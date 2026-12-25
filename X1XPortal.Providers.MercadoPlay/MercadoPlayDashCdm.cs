using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.RegularExpressions;
using System.Runtime.InteropServices;
using X1XPortalClient.Abstractions;
using TrackPlan = X1XPortalClient.MercadoPlay.MercadoPlayDashCdm.TrackPlan;

namespace X1XPortalClient.MercadoPlay;

/// <summary>
/// Starts DRM-gated DASH playback the way the reference plugin does with Kodi
/// inputstream.adaptive: parse the SSAI manifest, obtain content keys through
/// the user-installed Widevine CDM module (<see cref="WidevineCdmHost"/>),
/// decrypt CENC segments on the fly and serve a clear synthesized manifest on a
/// loopback port for mpv/VLC.
///
/// Returns null when no CDM module is installed, the license cannot be
/// obtained, or the manifest carries no encrypted track — the caller then
/// falls back to clear playback.
/// </summary>
public static class MercadoPlayDashCdm
{
    private const string WidevinePss = "edef8ba9-79d6-4ace-a3c8-27dcd51d21ed";

    /// <summary>Optional trace hook (set by the host app / test harness).</summary>
    public static Action<string>? Log;

    /// <summary>One selected track: loopback route index, template and key info.</summary>
    public sealed record TrackPlan(
        bool IsVideo,
        string? Lang,
        string InitUrl,
        string MediaTemplate,
        int StartNumber,
        byte[]? Kid,
        string? PsshBase64,
        int PerSampleIvSize,
        byte[] ConstantIv);

    public sealed record Plan(
        IReadOnlyList<TrackPlan> Tracks,
        IReadOnlyList<TrackPlan> AudioTracks,
        int SelectedAudioIndex,
        string SynthesizedMpd,
        string? LicenseUrl,
        IReadOnlyDictionary<string, string> LicenseHeaders);

    /// <summary>Everything resolved for one playback.</summary>
    public sealed record Resolved(
        Plan Plan,
        byte[] VideoInitClear,
        IReadOnlyDictionary<int, byte[]> AudioInitClear,
        IWidevineCdm Cdm,
        string? SubtitlePath);

    /// <summary>Resolve playback: fetch the manifest, pick tracks, fetch +
    /// apply licenses through the CDM, synthesize the clear manifest, download
    /// clear inits. Disposes its CDM on failure. Null when not startable.</summary>
    public static async Task<Resolved?> ResolveAsync(
        MercadoPlayClient client,
        string manifestUrl,
        int maxHeight,
        string? licenseUrl,
        IReadOnlyDictionary<string, string> licenseHeaders,
        ProviderSubtitleOption? subtitle,
        CancellationToken ct)
    {
        // 1. CDM module must be installed.
        if (WidevineCdmHost.TryCreate(out _) is not { } cdm) { Log?.Invoke("ResolveAsync: no CDM"); return null; }
        Log?.Invoke($"ResolveAsync: CDM created ({(cdm is ChromeWidevineCdm cc ? cc.CdmVersion : "?")})");
        if (Environment.GetEnvironmentVariable("X1X_CDM_WARMUP_MS") is { } warm && int.TryParse(warm, out var warmMs) && warmMs > 0)
        {
            Log?.Invoke($"ResolveAsync: VMP warm-up delay {warmMs} ms");
            await Task.Delay(warmMs, ct).ConfigureAwait(false);
        }

        try
        {
            // 2. Manifest → tracks.
            string mpdText;
            try { mpdText = await client.DownloadManifestAsync(manifestUrl, ct).ConfigureAwait(false); }
            catch (Exception ex) { Log?.Invoke($"ResolveAsync: manifest download failed: {ex.Message}"); cdm.Dispose(); return null; }
            Log?.Invoke($"ResolveAsync: manifest downloaded ({mpdText.Length} chars)");
            try { var d = Path.Combine(AppContext.BaseDirectory, "cdm_dump"); Directory.CreateDirectory(d); File.WriteAllText(Path.Combine(d, "manifest.mpd"), mpdText); } catch { }

            var mpdBase = new Uri(manifestUrl).GetLeftPart(UriPartial.Authority);
            var tracks = DashMpd.ParseTracks(mpdText, mpdBase, maxHeight, out var audioTracks);
            if (tracks is null) { Log?.Invoke("ResolveAsync: ParseTracks returned null"); cdm.Dispose(); return null; }
            var video = tracks[0];
            Log?.Invoke($"ResolveAsync: parsed {tracks.Count} video track(s), {audioTracks.Count} audio track(s)");
            Log?.Invoke($"ResolveAsync: video track pssh={(video.PsshBase64 is null ? "null" : video.PsshBase64.Length + " b64 chars")} kid={FmtKid(video.Kid)}");
            Log?.Invoke($"ResolveAsync: video init URL = {video.InitUrl}");
            Log?.Invoke($"ResolveAsync: video media template = {video.MediaTemplate}");

            // 3. Video track: tenc from init + license.
            byte[] videoInit;
            try { videoInit = await client.DownloadAsync(video.InitUrl, ct).ConfigureAwait(false); }
            catch (Exception ex) { Log?.Invoke($"ResolveAsync: video init download failed: {ex.Message}"); cdm.Dispose(); return null; }
            Log?.Invoke($"ResolveAsync: video init downloaded ({videoInit.Length} bytes)");
            try { var dd = Path.Combine(AppContext.BaseDirectory, "cdm_dump"); Directory.CreateDirectory(dd); File.WriteAllBytes(Path.Combine(dd, "video_init_orig.bin"), videoInit); } catch { }
            var videoTenc = TencInfo.Parse(videoInit);
            var videoKid = videoTenc?.Kid is { Length: 16 } k ? k : video.Kid;
            var videoEncrypted = videoTenc?.IsEncrypted ?? true;
            Log?.Invoke($"ResolveAsync: video tenc parsed={(videoTenc is not null)} encrypted={videoEncrypted} kid={FmtKid(videoKid)} perSampleIv={videoTenc?.PerSampleIvSize} constIvLen={videoTenc?.ConstantIv.Length}");
            Log?.Invoke($"ResolveAsync: video init first bytes: {Convert.ToHexString(videoInit.AsSpan(0, Math.Min(64, videoInit.Length)).ToArray())}");
            if (videoEncrypted)
            {
                string? psshB64 = video.PsshBase64;
                if (psshB64 is null)
                {
                    var pssh = FindPssh(videoInit, WidevinePss);
                    if (pssh is not null) psshB64 = Convert.ToBase64String(pssh);
                }
                if (psshB64 is null || string.IsNullOrEmpty(licenseUrl)) { Log?.Invoke("ResolveAsync: no PSSH or no license URL"); cdm.Dispose(); return null; }
                byte[] psshBox;
                try { psshBox = Convert.FromBase64String(psshB64); }
                catch (Exception ex) { Log?.Invoke($"ResolveAsync: PSSH base64 decode failed: {ex.Message}"); cdm.Dispose(); return null; }
                byte[] challenge;
                try { challenge = cdm.Challenge(psshBox); }
                catch (Exception ex) { Log?.Invoke($"ResolveAsync: Challenge failed: {ex.Message}"); cdm.Dispose(); return null; }
                Log?.Invoke($"ResolveAsync: challenge built ({challenge.Length} bytes)");
                // dump raw challenge + license for protobuf analysis
                try
                {
                    var dir = Path.Combine(AppContext.BaseDirectory, "cdm_dump");
                    Directory.CreateDirectory(dir);
                    File.WriteAllBytes(Path.Combine(dir, "challenge.bin"), challenge);
                    Log?.Invoke($"ResolveAsync: dumped challenge.bin ({challenge.Length}) to {dir}");
                }
                catch (Exception ex) { Log?.Invoke($"ResolveAsync: dump failed: {ex.Message}"); }

                // The CDM may run several rounds: a certificate/individualization
                // exchange first (a 2-byte 08 04 challenge), then the actual
                // license request. Loop Update until the CDM has no follow-up.
                byte[]? license = await client.FetchLicenseAsync(licenseUrl, licenseHeaders, challenge, ct).ConfigureAwait(false);
                if (license is null) { Log?.Invoke("ResolveAsync: license fetch returned null"); cdm.Dispose(); return null; }
                Log?.Invoke($"ResolveAsync: license fetched ({license.Length} bytes) head={Convert.ToHexString(license.AsSpan(0, Math.Min(48, license.Length)).ToArray())}");
                var round = 0;
                byte[]? next;
                while (true)
                {
                    round++;
                    Log?.Invoke($"ResolveAsync: round {round} — calling Cdm.Update ({license.Length} bytes)");
                    try { next = cdm.Update(license); }
                    catch (Exception ex) { Log?.Invoke($"ResolveAsync: Update failed (round {round}): {ex.Message}"); cdm.Dispose(); return null; }
                    Log?.Invoke($"ResolveAsync: round {round} — Cdm.Update returned {(next is null ? "null (done)" : next.Length + " bytes")}");
                    try
                    {
                        var dir = Path.Combine(AppContext.BaseDirectory, "cdm_dump");
                        Directory.CreateDirectory(dir);
                        File.WriteAllBytes(Path.Combine(dir, $"license_round{round}.bin"), license);
                        if (next is not null) File.WriteAllBytes(Path.Combine(dir, $"challenge_round{round + 1}.bin"), next);
                    }
                    catch { /* best effort */ }
                    if (next is null) break;
                    Log?.Invoke($"ResolveAsync: round {round} done, follow-up challenge ({next.Length} bytes)");
                    license = await client.FetchLicenseAsync(licenseUrl, licenseHeaders, next, ct).ConfigureAwait(false);
                    if (license is null) { Log?.Invoke($"ResolveAsync: license fetch returned null (round {round + 1})"); cdm.Dispose(); return null; }
                    Log?.Invoke($"ResolveAsync: license fetched ({license.Length} bytes) head={Convert.ToHexString(license.AsSpan(0, Math.Min(48, license.Length)).ToArray())}");
                }
                Log?.Invoke($"ResolveAsync: license applied, keys loaded ({round} round(s))");
            }

            // Some services (DRMToday-style) issue several content keys whose IDs
            // only match *some* of the video AdaptationSets. E.g. MercadoPlay's
            // manifest has a 1080/720 AS with a KID absent from the license and a
            // 480..144 AS whose KID matches the "SD" key. Pick the candidate whose
            // KID actually has a usable key in this license.
            if (tracks.Count > 1)
            {
                IReadOnlyList<byte[]>? usable = cdm switch
                {
                    ChromeWidevineCdm c => c.UsableKeyIds,
                    ForgedWidevineCdm f => f.UsableKeyIds,
                    _ => null,
                };
                if (usable is { Count: > 0 })
                {
                    bool HasKey(MercadoPlayDashCdm.TrackPlan t) =>
                        t.Kid is { Length: 16 } k && usable.Any(u => u.AsSpan().SequenceEqual(k));
                    if (!HasKey(video))
                    {
                        var alt = tracks.FirstOrDefault(HasKey);
                        if (alt is not null)
                        {
                            Log?.Invoke($"ResolveAsync: video KID {FmtKid(video.Kid)} has no usable key; switching to candidate KID {FmtKid(alt.Kid)}");
                            video = alt;
                            try { videoInit = await client.DownloadAsync(video.InitUrl, ct).ConfigureAwait(false); }
                            catch (Exception ex) { Log?.Invoke($"ResolveAsync: alternate video init download failed: {ex.Message}"); cdm.Dispose(); return null; }
                            videoTenc = TencInfo.Parse(videoInit);
                            videoKid = videoTenc?.Kid is { Length: 16 } k2 ? k2 : video.Kid;
                            videoEncrypted = videoTenc?.IsEncrypted ?? true;
                            Log?.Invoke($"ResolveAsync: switched video: init {videoInit.Length} bytes kid={FmtKid(videoKid)} perSampleIv={videoTenc?.PerSampleIvSize}");
                        }
                        else Log?.Invoke("ResolveAsync: no video candidate has a usable license key");
                    }
                }
            }

            var videoPlan = video with
            {
                Kid = videoKid,
                PerSampleIvSize = videoTenc?.PerSampleIvSize ?? video.PerSampleIvSize,
                ConstantIv = videoTenc?.ConstantIv ?? video.ConstantIv,
            };

            // 4. Audio tracks: all of them, clear inits.
            var audioPlans = new List<TrackPlan>();
            var audioInits = new Dictionary<int, byte[]>();
            for (var i = 0; i < audioTracks.Count; i++)
            {
                var at = audioTracks[i];
                byte[] init;
                try { init = await client.DownloadAsync(at.InitUrl, ct).ConfigureAwait(false); }
                catch (Exception ex) { Log?.Invoke($"ResolveAsync: audio init download failed ({at.Lang}): {ex.Message}"); cdm.Dispose(); return null; }
                var tenc = TencInfo.Parse(init);
                if (tenc?.Kid is { Length: 16 } ak) at = at with { Kid = ak };
                audioPlans.Add(at with
                {
                    PerSampleIvSize = tenc?.PerSampleIvSize ?? at.PerSampleIvSize,
                    ConstantIv = tenc?.ConstantIv ?? at.ConstantIv,
                });
                audioInits[i] = ConvertInitToClear(init);
                Log?.Invoke($"ResolveAsync: audio track {i} ({at.Lang}) init {init.Length} bytes, tenc={(tenc is not null)}");
            }
            var selectedAudio = audioPlans.FindIndex(p =>
                string.Equals(p.Lang, "es", StringComparison.OrdinalIgnoreCase));
            if (selectedAudio < 0) selectedAudio = audioPlans.Count > 0 ? 0 : -1;

            var videoInitClear = ConvertInitToClear(videoInit);
            var plan = new Plan(
                new[] { videoPlan },
                audioPlans,
                selectedAudio,
                DashMpd.Synthesize(mpdText, new[] { videoPlan }, audioPlans, mpdBase),
                licenseUrl,
                licenseHeaders);
            Log?.Invoke($"ResolveAsync: plan built ({plan.SynthesizedMpd.Length} chars MPD, {audioPlans.Count} audio)");

            // 5. Subtitle → temp VTT file.
            string? subtitlePath = null;
            if (subtitle is not null && !string.IsNullOrEmpty(subtitle.Payload))
            {
                try
                {
                    var vtt = await client.DownloadAsync(subtitle.Payload, ct).ConfigureAwait(false);
                    subtitlePath = Path.Combine(Path.GetTempPath(),
                        "x1x-mp-" + Guid.NewGuid().ToString("N")[..8] + ".vtt");
                    await File.WriteAllBytesAsync(subtitlePath, vtt, ct).ConfigureAwait(false);
                }
                catch { subtitlePath = null; }
            }

            return new Resolved(plan, videoInitClear, audioInits, cdm, subtitlePath);
        }
        catch (Exception ex)
        {
            Log?.Invoke($"ResolveAsync: unexpected failure: {ex}");
            cdm.Dispose();
            return null;
        }
    }

    private static string FmtKid(byte[]? kid) =>
        kid is { Length: 16 } k ? Convert.ToHexString(k) : (kid is null ? "null" : $"len={kid.Length}");

    internal static string TruncTag(string s) =>
        s.Length <= 200 ? s : s[..200] + "…";

    /// <summary>Start the loopback server for a resolved plan and return the
    /// playback session.</summary>
    public static ProviderPlaybackSession Start(MercadoPlayClient client, Resolved resolved, string label = "Mercado Play · DASH (CDM)")
    {
        var server = new DashLoopbackServer(client, resolved);
        server.Start();
        return new CdmSession(server.BaseUrl + "/manifest.mpd", server, resolved.SubtitlePath, label);
    }

    /// <summary>Find the first pssh box whose system_id matches the hex string.
    /// systemHex may carry dashes (e.g. "edef8ba9-79d6-4ace-a3c8-27dcd51d21ed").</summary>
    private static byte[]? FindPssh(byte[] data, string systemHex)
    {
        var hex = systemHex.Replace("-", "");
        var sys = new byte[16];
        for (var i = 0; i < 16; i++) sys[i] = Convert.ToByte(hex.Substring(i * 2, 2), 16);
        for (var off = 0; off + 8 <= data.Length; off++)
        {
            if (!(data[off + 4] == (byte)'p' && data[off + 5] == (byte)'s' && data[off + 6] == (byte)'s' && data[off + 7] == (byte)'h'))
                continue;
            var size = BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(off, 4));
            if (size < 32 || off + size > data.Length) continue;
            if (!data.AsSpan(off + 8, 16).SequenceEqual(sys)) continue;
            return data.AsSpan(off, (int)size).ToArray();
        }
        return null;
    }

    /// <summary>Rewrite an encrypted init segment so the player sees a clear
    /// track: encv→avc1/mp4a, drop the sinf child. Sample lengths are
    /// unchanged, so all offsets remain valid.</summary>
    internal static byte[] ConvertInitToClear(byte[] init)
    {
        var data = init.ToArray();
        var stsd = FindBox(data, 0, data.Length, "stsd");
        if (stsd < 0) return data;
        var entry = FindSampleEntry(data, stsd, out var entryType, out var entrySize, out var childrenOffset);
        if (entry < 0 || (entryType != "encv" && entryType != "enca")) return data;

        // patch the type to the clear codec
        var clearType = entryType == "encv" ? "avc1" : "mp4a";
        data[entry + 4] = (byte)clearType[0];
        data[entry + 5] = (byte)clearType[1];
        data[entry + 6] = (byte)clearType[2];
        data[entry + 7] = (byte)clearType[3];

        // rebuild the entry keeping every child except sinf
        var co = childrenOffset;
        var entryEnd = entry + entrySize;
        var newChildren = new List<byte[]>();
        while (co + 8 <= entryEnd)
        {
            var cs = BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(co, 4));
            if (cs < 8 || co + cs > entryEnd) break;
            var ct = Encoding.ASCII.GetString(data, co + 4, 4);
            if (ct != "sinf") newChildren.Add(data.AsSpan(co, (int)cs).ToArray());
            co += (int)cs;
        }
        var childrenLen = newChildren.Sum(c => c.Length);
        var fixedLen = childrenOffset - entry; // entry header + fixed part
        var newEntrySize = fixedLen + childrenLen;
        var rebuilt = new byte[newEntrySize];
        Array.Copy(data, entry, rebuilt, 0, fixedLen);
        var p = fixedLen;
        foreach (var c in newChildren) { Array.Copy(c, 0, rebuilt, p, c.Length); p += c.Length; }
        BinaryPrimitives.WriteUInt32BigEndian(rebuilt.AsSpan(0, 4), (uint)newEntrySize);

        var before = data.AsSpan(0, entry).ToArray();
        var after = data.AsSpan(entry + entrySize).ToArray();
        var result = new byte[before.Length + rebuilt.Length + after.Length];
        Array.Copy(before, 0, result, 0, before.Length);
        Array.Copy(rebuilt, 0, result, before.Length, rebuilt.Length);
        Array.Copy(after, 0, result, before.Length + rebuilt.Length, after.Length);

        // shrink the ancestor box sizes (moov, trak, stbl, stsd)
        var delta = entrySize - newEntrySize;
        var moov = FindBoxType(result, 0, "moov");
        if (moov >= 0) ShrinkAncestors(result, moov, delta);
        return result;
    }

    /// <summary>Scan for a box type without validating its (possibly stale,
    /// stale = not yet shrunk) size field.</summary>
    private static int FindBoxType(byte[] data, int from, string type)
    {
        var needle = Encoding.ASCII.GetBytes(type);
        var idx = data.AsSpan(from).IndexOf(needle);
        return idx < 0 ? -1 : from + idx - 4;
    }

    private static void ShrinkAncestors(byte[] data, int rootOff, int delta)
    {
        // The stale size fields are exactly what we are fixing, so locate the
        // chain by type bytes only (FindBox would reject the oversized moov).
        var trak = FindBoxType(data, rootOff + 8, "trak");
        if (trak < 0) return;
        var mdia = FindBoxType(data, trak + 8, "mdia");
        var minf = mdia >= 0 ? FindBoxType(data, mdia + 8, "minf") : -1;
        var stbl = minf >= 0 ? FindBoxType(data, minf + 8, "stbl") : -1;
        var stsd = stbl >= 0 ? FindBoxType(data, stbl + 8, "stsd") : -1;
        if (stsd < 0) return;
        foreach (var off in new[] { rootOff, trak, mdia, minf, stbl, stsd })
        {
            var size = (int)BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(off, 4));
            if (size >= delta) BinaryPrimitives.WriteUInt32BigEndian(data.AsSpan(off, 4), (uint)(size - delta));
        }
    }

    private static int FindBox(byte[] data, int start, int end, string type)
    {
        for (var i = start; i + 8 <= end; i++)
        {
            if (!(data[i] == (byte)type[0] && data[i + 1] == (byte)type[1] && data[i + 2] == (byte)type[2] && data[i + 3] == (byte)type[3]))
                continue;
            var size = BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(i - 4, 4));
            if (size >= 8 && i - 4 + size <= end) return i - 4;
        }
        return -1;
    }

    private static int FindSampleEntry(byte[] data, int stsdOff, out string type, out int size, out int childrenOffset)
    {
        type = ""; size = 0; childrenOffset = 0;
        var count = (int)BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(stsdOff + 12, 4));
        var o = stsdOff + 16;
        for (var i = 0; i < count && o + 8 <= data.Length; i++)
        {
            var es = (int)BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(o, 4));
            var et = Encoding.ASCII.GetString(data, o + 4, 4);
            if (es < 8 || o + es > data.Length) break;
            if (et is "encv" or "enca")
            {
                type = et; size = es;
                // visual sample entry: 8-byte box header + 78 bytes fixed part;
                // audio sample entry: 8-byte box header + 28 bytes fixed part
                // (8 reserved + channelcount 2 + samplesize 2 + pre_defined 2 +
                //  reserved 2 + samplerate 4).
                childrenOffset = et == "encv" ? o + 8 + 78 : o + 8 + 28;
                return o;
            }
            o += es;
        }
        return -1;
    }

    private sealed class CdmSession : ProviderPlaybackSession
    {
        private readonly DashLoopbackServer _server;
        public CdmSession(string url, DashLoopbackServer server, string? subtitlePath, string label)
        {
            PrimaryUrl = url; Label = label; SubtitlePath = subtitlePath; _server = server;
        }
        public string PrimaryUrl { get; }
        public string? SecondaryUrl => null;
        public string Label { get; }
        public bool IsLive => false;
        public string? SubtitlePath { get; }
        public async ValueTask DisposeAsync()
        {
            await _server.DisposeAsync().ConfigureAwait(false);
        }
    }
}

/// <summary>MPD parsing + clear-manifest synthesis for the loopback server.</summary>
internal static class DashMpd
{
    private const string WidevinePss = "edef8ba9-79d6-4ace-a3c8-27dcd51d21ed";

    /// <summary>Resolves a relative URL against the DASH BaseURL chain. Each
    /// BaseURL entry in the chain replaces the previous base (per the DASH
    /// spec: a non-empty BaseURL overrides the inherited base), so the last
    /// entry wins; an absolute entry resets to itself.</summary>
    private static Uri Resolve(Uri chainBase, string url)
    {
        if (Uri.TryCreate(url, UriKind.Absolute, out var abs)) return abs;
        return new Uri(chainBase, url);
    }

    /// <summary>Reads the BaseURL entries inside an element body (the element's
    /// own tag is not included). Returns the last non-empty entry, or null.</summary>
    private static string? LastBaseUrl(string body)
    {
        string? last = null;
        foreach (Match m in Regex.Matches(body, "<BaseURL[^>]*>([^<]*)</BaseURL>"))
        {
            var v = m.Groups[1].Value.Trim();
            if (v.Length > 0) last = v;
        }
        return last;
    }

    public static List<MercadoPlayDashCdm.TrackPlan>? ParseTracks(
        string mpdText, string mpdBase, int maxHeight, out List<MercadoPlayDashCdm.TrackPlan> audioTracks)
    {
        audioTracks = new List<MercadoPlayDashCdm.TrackPlan>();
        var videoTracks = new List<MercadoPlayDashCdm.TrackPlan>();
        // MPD-level BaseURL (before the first Period) seeds the chain.
        var mpdBody = mpdText;
        var firstPeriod = mpdText.IndexOf("<Period", StringComparison.Ordinal);
        if (firstPeriod > 0) mpdBody = mpdText.Substring(0, firstPeriod);
        var baseUrl = LastBaseUrl(mpdBody) ?? mpdBase;

        var periodMatches = Regex.Matches(mpdText, "<Period[^>]*>([\\s\\S]*?)</Period>");
        if (MercadoPlayDashCdm.Log is not null)
        {
            var firstCp = mpdText.IndexOf("<ContentProtection", StringComparison.Ordinal);
            MercadoPlayDashCdm.Log?.Invoke($"  [ParseTracks] first Period @ {mpdText.IndexOf("<Period", StringComparison.Ordinal)}, first ContentProtection @ {firstCp}, total CP = {Regex.Matches(mpdText, "<ContentProtection").Count}, periodMatches = {periodMatches.Count}");
            // which period contains the first CP?
            for (var pi = 0; pi < periodMatches.Count; pi++)
            {
                var body = periodMatches[pi].Groups[1].Value;
                var cpCount = Regex.Matches(body, "<ContentProtection").Count;
                if (cpCount > 0)
                {
                    MercadoPlayDashCdm.Log?.Invoke($"  [ParseTracks] period[{pi}] ({body.Length} chars) has {cpCount} CP(s)");
                    break;
                }
            }
            // dump period[0] structure: how many AdaptationSets, where are they
            if (periodMatches.Count > 0)
            {
                var p0 = periodMatches[0].Groups[1].Value;
                var asCount = Regex.Matches(p0, "<AdaptationSet").Count;
                MercadoPlayDashCdm.Log?.Invoke($"  [ParseTracks] period[0]: {asCount} AdaptationSet(s), {Regex.Matches(p0, "<ContentProtection").Count} CP(s)");
                // show the first 600 chars of period[0]
                MercadoPlayDashCdm.Log?.Invoke($"  [ParseTracks] period[0] head: {MercadoPlayDashCdm.TruncTag(p0.Substring(0, Math.Min(600, p0.Length)))}");
            }
        }
        foreach (Match pm in periodMatches)
        {
            var period = pm.Groups[1].Value;
            // Period-level BaseURL overrides the MPD-level base for this period.
            var periodBase = LastBaseUrl(period) ?? baseUrl;

            var asMatches = Regex.Matches(period, "<AdaptationSet[^>]*>([\\s\\S]*?)</AdaptationSet>");
            foreach (Match asm in asMatches)
            {
                var asTag = asm.Value.Substring(0, asm.Value.IndexOf('>') + 1);
                var asBody = asm.Groups[1].Value;
                var isVideo = asTag.Contains("mimeType=\"video/", StringComparison.Ordinal);
                var isAudio = asTag.Contains("mimeType=\"audio/", StringComparison.Ordinal);
                if (!isVideo && !isAudio) continue;

                // AdaptationSet-level BaseURL overrides the period base.
                var asBase = LastBaseUrl(asBody) ?? periodBase;

                var langM = Regex.Match(asTag, "lang=\"([^\"]+)\"");
                var lang = langM.Success ? langM.Groups[1].Value : null;

                string? kid = null, pssh = null;
                // ContentProtection may live in the AdaptationSet or at the Period
                // level (this CDN puts it at the Period level). Search the
                // AdaptationSet body first, then fall back to the whole Period.
                var cpMatches = Regex.Matches(asBody, "<ContentProtection[^>]*?(/>|>[\\s\\S]*?</ContentProtection>)");
                if (cpMatches.Count == 0)
                    cpMatches = Regex.Matches(period, "<ContentProtection[^>]*?(/>|>[\\s\\S]*?</ContentProtection>)");
                if (isVideo) MercadoPlayDashCdm.Log?.Invoke($"  [ParseTracks] video AdaptationSet: body={asBody.Length} chars, cpMatches={cpMatches.Count}, asTag={MercadoPlayDashCdm.TruncTag(asTag)}");
                // SSAI manifests interleave clear ad periods with ContentProtection-free
                // tracks and the DRM-protected main content. Only the protected
                // adaptation sets can be played through the CDM; skip the clear ones.
                if (cpMatches.Count == 0)
                {
                    if (isVideo) MercadoPlayDashCdm.Log?.Invoke("  [ParseTracks] skipping unprotected AdaptationSet (clear ad/period)");
                    continue;
                }
                foreach (Match cp in cpMatches)
                {
                    var cpText = cp.Value;
                    var kidM = Regex.Match(cpText, "default_KID=\"([0-9a-fA-F-]+)\"");
                    if (kidM.Success) kid = kidM.Groups[1].Value.Replace("-", "");
                    if (cpText.Contains(WidevinePss, StringComparison.Ordinal))
                    {
                        var psshM = Regex.Match(cpText, "<cenc:pssh[^>]*>([^<]+)</cenc:pssh>");
                        if (psshM.Success) pssh = psshM.Groups[1].Value.Trim();
                    }
                }
                if (isVideo) MercadoPlayDashCdm.Log?.Invoke($"  [ParseTracks] after CP loop: kid={kid ?? "null"}, pssh={(pssh is null ? "null" : pssh.Length + " chars")}");
                // If still no PSSH/KID, scan the WHOLE manifest for the first
                // Widevine ContentProtection (some CDNs scatter CP across periods).
                if (pssh is null && isVideo)
                {
                    var allCp = Regex.Matches(mpdText, "<ContentProtection[^>]*?(/>|>[\\s\\S]*?</ContentProtection>)");
                    foreach (Match cp in allCp)
                    {
                        var cpText = cp.Value;
                        if (kid is null)
                        {
                            var kidM = Regex.Match(cpText, "default_KID=\"([0-9a-fA-F-]+)\"");
                            if (kidM.Success) kid = kidM.Groups[1].Value.Replace("-", "");
                        }
                        if (cpText.Contains(WidevinePss, StringComparison.Ordinal))
                        {
                            var psshM = Regex.Match(cpText, "<cenc:pssh[^>]*>([^<]+)</cenc:pssh>");
                            if (psshM.Success) { pssh = psshM.Groups[1].Value.Trim(); break; }
                        }
                    }
                    MercadoPlayDashCdm.Log?.Invoke($"  [ParseTracks] whole-manifest scan: kid={kid ?? "null"}, pssh={(pssh is null ? "null" : pssh.Length + " chars")}");
                }
                byte[]? kidBytes = null;
                if (kid is { Length: 32 })
                {
                    try { kidBytes = Convert.FromHexString(kid); } catch { kidBytes = null; }
                }

                var repMatches = Regex.Matches(asBody, "<Representation[^>]*?(/>|>[\\s\\S]*?</Representation>)");
                Match? chosen = null;
                if (isVideo)
                {
                    var bestH = -1;
                    foreach (Match rep in repMatches)
                    {
                        var hM = Regex.Match(rep.Value, "height=\"(\\d+)\"");
                        if (!hM.Success) continue;
                        var h = int.Parse(hM.Groups[1].Value, CultureInfo.InvariantCulture);
                        if (h <= maxHeight && h > bestH) { bestH = h; chosen = rep; }
                    }
                    if (chosen is null && repMatches.Count > 0) chosen = repMatches[0];
                }
                else if (repMatches.Count > 0) chosen = repMatches[0];
                if (chosen is null) continue;

                // Representation-level BaseURL overrides the adaptation base.
                var repBase = LastBaseUrl(chosen.Value) ?? asBase;

                var segTM = Regex.Match(chosen.Value, "<SegmentTemplate[^>]*?(/>|>[\\s\\S]*?</SegmentTemplate>)");
                if (!segTM.Success) continue;
                var initM = Regex.Match(segTM.Value, "initialization=\"([^\"]+)\"");
                var mediaM = Regex.Match(segTM.Value, "media=\"([^\"]+)\"");
                var startM = Regex.Match(segTM.Value, "startNumber=\"(\\d+)\"");
                if (!initM.Success || !mediaM.Success) continue;

                var initUrl = Resolve(new Uri(repBase), initM.Groups[1].Value).ToString();
                // Resolve the media template against the SAME base as the init
                // (the representation BaseURL chain), not against the init URL:
                // templates like "../<hash>/<hash>/index_...$Number$.mp4" would
                // otherwise double the directory.
                var mediaTemplate = Resolve(new Uri(repBase), mediaM.Groups[1].Value).ToString();
                var plan = new MercadoPlayDashCdm.TrackPlan(
                    isVideo, lang, initUrl, mediaTemplate,
                    startM.Success ? int.Parse(startM.Groups[1].Value, CultureInfo.InvariantCulture) : 1,
                    kidBytes, pssh, 0, Array.Empty<byte>());
                if (isVideo) { videoTracks.Add(plan); continue; }
                // SSAI repeats the same audio AdaptationSets in every protected
                // period: keep only one plan per language/init URL.
                if (!audioTracks.Any(a => a.Lang == plan.Lang && a.InitUrl == plan.InitUrl))
                    audioTracks.Add(plan);
            }
        }
        return videoTracks.Count > 0 ? videoTracks : null;
    }

    /// <summary>Synthesize the clear manifest: route every SegmentTemplate URL
    /// through the loopback server and strip ContentProtection.</summary>
    public static string Synthesize(string mpdText, IReadOnlyList<MercadoPlayDashCdm.TrackPlan> videoPlans,
        IReadOnlyList<MercadoPlayDashCdm.TrackPlan> audioPlans, string mpdBase)
    {
        var sb = new StringBuilder(mpdText.Length);
        var pos = 0;
        foreach (Match m in Regex.Matches(mpdText, "<SegmentTemplate[^>]*?(/>|>[\\s\\S]*?</SegmentTemplate>)"))
        {
            sb.Append(mpdText, pos, m.Index - pos);
            var seg = m.Value;
            var initM = Regex.Match(seg, "initialization=\"([^\"]+)\"");
            if (initM.Success)
            {
                // Match by the init file name: the templates are relative to the
                // representation BaseURL chain which we don't carry through here.
                var initVal = initM.Groups[1].Value;
                var name = initVal.Substring(initVal.LastIndexOf('/') + 1);
                var idx = -1;
                for (var v = 0; v < videoPlans.Count; v++)
                    if (videoPlans[v].InitUrl.EndsWith("/" + name, StringComparison.Ordinal)) { idx = v; break; }
                if (idx < 0)
                    for (var a = 0; a < audioPlans.Count; a++)
                        if (audioPlans[a].InitUrl.EndsWith("/" + name, StringComparison.Ordinal)) { idx = 1 + a; break; }
                if (idx >= 0)
                {
                    seg = Regex.Replace(seg, "initialization=\"[^\"]+\"", $"initialization=\"/t/{idx}/init\"");
                    seg = Regex.Replace(seg, "media=\"[^\"]+\"", $"media=\"/t/{idx}/$Number$\"");
                }
            }
            sb.Append(seg);
            pos = m.Index + m.Length;
        }
        sb.Append(mpdText, pos, mpdText.Length - pos);
        var result = sb.ToString();
        result = Regex.Replace(result, "<ContentProtection[^>]*?(/>|>[\\s\\S]*?</ContentProtection>)", "");
        // Drop AdaptationSets we could not route through the loopback server
        // (their KID has no usable license key, or subtitle tracks handled
        // separately): the player must not pick them.
        result = Regex.Replace(result, "<AdaptationSet[^>]*>[\\s\\S]*?</AdaptationSet>", mm =>
            mm.Value.Contains("initialization=\"/t/", StringComparison.Ordinal) ? mm.Value : "");
        // Strip BaseURL elements: the rewritten "/t/..." paths must resolve
        // against the loopback manifest URL, not the original CDN BaseURL.
        result = Regex.Replace(result, "<BaseURL[^>]*>[\\s\\S]*?</BaseURL>", "");
        // Drop Period elements left without any AdaptationSet (the clear ad
        // periods): players choke on empty leading periods.
        result = Regex.Replace(result, "<Period[^>]*>[\\s\\S]*?</Period>",
            pm => pm.Value.Contains("<AdaptationSet", StringComparison.Ordinal) ? pm.Value : "");
        // Within the kept AdaptationSets, drop Representations that were not
        // routed (different resolutions sharing the same AS, unrouteable subs).
        result = Regex.Replace(result, "<Representation[^>]*?(/>|>[\\s\\S]*?</Representation>)", rm =>
            rm.Value.Contains("/t/", StringComparison.Ordinal) ? rm.Value : "");
        return result;
    }
}

/// <summary>The tenc box of an encrypted sample entry: encryption defaults and
/// the per-sample IV size.</summary>
internal sealed class TencInfo
{
    public bool IsEncrypted = true;
    public int PerSampleIvSize;
    public byte[] Kid = Array.Empty<byte>();
    public byte[] ConstantIv = Array.Empty<byte>();

    public static TencInfo? Parse(byte[] init)
    {
        for (var i = 4; i + 8 <= init.Length; i++)
        {
            if (!(init[i] == (byte)'t' && init[i + 1] == (byte)'e' && init[i + 2] == (byte)'n' && init[i + 3] == (byte)'c'))
                continue;
            var size = BinaryPrimitives.ReadUInt32BigEndian(init.AsSpan(i - 4, 4));
            if (size < 22 || i + size > init.Length) continue;
            var version = init[i + 4];
            var o = i + 8;
            o += 2; // reserved byte + (crypt/skip nibbles for v1, reserved for v0)
            var isEnc = init[o]; o += 1;
            var perIv = init[o]; o += 1;
            if (o + 16 > init.Length) continue;
            var kid = init.AsSpan(o, 16).ToArray(); o += 16;
            byte[] constIv = Array.Empty<byte>();
            if (perIv == 0 && o < init.Length)
            {
                var cSize = init[o]; o += 1;
                if (cSize > 0 && o + cSize <= init.Length) constIv = init.AsSpan(o, cSize).ToArray();
            }
            return new TencInfo { IsEncrypted = isEnc != 0, PerSampleIvSize = perIv, Kid = kid, ConstantIv = constIv };
        }
        return null;
    }
}

/// <summary>Loopback HTTP server: serves the synthesized clear manifest and
/// decrypts CENC segments on the fly. Raw TcpListener (no URL-ACL needed).</summary>
internal sealed class DashLoopbackServer : IAsyncDisposable
{
    private readonly MercadoPlayClient _client;
    private readonly MercadoPlayDashCdm.Resolved _resolved;
    private readonly TcpListener _listener;
    private readonly CancellationTokenSource _cts = new();
    private Task? _acceptLoop;
    private readonly object _decryptGate = new();
    private readonly Dictionary<int, long> _nextSample = new();

    public int Port { get; }
    public string BaseUrl => $"http://127.0.0.1:{Port}";

    public DashLoopbackServer(MercadoPlayClient client, MercadoPlayDashCdm.Resolved resolved)
    {
        _client = client;
        _resolved = resolved;
        var probe = new TcpListener(IPAddress.Loopback, 0);
        probe.Start();
        Port = ((IPEndPoint)probe.LocalEndpoint).Port;
        probe.Stop();
        _listener = new TcpListener(IPAddress.Loopback, Port);
    }

    public void Start()
    {
        _listener.Start();
        _acceptLoop = Task.Run(() => AcceptLoopAsync(_cts.Token));
    }

    private async Task AcceptLoopAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            TcpClient client;
            try { client = await _listener.AcceptTcpClientAsync(ct).ConfigureAwait(false); }
            catch { break; }
            _ = Task.Run(() => HandleClientAsync(client, ct), ct);
        }
    }

    private async Task HandleClientAsync(TcpClient tcp, CancellationToken ct)
    {
        try
        {
            using (tcp)
            {
                var stream = tcp.GetStream();
                var head = new List<byte>(512);
                var buf = new byte[512];
                while (true)
                {
                    var n = await stream.ReadAsync(buf, ct).ConfigureAwait(false);
                    if (n <= 0) return;
                    head.AddRange(buf.AsSpan(0, n));
                    if (head.Count >= 4 && head[^4] == 13 && head[^3] == 10 && head[^2] == 13 && head[^1] == 10) break;
                    if (head.Count > 32 * 1024) return;
                }
                var request = Encoding.ASCII.GetString(head.ToArray());
                var line1 = request.Split("\r\n", StringSplitOptions.None)[0];
                var parts = line1.Split(' ');
                if (parts.Length < 2) return;
                var path = parts[1];

                if (path.StartsWith("/manifest.mpd", StringComparison.Ordinal))
                {
                    await WriteResponseAsync(stream, "application/dash+xml",
                        Encoding.UTF8.GetBytes(_resolved.Plan.SynthesizedMpd), ct).ConfigureAwait(false);
                    return;
                }

                var segM = Regex.Match(path, "^/t/(\\d+)(?:/(init|(\\d+)))?");
                if (!segM.Success) { await WriteResponseAsync(stream, "text/plain", Array.Empty<byte>(), ct).ConfigureAwait(false); return; }
                var idx = int.Parse(segM.Groups[1].Value, CultureInfo.InvariantCulture);

                TrackPlan? plan;
                if (idx == 0) plan = _resolved.Plan.Tracks.Count > 0 ? _resolved.Plan.Tracks[0] : null;
                else
                {
                    var ai = idx - 1;
                    plan = ai >= 0 && ai < _resolved.Plan.AudioTracks.Count ? _resolved.Plan.AudioTracks[ai] : null;
                }
                if (plan is null) { await WriteResponseAsync(stream, "text/plain", Array.Empty<byte>(), ct).ConfigureAwait(false); return; }

                if (segM.Groups[2].Value == "init")
                {
                    byte[] initClear;
                    if (idx == 0) initClear = _resolved.VideoInitClear;
                    else if (_resolved.AudioInitClear.TryGetValue(idx - 1, out var ic)) initClear = ic;
                    else { await WriteResponseAsync(stream, "text/plain", Array.Empty<byte>(), ct).ConfigureAwait(false); return; }
                    await WriteResponseAsync(stream, "video/mp4", initClear, ct).ConfigureAwait(false);
                    return;
                }

                if (long.TryParse(segM.Groups[3].Value, out var number))
                {
                    var segBytes = await FetchAndDecryptAsync(idx, plan, number, ct).ConfigureAwait(false);
                    await WriteResponseAsync(stream, "video/mp4", segBytes, ct).ConfigureAwait(false);
                    return;
                }

                await WriteResponseAsync(stream, "text/plain", Array.Empty<byte>(), ct).ConfigureAwait(false);
            }
        }
        catch { /* player disconnected */ }
    }

    private async Task<byte[]> FetchAndDecryptAsync(int idx, TrackPlan plan, long number, CancellationToken ct)
    {
        var url = plan.MediaTemplate
            .Replace("$Number%09d$", number.ToString().PadLeft(9, '0'))
            .Replace("$Number$", number.ToString(CultureInfo.InvariantCulture));
        if (!url.StartsWith("http", StringComparison.OrdinalIgnoreCase))
        {
            var baseUrl = _resolved.Plan.Tracks.Count > 0 ? _resolved.Plan.Tracks[0].InitUrl : _resolved.Plan.AudioTracks[0].InitUrl;
            url = new Uri(new Uri(baseUrl), url).ToString();
        }
        var data = await _client.DownloadAsync(url, ct).ConfigureAwait(false);

        lock (_decryptGate)
        {
            DecryptSegment(data, idx, plan, number);
        }
        return data;
    }

    /// <summary>Decrypt every CENC sample of one segment in place.</summary>
    private void DecryptSegment(byte[] data, int idx, TrackPlan plan, long number)
    {
        var moof = FindBox(data, 0, data.Length, "moof");
        if (moof < 0) return;
        var moofSize = (int)BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(moof, 4));
        var mdat = FindBox(data, moof + moofSize, data.Length, "mdat");
        if (mdat < 0) return;
        var mdatData = mdat + 8;
        var mdatPayload = (int)BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(mdat, 4)) - 8;

        var key = idx;
        if (!_nextSample.TryGetValue(key, out var baseNumber)) baseNumber = plan.StartNumber;

        var off = moof + 8;
        var moofEnd = moof + moofSize;
        var samplesThisSegment = 0;
        while (off + 8 <= moofEnd)
        {
            var size = (int)BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(off, 4));
            var type = Encoding.ASCII.GetString(data, off + 4, 4);
            if (size < 8 || off + size > moofEnd) break;
            if (type == "traf")
            {
                var n = DecryptTraf(data, off + 8, off + size, mdatData, mdatPayload, baseNumber, plan);
                if (n > 0) samplesThisSegment = n;
            }
            off += size;
        }

        _nextSample[key] = baseNumber + Math.Max(samplesThisSegment, 1);
    }

    private int DecryptTraf(byte[] data, int start, int end, int mdatData, int mdatPayload, long sampleBase, TrackPlan plan)
    {
        var trunOff = -1; var sencOff = -1;
        var off = start;
        while (off + 8 <= end)
        {
            var size = (int)BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(off, 4));
            var type = Encoding.ASCII.GetString(data, off + 4, 4);
            if (size < 8 || off + size > end) break;
            if (type == "trun") trunOff = off;
            if (type == "senc") sencOff = off;
            off += size;
        }
        if (trunOff < 0) return 0;

        var flags = (data[trunOff + 9] << 16) | (data[trunOff + 10] << 8) | data[trunOff + 11];
        var trunEnd = trunOff + (int)BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(trunOff, 4));

        // The MercadoPlay encoder declares trun version 1 while writing
        // version-0-sized fields (verified on a live segment: count=180,
        // data-offset 4B + 180×16B consumes the box exactly and the sample
        // sizes sum to the mdat payload). Try both field sizings and accept
        // the one that validates.
        List<int>? sampleSizes = null;
        foreach (var v in new[] { 0, 1 })
        {
            var p = trunOff + 12;
            if (p + 4 > trunEnd) continue;
            var trunCount = (int)BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(p, 4)); p += 4;
            if (trunCount <= 0 || trunCount > 100000) continue;
            if ((flags & 0x1) != 0) p += v == 0 ? 4 : 8;   // data-offset
            if ((flags & 0x4) != 0) p += 4;                 // first-sample-flags
            var sizes = new List<int>(trunCount);
            var ok = true;
            for (var i = 0; i < trunCount; i++)
            {
                if ((flags & 0x100) != 0) { if (p + 4 > trunEnd) { ok = false; break; } p += 4; }
                if ((flags & 0x200) != 0) { if (p + 4 > trunEnd) { ok = false; break; } sizes.Add((int)BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(p, 4))); p += 4; }
                if ((flags & 0x400) != 0) { if (p + 4 > trunEnd) { ok = false; break; } p += 4; }
                if ((flags & 0x800) != 0) { if (p + (v == 0 ? 4 : 8) > trunEnd) { ok = false; break; } p += v == 0 ? 4 : 8; }
            }
            if (!ok) continue;
            var sum = 0L; foreach (var s in sizes) sum += s;
            if (p == trunEnd && sum == mdatPayload && sizes.Count == trunCount)
            { sampleSizes = sizes; break; }
        }
        if (sampleSizes is null) return 0;
        var sampleCount = sampleSizes.Count;

        // Parse a standard senc: sample_count(4) + per-sample
        // senc entries are: [IV (8 bytes for version 0, 16 for version 1)]
        // and, when flags & 2 (UseSubSampleEncryption), [subsample_count(2) +
        // n*(clear(4)+enc(4))]. The per-sample IV comes from the senc itself
        // when the track's per-sample IV size is non-zero.
        var sencSubs = new List<List<CencSubsample>>(sampleCount);
        var sencIvs = new List<byte[]>(sampleCount);
        var sencValid = false;
        if (sencOff >= 0)
        {
            var sencSize = (int)BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(sencOff, 4));
            var sencEnd = sencOff + sencSize;
            var sencVersion = data[sencOff + 8];
            var sencFlags = (data[sencOff + 9] << 16) | (data[sencOff + 10] << 8) | data[sencOff + 11];
            var sencIvSize = sencVersion == 0 ? 8 : 16;
            var sp = sencOff + 12;
            if (sencOff + 12 <= sencEnd)
            {
                var sencCount = (int)BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(sp, 4)); sp += 4;
                if (sencCount == sampleCount)
                {
                    var parsed = 0;
                    for (var i = 0; i < sencCount; i++)
                    {
                        if (sp + sencIvSize > sencEnd) break;
                        var iv = data.AsSpan(sp, sencIvSize).ToArray(); sp += sencIvSize;
                        var subs = new List<CencSubsample>();
                        long total = 0;
                        if ((sencFlags & 2) != 0)
                        {
                            if (sp + 2 > sencEnd) break;
                            var subCount = (int)BinaryPrimitives.ReadUInt16BigEndian(data.AsSpan(sp, 2)); sp += 2;
                            for (var j = 0; j < subCount; j++)
                            {
                                if (sp + 6 > sencEnd) break;
                                // senc SubsampleEncryption: BytesOfClearData is 16-bit,
                                // BytesOfProtectedData is 32-bit.
                                var clearLen = (int)BinaryPrimitives.ReadUInt16BigEndian(data.AsSpan(sp, 2)); sp += 2;
                                var encLen = (int)BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(sp, 4)); sp += 4;
                                total += clearLen + encLen;
                                subs.Add(new CencSubsample(clearLen, encLen));
                            }
                        }
                        else
                        {
                            subs.Add(new CencSubsample(0, sampleSizes[i]));
                            total = sampleSizes[i];
                        }
                        if (total != sampleSizes[i]) break;
                        sencSubs.Add(subs);
                        sencIvs.Add(iv);
                        parsed++;
                    }
                    sencValid = parsed == sampleCount;
                }
            }
            if (!sencValid) { sencSubs.Clear(); sencIvs.Clear(); }
            MercadoPlayDashCdm.Log?.Invoke($"  [senc] valid={sencValid} count={sampleCount} version={sencVersion} flags=0x{sencFlags:X} ivSize={sencIvSize}" +
                (sencValid ? $" firstSubs={(sencSubs.Count > 0 ? sencSubs[0].Count : 0)} firstIv={Convert.ToHexString(sencIvs.Count > 0 ? sencIvs[0] : Array.Empty<byte>())}" : ""));
        }

        var kid = plan.Kid ?? Array.Empty<byte>();
        var cursor = mdatData; // samples are contiguous in mdat (sizes sum to the payload)
        for (var i = 0; i < sampleCount; i++)
        {
            var sampleSize = sampleSizes[i];
            if (sampleSize <= 0) continue;
            var subs = i < sencSubs.Count && sencSubs[i].Count > 0
                ? sencSubs[i]
                : new List<CencSubsample> { new(0, sampleSize) };
            var sampleNo = sampleBase + i;
            var iv = i < sencIvs.Count ? sencIvs[i] : BuildIv(plan, sampleNo);

            // For CENC, feed the CDM only the concatenated encrypted bytes as one
            // subsample block (see Kodi WVCencSingleSampleDecrypter: "CDM should
            // get 1 block of encrypted data per sample, encrypted data from all
            // subsamples should be formed into a contiguous block"). We put the
            // clear bytes back ourselves after decrypting.
            var cipherLen = 0;
            foreach (var sub in subs) cipherLen += sub.EncryptedBytes;
            if (cipherLen <= 0) { cursor += sampleSize; continue; }
            var cipher = new byte[cipherLen];
            var segs = new List<(int Off, int Len)>(subs.Count);
            var p = cursor;
            var cp = 0;
            foreach (var sub in subs)
            {
                p += sub.ClearBytes;
                if (sub.EncryptedBytes > 0)
                {
                    Array.Copy(data, p, cipher, cp, sub.EncryptedBytes);
                    segs.Add((p, sub.EncryptedBytes));
                    cp += sub.EncryptedBytes;
                }
                p += sub.EncryptedBytes;
            }
            // CENC CTR: the 8-byte per-sample IV is the leading half of the
            // 16-byte counter block (zero-padded).
            var iv16 = new byte[16];
            Array.Copy(iv, 0, iv16, 0, Math.Min(iv.Length, 16));
            try
            {
                var clear = _resolved.Cdm.Decrypt(cipher, kid, iv16, new[] { new CencSubsample(0, cipherLen) });
                var cl = 0;
                foreach (var s in segs) { Array.Copy(clear, cl, data, s.Off, s.Len); cl += s.Len; }
                if (i == 0) MercadoPlayDashCdm.Log?.Invoke($"  [decrypt] sample0 OK kid={Convert.ToHexString(kid)} subs={subs.Count} cipherLen={cipherLen} iv={Convert.ToHexString(iv)} out0={Convert.ToHexString(clear.AsSpan(0, Math.Min(16, clear.Length)).ToArray())}");
            }
            catch (Exception ex) { if (i == 0) MercadoPlayDashCdm.Log?.Invoke($"  [decrypt] sample0 FAILED kid={Convert.ToHexString(kid)}: {ex.Message}"); }
            cursor += sampleSize;
        }
        return sampleCount;
    }

    /// <summary>Build the per-sample IV. CENC places the sample number in the
    /// last 8 bytes of the counter block; a tenc constant IV (if any) forms the
    /// leading bytes. perSampleIvSize == 0 means a constant IV for every sample.</summary>
    private static byte[] BuildIv(TrackPlan plan, long sampleNo)
    {
        if (plan.PerSampleIvSize == 0 && plan.ConstantIv.Length > 0)
            return plan.ConstantIv;
        var iv = new byte[16];
        if (plan.ConstantIv.Length > 0)
            plan.ConstantIv.AsSpan(0, Math.Min(plan.ConstantIv.Length, 8)).CopyTo(iv);
        BinaryPrimitives.WriteInt64BigEndian(iv.AsSpan(8, 8), sampleNo);
        return iv;
    }

    private static async Task WriteResponseAsync(NetworkStream stream, string contentType, byte[] body, CancellationToken ct)
    {
        var header = $"HTTP/1.1 200 OK\r\nContent-Type: {contentType}\r\nContent-Length: {body.Length}\r\nCache-Control: no-cache\r\nConnection: close\r\n\r\n";
        var headerBytes = Encoding.ASCII.GetBytes(header);
        await stream.WriteAsync(headerBytes, ct).ConfigureAwait(false);
        await stream.WriteAsync(body, ct).ConfigureAwait(false);
        await stream.FlushAsync(ct).ConfigureAwait(false);
    }

    private static int FindBox(byte[] data, int start, int end, string type)
    {
        for (var i = start; i + 8 <= end; i++)
        {
            if (!(data[i] == (byte)type[0] && data[i + 1] == (byte)type[1] && data[i + 2] == (byte)type[2] && data[i + 3] == (byte)type[3]))
                continue;
            var size = BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(i - 4, 4));
            if (size >= 8 && i - 4 + size <= end) return i - 4;
        }
        return -1;
    }

    public async ValueTask DisposeAsync()
    {
        _cts.Cancel();
        try { _listener.Stop(); } catch { }
        if (_acceptLoop is not null) try { await _acceptLoop.ConfigureAwait(false); } catch { }
        _cts.Dispose();
        _resolved.Cdm.Dispose();
    }
}

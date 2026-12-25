using System.Buffers.Binary;
using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using X1XPortalClient.Abstractions;

namespace X1XPortalClient.Flow;

/// <summary>
/// Widevine DASH playback for Flow, modelled on the MercadoPlay DASH stack and
/// the Kodi inputstream.adaptive flow: parse the PRM content manifest, obtain
/// content keys through the Widevine CDM plugin (plugins\cdm — e.g. the forged
/// host over the browser's native widevinecdm.dll), decrypt CENC segments on the fly and serve a clear
/// synthesized manifest on a loopback port for mpv/VLC.
/// </summary>
public static class FlowDashCdm
{
    private const string WidevinePss = "edef8ba9-79d6-4ace-a3c8-27dcd51d21ed";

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
        FlowClient client,
        FlowContentSource source,
        int maxHeight,
        ProviderSubtitleOption? subtitle,
        CancellationToken ct)
    {
        // 1. A CDM plugin must be available (plugins\cdm).
        if (WidevineCdmHost.TryCreate(out _) is not { } cdm) return null;

        try
        {
            // 2. Manifest → tracks.
            string mpdText;
            try { mpdText = await client.DownloadManifestAsync(source.ContentUrl, ct).ConfigureAwait(false); }
            catch { cdm.Dispose(); return null; }

            var mpdBase = new Uri(source.ContentUrl).GetLeftPart(UriPartial.Authority);
            var tracks = DashMpd.ParseTracks(mpdText, mpdBase, maxHeight, out var audioTracks);
            if (tracks is null) { cdm.Dispose(); return null; }

            // 3. Video track: tenc from init + license.
            var video = tracks[0];
            byte[] videoInit;
            try { videoInit = await client.DownloadAsync(video.InitUrl, ct).ConfigureAwait(false); }
            catch { cdm.Dispose(); return null; }
            var videoTenc = TencInfo.Parse(videoInit);
            var videoKid = videoTenc?.Kid is { Length: 16 } k ? k : video.Kid;
            var videoEncrypted = videoTenc?.IsEncrypted ?? true;
            if (videoEncrypted)
            {
                string? psshB64 = video.PsshBase64;
                if (psshB64 is null)
                {
                    var pssh = FindPssh(videoInit, WidevinePss);
                    if (pssh is not null) psshB64 = Convert.ToBase64String(pssh);
                }
                if (psshB64 is null || string.IsNullOrEmpty(source.LicenseUrl)) { cdm.Dispose(); return null; }
                byte[] psshBox;
                try { psshBox = Convert.FromBase64String(psshB64); }
                catch { cdm.Dispose(); return null; }
                byte[] challenge;
                try { challenge = cdm.Challenge(psshBox); }
                catch { cdm.Dispose(); return null; }
                var licenseHeaders = BuildLicenseHeaders(client, source);
                byte[]? license = await client.FetchLicenseAsync(source.LicenseUrl, licenseHeaders, challenge, ct).ConfigureAwait(false);
                if (license is null) { cdm.Dispose(); return null; }
                // The CDM may run several rounds (certificate/individualization
                // first, then the license request). Loop until no follow-up.
                byte[]? next;
                while (true)
                {
                    try { next = cdm.Update(license); }
                    catch { cdm.Dispose(); return null; }
                    if (next is null) break;
                    license = await client.FetchLicenseAsync(source.LicenseUrl, licenseHeaders, next, ct).ConfigureAwait(false);
                    if (license is null) { cdm.Dispose(); return null; }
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
                catch { cdm.Dispose(); return null; }
                var tenc = TencInfo.Parse(init);
                if (tenc?.Kid is { Length: 16 } ak) at = at with { Kid = ak };
                audioPlans.Add(at with
                {
                    PerSampleIvSize = tenc?.PerSampleIvSize ?? at.PerSampleIvSize,
                    ConstantIv = tenc?.ConstantIv ?? at.ConstantIv,
                });
                audioInits[i] = ConvertInitToClear(init);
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
                source.LicenseUrl,
                BuildLicenseHeaders(client, source));

            // 5. Subtitle → temp VTT file.
            string? subtitlePath = null;
            if (subtitle is not null && !string.IsNullOrEmpty(subtitle.Payload))
            {
                try
                {
                    var vtt = await client.DownloadAsync(subtitle.Payload, ct).ConfigureAwait(false);
                    subtitlePath = Path.Combine(Path.GetTempPath(),
                        "x1x-flow-" + Guid.NewGuid().ToString("N")[..8] + ".vtt");
                    await File.WriteAllBytesAsync(subtitlePath, vtt, ct).ConfigureAwait(false);
                }
                catch { subtitlePath = null; }
            }

            return new Resolved(plan, videoInitClear, audioInits, cdm, subtitlePath);
        }
        catch
        {
            cdm.Dispose();
            return null;
        }
    }

    /// <summary>Start the loopback server for a resolved plan and return the
    /// playback session.</summary>
    public static ProviderPlaybackSession Start(FlowClient client, Resolved resolved, string label = "Flow · DASH (CDM)")
    {
        var server = new DashLoopbackServer(client, resolved);
        server.Start();
        return new CdmSession(server.BaseUrl + "/manifest.mpd", server, resolved.SubtitlePath, label);
    }

    /// <summary>Build the license POST headers the way the reference play
    /// endpoint does (drmheadersbuilder.py): accept, origin, referer,
    /// authorization Bearer {jwt}, content-type and the DRM token.</summary>
    private static Dictionary<string, string> BuildLicenseHeaders(FlowClient client, FlowContentSource source)
    {
        var token = (source.DrmToken ?? "").Replace("+", "%2B").Replace("=", "%3D");
        return new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["accept"] = "*/*",
            ["origin"] = "https://web.app.flow.com.ar",
            ["referer"] = "https://web.app.flow.com.ar",
            ["authorization"] = $"Bearer {client.Jwt}",
            ["content-type"] = "application/octet-stream",
            ["drm-token"] = token,
        };
    }

    /// <summary>Find the first pssh box whose system_id matches the hex string.</summary>
    private static byte[]? FindPssh(byte[] data, string systemHex)
    {
        var sys = new byte[16];
        for (var i = 0; i < 16; i++) sys[i] = Convert.ToByte(systemHex.Substring(i * 2, 2), 16);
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
        var moov = FindBox(result, 0, result.Length, "moov");
        if (moov >= 0) ShrinkAncestors(result, moov, delta);
        return result;
    }

    private static void ShrinkAncestors(byte[] data, int rootOff, int delta)
    {
        var moovSize = (int)BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(rootOff, 4));
        var trak = FindBox(data, rootOff, rootOff + moovSize, "trak");
        if (trak < 0) return;
        var trakSize = (int)BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(trak, 4));
        var stbl = FindBox(data, trak, trak + trakSize, "stbl");
        if (stbl < 0) return;
        var stblSize = (int)BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(stbl, 4));
        var stsd = FindBox(data, stbl, stbl + stblSize, "stsd");
        if (stsd < 0) return;
        foreach (var off in new[] { rootOff, trak, stbl, stsd })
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
                // audio sample entry: 8-byte box header + 8 reserved + 8 sound header
                childrenOffset = et == "encv" ? o + 8 + 78 : o + 8 + 8 + 8;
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

    public static List<FlowDashCdm.TrackPlan>? ParseTracks(
        string mpdText, string mpdBase, int maxHeight, out List<FlowDashCdm.TrackPlan> audioTracks)
    {
        audioTracks = new List<FlowDashCdm.TrackPlan>();
        var periodMatches = Regex.Matches(mpdText, "<Period[^>]*>([\\s\\S]*?)</Period>");
        foreach (Match pm in periodMatches)
        {
            var period = pm.Groups[1].Value;
            var asMatches = Regex.Matches(period, "<AdaptationSet[^>]*>([\\s\\S]*?)</AdaptationSet>");
            foreach (Match asm in asMatches)
            {
                var asTag = asm.Value.Substring(0, asm.Value.IndexOf('>') + 1);
                var asBody = asm.Groups[1].Value;
                var isVideo = asTag.Contains("mimeType=\"video/", StringComparison.Ordinal);
                var isAudio = asTag.Contains("mimeType=\"audio/", StringComparison.Ordinal);
                if (!isVideo && !isAudio) continue;

                var langM = Regex.Match(asTag, "lang=\"([^\"]+)\"");
                var lang = langM.Success ? langM.Groups[1].Value : null;

                string? kid = null, pssh = null;
                var cpMatches = Regex.Matches(asBody, "<ContentProtection[^>]*?(/>|>[\\s\\S]*?</ContentProtection>)");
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

                var segTM = Regex.Match(chosen.Value, "<SegmentTemplate[^>]*?(/>|>[\\s\\S]*?</SegmentTemplate>)");
                if (!segTM.Success) continue;
                var initM = Regex.Match(segTM.Value, "initialization=\"([^\"]+)\"");
                var mediaM = Regex.Match(segTM.Value, "media=\"([^\"]+)\"");
                var startM = Regex.Match(segTM.Value, "startNumber=\"(\\d+)\"");
                if (!initM.Success || !mediaM.Success) continue;

                var initUrl = new Uri(new Uri(mpdBase), initM.Groups[1].Value).ToString();
                var plan = new FlowDashCdm.TrackPlan(
                    isVideo, lang, initUrl, mediaM.Groups[1].Value,
                    startM.Success ? int.Parse(startM.Groups[1].Value, CultureInfo.InvariantCulture) : 1,
                    kidBytes, pssh, 0, Array.Empty<byte>());
                if (isVideo) return new List<FlowDashCdm.TrackPlan> { plan };
                audioTracks.Add(plan);
            }
        }
        return null;
    }

    /// <summary>Synthesize the clear manifest: route every SegmentTemplate URL
    /// through the loopback server and strip ContentProtection.</summary>
    public static string Synthesize(string mpdText, IReadOnlyList<FlowDashCdm.TrackPlan> videoPlans,
        IReadOnlyList<FlowDashCdm.TrackPlan> audioPlans, string mpdBase)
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
                var initUrl = new Uri(new Uri(mpdBase), initM.Groups[1].Value).ToString();
                var route = videoPlans.FirstOrDefault(p => p.InitUrl == initUrl);
                var isVideo = route is not null;
                if (route is null) route = audioPlans.FirstOrDefault(p => p.InitUrl == initUrl);
                if (route is not null)
                {
                    var idx = 0;
                    if (!isVideo)
                    {
                        for (var ai = 0; ai < audioPlans.Count; ai++)
                            if (audioPlans[ai].InitUrl == initUrl) { idx = 1 + ai; break; }
                    }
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
            if (version == 0) o += 1; // reserved
            o += 2; // crypt + skip byte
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
    private readonly FlowClient _client;
    private readonly FlowDashCdm.Resolved _resolved;
    private readonly TcpListener _listener;
    private readonly CancellationTokenSource _cts = new();
    private Task? _acceptLoop;
    private readonly object _decryptGate = new();
    private readonly Dictionary<int, long> _nextSample = new();

    public int Port { get; }
    public string BaseUrl => $"http://127.0.0.1:{Port}";

    public DashLoopbackServer(FlowClient client, FlowDashCdm.Resolved resolved)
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

                FlowDashCdm.TrackPlan? plan;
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

    private async Task<byte[]> FetchAndDecryptAsync(int idx, FlowDashCdm.TrackPlan plan, long number, CancellationToken ct)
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
    private void DecryptSegment(byte[] data, int idx, FlowDashCdm.TrackPlan plan, long number)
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

    private int DecryptTraf(byte[] data, int start, int end, int mdatData, int mdatPayload, long sampleBase, FlowDashCdm.TrackPlan plan)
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

        // Try both trun field sizings and accept the one that validates.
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
        // [subsample_count(2) + n*(clear(4)+enc(4))]. Accept it only when
        // every sample's encrypted span is a non-zero multiple of 16 and the
        // encrypted bytes sum exactly to the trun sample size; anything else
        // falls back to whole-sample CTR.
        var sencSubs = new List<List<CencSubsample>>(sampleCount);
        var sencValid = false;
        if (sencOff >= 0)
        {
            var sencSize = (int)BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(sencOff, 4));
            var sencEnd = sencOff + sencSize;
            var sp = sencOff + 12;
            if (sencOff + 12 <= sencEnd)
            {
                var sencCount = (int)BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(sp, 4)); sp += 4;
                if (sencCount == sampleCount)
                {
                    var parsed = 0;
                    for (var i = 0; i < sencCount; i++)
                    {
                        if (sp + 2 > sencEnd) break;
                        var subCount = (int)BinaryPrimitives.ReadUInt16BigEndian(data.AsSpan(sp, 2)); sp += 2;
                        var subs = new List<CencSubsample>(subCount);
                        var encSum = 0L;
                        for (var j = 0; j < subCount; j++)
                        {
                            if (sp + 8 > sencEnd) break;
                            var clearLen = (int)BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(sp, 4)); sp += 4;
                            var encLen = (int)BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(sp, 4)); sp += 4;
                            encSum += encLen;
                            if (encLen > 0 && encLen % 16 != 0) { encSum = -1; break; }
                            subs.Add(new CencSubsample(clearLen, encLen));
                        }
                        if (encSum <= 0 || encSum != sampleSizes[i]) break;
                        sencSubs.Add(subs);
                        parsed++;
                    }
                    sencValid = parsed == sampleCount;
                }
            }
            if (!sencValid) sencSubs.Clear();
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
            var iv = BuildIv(plan, sampleNo);
            var sample = data.AsSpan(cursor, sampleSize);
            try
            {
                var clear = _resolved.Cdm.Decrypt(sample, kid, iv, CollectionsMarshal.AsSpan(subs));
                clear.CopyTo(data.AsMemory(cursor, sampleSize));
            }
            catch { /* leave the sample as-is; player will fail on it */ }
            cursor += sampleSize;
        }
        return sampleCount;
    }

    /// <summary>Build the per-sample IV. CENC places the sample number in the
    /// last 8 bytes of the counter block; a tenc constant IV (if any) forms the
    /// leading bytes. perSampleIvSize == 0 means a constant IV for every sample.</summary>
    private static byte[] BuildIv(FlowDashCdm.TrackPlan plan, long sampleNo)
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
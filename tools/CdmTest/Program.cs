using System.Runtime.InteropServices;
using X1XPortalClient.Abstractions;
using X1XPortalClient.MercadoPlay;

// ─────────────────────────────────────────────────────────────────────────────
// CdmTest — exercises the Widevine CDM stack end-to-end.
//
//   default (no args): synthetic CDM test against the installed Chrome/Edge
//     widevinecdm.dll:
//       1. discovery + LoadLibrary + VerifyCdmHost_0 + InitializeCdmModule_4
//       2. CreateCdmInstance (interface 12 → 11 → 10) + Initialize/OnInitialized
//       3. CreateSessionAndGenerateRequest with a synthesized Widevine PSSH
//          → session id + license challenge bytes
//       4. Decrypt a synthetic CENC sample (whole-sample encryption)
//
//   "real": full MercadoPlay playback through the production stack:
//       1. search a real item (anonymous AVOD catalog)
//       2. resolve the web playback (DASH manifest + Widevine license info)
//       3. MercadoPlayDashCdm.ResolveAsync → CDM challenge → license fetch →
//          Update (keys loaded) → clear init segments
//       4. download a real media segment and decrypt it through the CDM
//
// Run:  dotnet run --project tools\CdmTest            (synthetic)
//       dotnet run --project tools\CdmTest -- real    (real MercadoPlay)
// ─────────────────────────────────────────────────────────────────────────────

internal static class Program
{
    private static void Main(string[] args)
    {
        var real = args.Length > 0 && args[0].Equals("real", StringComparison.OrdinalIgnoreCase);
        if (real) RunRealAsync().GetAwaiter().GetResult();
        else RunSynthetic();
    }

    // ─────────────────────────── synthetic test ───────────────────────────

    private static void RunSynthetic()
    {
        void LogCdm(string msg) { Console.WriteLine($"  [cdm] {msg}"); Console.Out.Flush(); }
        void LogDash(string msg) { Console.WriteLine($"  [dash] {msg}"); Console.Out.Flush(); }
        WidevineCdmHost.Log = LogCdm;
        MercadoPlayDashCdm.Log = LogDash;
        MercadoPlayClient.Log = LogDash;

        Console.WriteLine("== WidevineCdmHost discovery ==");
        var cdmPath = WidevineCdmHost.FindChromeCdm();
        Console.WriteLine($"native CDM: {cdmPath ?? "(none found)"}");
        if (cdmPath is null)
        {
            Console.WriteLine("No browser CDM found — install Chrome or Edge.");
            return;
        }
        var (exe, dll, exeSig, dllSig) = WidevineCdmHost.BrowserHostFiles();
        Console.WriteLine($"VMP host files: exe={exe ?? "(none)"} dll={dll ?? "(none)"}");
        Console.WriteLine($"VMP sig files:  exeSig={exeSig ?? "(none)"} dllSig={dllSig ?? "(none)"}");

        Console.WriteLine();
        Console.WriteLine("== creating CDM instance ==");
        IWidevineCdm cdm;
        try
        {
            cdm = WidevineCdmHost.TryCreate(out var cdmErr) ?? throw new Exception(cdmErr ?? "no CDM plugin");
        }
        catch (Exception ex)
        {
            Console.WriteLine($"FAILED: {ex.Message}");
            return;
        }
        Console.WriteLine($"CDM created ({(cdm is IWidevineCdmInfo ci ? ci.DisplayName : cdm.GetType().Name)})");

        // Synthesized Widevine PSSH (WidevinePsshData protobuf, scheme CENC,
        // one key id) — the same shape inputstream.adaptive builds.
        var kid = new byte[16];
        new Random(42).NextBytes(kid);
        var pssh = MakeWidevinePssh(kid);
        Console.WriteLine($"PSSH: {pssh.Length} bytes, base64: {Convert.ToBase64String(pssh)}");

        Console.WriteLine();
        Console.WriteLine("== Challenge (license request) ==");
        byte[] challenge;
        try
        {
            challenge = cdm.Challenge(pssh);
        }
        catch (Exception ex)
        {
            Console.WriteLine($"Challenge FAILED: {ex}");
            return;
        }
        Console.WriteLine($"challenge: {challenge.Length} bytes");
        Console.WriteLine($"challenge head (hex): {Convert.ToHexString(challenge.AsSpan(0, Math.Min(64, challenge.Length)).ToArray())}");

        Console.WriteLine();
        Console.WriteLine("== Decrypt (synthetic sample, no license yet) ==");
        // Whole-sample CENC: one subsample covering everything.
        var sample = new byte[4096];
        new Random(7).NextBytes(sample);
        var iv = new byte[16];
        new Random(8).NextBytes(iv);
        var subs = new[] { new CencSubsample(0, sample.Length) };
        try
        {
            var clear = cdm.Decrypt(sample, kid, iv, subs);
            Console.WriteLine($"Decrypt OK: {clear.Length} bytes (first bytes: {Convert.ToHexString(clear.Take(16).ToArray())})");
        }
        catch (Exception ex)
        {
            Console.WriteLine($"Decrypt note: {ex.Message}");
        }

        cdm.Dispose();
        Console.WriteLine();
        Console.WriteLine("done.");
    }

    // ─────────────────────────── real test ───────────────────────────

    private static async Task RunRealAsync()
    {
        Console.WriteLine("== MercadoPlay real end-to-end test ==");
        using var client = new MercadoPlayClient();

        // 1. search a real item
        Console.WriteLine();
        Console.WriteLine("== search ==");
        List<MpHit> hits;
        try { hits = await client.SearchAsync("batman", 10, CancellationToken.None); }
        catch (Exception ex) { Console.WriteLine($"search FAILED: {ex}"); return; }
        Console.WriteLine($"{hits.Count} hit(s)");
        foreach (var h in hits.Take(5))
            Console.WriteLine($"  {h.Id} — {h.Title} [{h.Type}] {(h.HasTrailer ? "(trailer)" : "")}");
        if (hits.Count == 0) { Console.WriteLine("no hits"); return; }

        // pick the first movie with full playback potential
        var pick = hits.FirstOrDefault(h => h.Type == "MOVIE") ?? hits[0];
        Console.WriteLine();
        Console.WriteLine($"== resolving web playback for {pick.Id} ({pick.Title}) ==");
        MpWebPlayback? web;
        try { web = await client.GetWebPlaybackAsync(pick.Id, 1080, CancellationToken.None); }
        catch (Exception ex) { Console.WriteLine($"GetWebPlaybackAsync FAILED: {ex}"); return; }
        if (web is null) { Console.WriteLine("no web playback returned"); return; }
        Console.WriteLine($"manifest:  {web.ManifestUrl ?? "(null)"}");
        Console.WriteLine($"license:   {web.LicenseUrl ?? "(null)"}");
        Console.WriteLine($"headers:   {web.LicenseHeaders.Count}");
        foreach (var (k, v) in web.LicenseHeaders) Console.WriteLine($"  {k}: {Truncate(v, 80)}");
        Console.WriteLine($"subtitles: {web.Subtitles.Count}");
        Console.WriteLine($"session:   {web.SessionId ?? "(null)"}   title: {web.Title ?? "(null)"}");

        if (string.IsNullOrEmpty(web.ManifestUrl))
        {
            Console.WriteLine("manifest URL is null — cannot run the DASH CDM flow");
            return;
        }

        // dump the manifest structure for diagnosis
        Console.WriteLine();
        Console.WriteLine("== manifest structure ==");
        string mpdDump;
        try { mpdDump = await client.DownloadManifestAsync(web.ManifestUrl, CancellationToken.None); }
        catch (Exception ex) { Console.WriteLine($"manifest dump FAILED: {ex}"); return; }
        Console.WriteLine($"manifest length: {mpdDump.Length}");
        Console.WriteLine("--- MPD root tag ---");
        var mpdTag = System.Text.RegularExpressions.Regex.Match(mpdDump, "<MPD[^>]*>");
        Console.WriteLine(mpdTag.Success ? mpdTag.Value : "(no MPD tag)");
        Console.WriteLine("--- BaseURL elements ---");
        foreach (System.Text.RegularExpressions.Match bu in System.Text.RegularExpressions.Regex.Matches(mpdDump, "<BaseURL[^>]*>[^<]*</BaseURL>"))
            Console.WriteLine("  " + bu.Value);
        foreach (System.Text.RegularExpressions.Match bu in System.Text.RegularExpressions.Regex.Matches(mpdDump, "<BaseURL[^>]*/>"))
            Console.WriteLine("  " + bu.Value);
        Console.WriteLine("--- first video AdaptationSet (head) ---");
        var va = System.Text.RegularExpressions.Regex.Match(mpdDump, "<AdaptationSet[^>]*mimeType=\"video/[\\s\\S]*?</AdaptationSet>");
        Console.WriteLine(va.Success ? va.Value.Substring(0, Math.Min(2500, va.Value.Length)) : "(no video AdaptationSet)");

        // search the whole manifest for DRM markers
        Console.WriteLine();
        Console.WriteLine("== manifest DRM markers ==");
        foreach (var marker in new[] { "ContentProtection", "cenc:pssh", "default_KID", "data-aspect", "SampleAssist", "SampleAuxiliaryInformation" })
        {
            var cnt = System.Text.RegularExpressions.Regex.Matches(mpdDump, System.Text.RegularExpressions.Regex.Escape(marker)).Count;
            Console.WriteLine($"  {marker}: {cnt}");
        }
        // show every ContentProtection element (first few, truncated)
        var cps = System.Text.RegularExpressions.Regex.Matches(mpdDump, "<ContentProtection[^>]*?(/>|>[\\s\\S]*?</ContentProtection>)");
        for (var i = 0; i < Math.Min(6, cps.Count); i++)
            Console.WriteLine($"  CP[{i}]: {Truncate(cps[i].Value, 400)}");

        // dump the init segment box structure
        Console.WriteLine();
        Console.WriteLine("== init segment structure ==");
        var initUrlDump = ResolveInitUrl(mpdDump, web.ManifestUrl);
        Console.WriteLine($"init URL: {initUrlDump}");
        byte[] initDump;
        try { initDump = await client.DownloadAsync(initUrlDump, CancellationToken.None); }
        catch (Exception ex) { Console.WriteLine($"init download FAILED: {ex}"); return; }
        Console.WriteLine($"init length: {initDump.Length}");
        DumpBoxes(initDump, 0, initDump.Length, 0);
        ScanFourcc(initDump, "init");

        // dump the first media segment too
        Console.WriteLine();
        Console.WriteLine("== first media segment structure ==");
        var mediaUrl = ResolveMediaUrl(mpdDump, web.ManifestUrl);
        Console.WriteLine($"media URL: {mediaUrl}");
        byte[] segDump;
        try { segDump = await client.DownloadAsync(mediaUrl, CancellationToken.None); }
        catch (Exception ex) { Console.WriteLine($"segment download FAILED: {ex}"); return; }
        Console.WriteLine($"segment length: {segDump.Length}");
        DumpBoxes(segDump, 0, segDump.Length, 0);
        ScanFourcc(segDump, "segment");

        // trun flags + first sample bytes
        var trunOff2 = FindChildBox(segDump, 100, 100 + 2232, "trun");
        if (trunOff2 >= 0)
        {
            var flags2 = (segDump[trunOff2 + 9] << 16) | (segDump[trunOff2 + 10] << 8) | segDump[trunOff2 + 11];
            Console.WriteLine($"trun flags: 0x{flags2:X6}");
            var p = trunOff2 + 12;
            var trunCount = (int)System.Buffers.Binary.BinaryPrimitives.ReadUInt32BigEndian(segDump.AsSpan(p, 4)); p += 4;
            Console.WriteLine($"trun sample count: {trunCount}");
            if ((flags2 & 0x1) != 0) { p += 4; Console.WriteLine("  (data-offset present)"); }
            if ((flags2 & 0x4) != 0) { p += 4; Console.WriteLine("  (first-sample-flags present)"); }
            // first sample size + flags + dts/pts
            if ((flags2 & 0x100) != 0) Console.WriteLine($"  sample[0] duration: {System.Buffers.Binary.BinaryPrimitives.ReadUInt32BigEndian(segDump.AsSpan(p, 4))}");
            if ((flags2 & 0x200) != 0) Console.WriteLine($"  sample[0] size: {System.Buffers.Binary.BinaryPrimitives.ReadUInt32BigEndian(segDump.AsSpan(p, 4))}");
            if ((flags2 & 0x400) != 0) Console.WriteLine($"  sample[0] flags: 0x{System.Buffers.Binary.BinaryPrimitives.ReadUInt32BigEndian(segDump.AsSpan(p, 4)):X8}");
        }
        // first bytes of mdat payload (encrypted samples look random; clear H.264 starts with NAL)
        var mdatOff = FindChildBox(segDump, 0, segDump.Length, "mdat");
        if (mdatOff >= 0)
        {
            var mdatData2 = mdatOff + 8;
            Console.WriteLine($"mdat payload first 32 bytes: {Convert.ToHexString(segDump.AsSpan(mdatData2, Math.Min(32, segDump.Length - mdatData2)).ToArray())}");
        }

        // 2. resolve through the production DASH CDM stack
        Console.WriteLine();
        Console.WriteLine("== MercadoPlayDashCdm.ResolveAsync ==");
        void LogDash(string msg) { Console.WriteLine($"  [dash] {msg}"); Console.Out.Flush(); }
        void LogCdm(string msg) { Console.WriteLine($"  [cdm] {msg}"); Console.Out.Flush(); }
        MercadoPlayDashCdm.Log = LogDash;
        WidevineCdmHost.Log = LogCdm;
        MercadoPlayClient.Log = LogDash;
        MercadoPlayDashCdm.Resolved? resolved;
        try
        {
            resolved = await MercadoPlayDashCdm.ResolveAsync(
                client, web.ManifestUrl, 1080, web.LicenseUrl, web.LicenseHeaders, null, CancellationToken.None);
        }
        catch (Exception ex) { Console.WriteLine($"ResolveAsync FAILED: {ex}"); return; }
        if (resolved is null) { Console.WriteLine("ResolveAsync returned null"); return; }

        var plan = resolved.Plan;
        Console.WriteLine($"tracks:      {plan.Tracks.Count} video, {plan.AudioTracks.Count} audio, selected audio index {plan.SelectedAudioIndex}");
        foreach (var t in plan.Tracks)
            Console.WriteLine($"  video: kid={FmtKid(t.Kid)} pssh={(t.PsshBase64 is null ? "none" : t.PsshBase64.Length + " b64")} init={Truncate(t.InitUrl, 90)}");
        foreach (var a in plan.AudioTracks)
            Console.WriteLine($"  audio[{a.Lang}]: kid={FmtKid(a.Kid)} init={Truncate(a.InitUrl, 90)}");
        Console.WriteLine($"video init clear: {resolved.VideoInitClear.Length} bytes");
        Console.WriteLine($"audio inits clear: {resolved.AudioInitClear.Count}");
        Console.WriteLine($"CDM: {(resolved.Cdm is IWidevineCdmInfo ci2 ? ci2.DisplayName : resolved.Cdm.GetType().Name)}");
        Console.WriteLine($"subtitle: {resolved.SubtitlePath ?? "(none)"}");
        Console.WriteLine($"synthesized MPD length: {plan.SynthesizedMpd.Length} chars");

        // dump the raw license response for protobuf analysis
        Console.WriteLine();
        Console.WriteLine("== raw license response ==");
        var licUrl2 = web.LicenseUrl ?? throw new InvalidOperationException("no license URL");
        var challenge2 = resolved.Cdm.Challenge(Convert.FromBase64String(
            System.Text.RegularExpressions.Regex.Match(
                System.Text.RegularExpressions.Regex.Match(mpdDump, "<ContentProtection[^>]*?edef8ba9[\\s\\S]*?</ContentProtection>").Value,
                "<cenc:pssh[^>]*>([^<]+)</cenc:pssh>").Groups[1].Value));
        Console.WriteLine($"challenge: {challenge2.Length} bytes head={Convert.ToHexString(challenge2.AsSpan(0, Math.Min(32, challenge2.Length)).ToArray())}");
        byte[]? licRaw = await client.FetchLicenseAsync(licUrl2, web.LicenseHeaders, challenge2, CancellationToken.None);
        if (licRaw is not null)
        {
            Console.WriteLine($"license: {licRaw.Length} bytes");
            Console.WriteLine(Convert.ToHexString(licRaw));
            // Run the CDM through every round so the final license lands in the dump.
            byte[]? nxt = licRaw;
            var r = 0;
            while (nxt is not null)
            {
                r++;
                byte[]? follow;
                try { follow = resolved.Cdm.Update(nxt); }
                catch (Exception ex) { Console.WriteLine($"Update round {r} failed: {ex.Message}"); break; }
                Console.WriteLine($"round {r}: update resolved{(follow is null ? " (no follow-up)" : $", follow-up {follow.Length} bytes")}");
                if (follow is null) break;
                nxt = await client.FetchLicenseAsync(licUrl2, web.LicenseHeaders, follow, CancellationToken.None);
                if (nxt is null) { Console.WriteLine($"round {r + 1}: license fetch null"); break; }
                Console.WriteLine($"round {r + 1}: license {nxt.Length} bytes field10={LicenceField10(nxt)}");
            }
        }

        // 3. download a real media segment and decrypt it through the CDM
        Console.WriteLine();
        Console.WriteLine("== download + decrypt a real segment ==");
        var video = plan.Tracks[0];

        // 2b. exercise the production loopback server path FIRST (fresh CDM key state:
        // a failed Decrypt can mark keys unusable, so no bad attempts before this).
        Console.WriteLine();
        Console.WriteLine("== loopback server fetch (production decrypt path) ==");
        try
        {
            await using var session = MercadoPlayDashCdm.Start(client, resolved);
            var loopBase = session.PrimaryUrl.Substring(0, session.PrimaryUrl.Length - "/manifest.mpd".Length);
            using var http = new HttpClient();
            var mpdViaLoop = await http.GetStringAsync(session.PrimaryUrl);
            Console.WriteLine($"loopback manifest: {mpdViaLoop.Length} chars; contains ContentProtection: {mpdViaLoop.Contains("ContentProtection")}; contains /t/0/: {mpdViaLoop.Contains("/t/0/")}");
            File.WriteAllText(Path.Combine(Path.GetTempPath(), "loop_manifest.mpd"), mpdViaLoop);
            var loopSeg = await http.GetByteArrayAsync(loopBase + "/t/0/" + video.StartNumber);
            var loopInit = await http.GetByteArrayAsync(loopBase + "/t/0/init");
            Console.WriteLine($"loopback segment: {loopSeg.Length} bytes; init: {loopInit.Length} bytes");
            File.WriteAllBytes(Path.Combine(Path.GetTempPath(), "loop_init.mp4"), loopInit);
            File.WriteAllBytes(Path.Combine(Path.GetTempPath(), "loop_seg.mp4"), loopSeg);
            Console.WriteLine(DescribeSegment(loopSeg));
            for (var ai = 1; ai <= 2; ai++)
            {
                var aInit = await http.GetByteArrayAsync(loopBase + "/t/" + ai + "/init");
                var aSeg = await http.GetByteArrayAsync(loopBase + "/t/" + ai + "/1");
                File.WriteAllBytes(Path.Combine(Path.GetTempPath(), "loop_aud" + ai + "_init.mp4"), aInit);
                File.WriteAllBytes(Path.Combine(Path.GetTempPath(), "loop_aud" + ai + "_seg.mp4"), aSeg);
                Console.WriteLine($"loopback audio {ai}: init {aInit.Length} seg {aSeg.Length}");
            }

            if (Environment.GetEnvironmentVariable("X1X_VLC_TEST") == "1")
            {
                Console.WriteLine("== launching VLC against loopback manifest ==");
                var vlc = @"C:\Program Files\VideoLAN\VLC\vlc.exe";
                var psi = new System.Diagnostics.ProcessStartInfo(vlc,
                    $"-I dummy --play-and-exit --no-video-title-show --run-time=20 --vout=dummy --aout=dummy --verbose=2 \"{session.PrimaryUrl}\" vlc://quit")
                { RedirectStandardError = true, RedirectStandardOutput = true, UseShellExecute = false };
                var vp = System.Diagnostics.Process.Start(psi)!;
                var errT = vp.StandardError.ReadToEndAsync();
                var outT = vp.StandardOutput.ReadToEndAsync();
                if (!vp.WaitForExit(40000)) { try { vp.Kill(true); } catch { } Console.WriteLine("vlc timeout -> killed"); }
                Console.WriteLine("vlc exit " + (vp.HasExited ? vp.ExitCode : -999));
                var ve = errT.GetAwaiter().GetResult();
                File.WriteAllText(Path.Combine(Path.GetTempPath(), "vlc_err.txt"), ve);
                File.WriteAllText(Path.Combine(Path.GetTempPath(), "vlc_out.txt"), outT.GetAwaiter().GetResult());
                Console.WriteLine("vlc stderr: " + ve.Substring(0, Math.Min(3000, ve.Length)));
            }
        }
        catch (Exception ex) { Console.WriteLine($"loopback test failed: {ex.Message}"); }

        if (Environment.GetEnvironmentVariable("X1X_DIRECT_DECRYPT") != "1")
        {
            // The loopback decrypt consumed the session's usable-key state: a failed
            // Decrypt can mark keys unusable. Skip the direct whole-sample experiment
            // unless explicitly requested.
            Console.WriteLine("(skipping direct whole-sample decrypt; set X1X_DIRECT_DECRYPT=1)");
            resolved.Cdm.Dispose();
            Console.WriteLine();
            Console.WriteLine("done.");
            return;
        }

        // segment template → first segment URL
        var segUrl = video.MediaTemplate
            .Replace("$Number%09d$", video.StartNumber.ToString().PadLeft(9, '0'))
            .Replace("$Number$", video.StartNumber.ToString(System.Globalization.CultureInfo.InvariantCulture));
        if (!segUrl.StartsWith("http", StringComparison.OrdinalIgnoreCase))
            segUrl = new Uri(new Uri(video.InitUrl), segUrl).ToString();
        Console.WriteLine($"segment URL: {Truncate(segUrl, 120)}");
        byte[] seg;
        try { seg = await client.DownloadAsync(segUrl, CancellationToken.None); }
        catch (Exception ex) { Console.WriteLine($"segment download FAILED: {ex}"); return; }
        Console.WriteLine($"segment: {seg.Length} bytes");

        // locate moof/mdat like the loopback server does
        var moof = FindBox(seg, 0, seg.Length, "moof");
        if (moof < 0) { Console.WriteLine("no moof box found"); return; }
        var moofSize = (int)System.Buffers.Binary.BinaryPrimitives.ReadUInt32BigEndian(seg.AsSpan(moof, 4));
        var mdat = FindBox(seg, moof + moofSize, seg.Length, "mdat");
        if (mdat < 0) { Console.WriteLine("no mdat box found"); return; }
        var mdatData = mdat + 8;
        var mdatPayload = (int)System.Buffers.Binary.BinaryPrimitives.ReadUInt32BigEndian(seg.AsSpan(mdat, 4)) - 8;
        Console.WriteLine($"moof @{moof} ({moofSize} b), mdat @{mdat} (payload {mdatPayload} b)");
        {
            var o = moof + 8;
            while (o + 8 <= moof + moofSize)
            {
                var sz = (int)System.Buffers.Binary.BinaryPrimitives.ReadUInt32BigEndian(seg.AsSpan(o, 4));
                var tp = System.Text.Encoding.ASCII.GetString(seg, o + 4, 4);
                Console.WriteLine($"  moof child: {tp} size={sz}");
                if (sz < 8) break;
                if (tp == "traf")
                {
                    var co = o + 8;
                    while (co + 8 <= o + sz)
                    {
                        var cs = (int)System.Buffers.Binary.BinaryPrimitives.ReadUInt32BigEndian(seg.AsSpan(co, 4));
                        var ct = System.Text.Encoding.ASCII.GetString(seg, co + 4, 4);
                        Console.WriteLine($"    traf child: {ct} size={cs} head={Convert.ToHexString(seg.AsSpan(co, Math.Min(16, cs)))}");
                        if (ct == "senc") Console.WriteLine($"      senc hex: {Convert.ToHexString(seg.AsSpan(co, Math.Min(cs, 96)))}");
                        if (ct == "sgpd" || ct == "sbgp") Console.WriteLine($"      {ct} full: {Convert.ToHexString(seg.AsSpan(co, cs))}");
                        if (cs < 8) break;
                        co += cs;
                    }
                }
                o += sz;
            }
        }

        // parse trun sample sizes (try both v0/v1 field sizings)
        var trunOff = FindChildBox(seg, moof + 8, moof + moofSize, "trun");
        if (trunOff < 0) { Console.WriteLine("no trun box found"); return; }
        var trunEnd = trunOff + (int)System.Buffers.Binary.BinaryPrimitives.ReadUInt32BigEndian(seg.AsSpan(trunOff, 4));
        var flags = (seg[trunOff + 9] << 16) | (seg[trunOff + 10] << 8) | seg[trunOff + 11];
        List<int>? sizes = null;
        foreach (var v in new[] { 0, 1 })
        {
            var p = trunOff + 12;
            if (p + 4 > trunEnd) continue;
            var count = (int)System.Buffers.Binary.BinaryPrimitives.ReadUInt32BigEndian(seg.AsSpan(p, 4)); p += 4;
            if (count <= 0 || count > 100000) continue;
            if ((flags & 0x1) != 0) p += v == 0 ? 4 : 8;
            if ((flags & 0x4) != 0) p += 4;
            var sz = new List<int>(count);
            var ok = true;
            for (var i = 0; i < count; i++)
            {
                if ((flags & 0x100) != 0) { if (p + 4 > trunEnd) { ok = false; break; } p += 4; }
                if ((flags & 0x200) != 0) { if (p + 4 > trunEnd) { ok = false; break; } sz.Add((int)System.Buffers.Binary.BinaryPrimitives.ReadUInt32BigEndian(seg.AsSpan(p, 4))); p += 4; }
                if ((flags & 0x400) != 0) { if (p + 4 > trunEnd) { ok = false; break; } p += 4; }
                if ((flags & 0x800) != 0) { if (p + (v == 0 ? 4 : 8) > trunEnd) { ok = false; break; } p += v == 0 ? 4 : 8; }
            }
            if (!ok) continue;
            var sum = 0L; foreach (var s in sz) sum += s;
            if (p == trunEnd && sum == mdatPayload && sz.Count == count) { sizes = sz; break; }
        }
        if (sizes is null) { Console.WriteLine("trun parse failed"); return; }
        Console.WriteLine($"samples: {sizes.Count}, first sizes: {string.Join(",", sizes.Take(5))}");

        // decrypt the first sample whole-sample CENC
        var kid = video.Kid ?? Array.Empty<byte>();
        var iv = new byte[16];
        System.Buffers.Binary.BinaryPrimitives.WriteInt64BigEndian(iv.AsSpan(8, 8), video.StartNumber);
        var sampleSize = sizes[0];
        var sample = seg.AsSpan(mdatData, sampleSize).ToArray();
        Console.WriteLine($"sample 0 first 32: {Convert.ToHexString(sample.AsSpan(0, Math.Min(32, sample.Length)).ToArray())}");
        {
            var p = 0; var nalOk = 0;
            while (p + 4 <= sample.Length)
            {
                var n = (int)System.Buffers.Binary.BinaryPrimitives.ReadUInt32BigEndian(sample.AsSpan(p, 4));
                if (n <= 0 || p + 4 + n > sample.Length) break;
                p += 4 + n; nalOk++;
            }
            Console.WriteLine($"sample 0 length-prefixed NAL walk: pos={p}/{sample.Length} nals={nalOk} => {(p == sample.Length ? "looks like CLEAR AVC" : "not clear AVC")}");
        }
        Console.WriteLine($"decrypting sample 0: {sampleSize} bytes, kid={FmtKid(kid)}");
        try
        {
            var clear = resolved.Cdm.Decrypt(sample, kid, iv, Array.Empty<CencSubsample>());
            Console.WriteLine($"Decrypt OK: {clear.Length} bytes");
            Console.WriteLine($"  clear head (hex): {Convert.ToHexString(clear.AsSpan(0, Math.Min(32, clear.Length)).ToArray())}");
            // A decrypted H.264 sample typically starts with a NAL header; show it.
            Console.WriteLine($"  first byte: 0x{clear[0]:X2}");
        }
        catch (Exception ex)
        {
            Console.WriteLine($"Decrypt FAILED: {ex.Message}");
            if (resolved.Cdm is IWidevineKeyInventory cc)
            {
                foreach (var k in cc.UsableKeyIds)
                {
                    try
                    {
                        var clear = resolved.Cdm.Decrypt(sample, k, iv, Array.Empty<CencSubsample>());
                        Console.WriteLine($"Decrypt OK with usable kid {Convert.ToHexString(k)}: {clear.Length} bytes, first=0x{clear[0]:X2}");
                        Console.WriteLine($"  clear head: {Convert.ToHexString(clear.AsSpan(0, Math.Min(32, clear.Length)).ToArray())}");
                    }
                    catch (Exception ex2) { Console.WriteLine($"  kid {Convert.ToHexString(k)}: {ex2.Message}"); }
                }
            }
        }

        resolved.Cdm.Dispose();
        Console.WriteLine();
        Console.WriteLine("done.");
    }

    // ─────────────────────────── helpers ───────────────────────────

    // License.platform_verification_status (field 10) inside SignedMessage.msg (field 2).
    private static int? LicenceField10(byte[] licence)
    {
        static long Varint(byte[] b, ref int p)
        {
            long r = 0; int s = 0;
            while (true) { var x = b[p++]; r |= (long)(x & 0x7f) << s; if ((x & 0x80) == 0) return r; s += 7; }
        }
        byte[]? msg = null;
        int p = 0;
        while (p < licence.Length)
        {
            var t = Varint(licence, ref p); var f = (int)(t >> 3); var w = (int)(t & 7);
            if (w == 0) Varint(licence, ref p);
            else if (w == 2) { var l = (int)Varint(licence, ref p); if (f == 2) msg = licence.AsSpan(p, l).ToArray(); p += l; }
            else break;
        }
        if (msg is null) return null;
        p = 0;
        while (p < msg.Length)
        {
            var t = Varint(msg, ref p); var f = (int)(t >> 3); var w = (int)(t & 7);
            if (w == 0) { var v = Varint(msg, ref p); if (f == 10) return (int)v; }
            else if (w == 2) { var l = (int)Varint(msg, ref p); p += l; }
            else break;
        }
        return null;
    }

    private static string FmtKid(byte[]? kid) =>
        kid is { Length: 16 } k ? Convert.ToHexString(k) : (kid is null ? "null" : $"len={kid.Length}");

    private static string Truncate(string s, int max) =>
        s.Length <= max ? s : s[..max] + "…";

    private static string DescribeSegment(byte[] seg)
    {
        var mf = FindBox(seg, 0, seg.Length, "moof");
        if (mf < 0) return "no moof";
        var ms = (int)System.Buffers.Binary.BinaryPrimitives.ReadUInt32BigEndian(seg.AsSpan(mf, 4));
        var md = FindBox(seg, mf + ms, seg.Length, "mdat");
        if (md < 0) return "no mdat";
        var head = seg.AsSpan(md + 8, Math.Min(32, seg.Length - (md + 8)));
        var around = seg.AsSpan(md + 8 + 750, Math.Min(60, Math.Max(0, seg.Length - (md + 8) - 750)));
        var extra = new System.Text.StringBuilder();
        foreach (var tag in new[] { "sgpd", "sbgp" })
        {
            var bi = FindBox(seg, 0, seg.Length, tag);
            if (bi >= 0)
            {
                var bs = (int)System.Buffers.Binary.BinaryPrimitives.ReadUInt32BigEndian(seg.AsSpan(bi, 4));
                extra.Append($"\n  {tag} full: {Convert.ToHexString(seg.AsSpan(bi, bs))}");
            }
        }
        return $"loopback sample first 32: {Convert.ToHexString(head.ToArray())}\n  loopback sample[750..810]: {Convert.ToHexString(around.ToArray())}" + extra;
    }

    private static int FindBox(byte[] data, int start, int end, string type)
    {
        for (var i = start; i + 8 <= end; i++)
        {
            if (!(data[i] == (byte)type[0] && data[i + 1] == (byte)type[1] && data[i + 2] == (byte)type[2] && data[i + 3] == (byte)type[3]))
                continue;
            var size = System.Buffers.Binary.BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(i - 4, 4));
            if (size >= 8 && i - 4 + size <= end) return i - 4;
        }
        return -1;
    }

    private static int FindChildBox(byte[] data, int start, int end, string type)
    {
        for (var i = start; i + 8 <= end; i++)
        {
            if (!(data[i] == (byte)type[0] && data[i + 1] == (byte)type[1] && data[i + 2] == (byte)type[2] && data[i + 3] == (byte)type[3]))
                continue;
            var size = System.Buffers.Binary.BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(i - 4, 4));
            if (size >= 8 && i - 4 + size <= end) return i - 4;
        }
        return -1;
    }

    /// <summary>Recursively dump the MP4 box tree of a buffer.</summary>
    private static void DumpBoxes(byte[] data, int start, int end, int depth)
    {
        var o = start;
        while (o + 8 <= end)
        {
            var size = (int)System.Buffers.Binary.BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(o, 4));
            if (size < 8 || o + size > end) break;
            var type = System.Text.Encoding.ASCII.GetString(data, o + 4, 4);
            Console.WriteLine($"{new string(' ', depth * 2)}{type} ({size} bytes @ {o})");
            // recurse into container boxes
            if (type is "moov" or "trak" or "mdia" or "minf" or "stbl" or "stsd" or "edts" or "dinf" or "mvex" or "moof" or "traf")
                DumpBoxes(data, o + 8, o + size, depth + 1);
            o += size;
        }
    }

    /// <summary>Scan a buffer for known MP4 fourcc markers and report offsets.</summary>
    private static void ScanFourcc(byte[] data, string label)
    {
        var markers = new[] { "pssh", "tenc", "senc", "sinf", "schm", "schi", "saiz", "saes", "encv", "enca", "avc1", "avc3", "mp4a", "stsd", "trun", "sidx", "styp", "uuid" };
        Console.WriteLine($"--- {label} fourcc scan ---");
        foreach (var m in markers)
        {
            var hits = new List<int>();
            for (var i = 0; i + 4 <= data.Length; i++)
            {
                if (data[i] == m[0] && data[i + 1] == m[1] && data[i + 2] == m[2] && data[i + 3] == m[3])
                    hits.Add(i - 4); // box start includes the size field before the type
            }
            if (hits.Count > 0)
                Console.WriteLine($"  {m}: {hits.Count} occurrence(s) at box offsets {string.Join(", ", hits.Take(10))}");
        }
    }

    /// <summary>Resolve the first video representation's init URL from the MPD,
    /// applying the DASH BaseURL chain (MPD → Period → AdaptationSet → Representation).</summary>
    private static string ResolveInitUrl(string mpd, string manifestUrl)
    {
        var mpdBody = mpd;
        var firstPeriod = mpd.IndexOf("<Period", StringComparison.Ordinal);
        if (firstPeriod > 0) mpdBody = mpd.Substring(0, firstPeriod);
        var baseUrl = LastBaseUrl(mpdBody) ?? new Uri(manifestUrl).GetLeftPart(UriPartial.Authority);
        var period = System.Text.RegularExpressions.Regex.Match(mpd, "<Period[^>]*>([\\s\\S]*?)</Period>").Groups[1].Value;
        var periodBase = LastBaseUrl(period) ?? baseUrl;
        var asEl = System.Text.RegularExpressions.Regex.Match(period, "<AdaptationSet[^>]*mimeType=\"video/[\\s\\S]*?</AdaptationSet>").Value;
        var asBody = asEl.Length > 0 ? asEl.Substring(asEl.IndexOf('>') + 1) : "";
        var asBase = LastBaseUrl(asBody) ?? periodBase;
        var rep = System.Text.RegularExpressions.Regex.Match(asBody, "<Representation[^>]*?(/>|>[\\s\\S]*?</Representation>)").Value;
        var repBase = LastBaseUrl(rep) ?? asBase;
        var seg = System.Text.RegularExpressions.Regex.Match(rep, "<SegmentTemplate[^>]*?(/>|>[\\s\\S]*?</SegmentTemplate>)").Value;
        var init = System.Text.RegularExpressions.Regex.Match(seg, "initialization=\"([^\"]+)\"").Groups[1].Value;
        return new Uri(new Uri(repBase), init).ToString();
    }

    private static string? LastBaseUrl(string body)
    {
        string? last = null;
        foreach (System.Text.RegularExpressions.Match m in System.Text.RegularExpressions.Regex.Matches(body, "<BaseURL[^>]*>([^<]*)</BaseURL>"))
        {
            var v = m.Groups[1].Value.Trim();
            if (v.Length > 0) last = v;
        }
        return last;
    }

    /// <summary>Resolve the first video representation's media template URL.</summary>
    private static string ResolveMediaUrl(string mpd, string manifestUrl)
    {
        var mpdBody = mpd;
        var firstPeriod = mpd.IndexOf("<Period", StringComparison.Ordinal);
        if (firstPeriod > 0) mpdBody = mpd.Substring(0, firstPeriod);
        var baseUrl = LastBaseUrl(mpdBody) ?? new Uri(manifestUrl).GetLeftPart(UriPartial.Authority);
        var period = System.Text.RegularExpressions.Regex.Match(mpd, "<Period[^>]*>([\\s\\S]*?)</Period>").Groups[1].Value;
        var periodBase = LastBaseUrl(period) ?? baseUrl;
        var asEl = System.Text.RegularExpressions.Regex.Match(period, "<AdaptationSet[^>]*mimeType=\"video/[\\s\\S]*?</AdaptationSet>").Value;
        var asBody = asEl.Length > 0 ? asEl.Substring(asEl.IndexOf('>') + 1) : "";
        var asBase = LastBaseUrl(asBody) ?? periodBase;
        var rep = System.Text.RegularExpressions.Regex.Match(asBody, "<Representation[^>]*?(/>|>[\\s\\S]*?</Representation>)").Value;
        var repBase = LastBaseUrl(rep) ?? asBase;
        var seg = System.Text.RegularExpressions.Regex.Match(rep, "<SegmentTemplate[^>]*?(/>|>[\\s\\S]*?</SegmentTemplate>)").Value;
        var media = System.Text.RegularExpressions.Regex.Match(seg, "media=\"([^\"]+)\"").Groups[1].Value;
        var startM = System.Text.RegularExpressions.Regex.Match(seg, "startNumber=\"(\\d+)\"");
        var start = startM.Success ? int.Parse(startM.Groups[1].Value) : 1;
        var url = media.Replace("$Number%09d$", start.ToString().PadLeft(9, '0')).Replace("$Number$", start.ToString());
        return new Uri(new Uri(repBase), url).ToString();
    }

    /// <summary>Builds a minimal Widevine PSSH box: size + "pssh" + version +
    /// system id + WidevinePsshData protobuf (scheme=CENC, key ids).</summary>
    private static byte[] MakeWidevinePssh(byte[] kid)
    {
        // WidevinePsshData: field 1 = scheme_type (CENC = 1), field 2 = key id (repeated)
        var proto = new List<byte>();
        proto.AddRange([0x08, 0x01]);                       // scheme_type = 1 (CENC)
        proto.AddRange([0x12, (byte)kid.Length]);           // key id, length-delimited
        proto.AddRange(kid);

        var body = new List<byte>();
        body.AddRange([0, 0, 0, 0]);                        // version (1B) + flags (3B) = 0
        body.AddRange(new byte[16] { 0xED, 0xEF, 0x8B, 0xA9, 0x79, 0xD6, 0x4A, 0xCE,
                                     0xA3, 0xC8, 0x27, 0xDC, 0xD5, 0x1D, 0x21, 0xED }); // Widevine system id
        body.AddRange(Be32(proto.Count));                   // data size (4B, big-endian)
        body.AddRange(proto);

        var size = 8 + body.Count;                          // box header is part of the size
        var box = new List<byte>();
        box.AddRange(Be32(size));
        box.AddRange(System.Text.Encoding.ASCII.GetBytes("pssh"));
        box.AddRange(body);
        return box.ToArray();
    }

    private static byte[] Be32(int v) => [(byte)(v >> 24), (byte)(v >> 16), (byte)(v >> 8), (byte)v];
}
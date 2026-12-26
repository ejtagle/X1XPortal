// WvdExtract — extract a pywidevine-format .wvd from the Chrome Widevine CDM.
//
//   dotnet run --project tools\WvdExtract -c Release [outputDir]
//
// Runs the forged CDM challenge/licence flow, saves every challenge/licence, and
// scans process memory for the device RSA private key (PKCS#1 RSAPrivateKey and
// raw-component layouts). A companion Python script assembles the final .wvd.

using System.Runtime.InteropServices;
using System.Text;
using System.Diagnostics;
using System.Net.Http.Headers;
using X1XPortalClient.Abstractions;

internal static class Program
{
    private static readonly string TearsPsshB64 =
        "AAAARHBzc2gAAAAA7e+LqXnWSs6jyCfc1R0h7QAAACQIARIBNRoNd2lkZXZpbmVfdGVzdCIKMjAxNV90ZWFycyoCU0Q=";

    private static async Task<int> Main(string[] args)
{
        Console.OutputEncoding = Encoding.UTF8;
        var outDir = args.Length > 0 ? args[0] : Path.Combine(Path.GetTempPath(), "wvd_extract");
        Directory.CreateDirectory(outDir);

        if (Environment.GetEnvironmentVariable("WVDEXTRACT_BOGUS") == "1")
            return BogusUpdateExperiment(outDir);

        var cdm = WidevineCdmHost.TryCreate(out var error);
        Console.WriteLine($"WidevineCdmHost.TryCreate -> {cdm?.GetType().Name ?? "(null)"} error={error}");
        if (cdm is null) { Console.WriteLine("FAIL: no CDM"); return 1; }
        using var _ = cdm;

        var pssh = Convert.FromBase64String(TearsPsshB64);
        var challenge = cdm.Challenge(pssh);
        Console.WriteLine($"Challenge -> {challenge.Length} bytes head={Convert.ToHexString(challenge.AsSpan(0, Math.Min(8, challenge.Length)))}");
        Save(outDir, "challenge_round0.bin", challenge);

        using var http = new HttpClient();
        for (var round = 1; round <= 8 && challenge.Length > 0; round++)
        {
            using var content = new ByteArrayContent(challenge);
            content.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
using var resp = await http.PostAsync("https://proxy.widevine.com/proxy", content);
            var body = await resp.Content.ReadAsByteArrayAsync();
            Console.WriteLine($"POST round {round}: HTTP {(int)resp.StatusCode}, {body.Length} bytes");
            if (!resp.IsSuccessStatusCode) break;
            Save(outDir, $"licence_round{round}.bin", body);
            var next = cdm.Update(body);
            Console.WriteLine(next is null ? $"Update(round {round}) -> null (done)" : $"Update(round {round}) -> next challenge {next.Length} bytes");
            if (next is null) break;
            Save(outDir, $"challenge_round{round}.bin", next);
            if (round == 1)
            {
                // The plaintext ClientIdentification is most likely still resident
                // right after the first Update; grab provider_id-marked windows now.
                var early = ScanClientIdWindows();
                Console.WriteLine($"client-id early scan: {early.Count} windows");
                using var ems = new MemoryStream();
                using var ebw = new BinaryWriter(ems);
                ebw.Write(early.Count);
                foreach (var r in early) { ebw.Write(r.Offset); ebw.Write(r.Length); ebw.Write(r.Data); }
                Save(outDir, "client_id_windows_early.bin", ems.ToArray());

                // The public-key encodings (and possibly neighbouring private-key
                // BIGNUMs) are resident now; capture wide modulus windows early.
                var earlyRegs = ScanMemory();
                Console.WriteLine($"memory early scan: {earlyRegs.Count} regions");
                using var rms = new MemoryStream();
                using var rbw = new BinaryWriter(rms);
                rbw.Write(earlyRegs.Count);
                foreach (var r in earlyRegs) { rbw.Write(r.Offset); rbw.Write(r.Length); rbw.Write(r.Data); }
                Save(outDir, "mem_regions_early.bin", rms.ToArray());
                foreach (var (r, i) in earlyRegs.Select((r, i) => (r, i)).Take(40))
                    Console.WriteLine($"  early region[{i}]: off=0x{r.Offset:x} len={r.Length} head={Convert.ToHexString(r.Data.AsSpan(0, Math.Min(8, r.Data.Length)))}");

                // Frozen snapshot for offline analysis: the cert/key bytes are
                // transient, so dump everything readable right now.
                DumpFullMemory(outDir, "full_mem_early.bin");
            }
            challenge = next;
        }

        // Broad memory scan: collect windows around RSA-like structures.
        var regions = ScanMemory();
        Console.WriteLine($"memory scan: {regions.Count} candidate regions");
        using var ms = new MemoryStream();
        using var bw = new BinaryWriter(ms);
        bw.Write(regions.Count);
        foreach (var r in regions) { bw.Write(r.Offset); bw.Write(r.Length); bw.Write(r.Data); }
        Save(outDir, "mem_regions.bin", ms.ToArray());
        foreach (var (r, i) in regions.Select((r, i) => (r, i)).Take(40))
            Console.WriteLine($"  region[{i}]: off=0x{r.Offset:x} len={r.Length} head={Convert.ToHexString(r.Data.AsSpan(0, Math.Min(8, r.Data.Length)))}");

        // Post-flow client-id windows (in case the early scan missed it).
        var late = ScanClientIdWindows();
        Console.WriteLine($"client-id late scan: {late.Count} windows");
        using var lms = new MemoryStream();
        using var lbw = new BinaryWriter(lms);
        lbw.Write(late.Count);
        foreach (var r in late) { lbw.Write(r.Offset); lbw.Write(r.Length); lbw.Write(r.Data); }
        Save(outDir, "client_id_windows.bin", lms.ToArray());

        DumpFullMemory(outDir, "full_mem.bin");

        Console.WriteLine($"done — outputs in {outDir}");
        return 0;
    }

    // Experiment: does the CDM fall back to a plaintext client_id when fed an
    // empty/bogus service-certificate response instead of the real one?
    private static int BogusUpdateExperiment(string outDir)
    {
        var cdm = WidevineCdmHost.TryCreate(out var error);
        Console.WriteLine($"Bogus experiment: CDM -> {cdm?.GetType().Name ?? "(null)"} error={error}");
        if (cdm is null) return 1;
        using var _ = cdm;
        var pssh = Convert.FromBase64String(TearsPsshB64);
        var challenge = cdm.Challenge(pssh);
        Console.WriteLine($"Challenge -> {challenge.Length} bytes head={Convert.ToHexString(challenge.AsSpan(0, Math.Min(8, challenge.Length)))}");
        Save(outDir, "bogus_challenge0.bin", challenge);
        var next = cdm.Update(Array.Empty<byte>());
        Console.WriteLine(next is null ? "Update(empty) -> null" : $"Update(empty) -> {next.Length} bytes head={Convert.ToHexString(next.AsSpan(0, Math.Min(8, next.Length)))}");
        if (next is not null) Save(outDir, "bogus_next.bin", next);
        return 0;
    }

    private record MemRegion(long Offset, byte[] Data) { public int Length => Data.Length; }

    private static void Save(string dir, string name, byte[] data) => File.WriteAllBytes(Path.Combine(dir, name), data);

    [DllImport("kernel32.dll")] private static extern IntPtr VirtualQueryEx(IntPtr hProcess, IntPtr lpAddress, out MEMORY_BASIC_INFORMATION lpBuffer, uint dwLength);
    [StructLayout(LayoutKind.Sequential)] private struct MEMORY_BASIC_INFORMATION
    {
        public IntPtr BaseAddress; public IntPtr AllocationBase; public uint AllocationProtect;
        public IntPtr RegionSize; public uint State; public uint Protect; public uint Type;
    }

    private static List<MemRegion> ScanMemory()
    {
        var results = new List<MemRegion>();
        WalkReadableBuffers((buf, baseAddr) => ScanBuffer(buf, baseAddr, results));
        return results;
    }

    // Dump every readable committed region to a file (count + offset/length/data).
    private static void DumpFullMemory(string outDir, string fileName)
    {
        var path = Path.Combine(outDir, fileName);
        long total = 0;
        int count = 0;
        using var fs = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 20);
        using var bw = new BinaryWriter(fs);
        // Reserve 4 bytes for the count; rewrite at the end.
        bw.Write(0u);
        WalkReadableBuffers((buf, baseAddr) =>
        {
            bw.Write(baseAddr);
            bw.Write((int)buf.Length);
            bw.Write(buf);
            total += buf.Length;
            count++;
        });
        fs.Position = 0;
        using var cw = new BinaryWriter(fs);
        cw.Write((uint)count);
        Console.WriteLine($"dump {fileName}: {count} regions, {total / (1024 * 1024)} MB -> {path}");
    }

    // Find windows around DrmCertificate.provider_id occurrences. The plaintext
    // ClientIdentification (inside which the device DrmCertificate lives) is
    // built by the CDM before it privacy-encrypts it; a wide window around the
    // provider_id marker should contain it.
    private static List<MemRegion> ScanClientIdWindows()
    {
        var results = new List<MemRegion>();
        byte[] marker = new byte[] { 0x3A, 0x16 }.Concat(Encoding.ASCII.GetBytes("license.widevine.com")).ToArray();
        WalkReadableBuffers((buf, baseAddr) =>
        {
            for (int i = 0; i + marker.Length <= buf.Length; i++)
            {
                if (buf[i] != marker[0] || buf[i + 1] != marker[1]) continue;
                bool ok = true;
                for (int j = 2; j < marker.Length; j++) if (buf[i + j] != marker[j]) { ok = false; break; }
                if (!ok) continue;
                int windowStart = Math.Max(0, i - 4096);
                int windowLen = Math.Min(4096 + 8192, buf.Length - windowStart);
                if (windowLen > 0)
                    results.Add(new MemRegion(baseAddr + windowStart, buf.AsSpan(windowStart, windowLen).ToArray()));
            }
        });
        return results;
    }

    private static void WalkReadableBuffers(Action<byte[], long> consume)
    {
        var proc = Process.GetCurrentProcess().Handle;
        var addr = IntPtr.Zero;
        var envMax = Environment.GetEnvironmentVariable("MEMSCAN_MAX");
        var maxAddr = !string.IsNullOrEmpty(envMax) && long.TryParse(envMax, out var xv) ? xv : 0x7FFFFFFFFFFF;
        while (addr.ToInt64() < maxAddr)
        {
            if (VirtualQueryEx(proc, addr, out var mbi, (uint)Marshal.SizeOf<MEMORY_BASIC_INFORMATION>()) == IntPtr.Zero) break;
            var baseAddr = mbi.BaseAddress.ToInt64();
            var size = mbi.RegionSize.ToInt64();
            bool readable = (mbi.Protect & 0x08) != 0 || (mbi.Protect & 0x04) != 0 || (mbi.Protect & 0x02) != 0 ||
                            (mbi.Protect & 0x40) != 0 || (mbi.Protect & 0x20) != 0 || (mbi.Protect & 0x10) != 0;
            if (mbi.State == 0x1000 && readable && size > 0 && size <= 512L * 1024 * 1024)
            {
                try
                {
                    var buf = new byte[size];
                    Marshal.Copy(mbi.BaseAddress, buf, 0, (int)size);
                    consume(buf, baseAddr);
                }
                catch { }
            }
            addr = new IntPtr(baseAddr + Math.Max(1, size));
        }
    }

    private static void ScanBuffer(byte[] buf, long baseAddr, List<MemRegion> results)
    {
        // Pattern A: PKCS#1 RSAPrivateKey — SEQUENCE(0x30 0x82 len) followed by version INTEGER 02 01 00.
        for (int i = 0; i + 16 < buf.Length; i++)
        {
            if (buf[i] == 0x30 && (buf[i + 1] & 0x80) != 0 &&
                buf[i + 4] == 0x02 && buf[i + 5] == 0x01 && buf[i + 6] == 0x00 &&
                buf[i + 7] == 0x02)
            {
                var key = TryParseRsapriKey(buf, i);
                if (key is not null && key.Length >= 600)
                    results.Add(new MemRegion(baseAddr + i, key));
            }
        }

        // Pattern B: raw modulus-looking 256-byte runs preceded by an INTEGER header 02 82 01 xx.
        for (int i = 0; i + 8 < buf.Length; i++)
        {
            if (buf[i] == 0x02 && buf[i + 1] == 0x82 && (buf[i + 2] == 0x01 || buf[i + 2] == 0x00))
            {
                // modulus INTEGER: length is next 2 bytes (big-endian), value follows.
                int len = (buf[i + 3] << 8) | buf[i + 4];
                if (len >= 256 && len <= 260 && i + 5 + len <= buf.Length)
                {
                    // Capture a wide window around the modulus: the private-key
                    // BIGNUMs (little-endian limbs) may sit several KB away from
                    // the public-key encoding in the heap.
                    int windowStart = Math.Max(0, i - 4096);
                    int windowLen = Math.Min(4096 + 5 + len + 8192, buf.Length - windowStart);
                    if (windowLen > 0)
                        results.Add(new MemRegion(baseAddr + windowStart, buf.AsSpan(windowStart, windowLen).ToArray()));
                }
            }
        }

        // Pattern C: PKCS#8 PrivateKeyInfo — SEQUENCE { Version, AlgorithmIdentifier, PrivateKey }
        // The PrivateKey is itself a SEQUENCE (PKCS#1 RSAPrivateKey).
        for (int i = 0; i + 8 < buf.Length; i++)
        {
            if (buf[i] == 0x30 && (buf[i + 1] & 0x80) != 0)
            {
                // Try to parse as PKCS#8
                var key = TryParsePkcs8(buf, i);
                if (key is not null && key.Length >= 600)
                    results.Add(new MemRegion(baseAddr + i, key));
            }
        }
    }

    // Try to parse a PKCS#8 PrivateKeyInfo starting at seqStart.
    private static byte[]? TryParsePkcs8(byte[] buf, int seqStart)
    {
        int p = seqStart;
        if (buf[p] != 0x30) return null;
        p++;
        if ((buf[p] & 0x80) == 0) p++;
        else { int n = buf[p] & 0x7f; p++; for (int i = 0; i < n; i++) p++; }
        
        // Version INTEGER (usually 0)
        if (p >= buf.Length || buf[p] != 0x02) return null;
        p++;
        int verLen;
        if ((buf[p] & 0x80) == 0) { verLen = buf[p]; p++; }
        else { int n = buf[p] & 0x7f; p++; if (n == 1) verLen = buf[p++]; else if (n == 2) { verLen = (buf[p] << 8) | buf[p + 1]; p += 2; } else return null; }
        p += verLen;
        
        // AlgorithmIdentifier SEQUENCE
        if (p >= buf.Length || buf[p] != 0x30) return null;
        p++;
        if ((buf[p] & 0x80) == 0) p++;
        else { int n = buf[p] & 0x7f; p++; for (int i = 0; i < n; i++) p++; }
        // Skip algorithm identifier content (rough)
        int algStart = p;
        // Find the end of the AlgorithmIdentifier by looking for the next SEQUENCE or OCTET STRING
        while (p < buf.Length && buf[p] != 0x30 && buf[p] != 0x04) p++;
        if (p >= buf.Length) return null;
        
        // The PrivateKey is either a SEQUENCE (PKCS#1) or OCTET STRING wrapping a SEQUENCE
        if (buf[p] == 0x30)
        {
            // PKCS#1 RSAPrivateKey directly
            return TryParseRsapriKey(buf, p);
        }
        else if (buf[p] == 0x04)
        {
            // OCTET STRING wrapping PKCS#1
            p++;
            int osLen;
            if ((buf[p] & 0x80) == 0) { osLen = buf[p]; p++; }
            else { int n = buf[p] & 0x7f; p++; if (n == 1) osLen = buf[p++]; else if (n == 2) { osLen = (buf[p] << 8) | buf[p + 1]; p += 2; } else return null; }
            // The PKCS#1 key starts after the OCTET STRING header
            return TryParseRsapriKey(buf, p);
        }
        return null;
    }

    private static byte[]? TryParseRsapriKey(byte[] buf, int seqStart)
    {
        int p = seqStart;
        if (buf[p] != 0x30) return null;
        p++;
        if ((buf[p] & 0x80) == 0) p++;
        else { int n = buf[p] & 0x7f; p++; for (int i = 0; i < n; i++) p++; }
        int count = 0;
        for (int i = 0; i < 9; i++)
        {
            if (p >= buf.Length) return null;
            if (buf[p] != 0x02) break;
            p++;
            int len;
            if ((buf[p] & 0x80) == 0) { len = buf[p]; p++; }
            else
            {
                int n = buf[p] & 0x7f; p++;
                if (n == 1) len = buf[p++];
                else if (n == 2) { len = (buf[p] << 8) | buf[p + 1]; p += 2; }
                else if (n == 3) { len = (buf[p] << 16) | (buf[p + 1] << 8) | buf[p + 2]; p += 3; }
                else return null;
            }
            if (p + len > buf.Length) return null;
            p += len;
            count++;
        }
        if (count < 8) return null;
        int totalLen = p - seqStart;
        if (totalLen <= 0 || totalLen > buf.Length - seqStart) return null;
        return buf.AsSpan(seqStart, totalLen).ToArray();
    }
}

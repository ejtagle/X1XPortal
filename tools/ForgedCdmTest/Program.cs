// ForgedCdmTest — drives the forged CDM plugin (plugins\cdm\X1XPortal.Cdms.WidevineForged.dll
// + native x1xwvforge.dll) through the managed IWidevineCdm contract and checks
// the licence's field 10.
//
//   dotnet run --project tools\ForgedCdmTest -c Release
//
// Flow: WidevineCdmHost.TryCreate() -> CDM plugin -> Challenge(tears PSSH)
//       -> POST proxy.widevine.com/proxy -> Update -> ...
//       parse License.platform_verification_status (field 10) from the licence.
// Expect: field 10 = 5 (PLATFORM_SECURE_STORAGE_SOFTWARE_VERIFIED).

using System.Net.Http.Headers;
using System.Text;
using X1XPortalClient.Abstractions;

internal static class Program
{
    private static readonly string TearsPsshB64 =
        "AAAARHBzc2gAAAAA7e+LqXnWSs6jyCfc1R0h7QAAACQIARIBNRoNd2lkZXZpbmVfdGVzdCIKMjAxNV90ZWFycyoCU0Q=";

    private static async Task<int> Main()
    {
        Console.OutputEncoding = Encoding.UTF8;

        // --- 1. The integrated discovery path must yield the forged CDM plugin ---
        var cdm = WidevineCdmHost.TryCreate(out var error);
        Console.WriteLine($"WidevineCdmHost.TryCreate -> {cdm?.GetType().Name ?? "(null)"}  error={error}");
        if (cdm is null || !string.Equals(cdm.GetType().Name, "ForgedWidevineCdm", StringComparison.Ordinal))
        {
            Console.WriteLine("FAIL: TryCreate did not return the forged CDM plugin (ForgedWidevineCdm)");
            return 1;
        }

        using var _ = cdm;
        var inventory = cdm as IWidevineKeyInventory;
        var pssh = Convert.FromBase64String(TearsPsshB64);

        var challenge = cdm.Challenge(pssh);
        Console.WriteLine($"Challenge -> {challenge.Length} bytes (head {Convert.ToHexString(challenge.AsSpan(0, Math.Min(8, challenge.Length)))})");

        using var http = new HttpClient();
        byte[]? lastLicence = null;
        for (var round = 1; round <= 6 && challenge.Length > 0; round++)
        {
            using var content = new ByteArrayContent(challenge);
            content.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
            using var resp = await http.PostAsync("https://proxy.widevine.com/proxy", content);
            var body = await resp.Content.ReadAsByteArrayAsync();
            Console.WriteLine($"POST round {round}: HTTP {(int)resp.StatusCode}, {body.Length} bytes");
            if (!resp.IsSuccessStatusCode) break;

            lastLicence = body;
            var path = Path.Combine(Path.GetTempPath(), $"forged_cdm_licence_{round}.bin");
            File.WriteAllBytes(path, body);

            var next = cdm.Update(body);
            var kids = inventory?.UsableKeyIds.Count ?? 0;
            Console.WriteLine(next is null
                ? $"Update(round {round}) -> null (done), UsableKeyIds={kids}"
                : $"Update(round {round}) -> next challenge {next.Length} bytes, UsableKeyIds={kids}");
            if (next is null) break;
            challenge = next;
        }

        if (lastLicence is null)
        {
            Console.WriteLine("FAIL: no licence received");
            return 1;
        }

        var field10 = FindField10(lastLicence);
        Console.WriteLine($"Licence platform_verification_status (field 10) = {(field10.HasValue ? field10.Value.ToString() : "(absent)")}");

        var usableKids = inventory?.UsableKeyIds ?? Array.Empty<byte[]>();
        Console.WriteLine($"Usable KIDs: {string.Join(", ", usableKids.Select(k => Convert.ToHexString(k)))}");

        // Decrypt with a KID that the licence declared usable: the CDM must
        // return success and a buffer of the same length.
        if (usableKids.Count > 0)
        {
            var sample = new byte[64];
            new Random(2).NextBytes(sample);
            var iv = new byte[16];
            var kid = usableKids[0];
            var clear = cdm.Decrypt(sample, kid, iv, new[] { new CencSubsample(0, sample.Length) });
            Console.WriteLine($"Decrypt(usable KID {Convert.ToHexString(kid)}) -> {clear.Length} bytes (changed={!clear.AsSpan().SequenceEqual(sample)})");
        }

        // Exercise the decrypt entry point marshalling: with a random sample and
        // an unknown KID the CDM should reject it, but the call itself must return
        // cleanly (no crash / access violation).
        try
        {
            var sample = new byte[64];
            new Random(1).NextBytes(sample);
            var kid = new byte[16];
            var iv = new byte[16];
            var clear = cdm.Decrypt(sample, kid, iv, new[] { new CencSubsample(0, sample.Length) });
            Console.WriteLine($"Decrypt(random KID) -> {clear.Length} bytes");
        }
        catch (WidevineCdmException ex)
        {
            Console.WriteLine($"Decrypt(random KID) -> rejected cleanly: {ex.Message}");
        }

        if (field10 != 5)
        {
            Console.WriteLine("FAIL: field 10 != 5");
            return 1;
        }
        Console.WriteLine("PASS: field 10 = 5 (PLATFORM_SECURE_STORAGE_SOFTWARE_VERIFIED)");
        return 0;
    }

    // --- minimal protobuf field scan -------------------------------------
    private static (int Field, int Wire, long Varint, byte[]? Bytes)[] Fields(byte[] b)
    {
        var list = new List<(int, int, long, byte[]?)>();
        var p = 0;
        while (p < b.Length)
        {
            var tag = ReadVarint(b, ref p);
            var field = (int)(tag >> 3);
            var wire = (int)(tag & 7);
            if (field == 0) break;
            if (wire == 0)
            {
                list.Add((field, wire, ReadVarint(b, ref p), null));
            }
            else if (wire == 2)
            {
                var len = (int)ReadVarint(b, ref p);
                var bytes = b.AsSpan(p, len).ToArray();
                p += len;
                list.Add((field, wire, 0, bytes));
            }
            else break;
        }
        return list.ToArray();
    }

    private static long ReadVarint(byte[] b, ref int p)
    {
        long r = 0; var shift = 0;
        while (true)
        {
            var x = b[p++];
            r |= (long)(x & 0x7f) << shift;
            if ((x & 0x80) == 0) return r;
            shift += 7;
        }
    }

    private static int? FindField10(byte[] licence)
    {
        // SignedMessage: type=1, msg=2, signature=3...  License is inside msg.
        byte[]? licenseMsg = null;
        foreach (var f in Fields(licence))
            if (f.Field == 2 && f.Wire == 2 && f.Bytes is { Length: > 0 } m) { licenseMsg = m; break; }
        if (licenseMsg is null) return null;
        foreach (var f in Fields(licenseMsg))
            if (f.Field == 10 && f.Wire == 0) return (int)f.Varint;
        return null;
    }
}

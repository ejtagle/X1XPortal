using System.Net.Http;
using System.Text;
using System.Text.RegularExpressions;
using X1XPortalClient.Abstractions;

// WvProxyProbe — request a licence for the official Widevine test content
// ("tears", from the castlabs wv-vmp-lab list) through the production Widevine
// proxy, using the app's CDM with VerifyCdmHost_0 skipped (default).
//
//   WvProxyProbe [manifestUrl] [licenseUrl]

internal static class Program
{
    private static async Task<int> Main(string[] args)
    {
        var manifestUrl = args.Length > 0 ? args[0] : "https://storage.googleapis.com/wvmedia/cenc/h264/tears/tears.mpd";
        var licenseUrl = args.Length > 1 ? args[1] : "https://proxy.widevine.com/proxy";

        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(60) };
        var mpd = await http.GetStringAsync(manifestUrl);
        Console.WriteLine($"manifest {mpd.Length} chars");
        File.WriteAllText(Path.Combine(Path.GetTempPath(), "wvproxy_manifest.mpd"), mpd);

        var m = Regex.Match(mpd, "<cenc:pssh[^>]*>([^<]+)</cenc:pssh>");
        if (!m.Success) { Console.WriteLine("no pssh"); return 1; }
        var pssh = Convert.FromBase64String(m.Groups[1].Value.Trim());
        Console.WriteLine($"pssh {pssh.Length} bytes");
        var kids = Regex.Matches(mpd, "default_KID=\"([^\"]+)\"").Select(x => x.Groups[1].Value).Distinct().ToList();
        Console.WriteLine("default_KIDs: " + string.Join(", ", kids));

        ChromeWidevineCdm.Log = s => Console.WriteLine(s);
        var cdm = WidevineCdmHost.TryCreate(out var err);
        if (cdm is null) { Console.WriteLine("no cdm: " + err); return 2; }
        Console.WriteLine($"cdm: {cdm.GetType().Name} ver {(cdm as ChromeWidevineCdm)?.CdmVersion}");

        var challenge = cdm.Challenge(pssh);
        Console.WriteLine($"challenge {challenge.Length} bytes");
        for (var round = 1; round <= 6; round++)
        {
            using var req = new HttpRequestMessage(HttpMethod.Post, licenseUrl) { Content = new ByteArrayContent(challenge) };
            req.Content.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("application/octet-stream");
            using var resp = await http.SendAsync(req);
            var body = await resp.Content.ReadAsByteArrayAsync();
            Console.WriteLine($"POST round {round}: {(int)resp.StatusCode} {resp.ReasonPhrase} -> {body.Length} bytes");
            foreach (var h in resp.Headers) Console.WriteLine("  hdr " + h.Key + "=" + string.Join(",", h.Value));
            Console.WriteLine("  body head: " + Convert.ToHexString(body.AsSpan(0, Math.Min(64, body.Length)).ToArray()));
            if (!resp.IsSuccessStatusCode)
            {
                Console.WriteLine("  body text: " + Encoding.UTF8.GetString(body, 0, Math.Min(1000, body.Length)));
                break;
            }
            File.WriteAllBytes(Path.Combine(Path.GetTempPath(), $"wvproxy_round{round}.bin"), body);
            var next = cdm.Update(body);
            Console.WriteLine($"Update -> {(next is null ? "null (done)" : next.Length + " bytes")}");
            if (next is null) break;
            challenge = next;
        }

        if (cdm is ChromeWidevineCdm ch)
        {
            var usable = ch.UsableKeyIds;
            Console.WriteLine("usable keys (" + usable.Count + "): " + string.Join(", ", usable.Select(u => Convert.ToHexString(u))));
            foreach (var k in kids)
            {
                var hex = k.Replace("-", "");
                var match = usable.Any(u => Convert.ToHexString(u).Equals(hex, StringComparison.OrdinalIgnoreCase));
                Console.WriteLine($"  default_KID {k} usable? {match}");
            }
        }
        cdm.Dispose();
        return 0;
    }
}

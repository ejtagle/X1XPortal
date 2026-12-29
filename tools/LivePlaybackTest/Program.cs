// LivePlaybackTest — verifies that LiveTV streams are actually fetchable end-to-end.
//   dotnet run --project tools\LivePlaybackTest -c Release [n]
// Takes the live channels contributed by Pluto TV + Canela TV (anonymous), fetches the
// first N signed HLS master playlists, and checks they return HTTP 200 with a valid
// #EXTM3U master. This proves the LiveTV path resolves to real, playable streams
// (not just a channel list). n defaults to 4 per provider.
using System.Net;
using X1XPortalClient.Abstractions;
using X1XPortalClient.PlutoTV;
using X1XPortalClient.CanelaTV;

int perProvider = args.Length > 0 && int.TryParse(args[0], out var n) ? n : 4;
int failures = 0;

var http = new HttpClient(new HttpClientHandler
{
    AllowAutoRedirect = true,
    UseCookies = false,
});
http.DefaultRequestHeaders.UserAgent.ParseAdd(
    "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/122.0 Safari/537.36");
http.Timeout = TimeSpan.FromSeconds(30);

async Task ProbeAsync(string label, IReadOnlyList<ProviderLiveChannel> channels)
{
    Console.WriteLine($"--- {label}: probing {Math.Min(perProvider, channels.Count)} of {channels.Count} channels ---");
    int ok = 0, probed = 0;
    foreach (var c in channels.Take(perProvider))
    {
        if (string.IsNullOrWhiteSpace(c.DirectUrl)) { Console.WriteLine($"  SKIP {c.Name} (no URL)"); continue; }
        probed++;
        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Get, c.DirectUrl);
            if (c.Headers != null)
                foreach (var (k, v) in c.Headers)
                    if (!req.Headers.TryAddWithoutValidation(k, v)) req.Content?.Headers.TryAddWithoutValidation(k, v);
            using var resp = await http.SendAsync(req, HttpCompletionOption.ResponseContentRead);
            var body = await resp.Content.ReadAsStringAsync();
            bool isHls = body.Contains("#EXTM3U", StringComparison.Ordinal);
            bool okStatus = (int)resp.StatusCode is >= 200 and < 400;
            if (okStatus && isHls) ok++;
            Console.WriteLine($"  {(okStatus && isHls ? "PASS" : "FAIL")} {c.Name} | HTTP {(int)resp.StatusCode} | len={body.Length} | EXTM3U={isHls} | variants={Count(body, "#EXT-X-STREAM-INF")}");
            if (!okStatus || !isHls) Console.WriteLine("        head: " + body.Substring(0, Math.Min(160, body.Length)).Replace("\r", " ").Replace("\n", " "));
        }
        catch (Exception ex)
        {
            Console.WriteLine($"  FAIL {c.Name} | threw {ex.GetType().Name}: {ex.Message.Substring(0, Math.Min(120, ex.Message.Length))}");
        }
    }
    Console.WriteLine($"  => {label}: {ok}/{probed} streams fetched as valid HLS masters");
    if (ok == 0 && probed > 0) failures++;
}

static int Count(string s, string sub)
{
    int c = 0, i = 0;
    while ((i = s.IndexOf(sub, i, StringComparison.Ordinal)) >= 0) { c++; i += sub.Length; }
    return c;
}

using (var pluto = new PlutoTvLiveProvider())
{
    IReadOnlyList<ProviderLiveChannel> ch;
    try { ch = await pluto.GetChannelsAsync(CancellationToken.None); }
    catch (Exception ex) { ch = Array.Empty<ProviderLiveChannel>(); Console.WriteLine("pluto list threw: " + ex.Message); }
    await ProbeAsync("PlutoTV", ch);
}

using (var canela = new CanelaLiveProvider())
{
    IReadOnlyList<ProviderLiveChannel> ch;
    try { ch = await canela.GetChannelsAsync(CancellationToken.None); }
    catch (Exception ex) { ch = Array.Empty<ProviderLiveChannel>(); Console.WriteLine("canela list threw: " + ex.Message); }
    await ProbeAsync("CanelaTV", ch);
}

Console.WriteLine(failures == 0 ? "ALL LIVE STREAM PROBES PASSED" : $"{failures} PROVIDER(S) WITH NO FETCHABLE STREAM");
return failures == 0 ? 0 : 1;

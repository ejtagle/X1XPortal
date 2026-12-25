using System.Diagnostics;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using System.Text.Json;
using X1XPortalClient.MercadoPlay;

// ChromeEmeProbe — asks *Chrome's own* Widevine CDM (which runs with Chrome's
// genuine VMP host verification) for the MercadoPlay licence.
//
//   searches a movie -> GetWebPlaybackAsync(1080) -> downloads the manifest ->
//   builds a local EME page (requestMediaKeySystemAccess + generateRequest with
//   the manifest's Widevine PSSH), forwards the licence challenge from Chrome to
//   the MercadoPlay licence server and logs the key ids the CDM reports.
//
// Run:  dotnet run --project tools\ChromeEmeProbe -c Release

internal static class Program
{
    private static readonly List<string> Logs = new();
    private static readonly object Gate = new();
    private static MercadoPlayClient? _client;
    private static string? _licenseUrl;
    private static IReadOnlyDictionary<string, string>? _licenseHeaders;
    private static string? _dumpDir;

    private static bool _generic;
    private static readonly HttpClient Http = new();

    private static async Task<int> Main(string[] args)
    {
        _dumpDir = Path.Combine(AppContext.BaseDirectory, "eme_dump");
        Directory.CreateDirectory(_dumpDir);
        var entries = new List<(string Kid, string Pssh)>();
        string mpd;

        if (args.Length >= 2)
        {
            // Generic mode: ChromeEmeProbe <manifestUrl> <licenseUrl>
            _generic = true;
            _licenseUrl = args[1];
            Console.WriteLine($"manifest: {args[0]}");
            Console.WriteLine($"license : {args[1]}");
            mpd = await Http.GetStringAsync(args[0]);
            File.WriteAllText(Path.Combine(_dumpDir, "manifest.mpd"), mpd);
            Console.WriteLine($"manifest chars: {mpd.Length}");
            var p = Regex.Match(mpd, "<cenc:pssh[^>]*>([^<]+)</cenc:pssh>");
            if (!p.Success) { Console.WriteLine("no pssh"); return 1; }
            entries.Add(("generic", p.Groups[1].Value.Trim()));
        }
        else
        {
            using var client = new MercadoPlayClient();
            _client = client;

            Console.WriteLine("== search ==");
            var hits = await client.SearchAsync("batman", 10, CancellationToken.None);
            if (hits.Count == 0) { Console.WriteLine("no hits"); return 1; }
            var pick = hits.FirstOrDefault(h => h.Type == "MOVIE") ?? hits[0];
            Console.WriteLine($"pick: {pick.Id} — {pick.Title}");

            Console.WriteLine("== GetWebPlaybackAsync(1080) ==");
            var web = await client.GetWebPlaybackAsync(pick.Id, 1080, CancellationToken.None);
            if (web?.ManifestUrl is null || web.LicenseUrl is null) { Console.WriteLine("no web playback"); return 1; }
            _licenseUrl = web.LicenseUrl;
            _licenseHeaders = web.LicenseHeaders;
            Console.WriteLine($"manifest: {web.ManifestUrl}");
            Console.WriteLine($"license : {web.LicenseUrl}");

            mpd = await client.DownloadManifestAsync(web.ManifestUrl, CancellationToken.None);
            File.WriteAllText(Path.Combine(_dumpDir, "manifest.mpd"), mpd);
            Console.WriteLine($"manifest chars: {mpd.Length}");

            // Every protected video AdaptationSet: default_KID + Widevine PSSH.
            foreach (Match asm in Regex.Matches(mpd, "<AdaptationSet[^>]*>[\\s\\S]*?</AdaptationSet>"))
            {
                var t = asm.Value;
                if (!t.Contains("mimeType=\"video/", StringComparison.Ordinal)) continue;
                var kidM = Regex.Match(t, "default_KID=\"([^\"]+)\"");
                if (!kidM.Success) continue;
                var cpM = Regex.Match(t, "<ContentProtection[^>]*edef8ba9[\\s\\S]*?</ContentProtection>");
                if (!cpM.Success) continue;
                var psshM = Regex.Match(cpM.Value, "<cenc:pssh[^>]*>([^<]+)</cenc:pssh>");
                if (!psshM.Success) continue;
                var kid = kidM.Groups[1].Value;
                if (entries.Any(e => e.Kid == kid)) continue;
                entries.Add((kid, psshM.Groups[1].Value.Trim()));
            }
        }
        Console.WriteLine("video entries: " + string.Join(" | ", entries.Select(e => e.Kid)));
        if (entries.Count == 0) { Console.WriteLine("no video PSSH entries"); return 1; }

        var dumpJsonPath = Environment.GetEnvironmentVariable("EME_DUMP_JSON");
        if (!string.IsNullOrEmpty(dumpJsonPath))
        {
            var dumpObj = new
            {
                licenseUrl = _licenseUrl,
                headers = _licenseHeaders ?? new Dictionary<string, string>(),
                entries = entries.Select(e => new { kid = e.Kid, pssh = e.Pssh })
            };
            File.WriteAllText(dumpJsonPath, JsonSerializer.Serialize(dumpObj));
            Console.WriteLine("dumped " + dumpJsonPath + " (license=" + _licenseUrl + ", entries=" + entries.Count + ")");
            return 0;
        }

        var json = JsonSerializer.Serialize(entries.Select(e => new { kid = e.Kid, pssh = e.Pssh }));
        var html = PageTemplate.Replace("__ENTRIES__", json);
        File.WriteAllText(Path.Combine(_dumpDir, "probe.html"), html);

        var port = FreePort();
        var listener = new HttpListener();
        listener.Prefixes.Add($"http://127.0.0.1:{port}/");
        listener.Start();
        var cts = new CancellationTokenSource();
        _ = Task.Run(() => AcceptLoop(listener, cts.Token));

        Console.WriteLine($"listening on http://127.0.0.1:{port}/");

        var chrome = @"C:\Program Files\Google\Chrome\Application\chrome.exe";
        var profile = Path.Combine(Path.GetTempPath(), "x1x_chrome_eme_" + Guid.NewGuid().ToString("N")[..8]);
        var psi = new ProcessStartInfo(chrome)
        {
            UseShellExecute = false,
            RedirectStandardError = true,
            RedirectStandardOutput = true,
        };
        foreach (var a in new[]
        {
            "--headless=new", "--disable-gpu", "--no-first-run", "--no-default-browser-check",
            "--disable-extensions", "--mute-audio", "--autoplay-policy=no-user-gesture-required",
            $"--user-data-dir={profile}", $"--no-sandbox", $"http://127.0.0.1:{port}/",
        }) psi.ArgumentList.Add(a);

        Console.WriteLine("launching Chrome (headless=new)...");
        var proc = Process.Start(psi)!;
        var errTask = proc.StandardError.ReadToEndAsync();

        var sw = Stopwatch.StartNew();
        while (sw.Elapsed < TimeSpan.FromSeconds(60))
        {
            lock (Gate) { if (Logs.Any(l => l.Contains("ALLDONE"))) break; }
            await Task.Delay(300);
        }
        Console.WriteLine($"waited {sw.Elapsed.TotalSeconds:F1}s");

        var holdStr = Environment.GetEnvironmentVariable("EME_HOLD_MS");
        if (int.TryParse(holdStr, out var holdMs) && holdMs > 0)
        {
            Console.WriteLine($"holding {holdMs} ms, pid {proc.Id}");
            await Task.Delay(holdMs);
        }

        try { proc.Kill(entireProcessTree: true); } catch { }
        try { Console.WriteLine("chrome exit: " + proc.ExitCode); } catch { }

        cts.Cancel();
        try { listener.Stop(); } catch { }

        Console.WriteLine();
        Console.WriteLine("===== EME PAGE LOG =====");
        lock (Gate) foreach (var l in Logs) Console.WriteLine(l);
        var err = await errTask;
        if (!string.IsNullOrWhiteSpace(err))
        {
            Console.WriteLine("===== chrome stderr (first 2000) =====");
            Console.WriteLine(err.Substring(0, Math.Min(2000, err.Length)));
        }
        return 0;
    }

    private static async Task AcceptLoop(HttpListener listener, CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            HttpListenerContext ctx;
            try { ctx = await listener.GetContextAsync(); } catch { break; }
            _ = Task.Run(() => Handle(ctx));
        }
    }

    private static async Task Handle(HttpListenerContext ctx)
    {
        try
        {
            var path = ctx.Request.Url!.AbsolutePath;
            if (path == "/")
            {
                var html = File.ReadAllBytes(Path.Combine(_dumpDir!, "probe.html"));
                ctx.Response.ContentType = "text/html; charset=utf-8";
                ctx.Response.ContentLength64 = html.Length;
                await ctx.Response.OutputStream.WriteAsync(html);
                ctx.Response.Close();
                return;
            }
            if (path == "/log")
            {
                using var rd = new StreamReader(ctx.Request.InputStream, Encoding.UTF8);
                var body = await rd.ReadToEndAsync();
                lock (Gate) { Logs.Add(body); Console.WriteLine("[page] " + body); }
                ctx.Response.StatusCode = 200;
                ctx.Response.Close();
                return;
            }
            if (path == "/license")
            {
                using var ms = new MemoryStream();
                await ctx.Request.InputStream.CopyToAsync(ms);
                var challenge = ms.ToArray();
                var kid = ctx.Request.QueryString["kid"] ?? "?";
                Console.WriteLine($"[license] challenge kid={kid} len={challenge.Length}");
                File.WriteAllBytes(Path.Combine(_dumpDir!, $"challenge_{kid.Replace("-", "").Replace(":", "_")}.bin"), challenge);
                byte[]? license = null;
                if (_generic)
                {
                    using var req = new HttpRequestMessage(HttpMethod.Post, _licenseUrl) { Content = new ByteArrayContent(challenge) };
                    req.Content.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("application/octet-stream");
                    using var resp = await Http.SendAsync(req);
                    Console.WriteLine($"[license] generic POST -> {(int)resp.StatusCode} {resp.ReasonPhrase}");
                    var hdrs = string.Join(" | ", resp.Headers.Select(h => h.Key + "=" + string.Join(",", h.Value)));
                    Console.WriteLine("[license] hdr " + hdrs);
                    if (resp.IsSuccessStatusCode) license = await resp.Content.ReadAsByteArrayAsync();
                }
                else if (_licenseUrl is not null && _licenseHeaders is not null)
                {
                    license = await _client!.FetchLicenseAsync(_licenseUrl, _licenseHeaders, challenge, CancellationToken.None);
                }
                if (license is null)
                {
                    var msg = Encoding.UTF8.GetBytes("license fetch failed (see MercadoPlayClient log)");
                    ctx.Response.StatusCode = 502;
                    ctx.Response.ContentLength64 = msg.Length;
                    await ctx.Response.OutputStream.WriteAsync(msg);
                    ctx.Response.Close();
                    Console.WriteLine($"[license] -> FAILED (kid {kid})");
                    lock (Gate) Logs.Add($"LICENSE FETCH FAILED kid={kid}");
                    return;
                }
                File.WriteAllBytes(Path.Combine(_dumpDir!, $"license_{kid.Replace("-", "").Replace(":", "_")}.bin"), license);
                Console.WriteLine($"[license] -> 200, {license.Length} bytes (kid {kid})");
                ctx.Response.StatusCode = 200;
                ctx.Response.ContentType = "application/octet-stream";
                ctx.Response.ContentLength64 = license.Length;
                await ctx.Response.OutputStream.WriteAsync(license);
                ctx.Response.Close();
                return;
            }
            ctx.Response.StatusCode = 404;
            ctx.Response.Close();
        }
        catch (Exception ex) { Console.WriteLine("handler error: " + ex); }
    }

    private static int FreePort()
    {
        var l = new System.Net.Sockets.TcpListener(IPAddress.Loopback, 0);
        l.Start();
        var p = ((IPEndPoint)l.LocalEndpoint).Port;
        l.Stop();
        return p;
    }

    private const string PageTemplate = """
<!doctype html>
<html><head><meta charset="utf-8"><title>EME probe</title></head>
<body><pre id="out"></pre>
<script>
const ENTRIES = __ENTRIES__;
function hex(buf) {
  try { return Array.from(new Uint8Array(buf)).map(b => b.toString(16).padStart(2, '0')).join(''); }
  catch(e) { return '?'; }
}
function log(m) { fetch('/log', {method:'POST', body:String(m)}); }
(async () => {
  log('UA=' + navigator.userAgent);
  for (const e of ENTRIES) {
    try {
      log('=== KID ' + e.kid + ' ===');
      const access = await navigator.requestMediaKeySystemAccess('com.widevine.alpha', [{
        initDataTypes: ['cenc'],
        videoCapabilities: [{ contentType: 'video/mp4; codecs="avc1.640028"', robustness: 'SW_SECURE_CRYPTO' }]
      }]);
      log('requestMediaKeySystemAccess OK keySystem=' + access.keySystem);
      const keys = await access.createMediaKeys();
      log('createMediaKeys OK');
      const session = keys.createSession();
      session.addEventListener('message', async ev => {
        try {
          log('onmessage type=' + ev.messageType + ' len=' + ev.message.byteLength);
          const r = await fetch('/license?kid=' + encodeURIComponent(e.kid), {method:'POST', body: ev.message});
          const buf = await r.arrayBuffer();
          log('license HTTP ' + r.status + ' len=' + buf.byteLength);
          if (r.status === 200) {
            try { await session.update(buf); log('session.update OK'); }
            catch (err) { log('session.update ERR ' + err); }
          }
        } catch (err) { log('message handler ERR ' + err); }
      });
      session.addEventListener('keystatuseschange', () => {
        try {
          const arr = [];
          session.keyStatuses.forEach((st, id) => arr.push(hex(id) + '=' + st));
          log('keystatuses [' + arr.join(', ') + ']');
        } catch (err) { log('keystatuses ERR ' + err); }
      });
      const bytes = Uint8Array.from(atob(e.pssh), c => c.charCodeAt(0));
      await session.generateRequest('cenc', bytes.buffer);
      log('generateRequest returned');
      await new Promise(r => setTimeout(r, 8000));
      log('done with KID ' + e.kid);
    } catch (err) { log('KID ' + e.kid + ' ERROR: ' + err + ' ' + (err.stack || '')); }
  }
  log('ALLDONE');
})();
</script>
</body></html>
""";
}

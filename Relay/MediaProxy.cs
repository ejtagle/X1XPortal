using System.Buffers;
using System.Collections.Concurrent;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.RegularExpressions;
using X1XPortalClient.Abstractions;
using X1XPortalClient.Net;

namespace X1XPortalClient.Relay;

/// <summary>Port of proxy.js. Loopback HTTP listener on an ephemeral port.
/// Routes: /media/{24hex}/{sub}, /hls/{24hex}/{b64url}, /img/{b64url},
/// /sub/{24hex}.srt, /media/abort, /debug/tokens. Token ring 6. One active stream at a time.</summary>
public sealed class MediaProxy : IAsyncDisposable
{
    public sealed record StreamState
    {
        public required string Url { get; set; }
        public required Dictionary<string, string> Headers { get; set; }
        public required List<(string Url, Dictionary<string, string>? Headers)> BackupUrls { get; init; }
        public int BackupIndex { get; set; }
        public string ResolvedIp { get; set; } = "";
        public bool IsLive { get; init; }
        public bool Is247 { get; init; }
        public bool MaskSni { get; set; }
        public bool RetriedProtocol { get; set; }
        public bool DnsRetry { get; set; }
        public HlsManifest? HlsState { get; init; }
        /// <summary>Optional SOCKS5 egress for this stream (null = direct).</summary>
        public ProxyConfig? Proxy { get; set; }
    }

    private static readonly string LogPath = Path.Combine(Path.GetTempPath(), "x1x-proxy.log");
    private static readonly object LogLock = new();

    private static void Log(string msg)
    {
        try
        {
            lock (LogLock)
                File.AppendAllText(LogPath, $"{DateTime.Now:HH:mm:ss.fff} {msg}\n");
        }
        catch { }
    }

    private readonly HttpListener _listener;
    private readonly CancellationTokenSource _cts = new();
    private readonly ConcurrentDictionary<string, StreamState> _tokens = new();
    private readonly ConcurrentQueue<string> _tokenOrder = new();
    private readonly ConcurrentDictionary<string, string> _subtitles = new();
    // One HlsManifest per (token, playlist path). A shared instance mixed the sequence
    // numbering of different renditions (video / audio / variants) and corrupted live playlists.
    private readonly ConcurrentDictionary<string, HlsManifest> _hlsStates = new();

    /// <summary>If upstream sends no bytes for this long mid-body, drop the connection so the
    /// player reconnects instead of hanging forever on a dead live stream.</summary>
    private static readonly TimeSpan BodyIdleTimeout = TimeSpan.FromSeconds(20);
    private readonly HttpClient _http;
    private readonly ConcurrentDictionary<string, HttpClient> _proxyClients = new();
    private Task? _loop;
    private volatile string? _activeToken;

    public int Port { get; }
    public string BaseUrl => $"http://127.0.0.1:{Port}";

    public MediaProxy()
    {
        var probe = new TcpListener(IPAddress.Loopback, 0);
        probe.Start();
        Port = ((IPEndPoint)probe.LocalEndpoint).Port;
        probe.Stop();

        _listener = new HttpListener();
        _listener.Prefixes.Add(BaseUrl + "/");

        var handler = new SocketsHttpHandler
        {
            AutomaticDecompression = DecompressionMethods.All,
            PooledConnectionLifetime = TimeSpan.FromMinutes(5),
            // Drop idle keep-alive connections before the CDN does, otherwise the next
            // segment/playlist request lands on a half-closed socket and stalls.
            PooledConnectionIdleTimeout = TimeSpan.FromSeconds(10),
            ConnectTimeout = TimeSpan.FromSeconds(10),
            ConnectCallback = async (ctx, ct) =>
            {
                var host = ctx.DnsEndPoint.Host;
                var port = ctx.DnsEndPoint.Port;
                var res = await DohResolver.ResolveAsync(host, preferDoh: true, ct: ct).ConfigureAwait(false);
                var ip = res is not null
                    ? DohResolver.Dial(host, res.Value.Ips)
                    : (await Dns.GetHostAddressesAsync(host, ct).ConfigureAwait(false)).FirstOrDefault()
                      ?? throw new HttpRequestException($"cannot resolve {host}");
                var s = new Socket(ip.AddressFamily, SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
                try { await s.ConnectAsync(ip, port, ct).ConfigureAwait(false); return new NetworkStream(s, ownsSocket: true); }
                catch { s.Dispose(); throw; }
            },
        };
        handler.SslOptions.RemoteCertificateValidationCallback = (_, _, _, _) => true;
        _http = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(20) };

        Log($"ctor port={Port}");
    }

    public void Start()
    {
        _listener.Start();
        Log($"listener started port={Port}");
        _loop = Task.Run(() => AcceptLoopAsync(_cts.Token));
    }

    public string Add(string url, Dictionary<string, string>? headers, int duration, string resolvedIp,
                      List<(string, Dictionary<string, string>?)>? backupUrls = null,
                      bool isLive = false, bool is247 = false, ProxyConfig? proxy = null)
    {
        var token = Convert.ToHexString(
            System.Security.Cryptography.RandomNumberGenerator.GetBytes(12)).ToLowerInvariant();
        var state = new StreamState
        {
            Url = url,
            Headers = headers ?? new Dictionary<string, string>(),
            BackupUrls = backupUrls ?? new List<(string, Dictionary<string, string>?)>(),
            ResolvedIp = resolvedIp,
            IsLive = isLive,
            Is247 = is247,
            HlsState = new HlsManifest(),
            Proxy = proxy,
        };
        _tokens[token] = state;
        _tokenOrder.Enqueue(token);
        while (_tokenOrder.Count > 6)
            if (_tokenOrder.TryDequeue(out var old))
            {
                _tokens.TryRemove(old, out _);
                foreach (var k in _hlsStates.Keys)
                    if (k.StartsWith(old + "|", StringComparison.Ordinal)) _hlsStates.TryRemove(k, out _);
            }

        Log($"ADD {token} url={url}");
        return token;
    }

    public string AddSubtitle(string url)
    {
        var token = Convert.ToHexString(
            System.Security.Cryptography.RandomNumberGenerator.GetBytes(12)).ToLowerInvariant();
        _subtitles[token] = url;
        return $"{BaseUrl}/sub/{token}.srt";
    }

    public void KillActiveStreams() => _activeToken = null;

    private async Task AcceptLoopAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            HttpListenerContext? ctx = null;
            try { ctx = await _listener.GetContextAsync().ConfigureAwait(false); }
            catch (HttpListenerException) { break; }
            catch (ObjectDisposedException) { break; }
            if (ctx is not null) _ = Task.Run(() => HandleAsync(ctx, ct), ct);
        }
    }

    private async Task HandleAsync(HttpListenerContext ctx, CancellationToken ct)
    {
        try
        {
            var path = ctx.Request.Url!.AbsolutePath;
            Log($"REQ {ctx.Request.HttpMethod} {path}");

            if (ctx.Request.HttpMethod == "OPTIONS") { NoContent(ctx.Response, 204); return; }
            if (path == "/media/abort") { KillActiveStreams(); await WriteText(ctx.Response, 200, "aborted").ConfigureAwait(false); return; }

            if (path == "/debug/tokens")
            {
                var sb = new StringBuilder();
                foreach (var kv in _tokens)
                    sb.AppendLine($"{kv.Key} => {kv.Value.Url}");
                await WriteText(ctx.Response, 200, sb.ToString()).ConfigureAwait(false);
                return;
            }

            var imgMatch = Regex.Match(path, @"^/img/([A-Za-z0-9_-]+)$");
            if (imgMatch.Success) { await ServeImageAsync(ctx, HlsManifest.FromBase64Url(imgMatch.Groups[1].Value), ct).ConfigureAwait(false); return; }

            var subMatch = Regex.Match(path, @"^/sub/([a-f0-9]{24})\.srt$");
            if (subMatch.Success && _subtitles.TryGetValue(subMatch.Groups[1].Value, out var subUrl))
            { await ServeSubtitleAsync(ctx, subUrl, ct).ConfigureAwait(false); return; }

            var hlsMatch = Regex.Match(path, @"^/hls/([a-f0-9]{24})/([A-Za-z0-9_-]+)$");
            if (hlsMatch.Success && _tokens.TryGetValue(hlsMatch.Groups[1].Value, out var parent))
            {
                var childUrl = HlsManifest.FromBase64Url(hlsMatch.Groups[2].Value);
                var childState = new StreamState
                {
                    Url = childUrl,
                    Headers = parent.Headers,
                    // Segments / variant playlists must never fail over to a backup *playlist*
                    // URL: that returned an m3u8 in place of a .ts segment and froze playback.
                    BackupUrls = new List<(string, Dictionary<string, string>?)>(),
                    ResolvedIp = "",
                    IsLive = parent.IsLive,
                    Is247 = parent.Is247,
                    HlsState = parent.HlsState,
                    Proxy = parent.Proxy,
                };
                await ForwardAsync(ctx, childState, hlsMatch.Groups[1].Value, ct).ConfigureAwait(false);
                return;
            }

            var medMatch = Regex.Match(path, @"^/media/([a-f0-9]{24})");
            if (medMatch.Success && _tokens.TryGetValue(medMatch.Groups[1].Value, out var state))
            { await ForwardAsync(ctx, state, medMatch.Groups[1].Value, ct).ConfigureAwait(false); return; }

            Log($"404 token missing: {path}");
            await WriteText(ctx.Response, 404, "not found").ConfigureAwait(false);
        }
        catch { try { ctx.Response.Abort(); } catch { } }
    }

    private async Task ForwardAsync(HttpListenerContext ctx, StreamState state, string token, CancellationToken ct)
    {
        // upstream client for this stream: a dedicated proxied client when the
        // stream has a SOCKS5 egress (geo-restricted community channels), else
        // the shared direct DoH client.
        HttpClient ClientFor(StreamState st)
        {
            if (st.Proxy is not { } proxy) return _http;
            var key = $"{proxy.Host}:{proxy.Port}:{proxy.UserName}";
            return _proxyClients.GetOrAdd(key, _ =>
            {
                var client = ProxySupport.CreateSocketClient(proxy, h =>
                {
                    h.AutomaticDecompression = DecompressionMethods.All;
                    h.PooledConnectionIdleTimeout = TimeSpan.FromSeconds(10);
                    h.ConnectTimeout = TimeSpan.FromSeconds(10);
                    h.SslOptions.RemoteCertificateValidationCallback = (_, _, _, _) => true;
                }, TimeSpan.FromMinutes(5));
                client.Timeout = TimeSpan.FromSeconds(20);
                return client;
            });
        }

        var headersStarted = false;
        try
        {
            if (_activeToken != token) _activeToken = token;

            if (state.Proxy is null && string.IsNullOrEmpty(state.ResolvedIp) && !DohResolver.IsIpv4(new Uri(state.Url).Host))
            {
                var res = await DohResolver.ResolveAsync(new Uri(state.Url).Host, preferDoh: true, ct: ct).ConfigureAwait(false);
                if (res is not null) state.ResolvedIp = DohResolver.Dial(new Uri(state.Url).Host, res.Value.Ips).ToString();
            }

            var uri = new Uri(state.Url);
            if (state.Proxy is null && IsCacheFlyHost(uri.Host, state.ResolvedIp) && state.MaskSni)
            {
                await ForwardCacheflyMaskedAsync(ctx, state, token, ct).ConfigureAwait(false);
                return;
            }

            var req = new HttpRequestMessage(HttpMethod.Get, uri);
            foreach (var h in state.Headers) req.Headers.TryAddWithoutValidation(h.Key, h.Value);
            if (ctx.Request.Headers["Range"] is { Length: > 0 } range)
                req.Headers.TryAddWithoutValidation("Range", range);

			if (state.Headers.TryGetValue("Content-Auth", out var authHdr))
				Log($"AUTH header={authHdr}");
			
            using var resp = await ClientFor(state).SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
            var status = (int)resp.StatusCode;
            Log($"UPSTREAM {status} {state.Url} (token {token})");

            // CacheFly 403/451 → retry with masked SNI
            if (state.Proxy is null && !state.MaskSni && IsCacheFlyHost(uri.Host, state.ResolvedIp) && (status == 403 || status == 451))
            {
                state.MaskSni = true;
                state.ResolvedIp = "";
                await ForwardAsync(ctx, state, token, ct).ConfigureAwait(false);
                return;
            }

            // Any 4xx/5xx → try next backup URL before giving up
            if (status >= 400 && state.BackupIndex < state.BackupUrls.Count)
            {
                resp.Dispose();
                var (backupUrl, backupHeaders) = state.BackupUrls[state.BackupIndex++];
                if (!string.IsNullOrEmpty(backupUrl))
                {
                    Log($"RETRY BACKUP {state.BackupIndex}/{state.BackupUrls.Count}: {backupUrl}");
                    state.Url = backupUrl;
                    if (backupHeaders is not null) state.Headers = backupHeaders;
                    state.ResolvedIp = "";
                    state.RetriedProtocol = false;
                    state.MaskSni = false;
                    state.DnsRetry = false;
                    await ForwardAsync(ctx, state, token, ct).ConfigureAwait(false);
                    return;
                }
            }

            var contentType = resp.Content.Headers.ContentType?.MediaType?.ToLowerInvariant() ?? "";
            var isHls = contentType.Contains("mpegurl") || uri.AbsolutePath.Contains(".m3u8");

            if (isHls)
            {
                var raw = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
                // Resolve relative URIs against the URL we actually ended up at (after redirects).
                var finalUri = resp.RequestMessage?.RequestUri ?? uri;
                var stateKey = token + "|" + finalUri.GetLeftPart(UriPartial.Path);
                var manifest = _hlsStates.GetOrAdd(stateKey, _ => new HlsManifest());
                string rewritten;
                lock (manifest)
                    rewritten = manifest.Rewrite(raw, token, BaseUrl, finalUri.ToString(), state.IsLive, state.Is247);
                headersStarted = true;
                ctx.Response.Headers["Cache-Control"] = "no-cache, no-store";
                await WriteText(ctx.Response, status, rewritten, "application/vnd.apple.mpegurl").ConfigureAwait(false);
                return;
            }

            headersStarted = true;
            ctx.Response.StatusCode = status;
            ctx.Response.ContentType = contentType.Length > 0 ? contentType : "video/mp2t";
            if (resp.Content.Headers.ContentLength is long cl)
                ctx.Response.ContentLength64 = cl;
            if (resp.Content.Headers.ContentRange is { } cr)
                ctx.Response.Headers["Content-Range"] = cr.ToString();
            ctx.Response.Headers["Access-Control-Allow-Origin"] = "*";
            await using (var upstream = await resp.Content.ReadAsStreamAsync(ct).ConfigureAwait(false))
                await CopyWithIdleTimeoutAsync(upstream, ctx.Response.OutputStream, BodyIdleTimeout, ct).ConfigureAwait(false);
            ctx.Response.Close();
        }
        catch (Exception ex)
        {
            Log($"FORWARD EXC (headersStarted={headersStarted}) {ex.GetType().Name}: {ex.Message} url={state.Url}");
            if (!headersStarted)
            {
                await RetryAsync(ctx, state, token, ex, ct).ConfigureAwait(false);
            }
            else
            {
                try { ctx.Response.Abort(); } catch { }
            }
        }
    }

    private async Task RetryAsync(HttpListenerContext ctx, StreamState state, string token, Exception ex, CancellationToken ct)
    {
        Log($"RETRY EXC {ex.Message} url={state.Url}");

        if (!state.MaskSni && IsCacheFlyHost(new Uri(state.Url).Host, state.ResolvedIp))
        {
            state.MaskSni = true;
            state.ResolvedIp = "";
            await ForwardAsync(ctx, state, token, ct).ConfigureAwait(false);
            return;
        }
        if (!state.RetriedProtocol)
        {
            state.RetriedProtocol = true;
            state.DnsRetry = false;
            state.Url = state.Url.StartsWith("https://") ? state.Url.Replace("https://", "http://")
                                                        : state.Url.Replace("http://", "https://");
            state.ResolvedIp = "";
            await ForwardAsync(ctx, state, token, ct).ConfigureAwait(false);
            return;
        }
        if (!state.DnsRetry)
        {
            state.DnsRetry = true;
            var host = new Uri(state.Url).Host;
            if (!DohResolver.IsIpv4(host))
            {
                DohResolver.ClearCache(host);
                state.ResolvedIp = "";
                await ForwardAsync(ctx, state, token, ct).ConfigureAwait(false);
                return;
            }
        }
        if (state.BackupIndex < state.BackupUrls.Count)
        {
            var (backupUrl, backupHeaders) = state.BackupUrls[state.BackupIndex++];
            if (!string.IsNullOrEmpty(backupUrl))
            {
                Log($"RETRY BACKUP {state.BackupIndex}/{state.BackupUrls.Count}: {backupUrl}");
                state.Url = backupUrl;
                if (backupHeaders is not null) state.Headers = backupHeaders;
                state.ResolvedIp = "";
                state.RetriedProtocol = false;
                state.MaskSni = false;
                state.DnsRetry = false;
                await ForwardAsync(ctx, state, token, ct).ConfigureAwait(false);
                return;
            }
        }

        Log($"GIVING UP 502 {state.Url}: {ex.Message}");
        await WriteText(ctx.Response, 502, "upstream error: " + ex.Message).ConfigureAwait(false);
    }

    private async Task ForwardCacheflyMaskedAsync(HttpListenerContext ctx, StreamState state, string token, CancellationToken ct)
    {
        var uri = new Uri(state.Url);
        var host = uri.Host;
        var ip = state.ResolvedIp.Length > 0 && IPAddress.TryParse(state.ResolvedIp, out var parsed)
            ? parsed
            : (await DohResolver.ResolveAsync(host, preferDoh: true, ct: ct).ConfigureAwait(false))?.Ips[0]
              ?? throw new HttpRequestException($"cannot resolve {host}");
        var port = uri.Port;

        var headersSent = false;
        var socket = new Socket(ip.AddressFamily, SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
        try
        {
            await socket.ConnectAsync(ip, port, ct).ConfigureAwait(false);
            var netStream = new NetworkStream(socket, ownsSocket: true);
            var ssl = new System.Net.Security.SslStream(netStream, false, (_, _, _, _) => true);
            await ssl.AuthenticateAsClientAsync(new System.Net.Security.SslClientAuthenticationOptions
            {
                TargetHost = "cachefly.net",
            }, ct).ConfigureAwait(false);

            var sb = new StringBuilder();
            sb.Append($"GET {uri.PathAndQuery} HTTP/1.1\r\n");
            sb.Append($"Host: {host}{(port != 443 ? ":" + port : "")}\r\n");
            sb.Append("User-Agent: Ranger/4.9.4-17294ac0\r\n");
            sb.Append("Accept: */*\r\n");
            if (ctx.Request.Headers["Range"] is { Length: > 0 } range)
                sb.Append($"Range: {range}\r\n");
            sb.Append("Connection: close\r\n\r\n");
            await ssl.WriteAsync(Encoding.ASCII.GetBytes(sb.ToString()), ct).ConfigureAwait(false);
            await ssl.FlushAsync(ct).ConfigureAwait(false);

            using var reader = new StreamReader(ssl, Encoding.ASCII, false, 8192, leaveOpen: true);
            var statusLine = await reader.ReadLineAsync(ct).ConfigureAwait(false) ?? "";
            var parts = statusLine.Split(' ');
            var statusCode = parts.Length >= 2 && int.TryParse(parts[1], out var sc) ? sc : 502;

            string? contentType = null; long? contentLength = null; string? contentRange = null;
            string? line;
            while (!string.IsNullOrEmpty(line = await reader.ReadLineAsync(ct).ConfigureAwait(false)))
            {
                var idx = line.IndexOf(':');
                if (idx < 0) continue;
                var k = line[..idx].Trim().ToLowerInvariant();
                var v = line[(idx + 1)..].Trim();
                if (k == "content-type") contentType = v;
                else if (k == "content-length" && long.TryParse(v, out var l)) contentLength = l;
                else if (k == "content-range") contentRange = v;
            }

            headersSent = true;
            ctx.Response.StatusCode = statusCode;
            ctx.Response.ContentType = contentType ?? "video/mp2t";
            if (contentLength is long len) ctx.Response.ContentLength64 = len;
            if (contentRange is not null) ctx.Response.Headers["Content-Range"] = contentRange;
            ctx.Response.Headers["Access-Control-Allow-Origin"] = "*";
            await CopyWithIdleTimeoutAsync(reader.BaseStream, ctx.Response.OutputStream, BodyIdleTimeout, ct).ConfigureAwait(false);
            ctx.Response.Close();
        }
        catch (Exception ex)
        {
            // Once headers went out we can't retry on this response; abort so the player reconnects.
            if (headersSent) { try { ctx.Response.Abort(); } catch { } }
            else await RetryAsync(ctx, state, token, ex, ct).ConfigureAwait(false);
        }
    }

    /// <summary>Copies src→dst, flushing every chunk (live data must not sit in a buffer) and
    /// failing with TimeoutException if the source delivers nothing for <paramref name="idle"/>.</summary>
    private static async Task CopyWithIdleTimeoutAsync(Stream src, Stream dst, TimeSpan idle, CancellationToken ct)
    {
        var buf = ArrayPool<byte>.Shared.Rent(64 * 1024);
        try
        {
            while (true)
            {
                int n;
                using (var cts = CancellationTokenSource.CreateLinkedTokenSource(ct))
                {
                    cts.CancelAfter(idle);
                    try { n = await src.ReadAsync(buf.AsMemory(), cts.Token).ConfigureAwait(false); }
                    catch (OperationCanceledException) when (!ct.IsCancellationRequested)
                    { throw new TimeoutException($"upstream stalled for {idle.TotalSeconds:0}s"); }
                }
                if (n == 0) break;
                await dst.WriteAsync(buf.AsMemory(0, n), ct).ConfigureAwait(false);
                await dst.FlushAsync(ct).ConfigureAwait(false);
            }
        }
        finally { ArrayPool<byte>.Shared.Return(buf); }
    }

    private static bool IsCacheFlyHost(string hostname, string? ip)
    {
        if (!string.IsNullOrEmpty(ip) &&
            (ip.StartsWith("66.225.") || ip.StartsWith("205.234.") || ip.StartsWith("167.99.")))
            return true;
        return Regex.IsMatch(hostname, @"swzablvpm|kyalbhxgw|m3x8o50te|qnrgmzpcw|faolmbghu",
            RegexOptions.IgnoreCase);
    }

    private async Task ServeImageAsync(HttpListenerContext ctx, string url, CancellationToken ct)
    {
        if (!url.StartsWith("http://") && !url.StartsWith("https://"))
        { await WriteText(ctx.Response, 400, "invalid url").ConfigureAwait(false); return; }
        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Get, url);
            req.Headers.TryAddWithoutValidation("User-Agent", "Ranger/4.9.4-17294ac0");
            using var resp = await _http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
            ctx.Response.StatusCode = 200;
            ctx.Response.ContentType = resp.Content.Headers.ContentType?.ToString() ?? "image/jpeg";
            ctx.Response.Headers["Access-Control-Allow-Origin"] = "*";
            ctx.Response.Headers["Cache-Control"] = "private, max-age=86400";
            await resp.Content.CopyToAsync(ctx.Response.OutputStream, ct).ConfigureAwait(false);
            ctx.Response.Close();
        }
        catch (Exception ex) { await WriteText(ctx.Response, 502, "image error: " + ex.Message).ConfigureAwait(false); }
    }

    private async Task ServeSubtitleAsync(HttpListenerContext ctx, string url, CancellationToken ct)
    {
        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Get, url);
            using var resp = await _http.SendAsync(req, ct).ConfigureAwait(false);
            var bytes = await resp.Content.ReadAsByteArrayAsync(ct).ConfigureAwait(false);
            ctx.Response.StatusCode = 200;
            ctx.Response.ContentType = "text/plain; charset=utf-8";
            ctx.Response.ContentLength64 = bytes.Length;
            ctx.Response.Headers["Access-Control-Allow-Origin"] = "*";
            await ctx.Response.OutputStream.WriteAsync(bytes, ct).ConfigureAwait(false);
            ctx.Response.Close();
        }
        catch (Exception ex) { await WriteText(ctx.Response, 502, "subtitle error: " + ex.Message).ConfigureAwait(false); }
    }

    private static async Task WriteText(HttpListenerResponse resp, int status, string text,
                                        string contentType = "text/plain")
    {
        try
        {
            var bytes = Encoding.UTF8.GetBytes(text);
            resp.StatusCode = status;
            resp.ContentType = contentType;
            resp.ContentLength64 = bytes.Length;
            resp.Headers["Access-Control-Allow-Origin"] = "*";
            await resp.OutputStream.WriteAsync(bytes).ConfigureAwait(false);
            resp.Close();
        }
        catch { try { resp.Abort(); } catch { } }
    }

    private static void NoContent(HttpListenerResponse resp, int status)
    {
        try
        {
            resp.StatusCode = status;
            resp.Headers["Access-Control-Allow-Origin"] = "*";
            resp.Headers["Access-Control-Allow-Methods"] = "GET, HEAD, OPTIONS";
            resp.Headers["Access-Control-Allow-Headers"] = "Range";
            resp.Close();
        }
        catch { }
    }

    public async ValueTask DisposeAsync()
    {
        _cts.Cancel();
        try { _listener.Stop(); _listener.Close(); } catch { }
        if (_loop is not null) try { await _loop.ConfigureAwait(false); } catch { }
        _http.Dispose();
        foreach (var c in _proxyClients.Values) c.Dispose();
        _proxyClients.Clear();
        _cts.Dispose();
    }
}

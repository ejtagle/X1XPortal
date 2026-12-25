using System.Net;
using System.Net.Sockets;
using System.Text;

namespace X1XPortalClient.Abstractions;

/// <summary>A user-configured SOCKS5 proxy: where traffic to one country's
/// egress goes out. <see cref="Country"/> is an ISO 3166-1 alpha-2 code.
/// Class (not record) so System.Text.Json round-trips it in settings.</summary>
public sealed class ProxyConfig
{
    public string Host { get; set; } = "";
    public int Port { get; set; }
    public string? UserName { get; set; }
    public string? Password { get; set; }
    public string Country { get; set; } = "";

    public ProxyConfig() { }

    public ProxyConfig(string host, int port, string? userName, string? password, string country)
    {
        Host = host;
        Port = port;
        UserName = userName;
        Password = password;
        Country = country;
    }

    public override string ToString() => $"{Host}:{Port} ({Country})";
}

/// <summary>One geolocalization region a provider can serve a different
/// catalog for (geolocked services). <see cref="Country"/> is ISO alpha-2.</summary>
public sealed record ProviderRegion(string Country, string DisplayName);

/// <summary>Optional capability: a provider whose catalog/live lineup depends
/// on the egress country. The host instantiates one instance per region the
/// user has a proxy for (plus the direct/home instance); instance ids carry
/// the country suffix ("plutotv:us").</summary>
public interface IRegionalProvider
{
    /// <summary>Regions this provider can serve, home country included.</summary>
    IReadOnlyList<ProviderRegion> Regions { get; }
}

/// <summary>Optional capability: route every provider HTTP request through a
/// SOCKS5 proxy. The host calls <see cref="SetProxy"/> once, before the first
/// network use (null = direct connection); providers rebuild their HttpClients
/// accordingly.</summary>
public interface IProxyConfigurableProvider
{
    void SetProxy(ProxyConfig? proxy);
}

/// <summary>
/// SOCKS5 egress helpers.
///
/// HttpClient traffic uses .NET's built-in SOCKS5 support (a socks5://
/// <see cref="WebProxy"/>; SocketsHttpHandler/HttpClientHandler both accept it,
/// including user/password auth and proxy-side DNS) — no bridge involved.
///
/// Only players that speak nothing but HTTP proxies (mpv builds without the
/// libcurl backend, and VLC via --http-proxy) get a tiny loopback HTTP-CONNECT
/// bridge that tunnels through the SOCKS5 server.  mpv with libcurl is handed
/// a socks5:// URL directly (see <see cref="Socks5UrlFor"/>).
/// </summary>
public static class ProxySupport
{
    private static readonly Dictionary<string, Bridge> Bridges = new();
    private static readonly object Gate = new();

    /// <summary>Stable bridge port for a proxy config (one bridge per proxy,
    /// shared by every instance routed through it).</summary>
    public static Bridge BridgeFor(ProxyConfig cfg)
    {
        var key = $"{cfg.Host}:{cfg.Port}:{cfg.UserName}:{cfg.Password}";
        lock (Gate)
        {
            if (!Bridges.TryGetValue(key, out var b))
            {
                b = new Bridge(cfg);
                Bridges[key] = b;
            }
            return b;
        }
    }

    /// <summary>The loopback bridge URL for a proxy config (mpv --http-proxy /
    /// VLC proxy), or null for direct access.</summary>
    public static string? ProxyUrlFor(ProxyConfig? cfg) =>
        cfg is null ? null : $"http://127.0.0.1:{BridgeFor(cfg).Port}";

    /// <summary>The SOCKS5 endpoint URL without credentials:
    /// socks5://host:port.  This is what .NET's WebProxy accepts (the runtime
    /// does not allow the socks5h scheme); its SOCKS5 implementation sends the
    /// hostname to the proxy (ATYP 3), i.e. SOCKS5h semantics.</summary>
    public static string Socks5Endpoint(ProxyConfig cfg) => $"socks5://{HostForUrl(cfg.Host)}:{cfg.Port}";

    /// <summary>The socks5h:// URL for libcurl-based mpv (--http-proxy),
    /// including percent-encoded user:password when configured.  mpv passes
    /// the string straight to CURLOPT_PROXY; the "h" makes libcurl send the
    /// hostname to the proxy for resolution (proxy-side DNS, like the bridge
    /// and .NET's socks5 scheme).  Null for direct access.</summary>
    public static string? Socks5UrlFor(ProxyConfig? cfg)
    {
        if (cfg is null) return null;
        var userInfo = string.IsNullOrEmpty(cfg.UserName)
            ? ""
            : Uri.EscapeDataString(cfg.UserName) + ":" + Uri.EscapeDataString(cfg.Password ?? "") + "@";
        return $"socks5h://{userInfo}{HostForUrl(cfg.Host)}:{cfg.Port}";
    }

    private static string HostForUrl(string host) =>
        host.Contains(':') && !host.StartsWith('[') ? "[" + host + "]" : host;

    /// <summary>Build an HttpClient whose traffic egresses through the proxy
    /// using .NET's built-in SOCKS5 support (null = plain client).</summary>
    public static HttpClient CreateClient(ProxyConfig? proxy, Action<HttpClientHandler>? configure = null)
    {
        var handler = new HttpClientHandler();
        if (proxy is not null)
        {
            // System.Web.Proxy is referenced by the app — fully qualify to
            // avoid resolving to that assembly's WebProxy type.
            handler.Proxy = new System.Net.WebProxy(Socks5Endpoint(proxy));
            handler.UseProxy = true;
            if (!string.IsNullOrEmpty(proxy.UserName))
                handler.Proxy.Credentials = new NetworkCredential(proxy.UserName, proxy.Password ?? "");
        }
        configure?.Invoke(handler);
        return new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(30) };
    }

    /// <summary>Build an HttpClient on a <see cref="SocketsHttpHandler"/> — the
    /// handler that supports <see cref="SocketsHttpHandler.PooledConnectionLifetime"/>
    /// (HttpClientHandler has no such property). When <paramref name="proxy"/> is
    /// set, traffic egresses through .NET's built-in SOCKS5 support; null = direct.
    /// <paramref name="configure"/> may install a custom ConnectCallback (e.g. the
    /// portal's DoH resolver) for the direct path.</summary>
    public static HttpClient CreateSocketClient(ProxyConfig? proxy, Action<SocketsHttpHandler>? configure = null,
                                                TimeSpan? pooledConnectionLifetime = null)
    {
        var handler = new SocketsHttpHandler
        {
            PooledConnectionLifetime = pooledConnectionLifetime ?? TimeSpan.FromMinutes(5),
        };
        if (proxy is not null)
        {
            handler.Proxy = new System.Net.WebProxy(Socks5Endpoint(proxy));
            handler.UseProxy = true;
            if (!string.IsNullOrEmpty(proxy.UserName))
                handler.Proxy.Credentials = new NetworkCredential(proxy.UserName, proxy.Password ?? "");
        }
        configure?.Invoke(handler);
        return new HttpClient(handler);
    }

    /// <summary>Loopback bridge: accepts HTTP-proxy requests and relays them
    /// through a SOCKS5 server. CONNECT requests become raw tunnels (https);
    /// absolute-URI requests are forwarded origin-form (plain http).</summary>
    public sealed class Bridge
    {
        private readonly TcpListener _listener;
        public int Port { get; }
        public Uri Uri { get; }

        internal Bridge(ProxyConfig cfg)
        {
            _listener = new TcpListener(IPAddress.Loopback, 0);
            _listener.Start();
            Port = ((IPEndPoint)_listener.LocalEndpoint).Port;
            Uri = new Uri($"http://127.0.0.1:{Port}");
            _ = Task.Run(() => AcceptLoopAsync(cfg));
        }

        private async Task AcceptLoopAsync(ProxyConfig cfg)
        {
            while (true)
            {
                TcpClient client;
                try { client = await _listener.AcceptTcpClientAsync().ConfigureAwait(false); }
                catch { return; }
                _ = Task.Run(() => HandleAsync(client, cfg));
            }
        }

        private static async Task HandleAsync(TcpClient client, ProxyConfig cfg)
        {
            using (client)
            {
                client.NoDelay = true;
                var stream = client.GetStream();
                try
                {
                    var request = await ReadRequestHeadAsync(stream).ConfigureAwait(false);
                    if (request is not { } req) return;
                    var (method, target, _) = req;

                    string host;
                    int port;
                    bool tunnel;
                    if (method.Equals("CONNECT", StringComparison.OrdinalIgnoreCase))
                    {
                        var hp = target.Split(':');
                        host = hp[0];
                        port = hp.Length > 1 && int.TryParse(hp[1], out var p) ? p : 443;
                        tunnel = true;
                    }
                    else
                    {
                        var uri = new Uri(target);
                        host = uri.Host;
                        port = uri.Port == 0 ? 80 : uri.Port;
                        tunnel = false;
                    }

                    // dial the SOCKS5 server on a SEPARATE connection and
                    // handshake there; the client socket stays untouched
                    using var socks = new TcpClient { NoDelay = true };
                    await socks.ConnectAsync(cfg.Host, cfg.Port).ConfigureAwait(false);
                    var socksStream = socks.GetStream();
                    if (!await SOCKS5ConnectAsync(socksStream, cfg, host, port).ConfigureAwait(false)) return;

                    if (tunnel)
                    {
                        await stream.WriteAsync(Encoding.ASCII.GetBytes("HTTP/1.1 200 Connection established\r\n\r\n")).ConfigureAwait(false);
                    }
                    else
                    {
                        // plain HTTP proxy request: rewrite to origin-form
                        var uri2 = new Uri(target);
                        var path = !string.IsNullOrEmpty(uri2.AbsolutePath) ? uri2.AbsolutePath + uri2.Query : "/";
                        var sb = new StringBuilder($"{method} {path} HTTP/1.1\r\n");
                        var lines = req.Full.Split("\r\n");
                        for (var i = 1; i < lines.Length; i++)
                            if (lines[i].Length > 0 && !lines[i].StartsWith("Proxy-", StringComparison.OrdinalIgnoreCase))
                                sb.Append(lines[i]).Append("\r\n");
                        sb.Append("\r\n");
                        await socksStream.WriteAsync(Encoding.ASCII.GetBytes(sb.ToString())).ConfigureAwait(false);
                    }
                    await PumpBothAsync(stream, socksStream).ConfigureAwait(false);
                }
                catch { /* bridge connection dropped — fine */ }
            }
        }

        private static async Task<(string Method, string Target, string Full)?> ReadRequestHeadAsync(NetworkStream stream)
        {
            var buf = new List<byte>(4096);
            var single = new byte[1];
            var sb = new StringBuilder();
            while (true)
            {
                var n = await stream.ReadAsync(single, 0, 1).ConfigureAwait(false);
                if (n <= 0) return null;
                buf.Add(single[0]);
                sb.Append((char)single[0]);
                if (sb.ToString().EndsWith("\r\n\r\n", StringComparison.Ordinal)) break;
                if (sb.Length > 16384) return null;
            }
            var full = sb.ToString();
            var parts = full.Split("\r\n")[0].Split(' ');
            if (parts.Length < 2) return null;
            return (parts[0], parts[1], full);
        }

        /// <summary>SOCKS5 handshake + CONNECT; leaves <paramref name="stream"/>
        /// as the raw tunnel (the caller then hands it to the client).</summary>
        private static async Task<bool> SOCKS5ConnectAsync(NetworkStream stream, ProxyConfig cfg, string host, int port)
        {
            // greeting: no-auth + user/pass
            var methods = string.IsNullOrEmpty(cfg.UserName) ? new byte[] { 0x05, 0x00 } : new byte[] { 0x05, 0x00, 0x02 };
            await stream.WriteAsync(methods, 0, methods.Length).ConfigureAwait(false);
            var greet = await ReadExactAsync(stream, 2).ConfigureAwait(false);
            if (greet is null || greet[0] != 0x05) return false;
            if (greet[1] == 0x02)
            {
                if (string.IsNullOrEmpty(cfg.UserName)) return false;
                var u = Encoding.UTF8.GetBytes(cfg.UserName);
                var p = Encoding.UTF8.GetBytes(cfg.Password ?? "");
                var auth = new List<byte> { 0x01, (byte)u.Length };
                auth.AddRange(u);
                auth.Add((byte)p.Length);
                auth.AddRange(p);
                await stream.WriteAsync(auth.ToArray(), 0, auth.Count).ConfigureAwait(false);
                var ar = await ReadExactAsync(stream, 2).ConfigureAwait(false);
                if (ar is null || ar[1] != 0x00) return false;
            }
            else if (greet[1] != 0x00)
            {
                return false;   // only no-auth or user/pass accepted
            }

            // CONNECT with domain ATYP
            var hb = Encoding.UTF8.GetBytes(host);
            var req = new List<byte> { 0x05, 0x01, 0x00, 0x03, (byte)hb.Length };
            req.AddRange(hb);
            req.AddRange(new[] { (byte)(port >> 8), (byte)(port & 0xFF) });
            await stream.WriteAsync(req.ToArray(), 0, req.Count).ConfigureAwait(false);
            var rep = await ReadExactAsync(stream, 4).ConfigureAwait(false);
            if (rep is null || rep[1] != 0x00) return false;
            // consume the bound address (ATYP-dependent) AND the 2-byte bound
            // port — leaving the port in the stream corrupts the first tunneled
            // bytes (TLS ClientHello/ServerHello).
            var atyp = rep[3];
            int addrLen = atyp switch { 0x01 => 4, 0x03 => 1 + rep[4], 0x04 => 16, _ => -1 };
            if (addrLen < 0) return false;
            var rest = await ReadExactAsync(stream, addrLen + 2).ConfigureAwait(false);
            return rest is not null;
        }

        private static async Task<byte[]?> ReadExactAsync(NetworkStream stream, int count)
        {
            var buf = new byte[count];
            var read = 0;
            while (read < count)
            {
                var n = await stream.ReadAsync(buf, read, count - read).ConfigureAwait(false);
                if (n <= 0) return null;
                read += n;
            }
            return buf;
        }

        private static async Task PumpBothAsync(NetworkStream a, NetworkStream b)
        {
            async Task Copy(NetworkStream from, NetworkStream to)
            {
                try
                {
                    var buf = new byte[64 * 1024];
                    while (true)
                    {
                        var n = await from.ReadAsync(buf, 0, buf.Length).ConfigureAwait(false);
                        if (n <= 0) break;
                        await to.WriteAsync(buf, 0, n).ConfigureAwait(false);
                        await to.FlushAsync().ConfigureAwait(false);
                    }
                }
                catch { }
            }
            var t1 = Copy(a, b);
            var t2 = Copy(b, a);
            await Task.WhenAny(t1, t2).ConfigureAwait(false);
        }
    }
}

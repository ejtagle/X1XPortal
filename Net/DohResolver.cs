using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Text.Json;

namespace X1XPortalClient.Net;

/// <summary>Port of dnsx.js. Queries DoH providers by IP literal with explicit SNI
/// so the query itself cannot be poisoned by the operator DNS. Per-provider 45s
/// quarantine, STATIC_BOOTSTRAP 90s TTL, system DNS last resort.</summary>
public static class DohResolver
{
    public enum QueryMode { Auto, DohOnly, SystemOnly }
    public static QueryMode Mode { get; set; } = QueryMode.Auto;

    private sealed record Provider(string Ip, string Sni, string Path);
    public sealed record CacheEntry(IPAddress[] Ips, DateTimeOffset ExpiresAt, string Source);

    // Exact pool from dnsx.js PROVIDERS (20 providers)
    private static readonly Provider[] Providers =
    {
        new("1.1.1.1","cloudflare-dns.com","/dns-query"),
        new("1.0.0.1","cloudflare-dns.com","/dns-query"),
        new("1.1.1.2","security.cloudflare-dns.com","/dns-query"),
        new("1.0.0.2","security.cloudflare-dns.com","/dns-query"),
        new("8.8.8.8","dns.google","/resolve"),
        new("8.8.4.4","dns.google","/resolve"),
        new("94.140.14.14","dns.adguard-dns.com","/resolve"),
        new("94.140.15.15","dns.adguard-dns.com","/resolve"),
        new("94.140.14.140","unfiltered.adguard-dns.com","/resolve"),
        new("94.140.14.141","unfiltered.adguard-dns.com","/resolve"),
        new("223.5.5.5","dns.alidns.com","/resolve"),
        new("223.6.6.6","dns.alidns.com","/resolve"),
        new("185.222.222.222","doh.dns.sb","/dns-query"),
        new("45.11.45.11","doh.dns.sb","/dns-query"),
        new("45.90.28.0","dns.nextdns.io","/dns-query"),
        new("45.90.30.0","dns.nextdns.io","/dns-query"),
        new("193.110.81.0","dns0.eu","/dns-query"),
        new("185.253.5.0","dns0.eu","/dns-query"),
        new("76.76.2.0","freedns.controld.com","/p0/dns-query"),
        new("116.202.176.26","doh.libredns.gr","/dns-query"),
    };

    // STATIC_BOOTSTRAP from dnsx.js (90s TTL)
    private static readonly Dictionary<string, string[]> StaticBootstrap = new(StringComparer.OrdinalIgnoreCase)
    {
        ["mptec.dhkrxuzcy.com"] = new[]{"104.21.83.57","172.67.214.241"},
        ["ftmrmy.jdfey0cd.com"] = new[]{"104.21.77.97","172.67.206.119"},
        ["fuxok.nguvmqhpk.com"] = new[]{"104.21.1.145","172.67.129.108"},
        ["eajmnp.hcgv1dt8.com"] = new[]{"172.67.215.237","104.21.16.208"},
        ["hinumz.a878kkoyc.com"] = new[]{"172.67.140.134","104.21.94.218"},
        ["krdwvd.swcaw7qx.com"] = new[]{"172.67.139.240","104.21.65.29"},
        ["osuhk.m3x8o50te.com"] = new[]{"172.67.164.28","104.21.65.148"},
        ["oogoy.f30c96w8.com"] = new[]{"104.21.36.120","172.67.193.253"},
    };

    private const int DOH_TIMEOUT_MS = 5000;
    private const int PROVIDER_COOLDOWN_MS = 45000;
    private const int DOH_CACHE_MS = 600000;
    private const int SYSTEM_CACHE_MS = 60000;
    private const int BOOTSTRAP_CACHE_MS = 90000;
    private const int SYSTEM_TIMEOUT_MS = 2500;

    private static readonly ConcurrentDictionary<string, CacheEntry> Cache = new();
    private static readonly ConcurrentDictionary<string, DateTimeOffset> ProviderDown = new();
    private static readonly ConcurrentDictionary<string, HttpClient> Clients = new();
    private static readonly ConcurrentDictionary<string, int> DialIndex = new();

    public static bool IsIpv4(string s)
    {
        var parts = s.Split('.');
        return parts.Length == 4 && parts.All(p => byte.TryParse(p, out _));
    }

    public static CacheEntry? Cached(string host) =>
        Cache.TryGetValue(host, out var e) && e.ExpiresAt > DateTimeOffset.UtcNow ? e : null;

    public static void ClearCache(string? host = null)
    {
        if (host is null) Cache.Clear();
        else Cache.TryRemove(host, out _);
    }

    public static IPAddress Dial(string host, IPAddress[] ips)
    {
        if (ips.Length == 1) return ips[0];
        var n = DialIndex.AddOrUpdate(host, 1, (_, v) => v + 1);
        return ips[n % ips.Length];
    }

    public static async Task<(IPAddress[] Ips, string Source)?> ResolveAsync(
        string host, bool preferDoh = false, bool dohOnly = false, CancellationToken ct = default)
    {
        if (string.IsNullOrEmpty(host)) return null;
        if (IPAddress.TryParse(host, out var lit)) return (new[] { lit }, "ip");

        var cached = Cached(host);
        if (cached is not null && !(preferDoh && cached.Source == "system"))
            return (cached.Ips, cached.Source);

        if (Mode != QueryMode.SystemOnly || dohOnly)
        {
            var doh = await QueryDohAsync(host, ct).ConfigureAwait(false);
            if (doh.Length > 0)
            {
                Cache[host] = new CacheEntry(doh, DateTimeOffset.UtcNow.AddMilliseconds(DOH_CACHE_MS), "doh");
                return (doh, "doh");
            }
        }

        if (StaticBootstrap.TryGetValue(host, out var boot))
        {
            var ips = boot.Select(IPAddress.Parse).ToArray();
            Cache[host] = new CacheEntry(ips, DateTimeOffset.UtcNow.AddMilliseconds(BOOTSTRAP_CACHE_MS), "static");
            return (ips, "static");
        }

        if (!dohOnly)
        {
            var sys = await SystemLookupAsync(host, ct).ConfigureAwait(false);
            if (sys.Length > 0)
            {
                Cache[host] = new CacheEntry(sys, DateTimeOffset.UtcNow.AddMilliseconds(SYSTEM_CACHE_MS), "system");
                return (sys, "system");
            }
        }
        return null;
    }

    private static async Task<IPAddress[]> QueryDohAsync(string host, CancellationToken ct)
    {
        var ready = Providers.Where(p =>
            !ProviderDown.TryGetValue(p.Ip, out var until) || until <= DateTimeOffset.UtcNow).ToArray();
        if (ready.Length == 0) return Array.Empty<IPAddress>();

        var winner = new TaskCompletionSource<IPAddress[]>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);

        async Task TryAsync(Provider p)
        {
            if (winner.Task.IsCompleted) return;
            try
            {
                var ips = await QueryOneAsync(p, host, cts.Token).ConfigureAwait(false);
                if (ips.Length > 0)
                {
                    ProviderDown.TryRemove(p.Ip, out _);
                    if (winner.TrySetResult(ips)) cts.Cancel();
                }
                else ProviderDown[p.Ip] = DateTimeOffset.UtcNow.AddMilliseconds(PROVIDER_COOLDOWN_MS);
            }
            catch (OperationCanceledException) { }
            catch { ProviderDown[p.Ip] = DateTimeOffset.UtcNow.AddMilliseconds(PROVIDER_COOLDOWN_MS); }
        }

        var first = ready.Take(6).Select(TryAsync).ToArray();
        _ = Task.Run(async () =>
        {
            try
            {
                await Task.WhenAny(Task.WhenAll(first), Task.Delay(600, cts.Token)).ConfigureAwait(false);
                if (winner.Task.IsCompleted) return;
                foreach (var p in ready.Skip(6)) await TryAsync(p).ConfigureAwait(false);
            }
            catch { }
        }, cts.Token);

        var completed = await Task.WhenAny(winner.Task, Task.Delay(5000, ct)).ConfigureAwait(false);
        if (completed == winner.Task) return await winner.Task.ConfigureAwait(false);
        return Array.Empty<IPAddress>();
    }

    private static HttpClient GetClientFor(Provider p) => Clients.GetOrAdd(p.Ip, _ =>
    {
        var handler = new SocketsHttpHandler
        {
            ConnectCallback = async (ctx, ct) =>
            {
                var s = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
                try
                {
                    await s.ConnectAsync(IPAddress.Parse(p.Ip), ctx.DnsEndPoint.Port, ct).ConfigureAwait(false);
                    return new NetworkStream(s, ownsSocket: true);
                }
                catch { s.Dispose(); throw; }
            },
        };
        handler.SslOptions.RemoteCertificateValidationCallback = (_, _, _, _) => true;
        return new HttpClient(handler) { Timeout = TimeSpan.FromMilliseconds(DOH_TIMEOUT_MS) };
    });

    private static async Task<IPAddress[]> QueryOneAsync(Provider p, string host, CancellationToken ct)
    {
        var url = $"https://{p.Sni}{p.Path}?name={Uri.EscapeDataString(host)}&type=A";
        using var req = new HttpRequestMessage(HttpMethod.Get, url);
        req.Headers.TryAddWithoutValidation("Accept", "application/dns-json");
        req.Headers.TryAddWithoutValidation("User-Agent", "XuperTV/webOS");

        using var resp = await GetClientFor(p).SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
        if (!resp.IsSuccessStatusCode) return Array.Empty<IPAddress>();

        await using var stream = await resp.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
        using var doc = await JsonDocument.ParseAsync(stream, cancellationToken: ct).ConfigureAwait(false);

        if (!doc.RootElement.TryGetProperty("Answer", out var answers) || answers.ValueKind != JsonValueKind.Array)
            return Array.Empty<IPAddress>();

        var list = new List<IPAddress>();
        foreach (var a in answers.EnumerateArray())
        {
            if (!a.TryGetProperty("type", out var t) || t.GetInt32() != 1) continue;
            if (!a.TryGetProperty("data", out var d)) continue;
            var s = d.GetString();
            if (s is not null && IsIpv4(s)) list.Add(IPAddress.Parse(s));
        }
        return list.ToArray();
    }

    private static async Task<IPAddress[]> SystemLookupAsync(string host, CancellationToken ct)
    {
        try
        {
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(SYSTEM_TIMEOUT_MS);
            var ips = await Dns.GetHostAddressesAsync(host, cts.Token).ConfigureAwait(false);
            return ips.Where(ip => ip.AddressFamily == AddressFamily.InterNetwork).ToArray();
        }
        catch { return Array.Empty<IPAddress>(); }
    }
}
using System.Text.Json;
using X1XPortalClient.Abstractions;

namespace X1XPortalClient.Socks5Plugins;

/// <summary>SOCKS5 provider plugin — source: Geonode proxy-list API
/// (proxylist.geonode.com).  JSON with ip/port/country per entry; the only
/// source that publishes country codes.</summary>
public sealed class GeonodeSocks5Provider : ISocks5ListProvider, IProxyConfigurableProvider
{
    public string Id => "socks5-geonode";
    public string DisplayName => "SOCKS5: Geonode";
    public string? LogoUrl => null;

    private static readonly TimeSpan CacheTtl = TimeSpan.FromHours(12);
    private const string CacheKey = "cache-socks5-source-geonode";

    private readonly SemaphoreSlim _gate = new(1, 1);
    private IReadOnlyList<Socks5Server>? _cached;
    private ProxyConfig? _proxy;
    private List<string> _errors = new();

    public IReadOnlyList<string> Errors => _errors;
    public void SetProxy(ProxyConfig? proxy) => _proxy = proxy;

    public IReadOnlyList<string> SupportedCountries =>
        Socks5PluginCommon.CountriesFromCache(CacheKey, _cached, null);

    public async Task<IReadOnlyList<Socks5Server>> GetServersAsync(string country, CancellationToken ct = default)
    {
        var servers = await GetServersAsync(ct).ConfigureAwait(false);
        return servers.Where(s => string.Equals(s.Country, country, StringComparison.OrdinalIgnoreCase))
                      .GroupBy(s => (s.Host, s.Port)).Select(g => g.First()).ToList();
    }

    public async Task<IReadOnlyList<Socks5Server>> GetServersAsync(CancellationToken ct = default)
    {
        if (_cached is { Count: > 0 }) return _cached;
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (_cached is { Count: > 0 }) return _cached;
            var cached = MiniCache.TryGet<List<Socks5Server>>(CacheKey, CacheTtl);
            if (cached is { Count: > 0 }) { _cached = cached; _errors = new(); return _cached; }

            var servers = new List<Socks5Server>();
            _errors = new List<string>();
            await FetchAsync(servers, _errors, ct).ConfigureAwait(false);

            if (servers.Count == 0)
            {
                var stale = MiniCache.TryGet<List<Socks5Server>>(CacheKey, TimeSpan.FromDays(30));
                if (stale is { Count: > 0 }) { _cached = stale; return _cached; }
                return Array.Empty<Socks5Server>();
            }
            _cached = servers;
            MiniCache.Put(CacheKey, servers.ToList());
            return _cached;
        }
        finally { _gate.Release(); }
    }

    private async Task FetchAsync(List<Socks5Server> sink, List<string> errors, CancellationToken ct)
    {
        try
        {
            const int limit = 500;
            const int maxPages = 12;   // safety cap (12 x 500 = 6000 servers)
            var page = 1;
            var added = 0;
            while (page <= maxPages)
            {
                using var client = Socks5PluginCommon.Client(_proxy);
                using var resp = await client.GetAsync(
                    $"https://proxylist.geonode.com/api/proxy-list?limit={limit}&page={page}&sort_by=lastChecked&sort_type=desc&protocols=socks5",
                    ct).ConfigureAwait(false);
                if (!resp.IsSuccessStatusCode)
                {
                    errors.Add($"geonode: HTTP {(int)resp.StatusCode} (page {page})");
                    break;
                }
                var json = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
                using var doc = JsonDocument.Parse(json);
                if (!doc.RootElement.TryGetProperty("data", out var data) || data.ValueKind != JsonValueKind.Array)
                {
                    errors.Add("geonode: unexpected payload");
                    break;
                }
                var pageCount = 0;
                foreach (var item in data.EnumerateArray())
                {
                    var host = item.TryGetProperty("ip", out var h) ? h.GetString() : null;
                    var portText = item.TryGetProperty("port", out var p) ? p.GetString() : null;
                    var country = item.TryGetProperty("country", out var c) ? c.GetString() : null;
                    if (host is null || portText is null || country is null) continue;
                    if (!int.TryParse(portText, out var port)) continue;
                    if (Socks5PluginCommon.NormalizeCountry(country) is not { } cc) continue;
                    sink.Add(new Socks5Server(host, port, null, null, cc, "geonode"));
                    added++;
                    pageCount++;
                }
                var total = doc.RootElement.TryGetProperty("total", out var t) && t.ValueKind == JsonValueKind.Number
                    ? t.GetInt32() : 0;
                if (pageCount == 0 || page * limit >= total) break;
                page++;
            }
            if (added == 0) errors.Add("geonode: 0 entries parsed");
        }
        catch (Exception ex) { errors.Add("geonode: " + ex.Message); }
    }

    public void Dispose() => _gate.Dispose();
}

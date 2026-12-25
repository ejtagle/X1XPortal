using X1XPortalClient.Abstractions;

namespace X1XPortalClient.Socks5Plugins;

/// <summary>SOCKS5 provider plugin — source: TheSpeedX/PROXY-List socks5.txt
/// (GitHub raw).  Plain ip:port lines, no country; country is resolved per IP
/// via ip-api.com.</summary>
public sealed class TheSpeedXSocks5Provider : ISocks5ListProvider, IProxyConfigurableProvider
{
    public string Id => "socks5-thespeedx";
    public string DisplayName => "SOCKS5: TheSpeedX";
    public string? LogoUrl => null;

    private static readonly TimeSpan CacheTtl = TimeSpan.FromHours(12);
    private const string CacheKey = "cache-socks5-source-thespeedx";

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
            if (servers.Count > 0)
                await Socks5PluginCommon.ResolveUnmappedCountriesAsync(servers, _errors, ct).ConfigureAwait(false);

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
            using var client = Socks5PluginCommon.Client(_proxy);
            using var resp = await client.GetAsync(
                "https://raw.githubusercontent.com/TheSpeedX/PROXY-List/master/socks5.txt", ct).ConfigureAwait(false);
            if (!resp.IsSuccessStatusCode) { errors.Add($"TheSpeedX: HTTP {(int)resp.StatusCode}"); return; }
            var text = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            var added = 0;
            foreach (var raw in text.Split('\n'))
            {
                var line = raw.Trim();
                if (line.Length == 0 || line[0] == '#') continue;
                if (Socks5PluginCommon.ParseLine(line, "TheSpeedX") is { } s) { sink.Add(s); added++; }
            }
            if (added == 0) errors.Add("TheSpeedX: 0 entries parsed");
        }
        catch (Exception ex) { errors.Add("TheSpeedX: " + ex.Message); }
    }

    public void Dispose() => _gate.Dispose();
}

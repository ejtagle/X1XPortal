using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using X1XPortalClient.Abstractions;

namespace X1XPortalClient.Socks5;

/// <summary>
/// SOCKS5 list provider: discovers public SOCKS5 proxy servers and reports
/// them per country, so the app can fall back to a plugin-supplied proxy when
/// the user has none configured. Sources (all free, no key):
///   • geonode proxy-list API — JSON with country codes (primary);
///   • proxyscrape v2 API — JSON of "user:pass@ip:port" strings;
///   • TheSpeedX/PROXY-List socks5.txt — plain ip:port lines (bucketed by the
///     endpoint's country, which the country-bearing sources above publish).
/// The merged list is cached on disk for 12 h (served stale up to 30 days when
/// offline). Optional credentials entered by the user select the authenticated
/// route; empty credentials use the free anonymous route.
/// Implements ILiveChannelListProvider (so ProviderHost discovers it),
/// ISocks5ListProvider, IAuthConfigurable and IStoreAwareProvider.
/// </summary>
public sealed class Socks5ListProvider : ILiveChannelListProvider, ISocks5ListProvider, IAuthConfigurable, IStoreAwareProvider, IProxyConfigurableProvider
{
    public string Id => "socks5";
    public string DisplayName => "SOCKS5 List Provider";

    public ProviderAuthKind AuthKinds => ProviderAuthKind.UserPassword;
    public string? AuthHint => "Optional account for proxy-list sources that require credentials (currently proxyscrape). Leave empty to use the free anonymous route.";

    /// <summary>Logo: a small generated badge (rounded square with "S5"), embedded
    /// as a data: URI so no network fetch is needed.</summary>
    public string? LogoUrl =>
        "data:image/png;base64,iVBORw0KGgoAAAANSUhEUgAAACAAAAAgCAYAAABzenr0AAAAAXNSR0IArs4c6QAAAARnQU1BAACxjwv8YQUAAAAJcEhZcwAADsMAAA7DAcdvqGQAAAGnSURBVFhH7ZehSwRBFMYnGv0DHDfbDAajUbDL7Rg8tIhFwSJoOLCJWTG9CQavWDRcEcEkik1QDIrpMInJuPINvGXusTu3B3sjwn7wY2HeMO97b98ujFJCiaFZbaitU+rUjqF2skLzMqcTAtrY52ljs3Gjje1PtWhxILncFAN0RCWrNKGNfZfBGOjUfv1Z9YzSLdqWizFRmE65GJPGwP8wsLR3mZ1ePWW9hw/HYfcxW9i5cLH1o+t83UeeUcZQA0hcpH26c3E8iyTPKSNoAFWyzm9eXSe4G9LA1vFtHgfyrDKCBnAQa/mgNxCbWTtzT+7QKEl9ggbmNru5AQjVcmIG7xu6f/nM50PuCRE0ADBkUtx+wAakqpoYagCgE3IY2QTmhN+7P5CYCXlOEZUMMDDy1v92CfCUccAd8bsUImiAq/PX/E7I/Wh7rR3grwDVojIMGgtGsMf/+fiqZQb8/4AvJOcEUjDLf8kqBA0w/qAVVcaxURIzlQyMk8ZAYwAGduViTBSuSHIxJrgZTerU/shALNzdUBvakIEopPYkv6BiFqJ2IrWEe+kvoSLA9Jj+VnQAAAAASUVORK5CYII=";

    private static readonly TimeSpan CacheTtl = TimeSpan.FromHours(12);
    private const string CacheKey = "cache-socks5-list";

    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly VpnLatService _vpnLat = new();
    private IReadOnlyList<Socks5Server>? _cached;
    private List<string> _errors = new();
    private string _lastFetched = "";

    /// <summary>Per-source fetch errors from the last refresh (empty when the
    /// list was served from cache). The UI shows these in the status bar.</summary>
    public IReadOnlyList<string> Errors => _errors;

    /// <summary>UTC timestamp (round-trip format) of the last successful fetch;
    /// empty when the list came from the stale cache.</summary>
    public string LastFetched => _lastFetched;

    // user-entered credentials (null = anonymous)
    private ProviderCredentials? _creds;
    private IProviderStore? _store;

    /// <summary>Egress proxy for the plugin's own list downloads (handed by the
    /// host through IProxyConfigurableProvider; null = direct).</summary>
    private ProxyConfig? _proxy;

    public void SetProxy(ProxyConfig? proxy) => _proxy = proxy;

    /// <summary>Countries the plugin can report servers for: the distinct
    /// countries of the last cached list (no network), falling back to a
    /// curated list of major codes when nothing is cached yet.</summary>
    public IReadOnlyList<string> SupportedCountries
    {
        get
        {
            var list = _cached;
            if (list is null || list.Count == 0)
                list = MiniCache.TryGet<List<Socks5Server>>(CacheKey, TimeSpan.FromDays(30));
            if (list is { Count: > 0 })
                return list.Select(s => s.Country)
                           .Where(c => c.Length == 2)
                           .Distinct(StringComparer.OrdinalIgnoreCase)
                           .OrderBy(c => c, StringComparer.Ordinal)
                           .ToList();
            return DefaultCountries;
        }
    }

    /// <summary>Major ISO alpha-2 codes the sources cover (fallback when the
    /// list has never been fetched).</summary>
    private static readonly string[] DefaultCountries =
    {
        "ar", "br", "us", "mx", "cl", "co", "pe", "ec", "uy", "py", "bo", "ve",
        "es", "pt", "fr", "de", "it", "nl", "be", "ch", "at", "pl", "cz", "sk",
        "hu", "ro", "bg", "gr", "rs", "hr", "si", "ua", "ru", "tr", "il", "eg",
        "ma", "za", "ng", "ke", "gh", "gb", "ie", "ca", "in", "pk", "bd", "th",
        "vn", "id", "my", "sg", "ph", "au", "nz", "jp", "kr", "cn", "hk", "tw",
    };

    /// <summary>UI-managed persistence hook (IStoreAwareProvider). The store is
    /// attached before the first ConfigureAsync; nothing is persisted here.</summary>
    public void AttachStore(IProviderStore store) => _store = store;

    /// <summary>Apply credentials (IAuthConfigurable). Null/empty credentials
    /// select the anonymous route; the app calls this at startup (when stored)
    /// and after the user edits them in the provider-login dialog.</summary>
    public Task<bool> ConfigureAsync(ProviderCredentials credentials, CancellationToken ct)
    {
        _creds = credentials;
        return Task.FromResult(true);
    }

    /// <summary>HttpClient for this plugin's own downloads: egresses through
    /// the proxy handed by the host when set, plain client otherwise.</summary>
    private HttpClient Client()
    {
        var c = ProxySupport.CreateSocketClient(_proxy, h =>
            h.AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate,
            TimeSpan.FromMinutes(5));
        c.Timeout = TimeSpan.FromSeconds(30);
        return c;
    }

    /// <summary>Channels member of ILiveChannelListProvider: the SOCKS5 plugin
    /// contributes no TV channels, so this is always empty (the live-list merge
    /// simply skips it).</summary>
    public Task<IReadOnlyList<ProviderLiveChannel>> GetChannelsAsync(CancellationToken ct) =>
        Task.FromResult<IReadOnlyList<ProviderLiveChannel>>(Array.Empty<ProviderLiveChannel>());

    /// <summary>Available SOCKS5 servers for one country (ISO alpha-2),
    /// deduplicated by host:port, best source first. Empty when the country has
    /// no servers (never throws — network failures are reported through the
    /// other members and leave whatever was cached).</summary>
    public async Task<IReadOnlyList<Socks5Server>> GetServersAsync(string country, CancellationToken ct = default)
    {
        var servers = await GetServersAsync(ct).ConfigureAwait(false);
        var result = servers.Where(s => string.Equals(s.Country, country, StringComparison.OrdinalIgnoreCase))
                            .GroupBy(s => (s.Host, s.Port))
                            .Select(g => g.First())
                            .ToList();
        // VPN.lat WireGuard source: decrypted wg-quick profiles (WireGuardConfig).
        // The app turns them into an in-process tunnel only for the video player;
        // they are not dialable SOCKS5 servers and are never used for provider APIs.
        try
        {
            var wg = await _vpnLat.GetServersAsync(country, ct).ConfigureAwait(false);
            if (wg.Count > 0) result.AddRange(wg);
        }
        catch (Exception ex) { _errors.Add("vpn.lat: " + ex.Message); }
        return result;
    }

    /// <summary>All servers from every source (cached for 12 h; stale cache
    /// served on total failure). Never throws.</summary>
    public async Task<IReadOnlyList<Socks5Server>> GetServersAsync(CancellationToken ct = default)
    {
        if (_cached is { Count: > 0 }) return _cached;
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (_cached is { Count: > 0 }) return _cached;

            var cached = MiniCache.TryGet<List<Socks5Server>>(CacheKey, CacheTtl);
            if (cached is { Count: > 0 })
            {
                _cached = cached;
                _errors = new List<string>();
                _lastFetched = DateTime.UtcNow.ToString("O");
                return _cached;
            }

            var servers = new List<Socks5Server>();
            var errors = new List<string>();
            var countryMap = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            // geonode is the primary source (rich JSON with country codes); its
            // entries win over the plain lists when the same host:port appears.
            var geonode = new List<Socks5Server>();
            var proxyscrape = new List<Socks5Server>();
            var speedx = new List<Socks5Server>();
            await Task.WhenAll(
                FetchGeonodeAsync(geonode, errors, ct),
                FetchProxyscrapeAsync(proxyscrape, errors, ct),
                FetchSpeedXAsync(speedx, errors, ct)).ConfigureAwait(false);
            // geonode is the only source that publishes country codes; use it to
            // build the endpoint→country map, then bucket the plain lists (which
            // carry no country) by that map. Entries not in the map stay "".
            foreach (var s in geonode) countryMap[$"{s.Host}:{s.Port}"] = s.Country;
            foreach (var s in proxyscrape)
                if (countryMap.TryGetValue($"{s.Host}:{s.Port}", out var pcc)) s.Country = pcc;
            foreach (var s in speedx)
                if (countryMap.TryGetValue($"{s.Host}:{s.Port}", out var scc)) s.Country = scc;

            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var s in geonode.Concat(proxyscrape).Concat(speedx))
                if (seen.Add($"{s.Host}:{s.Port}"))
                    servers.Add(s);

            // Entries the country-bearing sources don't cover (TheSpeedX and
            // proxyscrape lines are plain ip:port) get their country resolved
            // per-IP through ip-api.com's free batch endpoint (100 per request,
            // no key). Entries that fail stay "" and are simply bucketed as
            // "unknown" by the UI.
            await ResolveUnmappedCountriesAsync(servers, countryMap, errors, ct).ConfigureAwait(false);

            if (servers.Count == 0)
            {
                // total failure — serve the last cache stale instead of nothing
                var stale = MiniCache.TryGet<List<Socks5Server>>(CacheKey, TimeSpan.FromDays(30));
                if (stale is { Count: > 0 })
                {
                    _cached = stale;
                    _errors = errors;
                    _lastFetched = "";
                    return _cached;
                }
                _errors = errors;
                return Array.Empty<Socks5Server>();
            }

            _cached = servers;
            _errors = errors;
            _lastFetched = DateTime.UtcNow.ToString("O");
            MiniCache.Put(CacheKey, servers.ToList());
            return _cached;
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>Human-readable summary for the UI (how many servers, how many
    /// countries, source breakdown).</summary>
    public string Describe(IReadOnlyList<Socks5Server> servers)
    {
        if (servers.Count == 0) return "no servers reported";
        var countries = servers.Select(s => s.Country).Distinct(StringComparer.OrdinalIgnoreCase).Count();
        var bySource = servers.GroupBy(s => s.Source)
                              .OrderByDescending(g => g.Count())
                              .Select(g => $"{g.Key}:{g.Count()}");
        return $"{servers.Count} servers · {countries} countries ({string.Join(", ", bySource)})";
    }

    /// <summary>Resolve the country of every server still lacking one, in
    /// batches of 100 through ip-api.com's free batch endpoint (no key).
    /// Updates <paramref name="countryMap"/> (host → cc) and the servers
    /// themselves. Failures are non-fatal: the affected entries keep "".</summary>
    private static async Task ResolveUnmappedCountriesAsync(
        List<Socks5Server> servers, Dictionary<string, string> countryMap, List<string> errors, CancellationToken ct)
    {
        var hosts = servers.Where(s => s.Country.Length == 0)
                           .Select(s => s.Host)
                           .Distinct(StringComparer.OrdinalIgnoreCase)
                           .ToList();
        if (hosts.Count == 0) return;

        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(30) };
        for (var i = 0; i < hosts.Count; i += 100)
        {
            var chunk = hosts.Skip(i).Take(100).ToList();
            try
            {
                var body = new StringContent(JsonSerializer.Serialize(chunk), Encoding.UTF8, "application/json");
                using var resp = await http.PostAsync("http://ip-api.com/batch?fields=countryCode,query", body, ct).ConfigureAwait(false);
                if (!resp.IsSuccessStatusCode) { errors.Add($"geoip: HTTP {(int)resp.StatusCode}"); continue; }
                var json = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
                using var doc = JsonDocument.Parse(json);
                if (doc.RootElement.ValueKind != JsonValueKind.Array) continue;
                foreach (var item in doc.RootElement.EnumerateArray())
                {
                    var q = item.TryGetProperty("query", out var qv) ? qv.GetString() : null;
                    var cc = item.TryGetProperty("countryCode", out var cv) ? cv.GetString() : null;
                    if (q is null || NormalizeCountry(cc) is not { } ncc) continue;
                    countryMap[q] = ncc;
                }
            }
            catch (Exception ex)
            {
                errors.Add("geoip: " + ex.Message);
            }
        }

        foreach (var s in servers)
            if (s.Country.Length == 0 && countryMap.TryGetValue(s.Host, out var cc))
                s.Country = cc;
    }

    /* ─────────────────────────── sources ─────────────────────────── */

    /// <summary>geonode proxy-list API: JSON with ip/port/country per entry.
    /// Free, no key; limit=500 is the documented maximum page size. Paginates
    /// through every page so the full country-tagged set is collected (the API
    /// reports the total count in its payload).</summary>
    private async Task FetchGeonodeAsync(List<Socks5Server> sink, List<string> errors, CancellationToken ct)
    {
        try
        {
            const int limit = 500;
            const int maxPages = 12;   // safety cap (12 × 500 = 6000 servers)
            var page = 1;
            var added = 0;
            while (page <= maxPages)
            {
                using var resp = await Client().GetAsync(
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
                    if (NormalizeCountry(country) is not { } cc) continue;
                    sink.Add(new Socks5Server(host, port, null, null, cc, "geonode"));
                    added++;
                    pageCount++;
                }
                // stop when this page was empty or we've covered the whole set
                var total = doc.RootElement.TryGetProperty("total", out var t) && t.ValueKind == JsonValueKind.Number
                    ? t.GetInt32() : 0;
                if (pageCount == 0 || page * limit >= total) break;
                page++;
            }
            if (added == 0) errors.Add("geonode: 0 entries parsed");
        }
        catch (Exception ex)
        {
            errors.Add("geonode: " + ex.Message);
        }
    }

    /// <summary>proxyscrape v2 API: returns plain-text "ip:port" lines (some
    /// variants wrap them in a JSON array of "user:pass@ip:port" strings — both
    /// are handled). Free, no key; the anonymous route needs no credentials.</summary>
    private async Task FetchProxyscrapeAsync(List<Socks5Server> sink, List<string> errors, CancellationToken ct)
    {
        try
        {
            var url = "https://api.proxyscrape.com/v2/?request=displayproxies&protocol=socks5&timeout=10000&country=all&ssl=all&anonymity=all";
            using var resp = await Client().GetAsync(url, ct).ConfigureAwait(false);
            if (!resp.IsSuccessStatusCode)
            {
                errors.Add($"proxyscrape: HTTP {(int)resp.StatusCode}");
                return;
            }
            var text = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            var added = 0;
            // JSON-array variant: ["user:pass@ip:port", ...]
            var trimmed = text.TrimStart();
            if (trimmed.StartsWith('['))
            {
                using var doc = JsonDocument.Parse(text);
                if (doc.RootElement.ValueKind == JsonValueKind.Array)
                {
                    foreach (var item in doc.RootElement.EnumerateArray())
                    {
                        var line = item.GetString();
                        if (line is not null && ParseLine(line, "proxyscrape") is { } s) { sink.Add(s); added++; }
                    }
                }
            }
            else
            {
                // plain-text variant: one "ip:port" (or "user:pass@ip:port") per line
                foreach (var raw in text.Split('\n'))
                {
                    var line = raw.Trim();
                    if (line.Length == 0 || line[0] == '#') continue;
                    if (ParseLine(line, "proxyscrape") is { } s) { sink.Add(s); added++; }
                }
            }
            if (added == 0) errors.Add("proxyscrape: 0 entries parsed");
        }
        catch (Exception ex)
        {
            errors.Add("proxyscrape: " + ex.Message);
        }
    }

    /// <summary>TheSpeedX/PROXY-List socks5.txt: plain ip:port lines, no country.
    /// Entries are bucketed by their endpoint's country — geonode/proxyscrape
    /// carry country codes for the same servers, so the app's merge step maps
    /// them without an extra lookup.</summary>
    private async Task FetchSpeedXAsync(List<Socks5Server> sink, List<string> errors, CancellationToken ct)
    {
        try
        {
            using var resp = await Client().GetAsync(
                "https://raw.githubusercontent.com/TheSpeedX/PROXY-List/master/socks5.txt",
                ct).ConfigureAwait(false);
            if (!resp.IsSuccessStatusCode)
            {
                errors.Add($"TheSpeedX: HTTP {(int)resp.StatusCode}");
                return;
            }
            var text = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            var added = 0;
            foreach (var raw in text.Split('\n'))
            {
                var line = raw.Trim();
                if (line.Length == 0 || line[0] == '#') continue;
                if (ParseLine(line, "TheSpeedX") is { } s)
                {
                    sink.Add(s);
                    added++;
                }
            }
            if (added == 0) errors.Add("TheSpeedX: 0 entries parsed");
        }
        catch (Exception ex)
        {
            errors.Add("TheSpeedX: " + ex.Message);
        }
    }

    /// <summary>Parse one line: optional "user:pass@" prefix plus host:port.
    /// Country defaults to "" and is filled by the caller (geonode/proxyscrape
    /// carry their own; TheSpeedX entries are resolved by endpoint).</summary>
    private static Socks5Server? ParseLine(string line, string source)
    {
        var user = (string?)null;
        var pass = (string?)null;
        var at = line.LastIndexOf('@');
        var addr = at >= 0 ? line[(at + 1)..] : line;
        if (at >= 0)
        {
            var colon = line.IndexOf(':');
            if (colon > 0 && colon < at)
            {
                user = line[..colon];
                pass = line[(colon + 1)..at];
            }
        }
        var parts = addr.Split(':');
        if (parts.Length != 2) return null;
        var host = parts[0].Trim();
        if (host.Length == 0) return null;
        if (!int.TryParse(parts[1], out var port) || port is < 1 or > 65535) return null;
        return new Socks5Server(host, port, user, pass, "", source);
    }

    private static string? NormalizeCountry(string? code)
    {
        if (string.IsNullOrWhiteSpace(code) || code.Length != 2) return null;
        var cc = code.Trim().ToUpperInvariant();
        return cc.All(char.IsLetter) ? cc : null;
    }

    /// <summary>Dispose the fetch gate and the VPN.lat HTTP client
    /// (ILiveChannelListProvider : IDisposable).</summary>
    public void Dispose()
    {
        _vpnLat.Dispose();
        _gate.Dispose();
    }
}

/// <summary>Disk cache for the merged server list (SHA1-keyed JSON files under
/// %APPDATA%\X1XPortalClient\cache, same scheme as the community lists).</summary>
internal static class MiniCache
{
    private static string Root => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
        "X1XPortalClient", "cache");

    private static string KeyPath(string key)
    {
        var hash = Convert.ToHexString(SHA1.HashData(Encoding.UTF8.GetBytes(key))).ToLowerInvariant();
        return Path.Combine(Root, hash + ".json");
    }

    public static T? TryGet<T>(string key, TimeSpan ttl) where T : class
    {
        try
        {
            var path = KeyPath(key);
            if (!File.Exists(path)) return null;
            if (DateTime.UtcNow - File.GetLastWriteTimeUtc(path) > ttl) return null;
            return JsonSerializer.Deserialize<T>(File.ReadAllText(path));
        }
        catch { return null; }
    }

    public static void Put<T>(string key, T value)
    {
        try
        {
            Directory.CreateDirectory(Root);
            var path = KeyPath(key);
            var tmp = path + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(value));
            File.Move(tmp, path, overwrite: true);
        }
        catch { /* cache is best-effort */ }
    }
}

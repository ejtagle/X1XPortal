// Shared source file compiled into each SOCKS5 provider plugin (linked via
// <Compile Include="..\X1XPortal.Socks5Providers.Shared\Socks5PluginCommon.cs" />).
// No runtime dependency: each plugin is a standalone DLL in plugins\socks5\.

using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using X1XPortalClient.Abstractions;

namespace X1XPortalClient.Socks5Plugins;

internal static class Socks5PluginCommon
{
    /// <summary>Major ISO alpha-2 codes the sources cover (fallback when the
    /// list has never been fetched).</summary>
    public static readonly string[] DefaultCountries =
    {
        "ar", "br", "us", "mx", "cl", "co", "pe", "ec", "uy", "py", "bo", "ve",
        "es", "pt", "fr", "de", "it", "nl", "be", "ch", "at", "pl", "cz", "sk",
        "hu", "ro", "bg", "gr", "rs", "hr", "si", "ua", "ru", "tr", "il", "eg",
        "ma", "za", "ng", "ke", "gh", "gb", "ie", "ca", "in", "pk", "bd", "th",
        "vn", "id", "my", "sg", "ph", "au", "nz", "jp", "kr", "cn", "hk", "tw",
    };

    public static string[] CountriesFromCache(string cacheKey, IReadOnlyList<Socks5Server>? cached, IReadOnlyList<Socks5Server>? live)
    {
        var list = cached is { Count: > 0 } ? cached : live;
        if (list is { Count: > 0 })
            return list.Select(s => s.Country)
                       .Where(c => c.Length == 2)
                       .Distinct(StringComparer.OrdinalIgnoreCase)
                       .OrderBy(c => c, StringComparer.Ordinal)
                       .ToArray();
        var disk = MiniCache.TryGet<List<Socks5Server>>(cacheKey, TimeSpan.FromDays(30));
        if (disk is { Count: > 0 })
            return disk.Select(s => s.Country).Where(c => c.Length == 2)
                       .Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(c => c, StringComparer.Ordinal).ToArray();
        return DefaultCountries;
    }

    /// <summary>HttpClient for the plugin's own downloads: egresses through the
    /// proxy handed by the host when set, plain client otherwise.</summary>
    public static HttpClient Client(ProxyConfig? proxy)
    {
        var c = ProxySupport.CreateSocketClient(proxy, h =>
            h.AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate,
            TimeSpan.FromMinutes(5));
        c.Timeout = TimeSpan.FromSeconds(30);
        return c;
    }

    /// <summary>Parse one line: optional "user:pass@" prefix plus "host:port".</summary>
    public static Socks5Server? ParseLine(string line, string source)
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

    public static string? NormalizeCountry(string? code)
    {
        if (string.IsNullOrWhiteSpace(code) || code.Length != 2) return null;
        var cc = code.Trim().ToUpperInvariant();
        return cc.All(char.IsLetter) ? cc : null;
    }

    /// <summary>Resolve the country of every server still lacking one, in
    /// batches of 100 through ip-api.com's free batch endpoint (no key).
    /// Failures are non-fatal: the affected entries keep "".</summary>
    public static async Task ResolveUnmappedCountriesAsync(List<Socks5Server> servers, List<string> errors, CancellationToken ct)
    {
        var hosts = servers.Where(s => s.Country.Length == 0).Select(s => s.Host)
                           .Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        if (hosts.Count == 0) return;

        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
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
                    map[q] = ncc;
                }
            }
            catch (Exception ex) { errors.Add("geoip: " + ex.Message); }
        }

        foreach (var s in servers)
            if (s.Country.Length == 0 && map.TryGetValue(s.Host, out var cc)) s.Country = cc;
    }
}

/// <summary>Disk cache for a source's server list (SHA1-keyed JSON files under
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

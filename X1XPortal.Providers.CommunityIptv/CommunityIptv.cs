using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using X1XPortalClient.Abstractions;

namespace X1XPortalClient.CommunityIptv;

/// <summary>Result of a community-list load: the channels plus a per-source
/// breakdown (for the status bar) and any non-fatal errors.</summary>
public sealed class CommunityIptvResult
{
    public List<ProviderLiveChannel> Channels { get; set; } = new();
    public int FromWorldIpTv { get; set; }
    public int FromIptvOrg { get; set; }
    public List<string> Errors { get; set; } = new();
}

/// <summary>
/// Fetches the public community IPTV lists and turns them into regular live
/// channels, so they browse, filter and play exactly like portal channels:
///   • Romaxa55/world_ip_tv — output/{cc}.m3u per country, plus {cc}-{region}.m3u
///     subnational files and int.m3u (international);
///   • iptv-org/iptv — streams/{cc}.m3u per country, plus {cc}_{provider}.m3u
///     provider subsets (which contain unique URLs — verified — and are included).
/// The file list of each repo is discovered from jsDelivr's flat listing, so
/// new countries appear automatically; a static fallback list covers offline
/// discovery. Categories come from the file's country code (CLDR English
/// short names), NOT from group-title, so both sources use identical names
/// ("United States", "Russia", …). Files come from raw.githubusercontent.com
/// with jsDelivr as mirror; the merged catalogue is cached on disk for 12 h
/// (then served stale up to 30 days when offline). Entries are de-duplicated
/// by URL and by name+country across both sources.
/// </summary>
public static class CommunityIptv
{
    private const string WorldIpTvRaw = "https://raw.githubusercontent.com/Romaxa55/world_ip_tv/master/output";
    private const string WorldIpTvCdn = "https://cdn.jsdelivr.net/gh/Romaxa55/world_ip_tv@master/output";
    private const string IptvOrgRaw = "https://raw.githubusercontent.com/iptv-org/iptv/master/streams";
    private const string IptvOrgCdn = "https://cdn.jsdelivr.net/gh/iptv-org/iptv@master/streams";

    private static readonly TimeSpan CacheTtl = TimeSpan.FromHours(12);
    private const string CacheKey = "cache-community-iptv";

    /// <summary>Static fallback when jsDelivr's listing is unreachable:
    /// every {cc}.m3u both repos have ever published. Missing files 404
    /// quietly, extra ones would be picked up on the next successful listing.</summary>
    private static readonly string[] FallbackCodes =
    {
        "ad","ae","af","ag","ai","al","am","ao","ar","as","at","au","aw","az","ba","bb","bd","be","bf","bg","bh","bi","bj","bl","bm","bn","bo","bq","br","bs","bt","bv","bw","by","bz","ca","cd","cf","cg","ch","ci","ck","cl","cm","cn","co","cr","cu","cv","cw","cy","cz","de","dj","dk","dm","do","dz","ec","ee","eg","eh","er","es","et","fi","fj","fk","fm","fo","fr","ga","gd","ge","gf","gg","gh","gi","gl","gm","gn","gp","gq","gr","gs","gt","gu","gw","gy","hk","hn","hr","ht","hu","id","ie","il","im","in","iq","ir","is","it","je","jm","jo","jp","ke","kg","kh","ki","km","kn","kp","kr","kw","ky","kz","la","lb","lc","li","lk","lr","ls","lt","lu","lv","ly","ma","mc","md","me","mf","mg","mh","mk","ml","mm","mn","mo","mp","mq","mr","mt","mu","mv","mw","mx","my","mz","na","nc","ne","nf","ng","ni","nl","no","np","nr","nu","nz","om","pa","pe","pf","pg","ph","pk","pl","pm","pn","pr","ps","pt","pw","py","qa","re","ro","rs","ru","rw","sa","sb","sc","sd","se","sg","sh","si","sk","sl","sm","sn","so","sr","ss","st","sv","sx","sy","sz","tc","td","tf","tg","th","tj","tk","tl","tm","tn","to","tr","tt","tv","tw","tz","ua","ug","uk","us","uy","uz","va","vc","ve","vg","vi","vn","vu","wf","ws","xk","ye","yt","za","zm","zw",
    };

    private static readonly HttpClient Http = new(new SocketsHttpHandler
    {
        AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate,
        PooledConnectionLifetime = TimeSpan.FromMinutes(5),
    })
    { Timeout = TimeSpan.FromSeconds(20) };

    /// <summary>Optional egress proxy (SOCKS5 via the loopback bridge) that the
    /// host hands to the plugin through IProxyConfigurableProvider.SetProxy.
    /// When set, playlist downloads and stream probes egress through it.</summary>
    internal static ProxyConfig? _proxy;

    /// <summary>Builds the HttpClient used for every download/probe (plain
    /// client when direct).</summary>
    internal static HttpClient ClientFor(ProxyConfig? proxy) =>
        ProxySupport.CreateSocketClient(proxy, h =>
            h.AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate,
        TimeSpan.FromMinutes(5));

    /// <summary>Probe one stream URL through the configured proxy (or direct):
    /// returns the HTTP status code, or null when the probe could not complete
    /// (timeout / connection refused / TLS error). Used to flag geo-restricted
    /// community streams before the user tries to play them.</summary>
    internal static async Task<int?> ProbeAsync(string url, CancellationToken ct = default)
    {
        try
        {
            using var client = ClientFor(_proxy);
            using var resp = await client.GetAsync(url, ct).ConfigureAwait(false);
            return (int)resp.StatusCode;
        }
        catch { return null; }
    }

    /* ─────────────────────────── public API ─────────────────────────── */

    /// <summary>Returns the cached catalogue, refreshing from the network when
    /// older than 12 h. Never throws: on a total network failure the last
    /// cache is served stale (up to 30 days) instead.</summary>
    public static async Task<CommunityIptvResult> LoadAsync(CancellationToken ct = default) =>
        await LoadAsync(_proxy, ct).ConfigureAwait(false);

    /// <summary>Same as the parameterless overload, but playlist downloads
    /// (and stream probes) egress through <paramref name="proxy"/> when set.</summary>
    public static async Task<CommunityIptvResult> LoadAsync(ProxyConfig? proxy, CancellationToken ct = default)
    {
        var cached = MiniCache.TryGet<CommunityIptvResult>(CacheKey, CacheTtl);
        if (cached?.Channels is { Count: > 0 }) return cached;

        var errors = new List<string>();
        var channels = new List<ProviderLiveChannel>();
        var seenUrls = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var seenKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var fromWorld = 0;
        var fromIptvOrg = 0;

        // Pass 1 — world_ip_tv: its entries carry richer names/logos, so they
        // win when the same station is listed by both sources.
        var (wTotal, wFailed, wAdded) = await DownloadSourceAsync(
            "world_ip_tv", WorldIpTvRaw, WorldIpTvCdn, proxy, (file, text) =>
            {
                var added = 0;
                var category = CategoryOfWorldFile(file);
                foreach (var e in M3uEntry.Parse(text))
                    if (AddChannel(e, category, CountryCodeOf(file), channels, seenUrls, seenKeys)) added++;
                return added;
            }, errors, ct).ConfigureAwait(false);
        fromWorld = wAdded;
        if (wFailed == wTotal && wTotal > 0)
            errors.Add($"world_ip_tv: all {wTotal} playlists failed to download");
        else if (wFailed > 0)
            errors.Add($"world_ip_tv: {wFailed}/{wTotal} playlists failed");

        // Pass 2 — iptv-org.
        var (oTotal, oFailed, oAdded) = await DownloadSourceAsync(
            "iptv-org", IptvOrgRaw, IptvOrgCdn, proxy, (file, text) =>
            {
                var added = 0;
                var category = CategoryOfOrgFile(file);
                foreach (var e in M3uEntry.Parse(text))
                    if (AddChannel(e, category, CountryCodeOf(file), channels, seenUrls, seenKeys)) added++;
                return added;
            }, errors, ct).ConfigureAwait(false);
        fromIptvOrg = oAdded;
        if (oFailed == oTotal && oTotal > 0)
            errors.Add($"iptv-org: all {oTotal} playlists failed to download");
        else if (oFailed > 0)
            errors.Add($"iptv-org: {oFailed}/{oTotal} playlists failed");

        var result = new CommunityIptvResult
        {
            Channels = channels,
            FromWorldIpTv = fromWorld,
            FromIptvOrg = fromIptvOrg,
            Errors = errors,
        };

        if (channels.Count > 0)
        {
            MiniCache.Put(CacheKey, result);
        }
        else
        {
            // Nothing fresh came back (fully offline): serve the stale cache
            // rather than dropping the community channels from the list.
            var stale = MiniCache.TryGet<CommunityIptvResult>(CacheKey, TimeSpan.FromDays(30));
            if (stale?.Channels is { Count: > 0 }) return stale;
        }
        return result;
    }

    /* ─────────────────────────── categories ─────────────────────────── */

    /// <summary>world_ip_tv file stem → category. "ar" / "ar-s" → "Argentina",
    /// "int" → "International". The country is taken from the FILE NAME, not
    /// group-title, so categories stay stable and match iptv-org's.</summary>
    private static string CategoryOfWorldFile(string file)
    {
        var stem = Path.GetFileNameWithoutExtension(file);
        if (stem.Equals("int", StringComparison.Ordinal)) return "International";
        var cc = stem.Length >= 2 ? stem[..2] : "";
        return CountryNames.Name(cc);
    }

    /// <summary>iptv-org file stem → category. "ca" / "ca_pluto" → "Canada".</summary>
    private static string CategoryOfOrgFile(string file)
    {
        var stem = Path.GetFileNameWithoutExtension(file);
        var cc = stem.Length >= 2 ? stem[..2] : "";
        return CountryNames.Name(cc);
    }

    /// <summary>ISO alpha-2 code of a playlist file ("ar-s" → "ar", "int" → "").</summary>
    private static string CountryCodeOf(string file)
    {
        var stem = Path.GetFileNameWithoutExtension(file);
        if (stem.Length < 2 || !char.IsLetter(stem[0]) || !char.IsLetter(stem[1])) return "";
        return stem[..2].ToLowerInvariant();
    }

    /* ─────────────────────────── entry → channel ─────────────────────────── */

    /// <summary>De-duplicates and converts one playlist entry into a channel.
    /// Returns true when the channel was added (false = duplicate).
    /// Shared state (channels/seen sets) must be locked by the caller.</summary>
    internal static bool AddChannel(M3uEntry e, string category, string cc,
        List<ProviderLiveChannel> channels, HashSet<string> seenUrls, HashSet<string> seenKeys)
    {
        var url = e.Url.Trim();
        if (url.Length == 0) return false;

        // 1) exact URL de-duplication across all files and sources
        if (!seenUrls.Add(url)) return false;

        var (clean, quality, flags) = CleanName(e.Name);
        var name = clean.Length > 0 ? clean : url;

        // 2) same station in the same country with a different mirror URL →
        //    keep the first listing only, so nothing shows up twice.
        var key = name.ToUpperInvariant() + "|" + category.Trim().ToUpperInvariant();
        if (!seenKeys.Add(key)) return false;

        channels.Add(new ProviderLiveChannel(
            ChannelCode: "ci:" + Convert.ToHexString(SHA1.HashData(
                Encoding.UTF8.GetBytes(url))[..12]).ToLowerInvariant(),
            Name: name,
            Category: category,
            Quality: quality,
            Tags: flags.Length > 0 ? flags : (e.Group.Length > 0 ? e.Group : null),
            IconUrl: e.Logo.Length > 0 ? e.Logo : null,
            DirectUrl: url,
            Headers: e.Headers.Count > 0 ? new Dictionary<string, string>(e.Headers) : null,
            // "community:cc" — the UI maps the suffix to that country's
            // SOCKS5 bridge, so geo-restricted streams play through it.
            Source: cc.Length == 2 ? "community:" + cc : "community",
            Format: GuessFormat(url)));
        return true;
    }

    /// <summary>Splits "Channel (720p) [Not 24/7]" into ("Channel", "720p", "Not 24/7").
    /// Up to three trailing bracket groups are stripped (quality, status flags).</summary>
    private static (string Name, string Quality, string Flags) CleanName(string raw)
    {
        var name = raw.Trim();
        var quality = "";
        var flags = new List<string>();
        for (var guard = 0; guard < 3; guard++)
        {
            var m = Regex.Match(name, @"\s*\((?<inner>[^()]{1,24})\)$");
            if (!m.Success) break;
            var inner = m.Groups["inner"].Value.Trim();
            if (Regex.IsMatch(inner, @"^\d{3,4}[pi]?$")) quality = inner;
            else flags.Insert(0, inner);
            name = name[..m.Index].Trim();
        }
        return (name, quality, string.Join("; ", flags));
    }

    private static string GuessFormat(string url)
    {
        var u = url.ToLowerInvariant();
        if (u.Contains(".mpd")) return "dash";
        if (u.Contains(".m3u8")) return "hls";
        if (u.EndsWith(".ts")) return "ts";
        return "hls";
    }

    /* ─────────────────────────── download engine ─────────────────────────── */

    private sealed record SourceStats(int Total, int Failed, int Added);

    /// <summary>Downloads every playlist of one source and feeds it to
    /// <paramref name="consume"/> (which must be thread-safe — it is called
    /// under a lock). 8 parallel downloads, bounded by a 3-minute budget so a
    /// slow mirror cannot stall startup.</summary>
    private static async Task<SourceStats> DownloadSourceAsync(
        string sourceName, string rawBase, string cdnBase, ProxyConfig? proxy,
        Func<string, string, int> consume, List<string> errors, CancellationToken ct)
    {
        var files = await ListFilesAsync(sourceName, proxy, errors, ct).ConfigureAwait(false);
        var total = files.Count;
        if (total == 0) return new SourceStats(0, 0, 0);

        var index = 0;
        var failed = 0;
        var added = 0;
        var gate = new object();
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(TimeSpan.FromMinutes(3));

        await Task.WhenAll(Enumerable.Range(0, 8).Select(async _ =>
        {
            while (!cts.IsCancellationRequested)
            {
                string file;
                lock (gate)
                {
                    if (index >= files.Count) return;
                    file = files[index++];
                }
                try
                {
                    var text = await DownloadWithFallbackAsync(
                        rawBase + "/" + file, cdnBase + "/" + file, proxy, cts.Token)
                        .ConfigureAwait(false);
                    if (text is null)
                    {
                        lock (gate) failed++;
                        continue;
                    }
                    lock (gate) added += consume(file, text);
                }
                catch (OperationCanceledException) when (cts.IsCancellationRequested) { return; }
                catch (Exception ex)
                {
                    lock (gate)
                    {
                        failed++;
                        if (errors.Count < 12) errors.Add($"{sourceName}/{file}: {ex.Message}");
                    }
                }
            }
        })).ConfigureAwait(false);

        return new SourceStats(total, failed, added);
    }

    /// <summary>One playlist: raw.githubusercontent first, jsDelivr fallback.</summary>
    private static async Task<string?> DownloadWithFallbackAsync(string rawUrl, string cdnUrl, ProxyConfig? proxy, CancellationToken ct)
    {
        var text = await TryGetAsync(rawUrl, proxy, ct).ConfigureAwait(false);
        return text ?? await TryGetAsync(cdnUrl, proxy, ct).ConfigureAwait(false);
    }

    private static async Task<string?> TryGetAsync(string url, ProxyConfig? proxy, CancellationToken ct)
    {
        try
        {
            using var client = ClientFor(proxy);
            using var resp = await client.GetAsync(url, ct).ConfigureAwait(false);
            if (!resp.IsSuccessStatusCode) return null;
            return await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
        }
        catch { return null; }
    }

    /// <summary>Discovers a source's playlist files from jsDelivr's flat
    /// listing (so newly added countries appear automatically): every
    /// {cc}.m3u, {cc}-{x}.m3u, {cc}_{x}.m3u and int.m3u. Falls back to the
    /// static code list when the API is unreachable.</summary>
    private static async Task<List<string>> ListFilesAsync(
        string sourceName, ProxyConfig? proxy, List<string> errors, CancellationToken ct)
    {
        var (owner, repo, branch, dir) = sourceName switch
        {
            "world_ip_tv" => ("Romaxa55", "world_ip_tv", "master", "output"),
            _ => ("iptv-org", "iptv", "master", "streams"),
        };
        var files = new List<string>();
        try
        {
            var json = await TryGetAsync(
                $"https://data.jsdelivr.com/v1/packages/gh/{owner}/{repo}@{branch}?structure=flat", proxy, ct)
                .ConfigureAwait(false);
            if (json is not null)
            {
                using var doc = System.Text.Json.JsonDocument.Parse(json);
                foreach (var f in doc.RootElement.GetProperty("files").EnumerateArray())
                {
                    var name = f.GetProperty("name").GetString() ?? "";
                    var m = Regex.Match(name, $@"^/{dir}/(?<stem>(?<cc>[a-z]{{2}})(?:[-_][a-z0-9]+)?|int)\.m3u$");
                    if (m.Success) files.Add(m.Groups["stem"].Value + ".m3u");
                }
            }
        }
        catch (Exception ex) { errors.Add($"{sourceName}: file listing failed: {ex.Message}"); }

        if (files.Count == 0)
        {
            errors.Add($"{sourceName}: file listing unavailable — using static fallback list ({FallbackCodes.Length} countries)");
            files = FallbackCodes.Select(c => c + ".m3u").ToList();
            if (sourceName == "world_ip_tv") files.Add("int.m3u");
        }
        return files;
    }
}

/// <summary>Minimal disk cache mirroring the app's AssetCache scheme
/// (%APPDATA%\X1XPortalClient\cache\, SHA1-named JSON files, atomic writes) so
/// the app's "Clear cache" keeps clearing this too. Plugin-local to stay
/// decoupled from the app assemblies.</summary>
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

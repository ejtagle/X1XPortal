using System.Net;
using System.Text.RegularExpressions;
using X1XPortalClient.Abstractions;

namespace X1XPortalClient.Netflix;

/// <summary>
/// Netflix (Android TV "ninja") provider — placeholder scaffold.
///
/// Status: the Netflix TV app is heavily obfuscated and its runtime is blocked on
/// WSA Android 15 ("app is not compatible with the latest Android version").
/// Public web catalogue is login-gated (netflix.com/search → login redirect).
///
/// The TV sign-in is a device/pairing-code flow (8-digit code shown on TV, enter
/// at https://www.netflix.com/tv2) implemented over Netflix's MSL (Message
/// Security Layer) + CLCS GraphQL channel: TV MSL identity (Widevine key
/// exchange / .wvd) → CLCS session → tenfootSignUp in "webSignIn" mode → code →
/// poll /tv2 → continueAction → NetflixId/SecureNetflixId cookies + useridtoken.
/// See tools/StreamingPortals/FINDINGS.md (round 19).
///
/// All content methods are empty until the MSL layer exists.
/// </summary>
public sealed class NetflixProvider : IPlayableContentProvider, IRecommendedContentProvider,
    IRegionalProvider, IProxyConfigurableProvider
{
    public string Id => "netflix";
    public string DisplayName => "Netflix";

    public IReadOnlyList<ProviderRegion> Regions { get; } = new[]
    {
        "US", "CA", "GB", "DE", "FR", "ES", "IT", "AR", "BR", "MX", "AU", "JP",
    }.Select(c => new ProviderRegion(c, CountryNames.Name(c))).ToList();

    private ProxyConfig? _proxy;
    public void SetProxy(ProxyConfig? proxy) => _proxy = proxy;

    /// <summary>Details parsed from the Tudum `top10Video` payload, keyed by
    /// ItemId (the real Netflix watch id when available).</summary>
    private sealed record FeedMeta(string Title, string? Synopsis, long RuntimeSeconds, int? Year, string? Rating, string Label);
    private readonly Dictionary<string, FeedMeta> _feedCache = new(StringComparer.Ordinal);

    /// <summary>Last fetched feed (10-minute TTL) so SearchAsync reuses it
    /// instead of re-scraping both Tudum pages on every query.</summary>
    private readonly object _feedGate = new();
    private IReadOnlyList<ProviderSearchHit> _lastFeed = Array.Empty<ProviderSearchHit>();
    private DateTimeOffset _lastFeedAt = DateTimeOffset.MinValue;

    private static string? UnescapeJsonString(string raw)
    {
        try { return System.Text.Json.JsonSerializer.Deserialize<string>("\"" + raw + "\""); }
        catch { return raw; }
    }

    /// <summary>Parse the embedded `top10Video` objects (title, videoId,
    /// shortSynopsis, runtimeSeconds, releaseYear, maturityRating) into a
    /// lookup by videoId. The card HTML only carries rank/title/thumbnail.</summary>
    private static Dictionary<int, FeedMeta> ParseTop10VideoLookup(string html)
    {
        var lookup = new Dictionary<int, FeedMeta>();
        foreach (Match m in Regex.Matches(html, "\"top10Video\":\\{([^}]*)\\}"))
        {
            var block = m.Groups[1].Value;
            var idm = Regex.Match(block, "\"videoId\":(\\d+)");
            if (!idm.Success) continue;
            var id = int.Parse(idm.Groups[1].Value);
            var title = Regex.Match(block, "\"title\":\"((?:[^\"\\\\]|\\\\.)*)\"");
            var syn = Regex.Match(block, "\"shortSynopsis\":\"((?:[^\"\\\\]|\\\\.)*)\"");
            var rt = Regex.Match(block, "\"runtimeSeconds\":(\\d+)");
            var yr = Regex.Match(block, "\"releaseYear\":(\\d+)");
            var mr = Regex.Match(block, "\"maturityRating\":\"([^\"]*)\"");
            lookup[id] = new FeedMeta(
                Title: title.Success ? UnescapeJsonString(title.Groups[1].Value) ?? "" : "",
                Synopsis: syn.Success ? UnescapeJsonString(syn.Groups[1].Value) : null,
                RuntimeSeconds: rt.Success ? long.Parse(rt.Groups[1].Value) : 0,
                Year: yr.Success ? int.Parse(yr.Groups[1].Value) : null,
                Rating: mr.Success ? mr.Groups[1].Value : null,
                Label: "");
        }
        return lookup;
    }

    private HttpClient MakeHttp() =>
        PortalHttp.CreateClient(_proxy, PortalHttp.ChromeUserAgent, "en-US,en;q=0.9");

    /// <summary>No public Netflix search API: filter the Tudum Top-10 feed by title
    /// (or by year/rating in ExtraText) for now (placeholder until an
    /// authenticated MSL search exists).</summary>
    public async Task<IReadOnlyList<ProviderSearchHit>> SearchAsync(string query, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(query)) return Array.Empty<ProviderSearchHit>();
        var q = query.Trim();
        var all = await GetRecommendedAsync(ct).ConfigureAwait(false);
        return all.Where(h =>
            h.Title.Contains(q, StringComparison.OrdinalIgnoreCase) ||
            (h.ExtraText ?? "").Contains(q, StringComparison.OrdinalIgnoreCase)).ToList();
    }

    /// <summary>Parse the Top-10 table rows (title button + runtime cell) into
    /// a title → (duration text, seconds) lookup. The `top10Video` payload
    /// usually has `runtimeSeconds: null`, so the table is the only runtime
    /// source. Table runtimes use h:mm ("1:43" = 1 h 43 min).</summary>
    private static Dictionary<string, (string DurationText, long Seconds)> ParseTableRuntimes(string html)
    {
        var lookup = new Dictionary<string, (string, long)>(StringComparer.Ordinal);
        foreach (Match row in Regex.Matches(html, "<tr[^>]*>([\\s\\S]*?)</tr>"))
        {
            var titleM = Regex.Match(row.Groups[1].Value, "<button>([^<]+)</button>");
            var rtM = Regex.Match(row.Groups[1].Value, "data-uia=\"top10-table-row-runtime\"[^>]*>([^<]+)<");
            if (!titleM.Success || !rtM.Success) continue;
            var title = WebUtility.HtmlDecode(titleM.Groups[1].Value.Trim());
            var rt = rtM.Groups[1].Value.Trim();
            var parts = rt.Split(':');
            long seconds = 0;
            if (parts.Length == 2 && long.TryParse(parts[0], out var h) && long.TryParse(parts[1], out var m))
                seconds = h * 3600 + m * 60;
            if (!string.IsNullOrEmpty(title) && seconds > 0) lookup[title] = (rt, seconds);
        }
        return lookup;
    }

    /// <summary>Public Netflix Tudum Top-10 pages (no login): each card has
    /// &lt;use href="#top10-num-NN"&gt; (rank), an img whose alt is the title, and a
    /// play-on-netflix link with the real watch id. The embedded `top10Video`
    /// payload adds synopsis, runtime, release year and maturity rating.
    /// ItemId is the real Netflix watch id when available, else synthetic
    /// `tudum-movies-N` / `tudum-tv-N`.</summary>
    public async Task<IReadOnlyList<ProviderSearchHit>> GetRecommendedAsync(CancellationToken ct)
    {
        lock (_feedGate)
        {
            if (_lastFeed.Count > 0 && DateTimeOffset.UtcNow - _lastFeedAt < TimeSpan.FromMinutes(10))
                return _lastFeed;
        }
        var list = new List<ProviderSearchHit>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        try
        {
            using var http = MakeHttp();
            foreach (var (url, prefix, label) in new[]
                     {
                         ("https://www.netflix.com/tudum/top10", "tudum-movies-", "Movies Top 10 · #"),
                         ("https://www.netflix.com/tudum/top10/tv", "tudum-tv-", "TV Top 10 · #"),
                     })
            {
                using var resp = await http.GetAsync(url, ct).ConfigureAwait(false);
                if (!resp.IsSuccessStatusCode) continue;
                var html = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
                var meta = ParseTop10VideoLookup(html);
                var tableRuntimes = ParseTableRuntimes(html);
                foreach (Match m in Regex.Matches(html, "#top10-num-(\\d+)"))
                {
                    var start = m.Index;
                    var slice = html.Substring(start, Math.Min(4000, html.Length - start));
                    var am = Regex.Match(slice, "alt=\"([^\"]+)\"");
                    if (!am.Success) continue;
                    var title = WebUtility.HtmlDecode(am.Groups[1].Value);
                    var rank = m.Groups[1].Value;
                    var wm = Regex.Match(slice, "/watch/(\\d+)");
                    var watchId = wm.Success ? wm.Groups[1].Value : null;
                    var id = watchId ?? prefix + rank;
                    if (title.Length == 0 || !seen.Add(id)) continue;
                    var sm = Regex.Match(slice, "<img[^>]+src=\"([^\"]+)\"");
                    var thumb = sm.Success ? WebUtility.HtmlDecode(sm.Groups[1].Value) : null;
                    string? duration = null, extra = label + rank;
                    FeedMeta? cached = null;
                    if (watchId is not null && int.TryParse(watchId, out var wid) && meta.TryGetValue(wid, out var mm))
                    {
                        cached = mm with { Label = label + rank };
                        if (mm.RuntimeSeconds > 0)
                            duration = TimeSpan.FromSeconds(mm.RuntimeSeconds).ToString(@"h\:mm");
                        var parts = new List<string> { extra };
                        if (mm.Year is not null) parts.Add(mm.Year.Value.ToString());
                        if (!string.IsNullOrEmpty(mm.Rating)) parts.Add(mm.Rating);
                        extra = string.Join(" · ", parts);
                    }
                    // The table carries runtimes the top10Video payload omits.
                    if (duration is null && tableRuntimes.TryGetValue(title, out var tr))
                    {
                        duration = tr.DurationText;
                        if (cached is not null && cached.RuntimeSeconds == 0)
                            cached = cached with { RuntimeSeconds = tr.Seconds };
                    }
                    lock (_feedCache) _feedCache[id] = cached ?? new FeedMeta(title, null, 0, null, null, label + rank);
                    list.Add(new ProviderSearchHit(
                        ProviderId: Id, ProviderName: DisplayName, Kind: ProviderSearchKind.Vod,
                        ItemId: id, Title: title, Subtitle: null,
                        DurationText: duration, ExtraText: extra, ThumbnailUrl: thumb));
                }
            }
        }
        catch { }
        lock (_feedGate)
        {
            if (list.Count > 0) { _lastFeed = list; _lastFeedAt = DateTimeOffset.UtcNow; }
        }
        return list;
    }

    public async Task<ProviderContentDetails?> GetContentAsync(string itemId, CancellationToken ct)
    {
        ProviderContentDetails? FromCache()
        {
            lock (_feedCache)
            {
                if (_feedCache.TryGetValue(itemId, out var meta))
                    return new ProviderContentDetails(
                        Title: meta.Title, Author: null, LengthSeconds: meta.RuntimeSeconds,
                        IsLive: false, Description: meta.Synopsis,
                        Qualities: Array.Empty<ProviderQualityOption>(),
                        Audios: Array.Empty<ProviderAudioOption>(),
                        Subtitles: Array.Empty<ProviderSubtitleOption>(),
                        SkipSegments: Array.Empty<ProviderSkipSegment>());
            }
            return null;
        }
        var cached = FromCache();
        if (cached is not null) return cached;
        // Cache miss (feed not fetched yet, or stale): refresh the feed once
        // and retry — GetRecommendedAsync is TTL-cached so this is cheap.
        await GetRecommendedAsync(ct).ConfigureAwait(false);
        return FromCache();
    }

    public Task<ProviderPlaybackSession?> StartPlaybackAsync(
        string itemId, ProviderQualityOption quality, ProviderAudioOption? audio,
        ProviderSubtitleOption? subtitle, CancellationToken ct) =>
        Task.FromResult<ProviderPlaybackSession?>(null);

    public void Dispose() { }
}

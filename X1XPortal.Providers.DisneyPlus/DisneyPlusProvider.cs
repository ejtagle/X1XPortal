using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using X1XPortalClient.Abstractions;

namespace X1XPortalClient.DisneyPlus;

/// <summary>
/// Disney+ — first slice: the public disneyplus.com homepage is a Next.js page
/// whose __NEXT_DATA__.props.pageProps.stitchDocument contains the (unauthenticated)
/// merchandising page: sliders "Newly Added", "Top 10 …" with ImageCard /
/// TopRankedCard entries {title, url:"/browse/entity-&lt;uuid&gt;"}.
/// The homepage is used as the recommended feed (and a simple title filter for
/// search); the online search route is login-gated (all /search URLs 404).
///
/// The Android TV app's sign-in is the MyDisney e-mail/password form (no TV QR
/// login exists in this APK — see tools/StreamingPortals/FINDINGS.md). The DSS
/// qrcode service is only the license-plate promo QR renderer.
/// Catalog/playback APIs (DSS GraphQL) are the next slices.
/// </summary>
public sealed class DisneyPlusProvider : IPlayableContentProvider, IRecommendedContentProvider,
    IRegionalProvider, IProxyConfigurableProvider
{
    public string Id => "disneyplus";
    public string DisplayName => "Disney+";

    public IReadOnlyList<ProviderRegion> Regions { get; } = new[]
    {
        "US", "CA", "GB", "DE", "FR", "ES", "IT", "AR", "BR", "MX", "AU", "JP", "CO", "CL", "PE",
    }.Select(c => new ProviderRegion(c, CountryNames.Name(c))).ToList();

    private ProxyConfig? _proxy;
    private string? _accessToken;
    private DateTimeOffset _tokenExpiry;
    private string _region = "US";
    private readonly SemaphoreSlim _tokenGate = new(1, 1);
    private sealed record HitMeta(string Title, long RuntimeMs, string? Format, int? Year, string? Rating, string? KindLabel);
    private readonly Dictionary<string, HitMeta> _searchHits = new(StringComparer.Ordinal);

    private const string DisneyClientId = "disney-svod-3d9324fc";
    private const string DisneyApiKey = "ZGlzbmV5JmFuZHJvaWQmMS4wLjA.bkeb0m230uUhv8qrAXuNu39tbE_mD5EEhM_NAcohjyA";
    private const string DeviceGraphQlUrl = "https://disney.api.edge.bamgrid.com/graph/v1/device/graphql";

    public void SetProxy(ProxyConfig? proxy) => _proxy = proxy;

    // ── Anonymous DSS device token (registerDevice GraphQL, discovered round 15) ──

    private async Task<string?> EnsureAnonymousTokenAsync(CancellationToken ct)
    {
        if (!string.IsNullOrEmpty(_accessToken) && DateTimeOffset.UtcNow < _tokenExpiry) return _accessToken;
        await _tokenGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (!string.IsNullOrEmpty(_accessToken) && DateTimeOffset.UtcNow < _tokenExpiry) return _accessToken;
            using var http = MakeHttp();
            var payload = new Dictionary<string, object?>
            {
                ["operationName"] = "registerDevice",
                ["query"] = "mutation registerDevice($registerDevice: RegisterDeviceInput!) { registerDevice(registerDevice: $registerDevice) { __typename } }",
                ["variables"] = new Dictionary<string, object?>
                {
                    ["registerDevice"] = new Dictionary<string, object?>
                    {
                        ["applicationRuntime"] = "google",
                        ["deviceFamily"] = "android",
                        ["deviceLanguage"] = "en",
                        ["deviceProfile"] = "handset",
                        ["devicePlatformId"] = "android",
                        ["metadata"] = null,
                        ["attributes"] = new Dictionary<string, object?>
                        {
                            ["brand"] = "google", ["manufacturer"] = "Google", ["model"] = "Pixel 7",
                            ["modelNumber"] = "Pixel 7", ["operatingSystem"] = "Android",
                            ["operatingSystemVersion"] = "15", ["browserName"] = null,
                            ["browserVersion"] = null, ["osDeviceIds"] = Array.Empty<object>(),
                            ["preloadAttributes"] = new Dictionary<string, object?> { ["isPreloaded"] = true },
                        },
                    },
                },
            };
            using var req = new HttpRequestMessage(HttpMethod.Post, DeviceGraphQlUrl)
            {
                Content = new StringContent(JsonSerializer.Serialize(payload), Encoding.UTF8, "application/json"),
            };
            req.Headers.TryAddWithoutValidation("Authorization", "Bearer " + DisneyApiKey);
            req.Headers.TryAddWithoutValidation("X-BAMSDK-Client-ID", DisneyClientId);
            req.Headers.TryAddWithoutValidation("X-BAMSDK-Platform", "android/google/handset");
            req.Headers.TryAddWithoutValidation("X-BAMSDK-Version", "27.0.0");
            req.Headers.TryAddWithoutValidation("X-Application-Version", "26.22.0");
            req.Headers.TryAddWithoutValidation("X-DSS-Edge-Accept", "vnd.dss.edge+json; version=2");
            req.Headers.TryAddWithoutValidation("User-Agent", "okhttp/4.12.0");
            using var resp = await http.SendAsync(req, ct).ConfigureAwait(false);
            if (!resp.IsSuccessStatusCode) return null;
            using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false));
            if (!doc.RootElement.TryGetProperty("extensions", out var ext) ||
                !ext.TryGetProperty("sdk", out var sdk)) return null;
            if (sdk.TryGetProperty("token", out var token) &&
                token.TryGetProperty("accessToken", out var at) && at.ValueKind == JsonValueKind.String)
            {
                var secs = token.TryGetProperty("expiresIn", out var ev) && ev.TryGetInt32(out var s) ? s : 14400;
                _accessToken = at.GetString();
                _tokenExpiry = DateTimeOffset.UtcNow.AddSeconds(Math.Max(60, secs - 300));
            }
            if (sdk.TryGetProperty("session", out var session) &&
                session.TryGetProperty("location", out var loc) &&
                loc.TryGetProperty("countryCode", out var cc) && cc.ValueKind == JsonValueKind.String &&
                cc.GetString() is { Length: > 0 } region)
                _region = region;
            return _accessToken;
        }
        catch { return null; }
        finally { _tokenGate.Release(); }
    }

    private static string? FirstContent(JsonElement e)
    {
        if (e.ValueKind == JsonValueKind.Object)
        {
            if (e.TryGetProperty("content", out var c) && c.ValueKind == JsonValueKind.String) return c.GetString();
            foreach (var p in e.EnumerateObject())
            {
                var r = FirstContent(p.Value);
                if (!string.IsNullOrEmpty(r)) return r;
            }
        }
        else if (e.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in e.EnumerateArray())
            {
                var r = FirstContent(item);
                if (!string.IsNullOrEmpty(r)) return r;
            }
        }
        return null;
    }

    private HttpClient MakeHttp()
    {
        var h = ProxySupport.CreateClient(_proxy, c =>
            c.AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate | DecompressionMethods.Brotli);
        h.DefaultRequestHeaders.UserAgent.ParseAdd(
            "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/122.0 Safari/537.36");
        h.DefaultRequestHeaders.TryAddWithoutValidation("Accept-Language", "en-US,en;q=0.9");
        h.Timeout = TimeSpan.FromSeconds(40);
        return h;
    }

    private void CollectCards(JsonElement e, List<ProviderSearchHit> list, HashSet<string> seen, int limit)
    {
        if (list.Count >= limit) return;
        switch (e.ValueKind)
        {
            case JsonValueKind.Object:
                if (e.TryGetProperty("title", out var t) && t.ValueKind == JsonValueKind.String &&
                    e.TryGetProperty("url", out var u) && u.ValueKind == JsonValueKind.String)
                {
                    var title = t.GetString();
                    var url = u.GetString() ?? "";
                    const string prefix = "/browse/entity-";
                    if (!string.IsNullOrWhiteSpace(title) && url.StartsWith(prefix, StringComparison.Ordinal))
                    {
                        var id = url.Substring("/browse/".Length);
                        if (seen.Add(id))
                        {
                            string? poster = null;
                            if (e.TryGetProperty("imageVariants", out var iv) && iv.ValueKind == JsonValueKind.Object &&
                                iv.TryGetProperty("defaultImage", out var di) && di.ValueKind == JsonValueKind.Object)
                            {
                                if (di.TryGetProperty("source", out var src) && src.ValueKind == JsonValueKind.String &&
                                    !string.IsNullOrEmpty(src.GetString()))
                                    poster = src.GetString();
                                else if (di.TryGetProperty("ripcutId", out var rid) && rid.ValueKind == JsonValueKind.String &&
                                         !string.IsNullOrEmpty(rid.GetString()))
                                    poster = "https://disney.images.edge.bamgrid.com/ripcut-delivery/v2/variant/disney/" +
                                             rid.GetString() + "/compose?format=webp&width=600";
                            }
                            list.Add(new ProviderSearchHit(
                                ProviderId: Id,
                                ProviderName: DisplayName,
                                Kind: ProviderSearchKind.Vod,
                                ItemId: id,
                                Title: title,
                                Subtitle: null,
                                DurationText: null,
                                ExtraText: null,
                                ThumbnailUrl: poster));
                            if (list.Count >= limit) return;
                        }
                    }
                }
                foreach (var p in e.EnumerateObject())
                {
                    CollectCards(p.Value, list, seen, limit);
                    if (list.Count >= limit) return;
                }
                break;
            case JsonValueKind.Array:
                foreach (var item in e.EnumerateArray())
                {
                    CollectCards(item, list, seen, limit);
                    if (list.Count >= limit) return;
                }
                break;
        }
    }

    public async Task<IReadOnlyList<ProviderSearchHit>> GetRecommendedAsync(CancellationToken ct)
    {
        var list = new List<ProviderSearchHit>();
        try
        {
            using var http = MakeHttp();
            var seen = new HashSet<string>(StringComparer.Ordinal);
            List<string> pageUrls;
            using (var resp = await http.GetAsync("https://www.disneyplus.com/", ct).ConfigureAwait(false))
            {
                if (!resp.IsSuccessStatusCode) return list;
                var html = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
                var m = Regex.Match(html, "<script id=\"__NEXT_DATA__\"[^>]*>(.*?)</script>", RegexOptions.Singleline);
                if (!m.Success) return list;
                using var doc = JsonDocument.Parse(m.Groups[1].Value);
                if (!doc.RootElement.TryGetProperty("props", out var props) ||
                    !props.TryGetProperty("pageProps", out var pp) ||
                    !pp.TryGetProperty("stitchDocument", out var stitch)) return list;
                CollectCards(stitch, list, seen, 60);
                pageUrls = CollectPageUrls(stitch).Take(4).ToList();
            }
            // The homepage only previews a few rails; each /browse/page-<uuid>
            // collection page carries ~150 entity cards of its own.
            foreach (var page in pageUrls)
            {
                if (list.Count >= 60) break;
                using var resp = await http.GetAsync("https://www.disneyplus.com/browse/" + page, ct).ConfigureAwait(false);
                if (!resp.IsSuccessStatusCode) continue;
                var html = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
                var m = Regex.Match(html, "<script id=\"__NEXT_DATA__\"[^>]*>(.*?)</script>", RegexOptions.Singleline);
                if (!m.Success) continue;
                using var doc = JsonDocument.Parse(m.Groups[1].Value);
                if (!doc.RootElement.TryGetProperty("props", out var props) ||
                    !props.TryGetProperty("pageProps", out var pp) ||
                    !pp.TryGetProperty("stitchDocument", out var stitch)) continue;
                CollectCards(stitch, list, seen, 60);
            }
        }
        catch { }
        return list;
    }

    /// <summary>Collect distinct `/browse/page-<uuid>` segments from a
    /// stitchDocument (collection pages worth following for more cards).</summary>
    private static List<string> CollectPageUrls(JsonElement e)
    {
        var urls = new List<string>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        void Walk(JsonElement el)
        {
            if (el.ValueKind == JsonValueKind.Object)
            {
                foreach (var p in el.EnumerateObject())
                {
                    if (p.NameEquals("url") && p.Value.ValueKind == JsonValueKind.String &&
                        p.Value.GetString() is { } u && u.StartsWith("/browse/page-", StringComparison.Ordinal) &&
                        seen.Add(u.Substring("/browse/".Length)))
                        urls.Add(u.Substring("/browse/".Length));
                    Walk(p.Value);
                }
            }
            else if (el.ValueKind == JsonValueKind.Array)
            {
                foreach (var item in el.EnumerateArray()) Walk(item);
            }
        }
        Walk(e);
        return urls;
    }

    /// <summary>Real search via the content service's getSiteSearch endpoint
    /// (anonymous DSS device token from registerDevice):<br/>
    /// GET https://disney.content.edge.bamgrid.com/svc/search/DisneySearch/version/5.1/
    ///     region/{region}/audience/k-false,l-true/maturity/1850/language/en-US/query/{query}
    /// → data.disneysearch.hits[].hit {contentId, programType, runtimeMillis,
    ///   text.title.brief.program.default.content, …}. Falls back to the homepage
    /// card title filter when the API call fails.</summary>
    public async Task<IReadOnlyList<ProviderSearchHit>> SearchAsync(string query, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(query)) return Array.Empty<ProviderSearchHit>();
        var q = query.Trim();
        try
        {
            var token = await EnsureAnonymousTokenAsync(ct).ConfigureAwait(false);
            if (!string.IsNullOrEmpty(token))
            {
                using var http = MakeHttp();
                var url = "https://disney.content.edge.bamgrid.com/svc/search/DisneySearch/version/5.1/region/" +
                          Uri.EscapeDataString(_region) +
                          "/audience/k-false,l-true/maturity/1850/language/en-US/query/" +
                          Uri.EscapeDataString(q);
                // getSiteSearch 504s on the first attempt almost every time
                // (observed 3/3 probe runs); retry with backoff before falling
                // back to the homepage title filter.
                string? raw = null;
                for (var attempt = 0; attempt < 3 && raw is null; attempt++)
                {
                    try
                    {
                        using var req = new HttpRequestMessage(HttpMethod.Get, url);
                        req.Headers.TryAddWithoutValidation("Authorization", "Bearer " + token);
                        req.Headers.TryAddWithoutValidation("Accept", "application/json");
                        req.Headers.TryAddWithoutValidation("x-bamsdk-client-id", DisneyClientId);
                        req.Headers.TryAddWithoutValidation("x-bamsdk-platform", "android/google/handset");
                        req.Headers.TryAddWithoutValidation("x-bamsdk-version", "27.0.0");
                        req.Headers.TryAddWithoutValidation("x-application-version", "26.22.0");
                        using var resp = await http.SendAsync(req, ct).ConfigureAwait(false);
                        if (resp.IsSuccessStatusCode)
                            raw = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
                    }
                    catch (OperationCanceledException) { throw; }
                    catch { }
                    if (raw is null && attempt < 2)
                        await Task.Delay(TimeSpan.FromSeconds(1 + attempt), ct).ConfigureAwait(false);
                }
                if (raw is not null)
                {
                    using var doc = JsonDocument.Parse(raw);
                    var list = new List<ProviderSearchHit>();
                    if (doc.RootElement.TryGetProperty("data", out var data) &&
                        data.TryGetProperty("disneysearch", out var ds) &&
                        ds.TryGetProperty("hits", out var hits) && hits.ValueKind == JsonValueKind.Array)
                    {
                        foreach (var item in hits.EnumerateArray())
                        {
                            if (!item.TryGetProperty("hit", out var hit)) continue;
                            string? title = null;
                            if (hit.TryGetProperty("text", out var text) &&
                                text.TryGetProperty("title", out var titleEl))
                                title = FirstContent(titleEl);
                            if (string.IsNullOrEmpty(title) && hit.TryGetProperty("internalTitle", out var it) &&
                                it.ValueKind == JsonValueKind.String)
                            {
                                var s = it.GetString() ?? "";
                                var dash = s.IndexOf(" - ", StringComparison.Ordinal);
                                title = dash > 0 ? s[..dash] : s;
                            }
                            var id = hit.TryGetProperty("contentId", out var ci) && ci.ValueKind == JsonValueKind.String
                                ? ci.GetString() : null;
                            if (string.IsNullOrEmpty(title) || string.IsNullOrEmpty(id)) continue;
                            var kind = hit.TryGetProperty("programType", out var pt) && pt.ValueKind == JsonValueKind.String
                                ? pt.GetString() : null;
                            var type = hit.TryGetProperty("type", out var ty) && ty.ValueKind == JsonValueKind.String
                                ? ty.GetString() : null;
                            long ms = 0;
                            if (hit.TryGetProperty("runtimeMillis", out var rm) && rm.TryGetInt64(out var rms)) ms = rms;
                            int? year = null;
                            if (hit.TryGetProperty("releases", out var rel) && rel.ValueKind == JsonValueKind.Array)
                            {
                                foreach (var r in rel.EnumerateArray())
                                {
                                    if (r.TryGetProperty("releaseYear", out var ry) && ry.TryGetInt32(out var y) && y > 1900)
                                    {
                                        year = y;
                                        break;
                                    }
                                }
                            }
                            string? rating = null;
                            if (hit.TryGetProperty("ratings", out var rats) && rats.ValueKind == JsonValueKind.Array &&
                                rats.GetArrayLength() > 0 && rats[0].TryGetProperty("value", out var rv) &&
                                rv.ValueKind == JsonValueKind.String)
                                rating = rv.GetString();
                            string? format = null;
                            if (hit.TryGetProperty("mediaMetadata", out var mm) &&
                                mm.TryGetProperty("format", out var fm) && fm.ValueKind == JsonValueKind.String)
                                format = fm.GetString();
                            int? minYear = hit.TryGetProperty("seasonsMinYear", out var mn) && mn.ValueKind == JsonValueKind.Number && mn.TryGetInt32(out var mny) ? mny : null;
                            int? maxYear = hit.TryGetProperty("seasonsMaxYear", out var mx) && mx.ValueKind == JsonValueKind.Number && mx.TryGetInt32(out var mxy) ? mxy : null;
                            int episode = hit.TryGetProperty("episodeNumber", out var en) && en.ValueKind == JsonValueKind.Number && en.TryGetInt32(out var ep) ? ep : 0;
                            int season = hit.TryGetProperty("seasonSequenceNumber", out var sn) && sn.ValueKind == JsonValueKind.Number && sn.TryGetInt32(out var se) ? se : 0;
                            var hasSeriesId = hit.TryGetProperty("seriesId", out var sid) &&
                                              sid.ValueKind == JsonValueKind.String && !string.IsNullOrEmpty(sid.GetString());
                            // "movie"/"short-form" from programType; series entries
                            // have programType=null and type=DmcSeries.
                            var kindLabel = kind ?? (type == "DmcSeries" ? "Series" : null);
                            var parts = new List<string>();
                            if (!string.IsNullOrEmpty(kindLabel)) parts.Add(kindLabel);
                            if (hasSeriesId && episode > 0)
                                parts.Add(season > 0 ? $"S{season} E{episode}" : $"E{episode}");
                            if (minYear is not null && maxYear is not null && minYear != maxYear)
                                parts.Add($"{minYear}–{maxYear}");
                            else if (year is not null) parts.Add(year.Value.ToString());
                            if (!string.IsNullOrEmpty(rating)) parts.Add(rating);
                            if (!string.IsNullOrEmpty(format)) parts.Add(format);
                            var extra = parts.Count > 0 ? string.Join(" · ", parts) : (kindLabel ?? "");
                            string? poster = FirstTileUrl(hit.TryGetProperty("image", out var img) ? img : default);
                            list.Add(new ProviderSearchHit(
                                ProviderId: Id, ProviderName: DisplayName, Kind: ProviderSearchKind.Vod,
                                ItemId: "entity-" + id, Title: title, Subtitle: null,
                                DurationText: ms > 0 ? TimeSpan.FromMilliseconds(ms).ToString(@"h\:mm") : null,
                                ExtraText: extra, ThumbnailUrl: poster));
                            lock (_searchHits) _searchHits["entity-" + id] =
                                new HitMeta(title, ms, format, year, rating, kindLabel);
                        }
                    }
                    if (list.Count > 0) return list;
                }
            }
        }
        catch { }
        var all = await GetRecommendedAsync(ct).ConfigureAwait(false);
        return all.Where(h => h.Title.Contains(q, StringComparison.OrdinalIgnoreCase)).ToList();
    }

    /// <summary>First usable `image.tile` URL. Movies nest under "video",
    /// series under "series"; ratios are tried portrait-first.</summary>
    private static string? FirstTileUrl(JsonElement image)
    {
        if (image.ValueKind != JsonValueKind.Object ||
            !image.TryGetProperty("tile", out var tile) || tile.ValueKind != JsonValueKind.Object)
            return null;
        foreach (var ratio in new[] { "0.67", "1.33", "1.0", "0.75", "1.78" })
        {
            if (!tile.TryGetProperty(ratio, out var r)) continue;
            foreach (var kind in new[] { "video", "series" })
            {
                if (r.TryGetProperty(kind, out var k) && k.TryGetProperty("default", out var d) &&
                    d.TryGetProperty("url", out var u) && u.ValueKind == JsonValueKind.String &&
                    !string.IsNullOrEmpty(u.GetString()))
                    return u.GetString();
            }
        }
        return null;
    }

    private static JsonElement? FindHero(JsonElement e)
    {
        if (e.ValueKind == JsonValueKind.Object)
        {
            if (e.TryGetProperty("_type", out var ty) && ty.ValueKind == JsonValueKind.String &&
                ty.GetString() == "DetailEntityHero") return e;
            foreach (var p in e.EnumerateObject())
            {
                var r = FindHero(p.Value);
                if (r.HasValue) return r;
            }
        }
        else if (e.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in e.EnumerateArray())
            {
                var r = FindHero(item);
                if (r.HasValue) return r;
            }
        }
        return null;
    }

    /// <summary>Scrape /browse/entity-&lt;uuid&gt; __NEXT_DATA__.stitchDocument for the
    /// DetailEntityHero node (titleVisual.alt, synopsisText, releaseYear, runtimeMs,
    /// genres). Qualities stays empty — DSS playback is not wired yet.</summary>
    public async Task<ProviderContentDetails?> GetContentAsync(string itemId, CancellationToken ct)
    {
        // Search hits (content getSiteSearch) have a different id space than the
        // browse/entity-<uuid> pages (404). Serve their basic details from the
        // hit data cached by SearchAsync: title + runtime (synopsis/qualities stay null).
        lock (_searchHits)
        {
            if (_searchHits.TryGetValue(itemId, out var sh))
                return new ProviderContentDetails(sh.Title, null, sh.RuntimeMs / 1000, false, null,
                    Array.Empty<ProviderQualityOption>(), Array.Empty<ProviderAudioOption>(),
                    Array.Empty<ProviderSubtitleOption>(), Array.Empty<ProviderSkipSegment>());
        }
        try
        {
            using var http = MakeHttp();
            var url = "https://www.disneyplus.com/browse/" + Uri.EscapeDataString(itemId);
            using var resp = await http.GetAsync(url, ct).ConfigureAwait(false);
            if (!resp.IsSuccessStatusCode) return null;
            var html = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            var m = Regex.Match(html, "<script id=\"__NEXT_DATA__\"[^>]*>(.*?)</script>", RegexOptions.Singleline);
            if (!m.Success) return null;
            using var doc = JsonDocument.Parse(m.Groups[1].Value);
            if (!doc.RootElement.TryGetProperty("props", out var props) ||
                !props.TryGetProperty("pageProps", out var pp) ||
                !pp.TryGetProperty("stitchDocument", out var stitch)) return null;
            var hero = FindHero(stitch);
            if (hero is null) return null;
            var h = hero.Value;
            string? title = null;
            if (h.TryGetProperty("titleVisual", out var tv) && tv.ValueKind == JsonValueKind.Object &&
                tv.TryGetProperty("alt", out var alt) && alt.ValueKind == JsonValueKind.String)
                title = alt.GetString();
            var desc = h.TryGetProperty("synopsisText", out var sn) && sn.ValueKind == JsonValueKind.String
                ? sn.GetString() : null;
            long runtimeMs = 0;
            if (h.TryGetProperty("runtimeMs", out var rm) && rm.ValueKind == JsonValueKind.Number && rm.TryGetInt64(out var ms))
                runtimeMs = ms;
            return new ProviderContentDetails(
                Title: title ?? itemId,
                Author: null,
                LengthSeconds: runtimeMs / 1000,
                IsLive: false,
                Description: desc,
                Qualities: Array.Empty<ProviderQualityOption>(),
                Audios: Array.Empty<ProviderAudioOption>(),
                Subtitles: Array.Empty<ProviderSubtitleOption>(),
                SkipSegments: Array.Empty<ProviderSkipSegment>());
        }
        catch { return null; }
    }

    public Task<ProviderPlaybackSession?> StartPlaybackAsync(
        string itemId, ProviderQualityOption quality, ProviderAudioOption? audio,
        ProviderSubtitleOption? subtitle, CancellationToken ct) =>
        Task.FromResult<ProviderPlaybackSession?>(null);

    public void Dispose() { }
}

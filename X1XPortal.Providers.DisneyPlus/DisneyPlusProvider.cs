using System.Net;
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
    public void SetProxy(ProxyConfig? proxy) => _proxy = proxy;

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
            using var resp = await http.GetAsync("https://www.disneyplus.com/", ct).ConfigureAwait(false);
            if (!resp.IsSuccessStatusCode) return list;
            var html = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            var m = Regex.Match(html, "<script id=\"__NEXT_DATA__\"[^>]*>(.*?)</script>", RegexOptions.Singleline);
            if (!m.Success) return list;
            using var doc = JsonDocument.Parse(m.Groups[1].Value);
            if (!doc.RootElement.TryGetProperty("props", out var props) ||
                !props.TryGetProperty("pageProps", out var pp) ||
                !pp.TryGetProperty("stitchDocument", out var stitch)) return list;
            CollectCards(stitch, list, new HashSet<string>(StringComparer.Ordinal), 60);
        }
        catch { }
        return list;
    }

    /// <summary>The public search page is login-gated (404); filter the homepage
    /// cards by title as a first approximation until the authenticated GraphQL
    /// search endpoint is wired up.</summary>
    public async Task<IReadOnlyList<ProviderSearchHit>> SearchAsync(string query, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(query)) return Array.Empty<ProviderSearchHit>();
        var all = await GetRecommendedAsync(ct).ConfigureAwait(false);
        return all.Where(h => h.Title.Contains(query.Trim(), StringComparison.OrdinalIgnoreCase)).ToList();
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

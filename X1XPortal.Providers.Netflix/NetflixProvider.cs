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

    /// <summary>No public Netflix search API: filter the Tudum Top-10 feed by title
    /// for now (placeholder until an authenticated MSL search exists).</summary>
    public async Task<IReadOnlyList<ProviderSearchHit>> SearchAsync(string query, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(query)) return Array.Empty<ProviderSearchHit>();
        var all = await GetRecommendedAsync(ct).ConfigureAwait(false);
        return all.Where(h => h.Title.Contains(query.Trim(), StringComparison.OrdinalIgnoreCase)).ToList();
    }

    /// <summary>Public Netflix Tudum Top-10 page (no login): each card has
    /// &lt;use href="#top10-num-NN"&gt; (rank) followed by an img whose alt is the
    /// title. Gives a minimal public "what's hot" feed; no Netflix title ids are
    /// exposed there (ItemId is synthetic: tudum-top10-N).</summary>
    public async Task<IReadOnlyList<ProviderSearchHit>> GetRecommendedAsync(CancellationToken ct)
    {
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
                foreach (Match m in Regex.Matches(html, "#top10-num-(\\d+)"))
                {
                    var start = m.Index;
                    var slice = html.Substring(start, Math.Min(4000, html.Length - start));
                    var am = Regex.Match(slice, "alt=\"([^\"]+)\"");
                    if (!am.Success) continue;
                    var title = WebUtility.HtmlDecode(am.Groups[1].Value);
                    var rank = m.Groups[1].Value;
                    var id = prefix + rank;
                    if (title.Length == 0 || !seen.Add(id)) continue;
                    var sm = Regex.Match(slice, "<img[^>]+src=\"([^\"]+)\"");
                    var thumb = sm.Success ? WebUtility.HtmlDecode(sm.Groups[1].Value) : null;
                    list.Add(new ProviderSearchHit(
                        ProviderId: Id, ProviderName: DisplayName, Kind: ProviderSearchKind.Vod,
                        ItemId: id, Title: title, Subtitle: null,
                        DurationText: null, ExtraText: label + rank, ThumbnailUrl: thumb));
                }
            }
        }
        catch { }
        return list;
    }

    public Task<ProviderContentDetails?> GetContentAsync(string itemId, CancellationToken ct) =>
        Task.FromResult<ProviderContentDetails?>(null);

    public Task<ProviderPlaybackSession?> StartPlaybackAsync(
        string itemId, ProviderQualityOption quality, ProviderAudioOption? audio,
        ProviderSubtitleOption? subtitle, CancellationToken ct) =>
        Task.FromResult<ProviderPlaybackSession?>(null);

    public void Dispose() { }
}

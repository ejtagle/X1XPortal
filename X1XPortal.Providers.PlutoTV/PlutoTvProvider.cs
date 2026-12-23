using System.Text.Json;
using X1XPortalClient.Abstractions;

namespace X1XPortalClient.PlutoTV;

/// <summary>
/// Pluto TV plugin entry point: anonymous VOD search + playback. The boot
/// session (JWT + stitcher routing) is cached and refreshed automatically;
/// search hits map to VOD items, and playback hands the player the
/// authenticated stitched HLS URL (no loopback needed — Pluto streams are
/// plain HLS).
/// </summary>
public sealed class PlutoTvProvider : IPlayableContentProvider, IRecommendedContentProvider, IRegionalProvider, IProxyConfigurableProvider
{
    private PlutoTvClient _client;

    public PlutoTvProvider() : this(null) { }

    public PlutoTvProvider(ProxyConfig? proxy)
    {
        _client = new PlutoTvClient(proxy);
    }

    public string Id { get; set; } = "plutotv";
    public string DisplayName => "Pluto TV";

    public IReadOnlyList<ProviderRegion> Regions => PlutoRegions.List;

    public void SetProxy(ProxyConfig? proxy)
    {
        _client.Dispose();
        _client = new PlutoTvClient(proxy);
    }

    public async Task<IReadOnlyList<ProviderSearchHit>> SearchAsync(string query, CancellationToken ct)
    {
        try
        {
            var items = await _client.SearchAsync(query, 30, ct).ConfigureAwait(false);
            var hits = new List<ProviderSearchHit>(items.Count);
            foreach (var it in items)
            {
                var kind = it.Type is "series" or "episode" ? ProviderSearchKind.Vod : ProviderSearchKind.Vod;
                var extra = new List<string>();
                if (!string.IsNullOrEmpty(it.Language)) extra.Add(it.Language);
                if (!string.IsNullOrEmpty(it.Rating) && it.Rating != "NR") extra.Add(it.Rating);
                hits.Add(new ProviderSearchHit(
                    ProviderId: Id,
                    ProviderName: DisplayName,
                    Kind: kind,
                    ItemId: it.Id,
                    Title: it.Name,
                    Subtitle: it.Type.Length > 0 ? char.ToUpperInvariant(it.Type[0]) + it.Type[1..] : null,
                    DurationText: it.DurationMs > 0 ? FormatDuration(it.DurationMs / 1000) : null,
                    ExtraText: extra.Count > 0 ? string.Join(" · ", extra) : null,
                    ThumbnailUrl: null));
            }
            return hits;
        }
        catch
        {
            return Array.Empty<ProviderSearchHit>();   // never disturb the app
        }
    }

    /// <summary>VOD suggestions: the media-search endpoint rejects an empty
    /// query, so the feed is built from a few broad terms (the free catalog's
    /// own vocabulary), deduplicated by item id. Powers the all-sources
    /// suggestion feed of Movies &amp; Series.</summary>
    public async Task<IReadOnlyList<ProviderSearchHit>> GetRecommendedAsync(CancellationToken ct)
    {
        try
        {
            var hits = new List<ProviderSearchHit>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var q in new[] { "movie", "series", "comedy", "action", "kids" })
            {
                IReadOnlyList<ProviderSearchHit> batch;
                try { batch = await SearchAsync(q, ct).ConfigureAwait(false); }
                catch { continue; }
                foreach (var h in batch)
                {
                    if (seen.Add(h.ItemId)) hits.Add(h);
                    if (hits.Count >= 30) return hits;
                }
            }
            return hits;
        }
        catch
        {
            return Array.Empty<ProviderSearchHit>();
        }
    }

    public async Task<ProviderContentDetails?> GetContentAsync(string itemId, CancellationToken ct)
    {
        try
        {
            var item = await _client.GetItemAsync(itemId, ct).ConfigureAwait(false);
            if (item is null) return null;
            var streamUrl = await _client.GetVodStreamUrlAsync(itemId, ct).ConfigureAwait(false);
            if (string.IsNullOrEmpty(streamUrl)) return null;

            var qualities = new List<ProviderQualityOption>
            {
                // Pluto serves one adaptive HLS ladder per item; the player
                // picks the rendition. Payload = the authenticated URL.
                new ProviderQualityOption("Auto (HLS)", 0, 0,
                    JsonSerializer.Serialize(new { url = streamUrl })),
            };
            return new ProviderContentDetails(
                Title: item.Name,
                Author: item.Genre,
                LengthSeconds: item.DurationMs / 1000,
                IsLive: false,
                Description: null,
                Qualities: qualities,
                Audios: Array.Empty<ProviderAudioOption>(),
                Subtitles: Array.Empty<ProviderSubtitleOption>(),
                SkipSegments: Array.Empty<ProviderSkipSegment>());
        }
        catch
        {
            return null;
        }
    }

    public async Task<ProviderPlaybackSession?> StartPlaybackAsync(
        string itemId,
        ProviderQualityOption quality,
        ProviderAudioOption? audio,
        ProviderSubtitleOption? subtitle,
        CancellationToken ct)
    {
        try
        {
            using var doc = JsonDocument.Parse(quality.Payload);
            var url = doc.RootElement.GetProperty("url").GetString();
            if (string.IsNullOrEmpty(url)) return null;
            return new PlainSession(url, "Pluto TV · HLS");
        }
        catch
        {
            return null;
        }
    }

    private static string FormatDuration(double seconds)
    {
        var ts = TimeSpan.FromSeconds(seconds);
        return ts.TotalHours >= 1 ? $"{(int)ts.TotalHours}:{ts.Minutes:00}:{ts.Seconds:00}" : $"{ts.Minutes}:{ts.Seconds:00}";
    }

    private sealed class PlainSession : ProviderPlaybackSession
    {
        public PlainSession(string url, string label) { PrimaryUrl = url; Label = label; }
        public string PrimaryUrl { get; }
        public string? SecondaryUrl => null;
        public string Label { get; }
        public bool IsLive => false;
        public string? SubtitlePath => null;
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    public void Dispose() => _client.Dispose();
}

using System.Globalization;
using X1XPortalClient.Abstractions;

namespace X1XPortalClient.CanelaTV;

/// <summary>
/// Canela TV provider (anonymous, free SVOD). No account is needed: the
/// client performs the web app's guest chain (platform OAuth → guest QPAT →
/// device registration → device JWT → content authorize) and hands mpv/VLC
/// the signed HLS master URL. Series are played through their first episode.
/// </summary>
public sealed class CanelaProvider : IPlayableContentProvider, IRecommendedContentProvider, IRegionalProvider, IProxyConfigurableProvider
{
    private CanelaClient _client;

    public CanelaProvider() : this(null) { }

    public CanelaProvider(ProxyConfig? proxy)
    {
        _client = new CanelaClient(proxy);
    }

    public string Id { get; set; } = "canelatv";
    public string DisplayName => "Canela TV";

    public IReadOnlyList<ProviderRegion> Regions => CanelaRegions.List;

    public void SetProxy(ProxyConfig? proxy)
    {
        _client.Dispose();
        _client = new CanelaClient(proxy);
    }

    public async Task<IReadOnlyList<ProviderSearchHit>> SearchAsync(string query, CancellationToken ct)
    {
        try
        {
            var hits = await _client.SearchAsync(query, 30, ct).ConfigureAwait(false);
            var list = new List<ProviderSearchHit>(hits.Count);
            foreach (var h in hits)
            {
                var extra = new List<string>();
                if (h.Year > 0) extra.Add(h.Year.ToString(CultureInfo.InvariantCulture));
                if (!string.IsNullOrEmpty(h.Genre)) extra.Add(h.Genre);
                list.Add(new ProviderSearchHit(
                    ProviderId: Id,
                    ProviderName: DisplayName,
                    Kind: ProviderSearchKind.Vod,
                    ItemId: h.ItemId,
                    Title: h.Title,
                    Subtitle: h.Synopsis is { Length: > 0 } s ? Truncate(s, 90) : null,
                    DurationText: h.RuntimeSeconds > 0 ? FormatDuration(h.RuntimeSeconds) : null,
                    ExtraText: extra.Count > 0 ? string.Join(" · ", extra) : null,
                    ThumbnailUrl: h.Thumb));
            }
            return list;
        }
        catch { return Array.Empty<ProviderSearchHit>(); }
    }

    /// <summary>Catalogue suggestions: the search endpoint rejects empty
    /// terms, so the feed is built from broad single-letter/short terms
    /// (the catalogue's own vocabulary), deduplicated by item id. Powers the
    /// all-sources suggestion feed of Movies &amp; Series.</summary>
    public async Task<IReadOnlyList<ProviderSearchHit>> GetRecommendedAsync(CancellationToken ct)
    {
        try
        {
            var hits = new List<ProviderSearchHit>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var q in new[] { "a", "e", "i", "o", "u", "el", "la", "de", "mar", "s" })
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
        catch { return Array.Empty<ProviderSearchHit>(); }
    }

    public async Task<ProviderContentDetails?> GetContentAsync(string itemId, CancellationToken ct)
    {
        try
        {
            var item = await _client.GetItemAsync(itemId, ct).ConfigureAwait(false);
            if (item is null) return null;

            var title = item.Title;
            var markers = item.Markers;
            long length = item.RuntimeSeconds;
            var targetType = item.ContentType;
            var targetId = item.Id;

            if (item.ContentType == "tvseries")
            {
                var ep = await _client.GetFirstEpisodeAsync(item.Id, ct).ConfigureAwait(false);
                if (ep is null) return null;
                targetType = "tvepisode";
                targetId = ep.Id;
                title = $"{item.Title} · T{ep.SeasonNumber} E{ep.EpisodeNumber}";
                markers = ep.Markers;
                if (ep.RuntimeSeconds > 0) length = ep.RuntimeSeconds;
            }

            // Authorize once now (validates entitlement) and again in
            // StartPlaybackAsync (the signed URLs are short-lived).
            var master = await _client.AuthorizePlaybackAsync(targetId, targetType, ct).ConfigureAwait(false);
            if (string.IsNullOrEmpty(master)) return null;

            var qualities = new List<ProviderQualityOption>
            {
                // The master playlist carries separate audio groups; the
                // player picks both audio and rendition from the master.
                new("Auto (HLS)", 0, 0, $"{targetType}/{targetId}"),
            };
            var skipSegments = markers
                .Select(m => new ProviderSkipSegment(m.Kind, m.Start, m.End))
                .ToList();

            return new ProviderContentDetails(
                Title: title,
                Author: item.Director,
                LengthSeconds: length,
                IsLive: false,
                Description: item.Description,
                Qualities: qualities,
                Audios: Array.Empty<ProviderAudioOption>(),
                Subtitles: Array.Empty<ProviderSubtitleOption>(),
                SkipSegments: skipSegments);
        }
        catch { return null; }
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
            var target = quality.Payload;
            if (string.IsNullOrEmpty(target)) target = await ResolveTargetAsync(itemId, ct).ConfigureAwait(false);
            if (string.IsNullOrEmpty(target)) return null;

            var slash = target.IndexOf('/');
            if (slash <= 0 || slash == target.Length - 1) return null;
            var cty = target[..slash];
            var id = target[(slash + 1)..];

            if (cty == "tvseries")
            {
                var ep = await _client.GetFirstEpisodeAsync(id, ct).ConfigureAwait(false);
                if (ep is null) return null;
                cty = "tvepisode";
                id = ep.Id;
            }

            var master = await _client.AuthorizePlaybackAsync(id, cty, ct).ConfigureAwait(false);
            if (string.IsNullOrEmpty(master)) return null;
            return new PlainSession(master, "Canela TV · HLS");
        }
        catch { return null; }
    }

    private async Task<string?> ResolveTargetAsync(string itemId, CancellationToken ct)
    {
        var slash = itemId.IndexOf('/');
        if (slash <= 0 || slash == itemId.Length - 1) return null;
        var cty = itemId[..slash];
        if (cty != "tvseries") return itemId;
        var ep = await _client.GetFirstEpisodeAsync(itemId[(slash + 1)..], ct).ConfigureAwait(false);
        return ep is null ? null : "tvepisode/" + ep.Id;
    }

    private static string FormatDuration(int seconds)
    {
        var ts = TimeSpan.FromSeconds(seconds);
        return ts.TotalHours >= 1
            ? $"{(int)ts.TotalHours}:{ts.Minutes:00}:{ts.Seconds:00}"
            : $"{ts.Minutes}:{ts.Seconds:00}";
    }

    private static string Truncate(string s, int max) =>
        s.Length <= max ? s : s[..max].TrimEnd() + "…";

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

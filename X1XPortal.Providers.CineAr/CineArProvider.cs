using System.Text.Json;
using X1XPortalClient.Abstractions;
using System.Collections.Generic;

namespace X1XPortalClient.CineAr;

/// <summary>
/// Cine.ar Play provider (account-based; registration at play.cine.ar is free).
/// Implements <see cref="IAuthConfigurableProvider"/>: the UI 🔑 dialog collects
/// the account, <see cref="ConfigureAsync"/> exchanges it for a session token
/// (or adopts a pasted token), and search/detail/playback then run against
/// play.cine.ar api v1.7. Playback hands the player the signed HLS master
/// URL resolved from the Odeon player page, so mpv/VLC open it directly.
/// </summary>
public sealed class CineArProvider : IPlayableContentProvider, IAuthConfigurableProvider, IStoreAwareProvider, IRecommendedContentProvider, IRegionalProvider, IProxyConfigurableProvider
{
    private CineArClient _client;
    private IProviderStore? _store;

    public CineArProvider() : this(null) { }

    public CineArProvider(ProxyConfig? proxy)
    {
        _client = new CineArClient(proxy);
    }

    public string Id { get; set; } = "cinear";
    public string DisplayName => "Cine.ar";

    /// <summary>Argentine public service — region-locked to Argentina only.</summary>
    public IReadOnlyList<ProviderRegion> Regions => new[] { new ProviderRegion("AR", CountryNames.Name("AR")) };

    public void SetProxy(ProxyConfig? proxy)
    {
        _client.Dispose();
        _client = new CineArClient(proxy);
    }

    public ProviderAuthKind AuthKinds => ProviderAuthKind.UserPassword | ProviderAuthKind.Token;
    public string? AuthHint => "Cine.ar Play account (free at play.cine.ar): email + password, or a session token.";

    public void AttachStore(IProviderStore store) => _store = store;

    public async Task<bool> ConfigureAsync(ProviderCredentials credentials, CancellationToken ct)
    {
        // 1. credentials from the UI dialog — token first, then user+password
        if (!string.IsNullOrWhiteSpace(credentials.Token)
            && await _client.UseTokenAsync(credentials.Token, ct).ConfigureAwait(false))
        {
            _store?.Set("token", _client.Token);   // UI persists the derived session token
            return true;
        }
        if (!string.IsNullOrWhiteSpace(credentials.UserName) && !string.IsNullOrWhiteSpace(credentials.Password)
            && await _client.LoginAsync(credentials.UserName.Trim(), credentials.Password, ct).ConfigureAwait(false))
        {
            _store?.Set("token", _client.Token);
            return true;
        }
        // 2. session token remembered by the UI store (previous login) — resume
        var stored = _store?.Get("token");
        if (!string.IsNullOrEmpty(stored) && await _client.UseTokenAsync(stored, ct).ConfigureAwait(false))
            return true;
        return false;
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
                if (!string.IsNullOrEmpty(h.Year)) extra.Add(h.Year);
                if (!string.IsNullOrEmpty(h.Genre)) extra.Add(h.Genre);
                if (h.DurationMinutes > 0) extra.Add($"{h.DurationMinutes} min");
                list.Add(new ProviderSearchHit(
                    ProviderId: Id,
                    ProviderName: DisplayName,
                    Kind: ProviderSearchKind.Vod,
                    ItemId: h.Id,
                    Title: h.Title,
                    Subtitle: h.Synopsis is { Length: > 0 } s ? Truncate(s, 90) : null,
                    DurationText: null,
                    ExtraText: extra.Count > 0 ? string.Join(" · ", extra) : null,
                    ThumbnailUrl: h.Thumb));
            }
            return list;
        }
        catch { return Array.Empty<ProviderSearchHit>(); }
    }

    /// <summary>Catalogue suggestions: the search endpoint orders by "desta"
    /// (featured) — an empty query returns the featured catalogue when the
    /// account is configured; otherwise the feed is empty (Cine.ar is
    /// account-based). Powers the all-sources suggestion feed.</summary>
    public async Task<IReadOnlyList<ProviderSearchHit>> GetRecommendedAsync(CancellationToken ct)
    {
        try
        {
            return await SearchAsync(string.Empty, ct).ConfigureAwait(false);
        }
        catch { return Array.Empty<ProviderSearchHit>(); }
    }

    public async Task<ProviderContentDetails?> GetContentAsync(string itemId, CancellationToken ct)
    {
        try
        {
            using var doc = await _client.GetTitleAsync(itemId, ct).ConfigureAwait(false);
            if (doc is null) return null;
            var root = doc.RootElement;

            var title = FindString(root, "tit", "titulo", "title") ?? "";
            var desc = FindString(root, "sino", "sinopsis", "description");
            var lengthMin = FindInt(root, "dura") ?? 0;

            // director: pers map → first entry with rol "DIR"
            string? director = null;
            if (root.TryGetProperty("pers", out var pers) && pers.ValueKind == JsonValueKind.Object)
                foreach (var group in pers.EnumerateObject())
                    if (group.Value.ValueKind == JsonValueKind.Array)
                        foreach (var p in group.Value.EnumerateArray())
                            if (FindString(p, "rol") == "DIR")
                            { director = FindString(p, "nom", "name"); break; }
            if (director is null && root.TryGetProperty("pers", out var pers2) && pers2.ValueKind == JsonValueKind.Array)
                foreach (var p in pers2.EnumerateArray())
                    if (FindString(p, "rol") == "DIR") { director = FindString(p, "nom", "name"); break; }

            // qualities from the signed HLS master (fresh per details open)
            var qualities = new List<ProviderQualityOption>();
            var masterText = await _client.GetMasterTextAsync(itemId, ct).ConfigureAwait(false);
            if (masterText is not null)
                foreach (var v in CineArClient.ParseMaster(masterText))
                {
                    var label = v.Height > 0 ? $"{v.Height}p" : $"{v.Bandwidth / 1000} kbps";
                    qualities.Add(new ProviderQualityOption(label, v.Height, v.Bandwidth, v.Url));
                }

            return new ProviderContentDetails(
                Title: title,
                Author: director,
                LengthSeconds: lengthMin * 60L,
                IsLive: false,
                Description: desc,
                Qualities: qualities,
                Audios: Array.Empty<ProviderAudioOption>(),
                Subtitles: Array.Empty<ProviderSubtitleOption>(),
                SkipSegments: Array.Empty<ProviderSkipSegment>());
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
        // Always re-resolve the master (the signed variant URLs expire ~2h
        // after the details panel was opened) and pick the requested rendition.
        var masterText = await _client.GetMasterTextAsync(itemId, ct).ConfigureAwait(false);
        if (masterText is null) return null;

        var variants = CineArClient.ParseMaster(masterText);
        string chosen;
        if (variants.Count == 0) return null;
        chosen = quality.Payload;
        if (chosen is null || !variants.Any(v => v.Url == chosen))
            chosen = variants[0].Url; // best bandwidth

        await Task.CompletedTask;
        return new PlainSession(chosen, "Cine.ar · HLS");
    }

    private static string? FindString(JsonElement e, params string[] names)
    {
        foreach (var n in names)
            if (e.ValueKind == JsonValueKind.Object && e.TryGetProperty(n, out var v) && v.ValueKind == JsonValueKind.String)
                return v.GetString();
        return null;
    }

    private static int? FindInt(JsonElement e, params string[] names)
    {
        foreach (var n in names)
            if (e.ValueKind == JsonValueKind.Object && e.TryGetProperty(n, out var v) && v.ValueKind == JsonValueKind.Number)
                return v.GetInt32();
        return null;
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

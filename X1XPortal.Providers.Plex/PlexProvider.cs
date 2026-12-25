using System.Text.Json;
using X1XPortalClient.Abstractions;

namespace X1XPortalClient.Plex;

/// <summary>
/// Plex plugin entry point: anonymous free VOD search + playback. Plex's
/// free ad-supported tier is account-optional (watch.plex.tv works without
/// sign-in), so the provider creates an anonymous plex.tv user for the API
/// token and hands the player the resolved HLS URLs (VOD: vod-content
/// variants; live: the EPG part m3u8, whose variants embed the token in the
/// query string).
/// </summary>
public sealed class PlexProvider : IPlayableContentProvider, IAuthConfigurableProvider, IRecommendedContentProvider, IRegionalProvider, IProxyConfigurableProvider, IQrLoginProvider
{
    private PlexClient _client;

    public PlexProvider() : this(null) { }

    public PlexProvider(ProxyConfig? proxy)
    {
        _client = new PlexClient(proxy);
    }

    public string Id { get; set; } = "plex";
    public string DisplayName => "Plex";

    /// <summary>Plex is a global service; these are the regions with their own
    /// free FAST lineups / catalog routing.</summary>
    public IReadOnlyList<ProviderRegion> Regions => PlexRegions.List;

    public void SetProxy(ProxyConfig? proxy)
    {
        _client.Dispose();
        _client = new PlexClient(proxy);
    }

    public ProviderAuthKind AuthKinds => ProviderAuthKind.Token | ProviderAuthKind.UserPassword;
    public string? AuthHint => "Plex: anonymous free tier needs no account; optionally sign in with a plex.tv email + password, paste an X-Plex-Token, or use the QR / link-code sign-in.";

    /* ── QR / link-code sign-in (IQrLoginProvider) ── */

    /// <summary>Plex PIN flow: a short code to enter at https://plex.tv/link
    /// (the QR code opens that page) and a PIN id the host polls until the
    /// account token arrives.</summary>
    public async Task<QrLoginStart?> StartQrLoginAsync(CancellationToken ct)
    {
        var pin = await _client.CreatePinAsync(ct).ConfigureAwait(false);
        if (pin is null) return null;
        var (id, code, expires) = pin.Value;
        return new QrLoginStart(
            LoginId: id.ToString(),
            Payload: "https://plex.tv/link",
            ExpiresAt: expires,
            Instructions: $"Scan the QR code on your phone (it opens plex.tv/link) and enter the code {code}, or open https://plex.tv/link and type it there.",
            DisplayCode: code);
    }

    public async Task<QrLoginResult> PollQrLoginAsync(string loginId, CancellationToken ct)
    {
        if (!int.TryParse(loginId, out var id)) return QrLoginResult.Failed("invalid Plex PIN id");
        var token = await _client.PollPinAsync(id, ct).ConfigureAwait(false);
        return string.IsNullOrEmpty(token)
            ? QrLoginResult.Pending()
            : QrLoginResult.Confirmed(new ProviderCredentials { Token = token });
    }

    public async Task<bool> ConfigureAsync(ProviderCredentials credentials, CancellationToken ct)
    {
        // Token first (pasted X-Plex-Token), then plex.tv email + password.
        // Rejected credentials reset the token and report false — the UI says
        // "anonymous access only" and the provider keeps working anonymously.
        if (!string.IsNullOrWhiteSpace(credentials.Token))
        {
            _client.UseToken(credentials.Token);
            return true;
        }
        if (!string.IsNullOrWhiteSpace(credentials.UserName) && !string.IsNullOrWhiteSpace(credentials.Password))
        {
            var token = await _client.SigninAsync(credentials.UserName.Trim(), credentials.Password, ct).ConfigureAwait(false);
            if (token is null) return false;
            _client.UseToken(token);
            return true;
        }
        return true;   // no credentials — keep the anonymous route
    }

    public async Task<IReadOnlyList<ProviderSearchHit>> SearchAsync(string query, CancellationToken ct)
    {
        try
        {
            var hits = await _client.SearchAsync(query, 30, ct).ConfigureAwait(false);
            // the discover index includes paid titles; keep only those the
            // free VOD catalog actually serves (parallel metadata check)
            var free = new List<PlexHit>(hits.Count);
            var gate = new SemaphoreSlim(6);
            var checks = hits.Select(async h =>
            {
                await gate.WaitAsync(ct).ConfigureAwait(false);
                try
                {
                    var item = await _client.GetItemAsync(h.RatingKey, ct).ConfigureAwait(false);
                    if (item is not null && item.Media.Count > 0) lock (free) free.Add(h);
                }
                catch { /* not in the free catalog */ }
                finally { gate.Release(); }
            });
            await Task.WhenAll(checks).ConfigureAwait(false);
            var list = new List<ProviderSearchHit>(free.Count);
            foreach (var h in free)
            {
                var extra = new List<string>();
                if (!string.IsNullOrEmpty(h.Year)) extra.Add(h.Year);
                if (!string.IsNullOrEmpty(h.Type)) extra.Add(char.ToUpperInvariant(h.Type[0]) + h.Type[1..]);
                list.Add(new ProviderSearchHit(
                    ProviderId: Id,
                    ProviderName: DisplayName,
                    Kind: ProviderSearchKind.Vod,
                    ItemId: h.RatingKey,
                    Title: h.Title,
                    Subtitle: h.Summary is { Length: > 0 } s ? Truncate(s, 90) : null,
                    DurationText: h.DurationMs > 0 ? FormatDuration(h.DurationMs.Value / 1000) : null,
                    ExtraText: extra.Count > 0 ? string.Join(" · ", extra) : null,
                    ThumbnailUrl: h.Thumb));
            }
            return list;
        }
        catch
        {
            return Array.Empty<ProviderSearchHit>();   // never disturb the app
        }
    }

    /// <summary>Free-VOD suggestions: the discover index's generic queries,
    /// filtered to titles the free catalog actually serves (the SearchAsync
    /// path). Powers the all-sources suggestion feed of Movies &amp; Series.</summary>
    public async Task<IReadOnlyList<ProviderSearchHit>> GetRecommendedAsync(CancellationToken ct)
    {
        try
        {
            var hits = new List<ProviderSearchHit>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var q in new[] { "movie", "film", "series", "the", "a", "of", "love", "comedy", "action", "horror", "2024", "2025" })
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
            var qualities = item.Media
                .Where(m => !m.Drm)
                .Select(m => new ProviderQualityOption(
                    Label: m.Height > 0 ? $"Q{m.Height}p · {(m.Bitrate > 0 ? $"{m.Bitrate.Value / 1000.0:0.0} Mbps" : "HLS")}" : "HLS",
                    Height: m.Height ?? 0,
                    Bitrate: m.Bitrate ?? 0,
                    Payload: JsonSerializer.Serialize(new { partKey = m.PartKey })))
                .ToList();
            return new ProviderContentDetails(
                Title: item.Title,
                Author: item.Summary is { Length: > 0 } s ? Truncate(s, 120) : null,
                LengthSeconds: item.DurationMs > 0 ? item.DurationMs.Value / 1000 : 0,
                IsLive: false,
                Description: item.Summary,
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
            var partKey = doc.RootElement.GetProperty("partKey").GetString();
            if (string.IsNullOrEmpty(partKey)) return null;
            var partUrl = PlexClient.PartUrl("https://vod.provider.plex.tv", partKey);
            // the part m3u8 needs the token header; its video variants are
            // open — hand the player a variant URL it can fetch directly
            var variants = await _client.ResolveVariantsAsync(partUrl, ct).ConfigureAwait(false);
            if (variants.Count == 0) return null;
            var label = variants[0].Bandwidth > 0
                ? $"Plex · HLS {variants[0].Bandwidth / 1_000_000.0:0.0} Mbps"
                : "Plex · HLS";
            return new PlainSession(variants[0].Url, label);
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

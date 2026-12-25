using System.Globalization;
using X1XPortalClient.Abstractions;
using System.Collections.Generic;

namespace X1XPortalClient.MercadoPlay;

/// <summary>
/// Mercado Play provider (anonymous). The catalog is free (AVOD); full
/// playback is DRM-gated (DRM_TODAY), so only the clear trailer/preview HLS
/// is exposed for now. Series are played through their trailer as well.
/// </summary>
public sealed class MercadoPlayProvider : IPlayableContentProvider, IRecommendedContentProvider, IRegionalProvider, IProxyConfigurableProvider, IAuthConfigurableProvider, IQrLoginProvider
{
    private MercadoPlayClient _client;
    private string? _userToken;

    public MercadoPlayProvider() : this(null) { }

    public MercadoPlayProvider(ProxyConfig? proxy)
    {
        _client = new MercadoPlayClient(proxy);
    }

    public string Id { get; set; } = "mercadoplay";
    public string DisplayName => "Mercado Play";

    /// <summary>Mercado Play's eight markets.</summary>
    public IReadOnlyList<ProviderRegion> Regions => MercadoPlayRegions.List;

    public void SetProxy(ProxyConfig? proxy)
    {
        _client.Dispose();
        _client = new MercadoPlayClient(proxy);
        if (!string.IsNullOrEmpty(_userToken)) _client.UseAccessToken(_userToken);
    }

    // ── Mercado Play account: QR login (as in the Android TV app) ──

    public ProviderAuthKind AuthKinds => ProviderAuthKind.Token;
    public string? AuthHint => "Mercado Play account — sign in with the QR code from the Mercado Play app on your phone.";

    public Task<bool> ConfigureAsync(ProviderCredentials credentials, CancellationToken ct)
    {
        _userToken = string.IsNullOrWhiteSpace(credentials.Token) ? null : credentials.Token;
        _client.UseAccessToken(_userToken);
        return Task.FromResult(true);
    }

    public async Task<QrLoginStart?> StartQrLoginAsync(CancellationToken ct)
    {
        var start = await _client.StartQrLoginAsync(ct).ConfigureAwait(false);
        if (start is null) return null;
        return new QrLoginStart(
            LoginId: start.LoginId,
            Payload: start.QrCode,
            ExpiresAt: DateTimeOffset.UtcNow.AddSeconds(start.TtlSeconds),
            Instructions: "Scan this QR code with the Mercado Play app on your phone to sign in.",
            DisplayCode: start.ChallengeCode);
    }

    public Task<QrLoginResult> PollQrLoginAsync(string loginId, CancellationToken ct) =>
        _client.PollQrLoginAsync(loginId, ct);

    /// <summary>Default catalogue feed (empty query = the AVOD catalogue):
    /// powers the Movies &amp; Series tab's all-sources suggestions list.</summary>
    public Task<IReadOnlyList<ProviderSearchHit>> GetRecommendedAsync(CancellationToken ct) =>
        SearchAsync(string.Empty, ct);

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
                extra.Add(h.HasTrailer ? "tráiler" : "sin tráiler");
                list.Add(new ProviderSearchHit(
                    ProviderId: Id,
                    ProviderName: DisplayName,
                    Kind: ProviderSearchKind.Vod,
                    ItemId: h.Id,
                    Title: h.Title,
                    Subtitle: h.Synopsis is { Length: > 0 } s ? Truncate(s, 90) : null,
                    DurationText: h.RuntimeSeconds > 0 ? FormatDuration(h.RuntimeSeconds) : null,
                    ExtraText: extra.Count > 0 ? string.Join(" · ", extra) : null,
                    ThumbnailUrl: h.Poster));
            }
            return list;
        }
        catch { return Array.Empty<ProviderSearchHit>(); }
    }

    public async Task<ProviderContentDetails?> GetContentAsync(string itemId, CancellationToken ct)
    {
        try
        {
            var item = await _client.GetItemAsync(itemId, withPlayback: true, ct).ConfigureAwait(false);

            // Prefer the web frontend flow (full DASH playback, like the
            // reference plugin); fall back to the mobile-API trailer.
            var web = await _client.GetWebPlaybackAsync(itemId, 1080, ct).ConfigureAwait(false);
            if (web?.ManifestUrl is { Length: > 0 })
            {
                var heights = await _client.GetManifestHeightsAsync(web.ManifestUrl, ct).ConfigureAwait(false);
                var qualities = new List<ProviderQualityOption>();
                foreach (var h in heights)
                    qualities.Add(new ProviderQualityOption($"{h}p (DASH)", h, 0, web.ManifestUrl));
                if (qualities.Count == 0)
                    qualities.Add(new ProviderQualityOption("Auto (DASH)", 0, 0, web.ManifestUrl));

                var subs = web.Subtitles
                    .Select(s => new ProviderSubtitleOption(s.Label, s.Url))
                    .ToList();

                return new ProviderContentDetails(
                    Title: web.Title ?? item?.Title ?? itemId,
                    Author: item is not null && item.Directors.Count > 0 ? string.Join(" · ", item.Directors) : null,
                    LengthSeconds: item?.RuntimeSeconds ?? 0,
                    IsLive: false,
                    Description: item?.Description,
                    Qualities: qualities,
                    Audios: Array.Empty<ProviderAudioOption>(),
                    Subtitles: subs,
                    SkipSegments: Array.Empty<ProviderSkipSegment>());
            }

            // fallback: clear trailer from the mobile API
            if (item is null) return null;
            string? playUrl = null;
            foreach (var s in item.Sources)
                if (s.Kind == "hls") { playUrl = s.Url; break; }
            playUrl ??= item.TrailerHls;
            if (string.IsNullOrEmpty(playUrl)) return null;

            var title = item.Title;
            if (item.Type == "SHOW") title += " (tráiler)";
            return new ProviderContentDetails(
                Title: title,
                Author: item.Directors.Count > 0 ? string.Join(" · ", item.Directors) : null,
                LengthSeconds: item.RuntimeSeconds,
                IsLive: false,
                Description: item.Description,
                Qualities: new List<ProviderQualityOption> { new("Auto (HLS)", 0, 0, playUrl) },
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
        try
        {
            var target = quality.Payload;
            if (string.IsNullOrEmpty(target))
            {
                var item = await _client.GetItemAsync(itemId, withPlayback: true, ct).ConfigureAwait(false);
                if (item is null) return null;
                foreach (var s in item.Sources)
                    if (s.Kind == "hls") { target = s.Url; break; }
                target ??= item.TrailerHls;
            }
            if (string.IsNullOrEmpty(target)) return null;

            // DASH manifest (DRM-gated): decrypt through the Widevine CDM module
            // when one is installed, otherwise hand the manifest to the player.
            if (target.StartsWith("http", StringComparison.OrdinalIgnoreCase) &&
                target.Contains(".mpd", StringComparison.OrdinalIgnoreCase))
            {
                var maxHeight = quality.Height > 0 ? quality.Height : 1080;
                // Re-resolve the web playback to obtain the DRM license URL +
                // headers (the quality payload only carries the manifest URL).
                var web = await _client.GetWebPlaybackAsync(itemId, maxHeight, ct).ConfigureAwait(false);
                var licenseUrl = web?.LicenseUrl;
                var licenseHeaders = web?.LicenseHeaders ?? new Dictionary<string, string>();
                var resolved = await MercadoPlayDashCdm.ResolveAsync(
                    _client, target, maxHeight, licenseUrl, licenseHeaders, subtitle, ct).ConfigureAwait(false);
                if (resolved is not null)
                    return MercadoPlayDashCdm.Start(_client, resolved);
                return new PlainSession(target, "Mercado Play · DASH (DRM)");
            }
            return new PlainSession(target, "Mercado Play · HLS");
        }
        catch { return null; }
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

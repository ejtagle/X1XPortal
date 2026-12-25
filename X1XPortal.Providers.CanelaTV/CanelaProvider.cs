using System.Globalization;
using X1XPortalClient.Abstractions;

namespace X1XPortalClient.CanelaTV;

/// <summary>
/// Canela TV provider (anonymous, free SVOD). No account is needed: the
/// client performs the web app's guest chain (platform OAuth → guest QPAT →
/// device registration → device JWT → content authorize) and hands mpv/VLC
/// the signed HLS master URL. Series are played through their first episode.
/// </summary>
public sealed class CanelaProvider : IPlayableContentProvider, IRecommendedContentProvider, IRegionalProvider, IProxyConfigurableProvider, IAuthConfigurableProvider, IQrLoginProvider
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
        if (!string.IsNullOrEmpty(_userToken)) _client.UseUserToken(_userToken);
    }

    // ── Canela TV account: QR / device-code login (as in the Android TV app) ──

    public ProviderAuthKind AuthKinds => ProviderAuthKind.Token;
    public string? AuthHint => "Canela TV account — sign in with the QR code from the Canela TV Android TV app (or paste the session token).";
    private string? _userToken;

    public Task<bool> ConfigureAsync(ProviderCredentials credentials, CancellationToken ct)
    {
        var token = credentials.Token;
        if (string.IsNullOrWhiteSpace(token))
        {
            _userToken = null;
            _client.UseUserToken(null);
            return Task.FromResult(true);
        }
        _userToken = token;
        _client.UseUserToken(token);
        return Task.FromResult(true);
    }

    /// <summary>Starts the Canela TV device-code login: the phone opens the QR /
    /// verification URL, enters the user code and approves the TV.</summary>
    public async Task<QrLoginStart?> StartQrLoginAsync(CancellationToken ct)
    {
        var code = await _client.RequestDeviceCodeAsync(ct).ConfigureAwait(false);
        if (code is null) return null;
        var payload = string.IsNullOrEmpty(code.VerificationUriComplete)
            ? code.VerificationUri ?? "" : code.VerificationUriComplete!;
        return new QrLoginStart(
            LoginId: code.DeviceCode,
            Payload: payload,
            ExpiresAt: DateTimeOffset.UtcNow.AddSeconds(code.ExpiresIn),
            Instructions: $"Scan the QR code with your phone, or open {code.VerificationUri} and enter the code {code.UserCode}.",
            DisplayCode: code.UserCode);
    }

    public async Task<QrLoginResult> PollQrLoginAsync(string loginId, CancellationToken ct)
    {
        var t = await _client.PollDeviceTokenAsync(loginId, ct).ConfigureAwait(false);
        if (t is null) return QrLoginResult.Pending();
        if (!string.IsNullOrEmpty(t.AccessToken)) return QrLoginResult.Confirmed(new ProviderCredentials { Token = t.RawJson });
        var err = t.Error ?? "";
        if (err is "authorization_pending" or "slow_down") return QrLoginResult.Pending();
        if (err is "expired_token") return QrLoginResult.Expired(t.ErrorDescription ?? err);
        return QrLoginResult.Failed(t.ErrorDescription ?? err);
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

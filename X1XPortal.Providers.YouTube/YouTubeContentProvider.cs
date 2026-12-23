using System.Text.Json;
using X1XPortalClient.Abstractions;
using X1XPortalClient.YouTube.Sabr;

namespace X1XPortalClient.YouTube;

/// <summary>
/// YouTube plugin entry point. Search hits come from the innertube search
/// endpoint; content resolution walks the anonymous client chain
/// (VISIONOS → ANDROID_VR → IOS → ANDROID → SABR reel → web family) and turns
/// the winner into quality/audio/subtitle options. Playback sessions hand the
/// player a plain URL pair, or pump a SABR loopback source for SABR-only
/// responses. Guest access — no YouTube login.
/// </summary>
public sealed class YouTubeContentProvider : IPlayableContentProvider, IRecommendedContentProvider, IRegionalProvider, IProxyConfigurableProvider
{
    public string Id { get; set; } = "youtube";
    public string DisplayName => "YouTube";

    private static readonly JsonSerializerOptions PayloadJson = new(JsonSerializerDefaults.General);

    private ProxyConfig? _proxy;
    private YouTubeClient _client;

    public YouTubeContentProvider() : this(null) { }

    public YouTubeContentProvider(ProxyConfig? proxy)
    {
        _proxy = proxy;
        _client = new YouTubeClient(proxy);
    }

    /// <summary>YouTube is global; the region mainly affects catalog and
    /// trending.</summary>
    public IReadOnlyList<ProviderRegion> Regions => YouTubeRegions.List;

    public void SetProxy(ProxyConfig? proxy)
    {
        _proxy = proxy;
        _client.Dispose();
        _client = new YouTubeClient(proxy);
    }

    // recently resolved videos, so StartPlaybackAsync doesn't re-resolve
    private readonly Dictionary<string, YouTubeVideoInfo> _cache = new();
    private readonly object _gate = new();

    public async Task<IReadOnlyList<ProviderSearchHit>> SearchAsync(string query, CancellationToken ct)
    {
        var results = await _client.SearchAsync(query, 25, ct).ConfigureAwait(false);
        return results
            .Select(r => new ProviderSearchHit(Id, DisplayName, ProviderSearchKind.Vod,
                r.VideoId, r.Title, r.Author, r.DurationText, r.ViewsText, r.ThumbnailUrl))
            .ToList();
    }

    /// <summary>Trending videos (innertube browse FEtrending) — the
    /// all-sources suggestion feed of the Movies &amp; Series tab.</summary>
    public async Task<IReadOnlyList<ProviderSearchHit>> GetRecommendedAsync(CancellationToken ct)
    {
        var results = await _client.GetTrendingAsync(25, ct).ConfigureAwait(false);
        return results
            .Select(r => new ProviderSearchHit(Id, DisplayName, ProviderSearchKind.Vod,
                r.VideoId, r.Title, r.Author, r.DurationText, r.ViewsText, r.ThumbnailUrl))
            .ToList();
    }

    public async Task<ProviderContentDetails?> GetContentAsync(string itemId, CancellationToken ct)
    {
        var info = await ResolveInfoAsync(itemId, ct).ConfigureAwait(false);
        if (info is null) return null;
        Cache(itemId, info);

        List<SbSegment> segments;
        try { segments = await _client.GetSponsorSegmentsAsync(itemId).ConfigureAwait(false); }
        catch { segments = new(); }

        return new ProviderContentDetails(
            info.Title, info.Author, info.LengthSeconds, info.IsLive, info.Description,
            YouTubePlaybackResolver.BuildQualityOptions(info)
                .Select(q => new ProviderQualityOption(q.Label, q.Height, q.Bitrate,
                    JsonSerializer.Serialize(q, PayloadJson))).ToList(),
            YouTubePlaybackResolver.BuildAudioOptions(info)
                .Select(a => new ProviderAudioOption(a.Label, a.IsDefault,
                    JsonSerializer.Serialize(a, PayloadJson))).ToList(),
            YouTubePlaybackResolver.BuildSubtitleOptions(info)
                .Select(s => new ProviderSubtitleOption(s.Label,
                    JsonSerializer.Serialize(s.Caption, PayloadJson))).ToList(),
            segments.Select(s => new ProviderSkipSegment(s.Category, s.Start, s.End)).ToList());
    }

    public async Task<ProviderPlaybackSession?> StartPlaybackAsync(
        string itemId, ProviderQualityOption quality, ProviderAudioOption? audio,
        ProviderSubtitleOption? subtitle, CancellationToken ct)
    {
        YouTubeVideoInfo? info;
        lock (_gate) _cache.TryGetValue(itemId, out info);
        if (info is null) return null;

        var q = Deserialize<YtQualityOption>(quality.Payload);
        if (q is null) return null;
        var a = audio is null
            ? new YtAudioOption("Original audio", null, true, null)
            : Deserialize<YtAudioOption>(audio.Payload) ?? new YtAudioOption("Original audio", null, true, null);

        string? subtitlePath = null;
            if (subtitle is not null)
            {
                var caption = Deserialize<YtCaption>(subtitle.Payload);
                if (caption is { } c && !string.IsNullOrEmpty(c.BaseUrl))
                    subtitlePath = await YouTubePlaybackResolver.DownloadCaptionAsync(
                        new YtSubtitleOption(subtitle.Label, c), itemId, ct, _proxy).ConfigureAwait(false);
            }

        var plan = YouTubePlaybackResolver.ResolvePlan(info, q, a);
        if (plan.PrimaryUrl == "sabr")
            return await StartSabrAsync(info, q, subtitlePath).ConfigureAwait(false);

        return new PlainSession(plan.PrimaryUrl, plan.SecondaryUrl, plan.Label, info.IsLive, subtitlePath);
    }

    public void Dispose() => _client.Dispose();

    // ── resolution chain (moved from the UI: same order, same fallbacks) ──

    private async Task<YouTubeVideoInfo?> ResolveInfoAsync(string videoId, CancellationToken ct)
    {
        YouTubeVideoInfo? info = null;
        YouTubeVideoInfo? anyInfo = null;

        // clients that work anonymously — plain URLs first, SABR-only after
        foreach (var clientKey in new[] { "visionos", "android_vr", "ios", "android" })
        {
            var candidate = await _client.GetVideoInfoAsync(videoId, clientKey, ct).ConfigureAwait(false);
            if (candidate is null) continue;
            anyInfo ??= candidate;
            if (YouTubePlaybackResolver.BuildQualityOptions(candidate).Count > 0)
            {
                info = candidate;
                break;
            }
        }
        info ??= anyInfo;

        // SABR reel fallback — the reliable anonymous path when the player
        // endpoint gave nothing usable (yt-dlp likewise points at SABR).
        if (info is null || YouTubePlaybackResolver.BuildQualityOptions(info).Count == 0)
        {
            var reel = await _client.GetReelVideoInfoAsync(videoId, ct).ConfigureAwait(false);
            if (reel is not null && YouTubePlaybackResolver.BuildQualityOptions(reel).Count > 0)
                info = reel;
        }

        // web family: PO-token gated, currently unusable — absolute last resort
        if (info is null || YouTubePlaybackResolver.BuildQualityOptions(info).Count == 0)
        {
            foreach (var clientKey in new[] { "tv_embedded", "web_embedded", "web" })
            {
                var candidate = await _client.GetVideoInfoAsync(videoId, clientKey, ct).ConfigureAwait(false);
                if (candidate is null) continue;
                anyInfo ??= candidate;
                if (YouTubePlaybackResolver.BuildQualityOptions(candidate).Count > 0)
                {
                    info = candidate;
                    break;
                }
            }
            info ??= anyInfo;
        }

        return info is { HasPlayableData: true } ? info : null;
    }

    // ── SABR session (moved from the UI: loopback source + pumps) ──

    private async Task<ProviderPlaybackSession?> StartSabrAsync(YouTubeVideoInfo info, YtQualityOption quality, string? subtitlePath)
    {
        if (info.ServerAbrStreamingUrl is not { } abrUrl || info.UstreamerConfigBase64Url is not { } ustreamer)
            return null;
        var (clientName, clientVersion, osName, osVersion) = SabrClientInfoFor(info.ClientProfile);

        // RELOAD_PLAYER_RESPONSE handler: the server stops sending media until the
        // player response is re-fetched with its reload context — then the pump
        // retries the request on the refreshed session.
        async Task<(string AbrUrl, string UstreamerConfig)?> ReloadPlayerAsync(string? contextJson)
        {
            try
            {
                var fresh = await _client.GetVideoInfoAsync(info.VideoId, info.ClientProfile, reloadContextJson: contextJson).ConfigureAwait(false);
                return fresh is { HasSabr: true } ? (fresh.ServerAbrStreamingUrl!, fresh.UstreamerConfigBase64Url!) : null;
            }
            catch { return null; }
        }

        var video = new SabrClient(abrUrl, ustreamer, clientName, clientVersion, osName, osVersion,
            true, quality.SabrVideoItag, quality.SabrAudioItag, 0,
            quality.Height, quality.Bitrate, reloadPlayer: ReloadPlayerAsync, proxy: _proxy);
        var audio = new SabrClient(abrUrl, ustreamer, clientName, clientVersion, osName, osVersion,
            false, quality.SabrAudioItag, quality.SabrVideoItag, 0,
            0, quality.SabrAudioBitrate, reloadPlayer: ReloadPlayerAsync, proxy: _proxy);

        var source = new SabrStreamSource();
        source.Start();
        source.StartPumps(video, audio);
        return new SabrSession(source, quality.Label, info.IsLive, subtitlePath);
    }

    private static (string ClientName, string Version, string OsName, string OsVersion) SabrClientInfoFor(string profile) => profile switch
    {
        "android" => ("ANDROID", "21.26.364", "Android", "11"),
        "ios" => ("IOS", "21.26.4", "iPhone OS", "18.3"),
        "tv_embedded" => ("TVHTML5_SIMPLY_EMBEDDED_PLAYER", "1.0.0", "Linux", "3.2"),
        "web_embedded" => ("WEB_EMBEDDED_PLAYER", "2.20260101.01.00", "Windows", "10.0"),
        _ => ("WEB", "2.20260101.01.00", "Windows", "10.0"),
    };

    // ── helpers ──

    private void Cache(string itemId, YouTubeVideoInfo info)
    {
        lock (_gate)
        {
            _cache[itemId] = info;
            while (_cache.Count > 16)
            {
                var oldest = _cache.Keys.First();
                _cache.Remove(oldest);
            }
        }
    }

    private static T? Deserialize<T>(string payload) where T : class
    {
        try { return JsonSerializer.Deserialize<T>(payload, PayloadJson); }
        catch { return null; }
    }

    private sealed class PlainSession(string primary, string? secondary, string label, bool isLive, string? subtitlePath)
        : ProviderPlaybackSession
    {
        public string PrimaryUrl { get; } = primary;
        public string? SecondaryUrl { get; } = secondary;
        public string Label { get; } = label;
        public bool IsLive { get; } = isLive;
        public string? SubtitlePath { get; } = subtitlePath;
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    private sealed class SabrSession(SabrStreamSource source, string label, bool isLive, string? subtitlePath)
        : ProviderPlaybackSession
    {
        public string PrimaryUrl => source.VideoUrl;
        public string? SecondaryUrl => source.AudioUrl;
        public string Label { get; } = label;
        public bool IsLive { get; } = isLive;
        public string? SubtitlePath { get; } = subtitlePath;

        public async ValueTask DisposeAsync()
        {
            try { await source.DisposeAsync().ConfigureAwait(false); }
            catch { /* best effort */ }
        }
    }
}

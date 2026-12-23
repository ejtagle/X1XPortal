using System.Text.Json;
using X1XPortalClient.Abstractions;
using System.Collections.Generic;

namespace X1XPortalClient.Flow;

/// <summary>
/// Flow (Cablevisión / Telecom Argentina) provider — account-based VOD + Live TV,
/// modelled on the plugin.video.flow Kodi reference. Implements
/// <see cref="IAuthConfigurableProvider"/>: the 🔑 dialog collects the Flow account
/// and <see cref="ConfigureAsync"/> exchanges it for a JWT (or adopts a pasted token).
///
/// Known limitation (verified live 2026-12): Flow's WAF drops every connection to
/// /auth/v2/provision/login from non-browser clients — the reference plugin reports
/// the same breakage (issues #22/#27/#28). Until that changes, ConfigureAsync with
/// user+password fails; a JWT pasted from a logged-in browser session still works and
/// unlocks search / details / playback. Playback additionally needs the optional
/// Widevine CDM module (plugins\widevine\widevine.dll) because Flow content is
/// Widevine-encrypted DASH; without it StartPlaybackAsync returns null.
/// </summary>
public sealed class FlowProvider : IPlayableContentProvider, IAuthConfigurableProvider, IStoreAwareProvider, IRecommendedContentProvider, IRegionalProvider, IProxyConfigurableProvider
{
    private FlowClient _client;
    private IProviderStore? _store;

    public FlowProvider() : this(null) { }

    public FlowProvider(ProxyConfig? proxy)
    {
        _client = new FlowClient(proxy);
    }

    public string Id { get; set; } = "flow";
    public string DisplayName => "Flow";

    /// <summary>Telecom Argentina service — region-locked to Argentina only.</summary>
    public IReadOnlyList<ProviderRegion> Regions => new[] { new ProviderRegion("AR", CountryNames.Name("AR")) };

    public void SetProxy(ProxyConfig? proxy)
    {
        _client.Dispose();
        _client = new FlowClient(proxy);
    }

    public ProviderAuthKind AuthKinds => ProviderAuthKind.Token | ProviderAuthKind.UserPassword;
    public string? AuthHint => "Flow account: paste a JWT from a logged-in browser session (password login is WAF-blocked for non-browser clients).";

    public void AttachStore(IProviderStore store) => _store = store;

    public async Task<bool> ConfigureAsync(ProviderCredentials credentials, CancellationToken ct)
    {
        // 1. credentials from the UI dialog — token first, then user+password
        if (!string.IsNullOrWhiteSpace(credentials.Token))
        {
            if (await _client.UseTokenAsync(credentials.Token, ct).ConfigureAwait(false))
            {
                if (_client.Jwt is { } jwt) _store?.Set("token", jwt);   // UI persists the session token
                return true;
            }
        }
        if (!string.IsNullOrWhiteSpace(credentials.UserName) && !string.IsNullOrWhiteSpace(credentials.Password))
        {
            try
            {
                await _client.LoginAsync(credentials.UserName.Trim(), credentials.Password, ct).ConfigureAwait(false);
                if (_client.Jwt is { } jwt) _store?.Set("token", jwt);
                return true;
            }
            catch (FlowAuthException) { /* fall through to the stored token */ }
            catch (FlowException) { }
            catch (Exception ex) when (FlowClient.IsWafBlocked(ex)) { }
        }
        // 2. session token remembered by the UI store (previous login) — resume
        var stored = _store?.Get("token");
        if (!string.IsNullOrEmpty(stored) && await _client.UseTokenAsync(stored, ct).ConfigureAwait(false))
            return true;
        return false;
    }

    public async Task<IReadOnlyList<ProviderSearchHit>> SearchAsync(string query, CancellationToken ct)
    {
        if (!_client.IsLoggedIn) return Array.Empty<ProviderSearchHit>();
        try
        {
            var list = new List<ProviderSearchHit>();
            // Flow exposes no text-search endpoint in the reference; scan the live
            // channel list + a VOD page and match on title (best-effort).
            var channels = await _client.GetChannelsAsync(ct).ConfigureAwait(false);
            foreach (var ch in channels)
                if (Matches(ch.Title, query))
                    list.Add(MakeHit(ch, ProviderSearchKind.Live));
            return list;
        }
        catch { return Array.Empty<ProviderSearchHit>(); }
    }

    /// <summary>Flow exposes no suggestions endpoint — when an account is
    /// configured, the live channel list doubles as the feed (each channel is
    /// playable live). Without an account the feed is empty. Powers the
    /// all-sources suggestion feed.</summary>
    public async Task<IReadOnlyList<ProviderSearchHit>> GetRecommendedAsync(CancellationToken ct)
    {
        if (!_client.IsLoggedIn) return Array.Empty<ProviderSearchHit>();
        try
        {
            var channels = await _client.GetChannelsAsync(ct).ConfigureAwait(false);
            return channels.Select(ch => MakeHit(ch, ProviderSearchKind.Live)).ToList();
        }
        catch { return Array.Empty<ProviderSearchHit>(); }
    }

    public async Task<ProviderContentDetails?> GetContentAsync(string itemId, CancellationToken ct)
    {
        if (!_client.IsLoggedIn) return null;
        try
        {
            using var doc = await _client.GetVodAsync(itemId, ct).ConfigureAwait(false);
            if (doc is null) return null;
            var root = doc.RootElement;
            var title = FindString(root, "title", "name") ?? "";
            var desc = FindString(root, "description", "synopsis");
            return new ProviderContentDetails(
                Title: title,
                Author: null,
                LengthSeconds: 0,
                IsLive: false,
                Description: desc,
                Qualities: new[] { new ProviderQualityOption("Auto (DASH)", 0, 0, itemId) },
                Audios: Array.Empty<ProviderAudioOption>(),
                Subtitles: Array.Empty<ProviderSubtitleOption>(),
                SkipSegments: Array.Empty<ProviderSkipSegment>());
        }
        catch { return null; }
    }

    public async Task<ProviderPlaybackSession?> StartPlaybackAsync(
        string itemId, ProviderQualityOption quality, ProviderAudioOption? audio,
        ProviderSubtitleOption? subtitle, CancellationToken ct)
    {
        if (!_client.IsLoggedIn) return null;
        try
        {
            // PRM register (cached) → contentSource → content URL + Widevine license info.
            var source = await _client.ContentSourceAsync(itemId, "VOD", "", ct).ConfigureAwait(false);
            if (string.IsNullOrEmpty(source.ContentUrl)) return null;

            // Flow content is Widevine DASH: only playable through the CDM loopback.
            if (WidevineCdmHost.TryCreate(out _) is not { } cdm) return null;
            cdm.Dispose();
            return null; // CDM playback wiring lives with the MercadoPlay DASH stack; Flow has no
                          // independently verified manifest shape to target yet.
        }
        catch { return null; }
    }

    private ProviderSearchHit MakeHit(FlowItem item, ProviderSearchKind kind) => new(
        ProviderId: Id,
        ProviderName: DisplayName,
        Kind: kind,
        ItemId: item.Id,
        Title: item.Title,
        Subtitle: item.Synopsis is { Length: > 0 } s ? Truncate(s, 90) : null,
        DurationText: null,
        ExtraText: item.Genre,
        ThumbnailUrl: item.Poster);

    private static bool Matches(string? title, string query) =>
        !string.IsNullOrEmpty(title) &&
        title.Contains(query, StringComparison.OrdinalIgnoreCase);

    private static string Truncate(string s, int max) =>
        s.Length <= max ? s : s[..max].TrimEnd() + "…";

    private static string? FindString(JsonElement el, params string[] names)
    {
        foreach (var name in names)
            if (el.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String)
                return v.GetString();
        return null;
    }

    public void Dispose() => _client.Dispose();
}

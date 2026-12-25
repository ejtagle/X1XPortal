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

    public Task<IReadOnlyList<ProviderSearchHit>> SearchAsync(string query, CancellationToken ct) =>
        Task.FromResult<IReadOnlyList<ProviderSearchHit>>(Array.Empty<ProviderSearchHit>());

    public Task<IReadOnlyList<ProviderSearchHit>> GetRecommendedAsync(CancellationToken ct) =>
        Task.FromResult<IReadOnlyList<ProviderSearchHit>>(Array.Empty<ProviderSearchHit>());

    public Task<ProviderContentDetails?> GetContentAsync(string itemId, CancellationToken ct) =>
        Task.FromResult<ProviderContentDetails?>(null);

    public Task<ProviderPlaybackSession?> StartPlaybackAsync(
        string itemId, ProviderQualityOption quality, ProviderAudioOption? audio,
        ProviderSubtitleOption? subtitle, CancellationToken ct) =>
        Task.FromResult<ProviderPlaybackSession?>(null);

    public void Dispose() { }
}

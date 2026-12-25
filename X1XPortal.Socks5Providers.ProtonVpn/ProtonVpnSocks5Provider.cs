using System.Net;
using System.Text.Json;
using X1XPortalClient.Abstractions;

namespace X1XPortalClient.Socks5Plugins;

/// <summary>
/// Proton VPN as a SOCKS5 list source: its WireGuard endpoints (per country)
/// are handed to the app through <see cref="Socks5Server.WireGuardConfig"/>,
/// the same way the VPN.lat source works.
///
/// TV QR login (from the ProtonVPN android-app source):
///   • GET https://api.protonvpn.ch/auth/v4/sessions/forks
///       headers x-pm-appversion: android_tv-vpn@&lt;ver&gt;+apk, x-pm-apiversion: 4
///       → {Code:1000, Selector, UserCode}
///   • QR payload: https://account.proton.me/vpn/tv/code/{UserCode}?clientId=android_tv-vpn&amp;source=…
///   • poll GET …/auth/v4/sessions/forks/{selector} (HTTP 422 = still waiting)
///       → {UID, RefreshToken, UserID, …}
/// The fork response is stored as ProviderCredentials.Token for now; the
/// server-list/WireGuard part is being built on top of this session.
/// </summary>
public sealed class ProtonVpnSocks5Provider : ISocks5ListProvider, IAuthConfigurable, IQrLoginProvider, IProxyConfigurableProvider
{
    public string Id => "socks5-protonvpn";
    public string DisplayName => "Proton VPN (WireGuard)";
    public string? LogoUrl => null;

    private const string ApiBase = "https://api.protonvpn.ch";
    private const string AppVersion = "5.22.38.0";
    private const string AppVersionHeader = "android_tv-vpn@5.22.38.0+apk";
    private const string TvClientId = "android_tv-vpn";
    private const string QrPrefix = "https://account.proton.me/vpn/tv/code/";

    private ProxyConfig? _proxy;
    private string? _token;

    public void SetProxy(ProxyConfig? proxy) => _proxy = proxy;

    public IReadOnlyList<string> SupportedCountries => Array.Empty<string>();

    public Task<IReadOnlyList<Socks5Server>> GetServersAsync(string country, CancellationToken ct = default) =>
        Task.FromResult<IReadOnlyList<Socks5Server>>(Array.Empty<Socks5Server>());

    public Task<IReadOnlyList<Socks5Server>> GetServersAsync(CancellationToken ct = default) =>
        Task.FromResult<IReadOnlyList<Socks5Server>>(Array.Empty<Socks5Server>());

    // ── IAuthConfigurable ──

    public ProviderAuthKind AuthKinds => ProviderAuthKind.Token;
    public string? AuthHint => "Proton VPN — sign in by scanning the QR code with your phone (account.proton.me/vpn/tv/code). The VPN server list follows.";

    public Task<bool> ConfigureAsync(ProviderCredentials credentials, CancellationToken ct)
    {
        _token = string.IsNullOrWhiteSpace(credentials.Token) ? null : credentials.Token;
        return Task.FromResult(true);
    }

    // ── IQrLoginProvider ──

    private HttpClient MakeHttp()
    {
        var h = ProxySupport.CreateClient(_proxy, c =>
            c.AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate | DecompressionMethods.Brotli);
        h.DefaultRequestHeaders.UserAgent.ParseAdd($"ProtonVPN/{AppVersion} (Android 13; Google Pixel 7)");
        h.DefaultRequestHeaders.TryAddWithoutValidation("x-pm-appversion", AppVersionHeader);
        h.DefaultRequestHeaders.TryAddWithoutValidation("x-pm-apiversion", "4");
        h.DefaultRequestHeaders.Accept.ParseAdd("application/json");
        h.Timeout = TimeSpan.FromSeconds(30);
        return h;
    }

    private static string? Str(JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String
            ? v.GetString() : null;

    public async Task<QrLoginStart?> StartQrLoginAsync(CancellationToken ct)
    {
        try
        {
            using var http = MakeHttp();
            using var resp = await http.GetAsync($"{ApiBase}/auth/v4/sessions/forks", ct).ConfigureAwait(false);
            if (!resp.IsSuccessStatusCode) return null;
            using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false));
            var selector = Str(doc.RootElement, "Selector");
            var userCode = Str(doc.RootElement, "UserCode");
            if (string.IsNullOrEmpty(selector) || string.IsNullOrEmpty(userCode)) return null;
            var payload = QrPrefix + Uri.EscapeDataString(userCode) +
                          $"?clientId={TvClientId}&source=apk";
            return new QrLoginStart(
                LoginId: selector,
                Payload: payload,
                ExpiresAt: DateTimeOffset.UtcNow.AddMinutes(10),
                Instructions: "Scan this QR code with your phone and approve the sign-in on account.proton.me.",
                DisplayCode: userCode);
        }
        catch { return null; }
    }

    public async Task<QrLoginResult> PollQrLoginAsync(string loginId, CancellationToken ct)
    {
        try
        {
            using var http = MakeHttp();
            using var resp = await http.GetAsync(
                $"{ApiBase}/auth/v4/sessions/forks/{Uri.EscapeDataString(loginId)}", ct).ConfigureAwait(false);
            if (resp.StatusCode == HttpStatusCode.UnprocessableEntity) return QrLoginResult.Pending();
            if (!resp.IsSuccessStatusCode) return QrLoginResult.Failed("HTTP " + (int)resp.StatusCode);
            var raw = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            using var doc = JsonDocument.Parse(raw);
            var refresh = Str(doc.RootElement, "RefreshToken");
            if (string.IsNullOrEmpty(refresh)) return QrLoginResult.Pending();
            return QrLoginResult.Confirmed(new ProviderCredentials { Token = raw });
        }
        catch (Exception ex) { return QrLoginResult.Failed(ex.Message); }
    }

    public void Dispose() { }
}

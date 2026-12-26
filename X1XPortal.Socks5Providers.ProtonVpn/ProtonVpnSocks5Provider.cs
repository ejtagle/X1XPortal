using System.Net;
using System.Text;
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
    private string? _uid;
    private string? _refreshToken;
    private string? _accessToken;
    private DateTimeOffset _tokenExpiry = DateTimeOffset.MinValue;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly List<Logical> _logicals = new();
    private ProtonCertificateKeys? _certKeys;
    private bool _certRegistered;
    private sealed record Logical(string Country, string Name, string Id, string EntryIp, string PubKey, int Tier, int Features);

    public void SetProxy(ProxyConfig? proxy) => _proxy = proxy;

    public IReadOnlyList<string> SupportedCountries =>
        _logicals.Select(l => l.Country).Where(c => c.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).ToList();

    public async Task<IReadOnlyList<Socks5Server>> GetServersAsync(string country, CancellationToken ct = default)
    {
        var all = await GetServersAsync(ct).ConfigureAwait(false);
        return all.Where(s => string.Equals(s.Country, country, StringComparison.OrdinalIgnoreCase)).ToList();
    }

    public async Task<IReadOnlyList<Socks5Server>> GetServersAsync(CancellationToken ct = default)
    {
        try
        {
            if (!await FetchLogicalServersAsync(ct).ConfigureAwait(false)) return Array.Empty<Socks5Server>();
            if (!await EnsureCertificateAsync(ct).ConfigureAwait(false) || _certKeys is null)
                return Array.Empty<Socks5Server>();
            var priv = ProtonWireGuard.ToX25519PrivateKeyBase64(_certKeys.PrivateKeyPem);
            var list = new List<Socks5Server>();
            foreach (var l in _logicals)
            {
                var cfg = ProtonWireGuard.BuildConfig(priv, l.Name, l.PubKey, l.EntryIp);
                list.Add(new Socks5Server
                {
                    Host = l.Name, Port = 51820, Country = l.Country, Source = "protonvpn", WireGuardConfig = cfg,
                });
            }
            return list;
        }
        catch { return Array.Empty<Socks5Server>(); }
    }

    // ── IAuthConfigurable ──

    public ProviderAuthKind AuthKinds => ProviderAuthKind.Token;
    public string? AuthHint => "Proton VPN — sign in by scanning the QR code with your phone (account.proton.me/vpn/tv/code). The VPN server list follows.";

    public Task<bool> ConfigureAsync(ProviderCredentials credentials, CancellationToken ct)
    {
        _token = string.IsNullOrWhiteSpace(credentials.Token) ? null : credentials.Token;
        _uid = _refreshToken = _accessToken = null;
        _tokenExpiry = DateTimeOffset.MinValue;
        _logicals.Clear();
        _certKeys = null;
        _certRegistered = false;
        if (_token is null) return Task.FromResult(false);
        try
        {
            using var d = JsonDocument.Parse(_token);
            _uid = Str(d.RootElement, "UID");
            _refreshToken = Str(d.RootElement, "RefreshToken");
            return Task.FromResult(!string.IsNullOrEmpty(_uid) && !string.IsNullOrEmpty(_refreshToken));
        }
        catch { return Task.FromResult(false); }
    }

    // Refresh token (auth/v4/refresh) → access token, then /vpn/v2/logicals.

    private async Task<bool> EnsureAccessTokenAsync(CancellationToken ct)
    {
        if (!string.IsNullOrEmpty(_accessToken) && DateTimeOffset.UtcNow < _tokenExpiry) return true;
        if (string.IsNullOrEmpty(_uid) || string.IsNullOrEmpty(_refreshToken)) return false;
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (!string.IsNullOrEmpty(_accessToken) && DateTimeOffset.UtcNow < _tokenExpiry) return true;
            using var http = MakeHttp();
            var body = JsonSerializer.Serialize(new Dictionary<string, object?>
            {
                ["UID"] = _uid, ["RefreshToken"] = _refreshToken, ["ResponseType"] = "token",
                ["GrantType"] = "refresh_token", ["RedirectURI"] = "https://proton.me",
            });
            using var req = new HttpRequestMessage(HttpMethod.Post, $"{ApiBase}/auth/v4/refresh")
            {
                Content = new StringContent(body, Encoding.UTF8, "application/json"),
            };
            req.Headers.TryAddWithoutValidation("x-pm-uid", _uid);
            using var resp = await http.SendAsync(req, ct).ConfigureAwait(false);
            if (!resp.IsSuccessStatusCode) return false;
            using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false));
            var at = Str(doc.RootElement, "AccessToken");
            if (string.IsNullOrEmpty(at)) return false;
            _accessToken = at;
            var rt = Str(doc.RootElement, "RefreshToken");
            if (!string.IsNullOrEmpty(rt)) _refreshToken = rt;
            var secs = doc.RootElement.TryGetProperty("ExpiresIn", out var ev) && ev.TryGetInt32(out var e) ? e : 3600;
            _tokenExpiry = DateTimeOffset.UtcNow.AddSeconds(Math.Max(60, secs - 120));
            return true;
        }
        catch { return false; }
        finally { _gate.Release(); }
    }

    private async Task<bool> FetchLogicalServersAsync(CancellationToken ct)
    {
        if (_logicals.Count > 0) return true;
        if (!await EnsureAccessTokenAsync(ct).ConfigureAwait(false)) return false;
        using var http = MakeHttp();
        using var req = new HttpRequestMessage(HttpMethod.Get, $"{ApiBase}/vpn/v2/logicals");
        req.Headers.TryAddWithoutValidation("Authorization", "Bearer " + _accessToken);
        req.Headers.TryAddWithoutValidation("x-pm-uid", _uid);
        using var resp = await http.SendAsync(req, ct).ConfigureAwait(false);
        if (!resp.IsSuccessStatusCode) return false;
        using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false));
        if (!doc.RootElement.TryGetProperty("LogicalServers", out var list) || list.ValueKind != JsonValueKind.Array)
            return false;
        foreach (var s in list.EnumerateArray())
        {
            var name = Str(s, "Name") ?? "";
            var id = Str(s, "ID") ?? "";
            var country = Str(s, "ExitCountry") ?? "";
            int tier = s.TryGetProperty("Tier", out var tv) && tv.TryGetInt32(out var t) ? t : 0;
            int features = s.TryGetProperty("Features", out var fv) && fv.TryGetInt32(out var f) ? f : 0;
            if (!s.TryGetProperty("Servers", out var servers) || servers.ValueKind != JsonValueKind.Array) continue;
            foreach (var sv in servers.EnumerateArray())
            {
                var ip = Str(sv, "EntryIP");
                var pk = Str(sv, "X25519PublicKey");
                if (string.IsNullOrEmpty(ip) || string.IsNullOrEmpty(pk)) continue;
                _logicals.Add(new Logical(country, name, id, ip, pk, tier, features));
                break;
            }
        }
        return _logicals.Count > 0;
    }

    /// <summary>POST /vpn/v1/certificate with the generated Ed25519 public key
    /// (Mode session, ClientPublicKeyMode EC). Tries the PEM body then the full PEM.
    /// The response Certificate is not otherwise needed — the WireGuard key is
    /// derived locally from our private key.</summary>
    private async Task<bool> EnsureCertificateAsync(CancellationToken ct)
    {
        if (_certRegistered && _certKeys is not null) return true;
        if (!await EnsureAccessTokenAsync(ct).ConfigureAwait(false)) return false;
        _certKeys ??= ProtonCertificate.Generate();
        foreach (var clientKey in new[] { _certKeys.PublicKeyBase64, _certKeys.PublicKeyPem })
        {
            using var http = MakeHttp();
            var body = JsonSerializer.Serialize(new Dictionary<string, object?>
            {
                ["ClientPublicKey"] = clientKey,
                ["ClientPublicKeyMode"] = "EC",
                ["DeviceName"] = "Android TV",
                ["Mode"] = "session",
                ["Features"] = Array.Empty<string>(),
            });
            using var req = new HttpRequestMessage(HttpMethod.Post, $"{ApiBase}/vpn/v1/certificate")
            {
                Content = new StringContent(body, Encoding.UTF8, "application/json"),
            };
            req.Headers.TryAddWithoutValidation("Authorization", "Bearer " + _accessToken);
            req.Headers.TryAddWithoutValidation("x-pm-uid", _uid);
            using var resp = await http.SendAsync(req, ct).ConfigureAwait(false);
            if (resp.IsSuccessStatusCode)
            {
                _certRegistered = true;
                return true;
            }
        }
        return false;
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

    /// <summary>TV QR payload: the account.proton.me sign-in URL for a fork
    /// user code (scanned by the phone, or entered at the same URL).</summary>
    public static string BuildQrPayload(string userCode) =>
        QrPrefix + Uri.EscapeDataString(userCode) + $"?clientId={TvClientId}&source=apk";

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
            return new QrLoginStart(
                LoginId: selector,
                Payload: BuildQrPayload(userCode),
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

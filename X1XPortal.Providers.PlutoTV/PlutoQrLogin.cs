using System.Net;
using System.Text;
using System.Text.Json;
using X1XPortalClient.Abstractions;

namespace X1XPortalClient.PlutoTV;

/// <summary>
/// Pluto TV Android TV activation-code QR login (reverse-engineered from the
/// Viacom auth suite in the APK):
///   1. POST https://auth.mtvnservices-q.mtvi.com/accessToken?clientId=…&amp;countryCode=…
///        → {applicationAccessToken, deviceRefreshToken}   (Bearer for the next calls)
///   2. POST …/access/activationCode?countryCode=…&amp;clientId=…  (Bearer)
///        body {secondScreenEntryPoint:"viacomAccountSignIn", mvpdCode:null}
///        → {activationCode, activationUrl, activationQrCodeUrl}
///        The QR content is activationUrl + "?activationCode=" + activationCode.
///   3. GET …/access/activationCode/{code}?countryCode=…&amp;clientId=…  (Bearer)
///        → {signInStatus:"notStarted"|"started"|"succeeded"|"failed"|"cancelled"}
///      On "succeeded" a fresh accessToken is requested (now bound to the account).
/// </summary>
public sealed class PlutoQrLogin : IDisposable
{
    public sealed record StartInfo(string ActivationCode, string Payload, int ExpiresSeconds);

    public const string DefaultCountryCode = "us";
    private const string AuthBase = "https://auth.mtvnservices-q.mtvi.com";
    private const string ClientId = "paramount-plus-androidtv";
    private const string EntryPoint = "viacomAccountSignIn";

    private readonly HttpClient _http;
    private string _countryCode = DefaultCountryCode;
    private string _accessToken = "";
    private string _deviceRefreshToken = "";
    private string _activationCode = "";

    public PlutoQrLogin(ProxyConfig? proxy)
    {
        _http = ProxySupport.CreateClient(proxy, h =>
            h.AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate | DecompressionMethods.Brotli);
        _http.DefaultRequestHeaders.UserAgent.ParseAdd("okhttp/4.12.0");
        _http.DefaultRequestHeaders.Accept.ParseAdd("application/json; version=1");
    }

    private static string? Str(JsonElement e, string n) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(n, out var v) && v.ValueKind == JsonValueKind.String
            ? v.GetString() : null;

    private async Task<(string Access, string Refresh)?> RequestAccessTokenAsync(CancellationToken ct)
    {
        using var req = new HttpRequestMessage(HttpMethod.Post,
            $"{AuthBase}/accessToken?clientId={ClientId}&countryCode={_countryCode}");
        req.Content = new StringContent("{}", Encoding.UTF8, "application/json");
        using var resp = await _http.SendAsync(req, ct).ConfigureAwait(false);
        if (!resp.IsSuccessStatusCode) return null;
        using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false));
        var access = Str(doc.RootElement, "applicationAccessToken");
        var refresh = Str(doc.RootElement, "deviceRefreshToken") ?? "";
        if (string.IsNullOrEmpty(access)) return null;
        return (access, refresh);
    }

    public async Task<StartInfo?> StartAsync(CancellationToken ct)
    {
        try
        {
            var tok = await RequestAccessTokenAsync(ct).ConfigureAwait(false);
            if (tok is null) return null;
            _accessToken = tok.Value.Access;
            _deviceRefreshToken = tok.Value.Refresh;

            using var req = new HttpRequestMessage(HttpMethod.Post,
                $"{AuthBase}/access/activationCode?countryCode={_countryCode}&clientId={ClientId}");
            req.Content = new StringContent(
                JsonSerializer.Serialize(new Dictionary<string, object?>
                {
                    ["secondScreenEntryPoint"] = EntryPoint,
                    ["mvpdCode"] = null,
                }), Encoding.UTF8, "application/json");
            req.Headers.TryAddWithoutValidation("Authorization", "Bearer " + _accessToken);
            using var resp = await _http.SendAsync(req, ct).ConfigureAwait(false);
            if (!resp.IsSuccessStatusCode) return null;
            using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false));
            var root = doc.RootElement;
            var code = Str(root, "activationCode");
            var url = Str(root, "activationUrl");
            if (string.IsNullOrEmpty(code) || string.IsNullOrEmpty(url)) return null;
            _activationCode = code;
            return new StartInfo(code, url + "?activationCode=" + code, 900);
        }
        catch { return null; }
    }

    public async Task<QrLoginResult> PollAsync(CancellationToken ct)
    {
        try
        {
            if (_activationCode.Length == 0 || _accessToken.Length == 0) return QrLoginResult.Failed("QR login not started");
            var url = $"{AuthBase}/access/activationCode/{Uri.EscapeDataString(_activationCode)}" +
                      $"?countryCode={_countryCode}&clientId={ClientId}";
            using var req = new HttpRequestMessage(HttpMethod.Get, url);
            req.Headers.TryAddWithoutValidation("Authorization", "Bearer " + _accessToken);
            using var resp = await _http.SendAsync(req, ct).ConfigureAwait(false);
            if (!resp.IsSuccessStatusCode) return QrLoginResult.Failed("status HTTP " + (int)resp.StatusCode);
            using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false));
            var root = doc.RootElement;
            var status = Str(root, "signInStatus") ?? Str(root, "status") ?? "";
            switch (status)
            {
                case "succeeded":
                    {
                        var fresh = await RequestAccessTokenAsync(ct).ConfigureAwait(false);
                        var token = JsonSerializer.Serialize(new Dictionary<string, object?>
                        {
                            ["applicationAccessToken"] = fresh?.Access ?? _accessToken,
                            ["deviceRefreshToken"] = fresh?.Refresh ?? _deviceRefreshToken,
                        });
                        return QrLoginResult.Confirmed(new ProviderCredentials { Token = token });
                    }
                case "failed": return QrLoginResult.Failed("activation failed");
                case "cancelled": return QrLoginResult.Failed("activation cancelled");
                default: return QrLoginResult.Pending();
            }
        }
        catch (Exception ex) { return QrLoginResult.Failed(ex.Message); }
    }

    public void Dispose() => _http.Dispose();
}

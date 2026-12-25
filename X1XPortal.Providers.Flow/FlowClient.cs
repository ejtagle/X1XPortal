using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using X1XPortalClient.Abstractions;

namespace X1XPortalClient.Flow;

/// <summary>One account-authenticated session against the Flow web API.</summary>
public sealed record FlowLogin(
    string Jwt,
    string? RefreshToken,
    IReadOnlyList<FlowAccount> Accounts);

/// <summary>One Flow subscription account (the login response can carry several).</summary>
public sealed record FlowAccount(string Id, string? Name, string? Email);

/// <summary>PRM registration result: the token used as Bearer for PRM calls.</summary>
public sealed record FlowPrm(string TokenForPrm);

/// <summary>One playable source returned by the PRM contentSource call.</summary>
public sealed record FlowContentSource(
    string ContentUrl,
    string? LicenseUrl,
    string? DrmToken);

/// <summary>One Flow catalogue item (VOD / channel / series / schedule).</summary>
public sealed record FlowItem(
    string Id, string Title, string? Synopsis, string? Type,
    int Year, string? Genre, string? Poster);

/// <summary>
/// Flow (Cablevisión / Telecom, Argentina) web API client — modelled on the
/// plugin.video.flow Kodi reference (mariano-git/plugin.video.flow), reverse
/// engineering its ApiData defaults, auth/PRM/content/PRM endpoints and the
/// Widevine license-key construction.
///
/// Servers (settings.xml defaults):
///   MAIN   https://web.flow.com.ar        (API)
///   IMAGES https://static.flow.com.ar     (artwork)
///   APP    https://web.app.flow.com.ar    (web player origin/referer)
///
/// Auth flow (reference flow/client/authclient.py + flow/api/auth.py):
///   POST {MAIN}/auth/v2/provision/login  body LoginData
///     → LoginModel { jwt, accounts, … }
///   NOTE: this endpoint is fronted by Flow's WAF, which drops connections from
///   non-browser clients (the reference plugin reports the same breakage in
///   issues #22/#27/#28). ConfigureAsync accepts a pasted JWT as a fallback.
///
/// PRM (flow/api/prm.py):
///   POST {MAIN}/prm/v1/register (JWT Bearer) → { tokenForPRM }
///   GET  {MAIN}/prm/v1/contentSource?id=&type=&drmId= (PRM Bearer)
///     → { contentUrl, drm: { url, token } }
///
/// Content (flow/api/content.py, JWT Bearer):
///   GET  {MAIN}/api/v1/content/channels
///   GET  {MAIN}/api/v1/content/serie?id=
///   GET  {MAIN}/api/v1/content?type=vod&id=
///   GET  {MAIN}/api/v1/dynamic/all?deviceType=Web%20Client&token=&lt;jwt&gt;
///
/// Mandatory headers on every call (mandatoryheadersfilter.py):
///   referer/origin = MAIN, x-request-id = web-{version}-{deviceId}-{uuid8}
/// </summary>
public sealed class FlowClient : IDisposable
{
    private const string Main = "https://web.flow.com.ar";
    private const string App = "https://web.app.flow.com.ar";
    private const string Version = "3.78.1";
    private const string Type = "CVA";
    private const string DeviceName = "KODI";
    private const string DeviceType = "WEB";
    private const string DevicePlatform = "WINDOWS";
    private const string DeviceModel = "PC";
    private const string Company = "flow";
    private const string UserAgent =
        "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/122.0.0.0 Safari/537.36";

    private readonly HttpClient Http;

    private readonly string _deviceId = Guid.NewGuid().ToString("N")[..16];
    private string? _jwt;
    private string? _prmToken;

    public FlowClient() : this(null) { }

    public FlowClient(ProxyConfig? proxy)
    {
        // PooledConnectionLifetime is a SocketsHttpHandler setting; the shared
        // bridge handler cannot expose it, so only the handler-valid settings
        // are applied here.
        Http = ProxySupport.CreateClient(proxy, h =>
        {
            h.AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate | DecompressionMethods.Brotli;
        });
        Http.DefaultRequestHeaders.UserAgent.ParseAdd(UserAgent);
        Http.DefaultRequestHeaders.Accept.ParseAdd("application/json");
    }

    public bool IsLoggedIn => !string.IsNullOrEmpty(_jwt);
    public string? Jwt => _jwt;

    /// <summary>True when the exception looks like the WAF dropping the
    /// provision/login call (connection closed before any HTTP answer).</summary>
    public static bool IsWafBlocked(Exception ex) =>
        ex is HttpRequestException or TaskCanceledException
        or System.IO.IOException or SocketException;

    // ---------------------------------------------------------------- login

    /// <summary>Exchange account credentials for a JWT (reference AuthClient.login).</summary>
    public async Task<FlowLogin> LoginAsync(string accountId, string password, CancellationToken ct)
    {
        var body = new Dictionary<string, object>
        {
            ["accountId"] = accountId,
            ["password"] = password,
            ["deviceName"] = DeviceName,
            ["deviceType"] = DeviceType,
            ["devicePlatform"] = DevicePlatform,
            ["clientCasId"] = Guid.NewGuid().ToString("N"),
            ["version"] = Version,
            ["type"] = Type,
            ["deviceModel"] = DeviceModel,
            ["company"] = Company,
        };
        using var resp = await PostJsonAsync($"{Main}/auth/v2/provision/login", body, bearer: null, ct).ConfigureAwait(false);
        var doc = Parse(resp);
        var jwt = FindString(doc.RootElement, "jwt", "accessToken", "access_token", "token")
            ?? throw new FlowAuthException("la respuesta de login no incluyó el token (jwt)");
        _jwt = jwt;

        var refresh = FindString(doc.RootElement, "refreshToken", "refresh_token");
        var accounts = new List<FlowAccount>();
        if (doc.RootElement.TryGetProperty("accounts", out var accs) && accs.ValueKind == JsonValueKind.Array)
            foreach (var a in accs.EnumerateArray())
                accounts.Add(new FlowAccount(
                    FindString(a, "id", "accountId", "username") ?? "",
                    FindString(a, "name", "accountName", "firstName"),
                    FindString(a, "email", "mail")));
        return new FlowLogin(jwt, refresh, accounts);
    }

    /// <summary>Adopt a pasted JWT (fallback when the WAF blocks provision/login).</summary>
    public Task<bool> UseTokenAsync(string token, CancellationToken ct)
    {
        token = token.Trim();
        if (string.IsNullOrEmpty(token)) return Task.FromResult(false);
        _jwt = token;
        return Task.FromResult(true);
    }

    // ---------------------------------------------------------------- PRM

    /// <summary>Register this device with PRM and cache the PRM token (reference PrmClient.registerForPrm).</summary>
    public async Task<FlowPrm> RegisterForPrmAsync(CancellationToken ct)
    {
        var body = new Dictionary<string, object>
        {
            ["deviceBrand"] = "",
            ["deviceModel"] = DeviceModel,
            ["deviceType"] = DeviceType,
            ["playerType"] = "VISUAL_ON",
            ["networkType"] = "BROADBAND",
        };
        using var resp = await PostJsonAsync($"{Main}/prm/v1/register", body, BearerJwt(), ct).ConfigureAwait(false);
        var doc = Parse(resp);
        var token = FindString(doc.RootElement, "tokenForPRM", "token", "prmToken")
            ?? throw new FlowException("PRM register no devolvió tokenForPRM");
        _prmToken = token;
        return new FlowPrm(token);
    }

    /// <summary>Resolve one playable source (reference PlayEndpoint.getContentSource).</summary>
    public async Task<FlowContentSource> ContentSourceAsync(string sourceId, string sourceType, string drmId, CancellationToken ct)
    {
        if (string.IsNullOrEmpty(_prmToken)) await RegisterForPrmAsync(ct).ConfigureAwait(false);
        var url = $"{Main}/prm/v1/contentSource?id={Uri.EscapeDataString(sourceId)}" +
                  $"&type={Uri.EscapeDataString(sourceType)}&drmId={Uri.EscapeDataString(drmId)}";
        using var resp = await SendAsync(HttpMethod.Get, url, BearerPrm(), ct).ConfigureAwait(false);
        var doc = Parse(resp);
        var contentUrl = FindString(doc.RootElement, "contentUrl", "url")
            ?? throw new FlowException("contentSource no devolvió contentUrl");
        if (contentUrl.StartsWith("http://", StringComparison.OrdinalIgnoreCase))
            contentUrl = "https://" + contentUrl[7..];
        var licenseUrl = FindString(doc.RootElement, "url");
        var drmToken = FindString(doc.RootElement, "token");
        return new FlowContentSource(contentUrl, licenseUrl, drmToken);
    }

    /// <summary>Build the inputstream.adaptive Widevine license-key string the
    /// reference play endpoint hands to Kodi (drmheadersbuilder.py):
    /// url|accept=*/*&origin=…&referer=…&authorization=Bearer {jwt}&content-type=…&drm-token=…|R{SSM}|</summary>
    public string BuildLicenseKey(FlowContentSource source)
    {
        var token = (source.DrmToken ?? "").Replace("+", "%2B").Replace("=", "%3D");
        var headers = "accept=*/*" +
            $"&origin={App}" +
            $"&referer={App}" +
            $"&authorization=Bearer {_jwt}" +
            "&content-type=application/octet-stream" +
            $"&drm-token={token}";
        return $"{source.LicenseUrl}|{headers}|R{{SSM}}|";
    }

    // ------------------------------------------------------------ content

    /// <summary>Live channels (reference ContentClient.getChannels).</summary>
    public async Task<List<FlowItem>> GetChannelsAsync(CancellationToken ct)
    {
        using var resp = await SendAsync(HttpMethod.Get, $"{Main}/api/v1/content/channels", BearerJwt(), ct).ConfigureAwait(false);
        var doc = Parse(resp);
        return ParseItems(doc.RootElement);
    }

    /// <summary>One VOD item (reference comment: content?type=vod&id=…).</summary>
    public async Task<JsonDocument?> GetVodAsync(string id, CancellationToken ct)
    {
        using var resp = await SendAsync(HttpMethod.Get, $"{Main}/api/v1/content?type=vod&id={Uri.EscapeDataString(id)}", BearerJwt(), ct).ConfigureAwait(false);
        return Parse(resp);
    }

    /// <summary>One series (reference ContentApi.getVODSerie).</summary>
    public async Task<JsonDocument?> GetSerieAsync(string id, CancellationToken ct)
    {
        using var resp = await SendAsync(HttpMethod.Get, $"{Main}/api/v1/content/serie?id={Uri.EscapeDataString(id)}", BearerJwt(), ct).ConfigureAwait(false);
        return Parse(resp);
    }

    /// <summary>Dynamic catalogue root (reference DynamicClient.getDynamicAll).</summary>
    public async Task<JsonDocument?> DynamicAllAsync(CancellationToken ct)
    {
        var url = $"{Main}/api/v1/dynamic/all?deviceType={Uri.EscapeDataString("Web Client")}&token={Uri.EscapeDataString(_jwt ?? "")}";
        using var resp = await SendAsync(HttpMethod.Get, url, BearerJwt(), ct).ConfigureAwait(false);
        return Parse(resp);
    }

    // ------------------------------------------------- media downloads (CDM)

    /// <summary>Download raw bytes (segments / manifests / inits).</summary>
    public async Task<byte[]> DownloadAsync(string url, CancellationToken ct)
    {
        using var resp = await SendAsync(HttpMethod.Get, url, null, ct).ConfigureAwait(false);
        return await resp.Content.ReadAsByteArrayAsync(ct).ConfigureAwait(false);
    }

    /// <summary>Download a DASH manifest as text (no auth: CDN URLs are token-signed).</summary>
    public async Task<string> DownloadManifestAsync(string url, CancellationToken ct)
    {
        using var msg = new HttpRequestMessage(HttpMethod.Get, url);
        msg.Headers.Referrer = new Uri(Main + "/");
        msg.Headers.Add("Origin", Main);
        using var resp = await Http.SendAsync(msg, ct).ConfigureAwait(false);
        if (!resp.IsSuccessStatusCode)
            throw new FlowException($"HTTP {(int)resp.StatusCode} al bajar el manifiesto");
        return await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
    }

    /// <summary>Parse the video representation heights (p) from a DASH MPD,
    /// descending and de-duplicated. Empty when none are found.</summary>
    public async Task<IReadOnlyList<int>> GetManifestHeightsAsync(string manifestUrl, CancellationToken ct)
    {
        try
        {
            var mpd = await DownloadManifestAsync(manifestUrl, ct).ConfigureAwait(false);
            var heights = new SortedSet<int>();
            foreach (System.Text.RegularExpressions.Match m in System.Text.RegularExpressions.Regex.Matches(mpd, "<Representation[^>]*height=\"(\\d+)\""))
                if (int.TryParse(m.Groups[1].Value, out var h) && h > 0) heights.Add(h);
            return heights.OrderByDescending(x => x).ToList();
        }
        catch { return Array.Empty<int>(); }
    }

    /// <summary>POST a Widevine challenge to the license server, returning the license blob.</summary>
    public async Task<byte[]?> FetchLicenseAsync(string url, IReadOnlyDictionary<string, string> headers, byte[] challenge, CancellationToken ct)
    {
        using var msg = new HttpRequestMessage(HttpMethod.Post, url)
        {
            Content = new ByteArrayContent(challenge),
        };
        msg.Content.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
        foreach (var (k, v) in headers)
            try { msg.Headers.TryAddWithoutValidation(k, v); } catch { }
        using var resp = await Http.SendAsync(msg, ct).ConfigureAwait(false);
        if (!resp.IsSuccessStatusCode) return null;
        return await resp.Content.ReadAsByteArrayAsync(ct).ConfigureAwait(false);
    }

    // ------------------------------------------------------------ helpers

    private string? BearerJwt() => string.IsNullOrEmpty(_jwt) ? null : $"Bearer {_jwt}";
    private string? BearerPrm() => string.IsNullOrEmpty(_prmToken) ? null : $"Bearer {_prmToken}";

    private async Task<HttpResponseMessage> PostJsonAsync(string url, object body, string? bearer, CancellationToken ct)
    {
        using var msg = new HttpRequestMessage(HttpMethod.Post, url)
        {
            Content = new StringContent(JsonSerializer.Serialize(body), Encoding.UTF8, "application/json"),
        };
        return await SendCoreAsync(msg, bearer, ct).ConfigureAwait(false);
    }

    private async Task<HttpResponseMessage> SendAsync(HttpMethod method, string url, string? bearer, CancellationToken ct)
    {
        using var msg = new HttpRequestMessage(method, url);
        return await SendCoreAsync(msg, bearer, ct).ConfigureAwait(false);
    }

    private async Task<HttpResponseMessage> SendCoreAsync(HttpRequestMessage msg, string? bearer, CancellationToken ct)
    {
        msg.Headers.Referrer = new Uri(Main + "/");
        msg.Headers.Add("Origin", Main);
        msg.Headers.Add("x-request-id", $"web-{Version}-{_deviceId}-{Guid.NewGuid().ToString("N")[..8]}");
        if (bearer is not null) msg.Headers.Authorization = AuthenticationHeaderValue.Parse(bearer);

        using var resp = await Http.SendAsync(msg, ct).ConfigureAwait(false);
        if (!resp.IsSuccessStatusCode)
            throw new FlowException($"HTTP {(int)resp.StatusCode} en {msg.RequestUri?.AbsolutePath}: {await SafeTextAsync(resp, ct).ConfigureAwait(false)}");
        return resp;
    }

    private static async Task<string> SafeTextAsync(HttpResponseMessage resp, CancellationToken ct)
    {
        try { var t = await resp.Content.ReadAsStringAsync().ConfigureAwait(false); return t.Length > 200 ? t[..200] : t; }
        catch { return ""; }
    }

    private static JsonDocument Parse(HttpResponseMessage resp)
    {
        var text = resp.Content.ReadAsStringAsync().GetAwaiter().GetResult();
        try { return JsonDocument.Parse(text); }
        catch { throw new FlowException("respuesta no-JSON del servidor"); }
    }

    private static string? FindString(JsonElement el, params string[] names)
    {
        foreach (var name in names)
            if (el.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String)
                return v.GetString();
        return null;
    }

    private static List<FlowItem> ParseItems(JsonElement root)
    {
        var list = new List<FlowItem>();
        JsonElement arr;
        if (root.ValueKind == JsonValueKind.Array) arr = root;
        else if (root.TryGetProperty("content", out var c) && c.ValueKind == JsonValueKind.Array) arr = c;
        else if (root.TryGetProperty("items", out var i) && i.ValueKind == JsonValueKind.Array) arr = i;
        else if (root.TryGetProperty("data", out var d) && d.ValueKind == JsonValueKind.Array) arr = d;
        else return list;

        foreach (var el in arr.EnumerateArray())
        {
            var id = FindString(el, "id", "contentId", "sourceId") ?? "";
            var title = FindString(el, "title", "name", "label") ?? "";
            if (string.IsNullOrEmpty(id) && string.IsNullOrEmpty(title)) continue;
            list.Add(new FlowItem(
                id, title,
                FindString(el, "description", "synopsis", "shortDescription"),
                FindString(el, "type", "contentType", "sourceType"),
                0,
                FindString(el, "genre", "genres"),
                FindString(el, "imageUrl", "poster", "image", "thumbnail")));
        }
        return list;
    }

    public void Dispose() { }
}

/// <summary>Flow API error (HTTP failure / unexpected payload).</summary>
public sealed class FlowException : Exception
{
    public FlowException(string message) : base(message) { }
}

/// <summary>Login failed because Flow's WAF dropped the connection.</summary>
public sealed class FlowAuthException : Exception
{
    public FlowAuthException(string message) : base(message) { }
}

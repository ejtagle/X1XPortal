using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using X1XPortalClient.Abstractions;

namespace X1XPortalClient.PrimeVideo;

/// <summary>
/// Amazon Prime Video (Android TV "livingroom") provider — first slice:
/// the QR / device-code sign-in, reverse-engineered from the app and verified
/// live against Amazon's API.
///
/// Flow (same as the TV app's "Dos formas de iniciar sesión" screen):
///   1. POST https://api.amazon.com/auth/create/codepair  {"code_data": device}
///      → {public_code, private_code, polling_interval_in_seconds, expires_in}
///      The QR is https://app.primevideo.com/mytv?r=web&amp;code=&lt;public_code&gt;
///      (and the on-screen code is public_code).
///   2. Poll POST https://api.amazon.com/auth/register
///      {"auth_data":{"code_pair":<the whole codepair response>},
///       "registration_data":device,
///       "requested_token_type":["bearer"],
///       "requested_extensions":["device_info","customer_info"]}
///      → HTTP 401 {"response":{"error":{"code":"Unauthorized"}}} while pending,
///      → 200 {"response":{"success":{"tokens":{"bearer":{access_token, refresh_token,…}}}}}
///      after the user enters the code / scans the QR.
///   3. The bearer token is the Prime Video device token used for the catalog
///      APIs (GetVodPlaybackResources etc.) — next slices.
///
/// Catalog / playback methods are placeholders for now.
/// </summary>
public sealed class PrimeVideoProvider : IPlayableContentProvider, IRecommendedContentProvider,
    IRegionalProvider, IProxyConfigurableProvider, IAuthConfigurableProvider, IQrLoginProvider
{
    public string Id => "primevideo";
    public string DisplayName => "Prime Video";

    public IReadOnlyList<ProviderRegion> Regions { get; } = new[]
    {
        "US", "GB", "DE", "FR", "ES", "IT", "JP", "AU", "CA", "MX", "BR", "AR", "CO", "CL", "PE",
    }.Select(c => new ProviderRegion(c, CountryNames.Name(c))).ToList();

    private const string CodePairUrl = "https://api.amazon.com/auth/create/codepair";
    private const string RegisterUrl = "https://api.amazon.com/auth/register";

    private ProxyConfig? _proxy;
    private string? _tokenJson;
    private string _bearer = "";
    private string? _refreshToken;
    private string? _actorToken;
    private const string DeviceId = "95047855cf573479341d134104cfa312"; // Device.device_serial

    public void SetProxy(ProxyConfig? proxy) => _proxy = proxy;

    private HttpClient MakeHttp()
    {
        var h = ProxySupport.CreateClient(_proxy, c =>
            c.AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate | DecompressionMethods.Brotli);
        // The Unshackle AMZN device profile (Android TV "AIV" app on Android 9).
        h.DefaultRequestHeaders.UserAgent.ParseAdd("Dalvik/2.1.0 (Linux; U; Android 9; WV_ELPTK514KT22_541264 Build/PPR1.180610.011)");
        h.DefaultRequestHeaders.TryAddWithoutValidation("Accept-Language", "en-US");
        h.Timeout = TimeSpan.FromSeconds(40);
        return h;
    }

    /// <summary>The "registration_data" device block the Android TV app sends
    /// with the code-pair request (fields from the Unshackle AMZN reference).</summary>
    private static Dictionary<string, object?> Device => new()
    {
        ["manufacturer"] = "WV",
        ["device_chipset"] = "MediaTek",
        ["domain"] = "Device",
        ["app_name"] = "AIV",
        ["os_name"] = "Android",
        ["app_version"] = "3.19.5",
        ["device_model"] = "WV_ELPTK514KT22_541264",
        ["os_version"] = "9",
        ["device_serial"] = "95047855cf573479341d134104cfa312",
        ["device_type"] = "A2SNKIF736WF4T",
        ["device_name"] = "Zos Android TV",
        ["software_version"] = "248",
        ["firmware"] = "Android 9",
        ["firmware_version"] = "9.0 | Android | TV | armeabi-v7a | CE CDM 14.0.0",
        ["user_agent"] = "Dalvik/2.1.0 (Linux; U; Android 9; WV_ELPTK514KT22_541264 Build/PPR1.180610.011)",
    };

    // ── IAuthConfigurableProvider ──

    public ProviderAuthKind AuthKinds => ProviderAuthKind.Token;
    public string? AuthHint => "Prime Video — sign in with the QR code (app.primevideo.com/mytv, or enter the code at PrimeVideo.com/mytv).";

    public Task<bool> ConfigureAsync(ProviderCredentials credentials, CancellationToken ct)
    {
        _tokenJson = string.IsNullOrWhiteSpace(credentials.Token) ? null : credentials.Token;
        _bearer = "";
        _refreshToken = null;
        _actorToken = null;
        if (_tokenJson is not null)
        {
            try
            {
                using var doc = JsonDocument.Parse(_tokenJson);
                if (doc.RootElement.ValueKind == JsonValueKind.Object)
                {
                    if (doc.RootElement.TryGetProperty("access_token", out var at) && at.ValueKind == JsonValueKind.String)
                        _bearer = at.GetString() ?? "";
                    else if (doc.RootElement.TryGetProperty("bearer", out var b) && b.ValueKind == JsonValueKind.String)
                        _bearer = b.GetString() ?? "";
                    if (doc.RootElement.TryGetProperty("refresh_token", out var rt) && rt.ValueKind == JsonValueKind.String)
                        _refreshToken = rt.GetString();
                }
            }
            catch { _bearer = ""; _refreshToken = null; }
        }
        return Task.FromResult(true);
    }

    // ── Authenticated playback resources (PrimePlaybackClient) ──
    // profile → actor token → playback envelope → manifest urlSets.
    // Returns null when not signed in or any step fails (anonymous fallback).

    private async Task<string?> EnsureActorTokenAsync(CancellationToken ct)
    {
        if (!string.IsNullOrEmpty(_actorToken)) return _actorToken;
        if (string.IsNullOrEmpty(_bearer) || string.IsNullOrEmpty(_refreshToken)) return null;
        try
        {
            using var http = MakeHttp();
            // 1. Default profile (device bearer).
            using var profReq = new HttpRequestMessage(HttpMethod.Get,
                $"https://{PrimePlaybackClient.ManifestHostUs}/lrcedge/getDataByJavaTransform/v1/lr/profiles/profileSelection");
            profReq.Headers.Add("deviceTypeID", Device["device_type"]!.ToString()!);
            profReq.Headers.Add("deviceID", DeviceId);
            profReq.Headers.TryAddWithoutValidation("Authorization", "Bearer " + _bearer);
            profReq.Headers.TryAddWithoutValidation("Accept", "application/json");
            using var profResp = await http.SendAsync(profReq, ct).ConfigureAwait(false);
            if (!profResp.IsSuccessStatusCode) return null;
            var profileId = PrimePlaybackClient.ParseProfileId(
                JsonDocument.Parse(await profResp.Content.ReadAsStringAsync(ct).ConfigureAwait(false)).RootElement);
            if (string.IsNullOrEmpty(profileId)) return null;
            // 2. Actor token exchange (refresh token).
            using var tokenReq = new HttpRequestMessage(HttpMethod.Post, "https://api.amazon.com/auth/token")
            {
                Content = new StringContent(
                    PrimePlaybackClient.BuildActorTokenRequest(profileId, Device["device_type"]!.ToString()!, _refreshToken)
                        .ToJsonString(), Encoding.UTF8, "application/json"),
            };
            using var tokenResp = await http.SendAsync(tokenReq, ct).ConfigureAwait(false);
            if (!tokenResp.IsSuccessStatusCode) return null;
            _actorToken = PrimePlaybackClient.ParseActorToken(
                JsonDocument.Parse(await tokenResp.Content.ReadAsStringAsync(ct).ConfigureAwait(false)).RootElement);
            return _actorToken;
        }
        catch { return null; }
    }

    private async Task<string?> FetchEnvelopeAsync(string titleId, CancellationToken ct)
    {
        var actorToken = await EnsureActorTokenAsync(ct).ConfigureAwait(false);
        if (string.IsNullOrEmpty(actorToken)) return null;
        try
        {
            using var http = MakeHttp();
            var url = $"https://{PrimePlaybackClient.ManifestHostUs}/lrcedge/getDataByJavaTransform/v1/lr/detailsPage/detailsPageATF" +
                      $"?itemId={Uri.EscapeDataString(titleId)}&presentationScheme=android-tv-react" +
                      $"&deviceTypeID={Device["device_type"]}&deviceID={DeviceId}&roles=playback-envelope-supported";
            using var req = new HttpRequestMessage(HttpMethod.Get, url);
            req.Headers.TryAddWithoutValidation("Authorization", "Bearer " + actorToken);
            req.Headers.TryAddWithoutValidation("Accept", "application/json");
            using var resp = await http.SendAsync(req, ct).ConfigureAwait(false);
            if (!resp.IsSuccessStatusCode) return null;
            return PrimePlaybackClient.ExtractPlaybackEnvelope(
                JsonDocument.Parse(await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false)).RootElement);
        }
        catch { return null; }
    }

    /// <summary>Fetch the DASH manifest URL set for a title (null when signed
    /// out or the resource call fails). The envelope is needed by the license
    /// step, so it is returned alongside the URL set.</summary>
    private async Task<(PrimePlaybackClient.UrlSet Set, string? Protocol, string Envelope)?> FetchManifestAsync(
        string titleId, CancellationToken ct)
    {
        if (string.IsNullOrEmpty(_bearer)) return null;
        var envelope = await FetchEnvelopeAsync(titleId, ct).ConfigureAwait(false);
        if (string.IsNullOrEmpty(envelope)) return null;
        try
        {
            using var http = MakeHttp();
            var url = $"https://{PrimePlaybackClient.ManifestHostUs}/playback/prs/GetVodPlaybackResources" +
                      $"?deviceID={DeviceId}&deviceTypeID={Device["device_type"]}&gascEnabled=false" +
                      $"&marketplaceID={PrimePlaybackClient.MarketplaceUs}&uxLocale=en_EN&firmware=1" +
                      $"&titleId={Uri.EscapeDataString(titleId)}&nerid={Guid.NewGuid():N}";
            using var req = new HttpRequestMessage(HttpMethod.Post, url)
            {
                Content = new StringContent(
                    PrimePlaybackClient.BuildManifestPayload(titleId, envelope).ToJsonString(),
                    Encoding.UTF8, "application/json"),
            };
            req.Headers.TryAddWithoutValidation("Authorization", "Bearer " + _bearer);
            using var resp = await http.SendAsync(req, ct).ConfigureAwait(false);
            if (!resp.IsSuccessStatusCode) return null;
            var (sets, protocol) = PrimePlaybackClient.ParseUrlSets(
                JsonDocument.Parse(await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false)).RootElement);
            return sets.Count > 0 ? (sets[0], protocol, envelope) : null;
        }
        catch { return null; }
    }

    // ── IQrLoginProvider ──

    public async Task<QrLoginStart?> StartQrLoginAsync(CancellationToken ct)
    {
        try
        {
            using var http = MakeHttp();
            var body = JsonSerializer.Serialize(new Dictionary<string, object?> { ["code_data"] = Device });
            using var content = new StringContent(body, Encoding.UTF8, "application/json");
            using var resp = await http.PostAsync(CodePairUrl, content, ct).ConfigureAwait(false);
            if (!resp.IsSuccessStatusCode) return null;
            var raw = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            using var doc = JsonDocument.Parse(raw);
            var root = doc.RootElement;
            var publicCode = Str(root, "public_code");
            if (string.IsNullOrEmpty(publicCode)) return null;
            var expires = root.TryGetProperty("expires_in", out var ev) && ev.TryGetInt32(out var secs) ? secs : 600;
            return new QrLoginStart(
                LoginId: raw,   // the whole codepair object is needed for /auth/register
                Payload: "https://app.primevideo.com/mytv?r=web&code=" + Uri.EscapeDataString(publicCode),
                ExpiresAt: DateTimeOffset.UtcNow.AddSeconds(expires),
                Instructions: "Scan the QR code with your phone (or go to PrimeVideo.com/mytv) and enter the code shown.",
                DisplayCode: publicCode);
        }
        catch { return null; }
    }

    public async Task<QrLoginResult> PollQrLoginAsync(string loginId, CancellationToken ct)
    {
        try
        {
            using var cpDoc = JsonDocument.Parse(loginId);
            using var http = MakeHttp();
            var body = JsonSerializer.Serialize(new Dictionary<string, object?>
            {
                ["auth_data"] = new Dictionary<string, object?> { ["code_pair"] = cpDoc.RootElement.Clone() },
                ["registration_data"] = Device,
                ["requested_token_type"] = new[] { "bearer" },
                ["requested_extensions"] = new[] { "device_info", "customer_info" },
            });
            using var content = new StringContent(body, Encoding.UTF8, "application/json");
            using var resp = await http.PostAsync(RegisterUrl, content, ct).ConfigureAwait(false);
            var raw = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            if (resp.StatusCode == HttpStatusCode.Unauthorized) return QrLoginResult.Pending();
            if (!resp.IsSuccessStatusCode) return QrLoginResult.Failed("HTTP " + (int)resp.StatusCode);

            using var doc = JsonDocument.Parse(raw);
            var root = doc.RootElement;
            if (!root.TryGetProperty("response", out var response)) return QrLoginResult.Failed("no response in register reply");
            if (response.TryGetProperty("error", out var err))
            {
                var code = err.TryGetProperty("code", out var c) ? c.GetString() : "";
                if (code == "Unauthorized") return QrLoginResult.Pending();
                return QrLoginResult.Failed("register error: " + raw[..Math.Min(300, raw.Length)]);
            }
            if (!response.TryGetProperty("success", out var success)) return QrLoginResult.Pending();
            if (!success.TryGetProperty("tokens", out var tokens) || !tokens.TryGetProperty("bearer", out var bearer))
                return QrLoginResult.Failed("no bearer token in register reply");

            var access = Str(bearer, "access_token");
            var refresh = Str(bearer, "refresh_token");
            if (string.IsNullOrEmpty(access)) return QrLoginResult.Failed("empty access token");

            var token = JsonSerializer.Serialize(new Dictionary<string, object?>
            {
                ["access_token"] = access,
                ["refresh_token"] = refresh,
                ["device"] = Device,
            });
            return QrLoginResult.Confirmed(new ProviderCredentials { Token = token });
        }
        catch (Exception ex) { return QrLoginResult.Failed(ex.Message); }
    }

    private static string? Str(JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String
            ? v.GetString() : null;

    // ── IContentProvider: search via the public primevideo.com search page ──
    // The page (HTML, server-rendered) has <article data-card-title="…"
    // data-card-entity-type="TV Show|Movie" data-card-entitlement="…"> blocks
    // and href="/detail/<titleId>". No account needed.

    private HttpClient MakeWebHttp()
    {
        var h = ProxySupport.CreateClient(_proxy, c =>
            c.AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate | DecompressionMethods.Brotli);
        h.DefaultRequestHeaders.UserAgent.ParseAdd(
            "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/122.0 Safari/537.36");
        h.DefaultRequestHeaders.TryAddWithoutValidation("Accept-Language", "en-US,en;q=0.9");
        h.Timeout = TimeSpan.FromSeconds(40);
        return h;
    }

    private static string? Attr(string block, string name)
    {
        var m = Regex.Match(block, name + "=\"([^\"]*)\"");
        return m.Success ? WebUtility.HtmlDecode(m.Groups[1].Value) : null;
    }

    public async Task<IReadOnlyList<ProviderSearchHit>> SearchAsync(string query, CancellationToken ct)
    {
        var list = new List<ProviderSearchHit>();
        if (string.IsNullOrWhiteSpace(query)) return list;
        try
        {
            using var http = MakeWebHttp();
            var url = "https://www.primevideo.com/search/ref=atv_nb_sr?phrase=" + Uri.EscapeDataString(query);
            using var resp = await http.GetAsync(url, ct).ConfigureAwait(false);
            if (!resp.IsSuccessStatusCode) return list;
            var html = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            foreach (Match m in Regex.Matches(html, "<article\\b.*?</article>", RegexOptions.Singleline))
            {
                var block = m.Value;
                var title = Attr(block, "data-card-title");
                var idm = Regex.Match(block, "href=\"/detail/([^?\"#]+)");
                if (string.IsNullOrEmpty(title) || !idm.Success) continue;
                var id = Uri.UnescapeDataString(idm.Groups[1].Value);
                var type = Attr(block, "data-card-entity-type");
                var entitlement = Attr(block, "data-card-entitlement");
                var imgm = Regex.Match(block, "<img[^>]+src=\"([^\"]+)\"");
                var img = imgm.Success ? WebUtility.HtmlDecode(imgm.Groups[1].Value) : null;
                var extra = type;
                if (!string.IsNullOrEmpty(entitlement) && !string.Equals(entitlement, "Unentitled", StringComparison.OrdinalIgnoreCase))
                    extra = (extra?.Length > 0 ? extra + " · " : "") + entitlement;
                list.Add(new ProviderSearchHit(
                    ProviderId: Id,
                    ProviderName: DisplayName,
                    Kind: ProviderSearchKind.Vod,
                    ItemId: id,
                    Title: title,
                    Subtitle: null,
                    DurationText: null,
                    ExtraText: extra,
                    ThumbnailUrl: img));
                if (list.Count >= 40) break;
            }
        }
        catch { }
        return list;
    }

    /// <summary>No public content feed exists on primevideo.com (the homepage has
    /// no detail links), so the suggestions feed reuses the public search page
    /// with broad and genre queries and de-duplicates the combined cards.</summary>
    public async Task<IReadOnlyList<ProviderSearchHit>> GetRecommendedAsync(CancellationToken ct)
    {
        var list = new List<ProviderSearchHit>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var q in new[]
                 {
                     "popular", "amazon original", "action", "comedy", "drama", "thriller",
                     "documentary", "horror", "romance", "kids",
                 })
        {
            var hits = await SearchAsync(q, ct).ConfigureAwait(false);
            foreach (var h in hits)
                if (seen.Add(h.ItemId)) list.Add(h);
            if (list.Count >= 120) break;
        }
        return list;
    }

    /// <summary>Scrape the public detail page's embedded JSON blob for the main
    /// title (parentTitle, synopsis, directors/cast, runtime). Playback
    /// renditions are not available yet — Qualities stays empty.</summary>
    public async Task<ProviderContentDetails?> GetContentAsync(string itemId, CancellationToken ct)
    {
        try
        {
            using var http = MakeWebHttp();
            var url = "https://www.primevideo.com/detail/" + Uri.EscapeDataString(itemId);
            using var resp = await http.GetAsync(url, ct).ConfigureAwait(false);
            if (!resp.IsSuccessStatusCode) return null;
            var html = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            var tm = Regex.Match(html, "<title>(.*?)</title>", RegexOptions.Singleline);
            if (!tm.Success) return null;
            var title = WebUtility.HtmlDecode(tm.Groups[1].Value).Trim();
            if (title.StartsWith("Prime Video:", StringComparison.OrdinalIgnoreCase))
                title = title["Prime Video:".Length..].Trim();
            var ptm = Regex.Match(html, "\"parentTitle\":\"([^\"]+)\"");
            if (ptm.Success) title = WebUtility.HtmlDecode(ptm.Groups[1].Value);
            // The detail page embeds one JSON blob for the main title: its
            // genres/cast/synopsis/directors occur just before parentTitle, and
            // its own "runtime" (e.g. "1 h 53 min", "" for series) right after.
            string? desc = null;
            var sm = Regex.Match(html, "\"synopsis\":\"((?:[^\"\\\\]|\\\\.)*)\"");
            if (sm.Success)
            {
                try { desc = JsonSerializer.Deserialize<string>("\"" + sm.Groups[1].Value + "\""); }
                catch { desc = WebUtility.HtmlDecode(sm.Groups[1].Value); }
            }
            if (string.IsNullOrEmpty(desc))
            {
                var dm = Regex.Match(html, "<meta[^>]+name=\"description\"[^>]+content=\"([^\"]*)\"");
                if (dm.Success) desc = WebUtility.HtmlDecode(dm.Groups[1].Value);
            }
            string? author = null;
            var drm = Regex.Match(html, "\"directors\":\\[(.*?)\\]", RegexOptions.Singleline);
            if (drm.Success)
            {
                var names = Regex.Matches(drm.Groups[1].Value, "\"name\":\"([^\"]+)\"")
                    .Cast<Match>().Select(m => m.Groups[1].Value).Take(3).ToList();
                if (names.Count > 0) author = string.Join(", ", names);
            }
            if (author is null)
            {
                var cm = Regex.Match(html, "\"cast\":\\[(.*?)\\]", RegexOptions.Singleline);
                if (cm.Success)
                {
                    var names = Regex.Matches(cm.Groups[1].Value, "\"name\":\"([^\"]+)\"")
                        .Cast<Match>().Select(m => m.Groups[1].Value).Take(3).ToList();
                    if (names.Count > 0) author = string.Join(", ", names);
                }
            }
            long length = 0;
            if (ptm.Success)
            {
                // TV page: the main title's own "runtime" follows parentTitle
                // ("" for series; episodes carry their own runtime later).
                var rm = Regex.Match(html[ptm.Index..], "\"runtime\":\"([^\"]*)\"");
                if (rm.Success) length = ParseRuntimeSeconds(rm.Groups[1].Value);
            }
            else
            {
                // Movie page: no parentTitle; the first "duration" (seconds)
                // belongs to the main title.
                var dm = Regex.Match(html, "\"duration\":(\\d+)");
                if (dm.Success && long.TryParse(dm.Groups[1].Value, out var dur)) length = dur;
                else
                {
                    var rm = Regex.Match(html, "\"runtime\":\"([^\"]*)\"");
                    if (rm.Success) length = ParseRuntimeSeconds(rm.Groups[1].Value);
                }
            }
            var qualities = Array.Empty<ProviderQualityOption>();
            // Signed in (QR bearer): fetch the real DASH manifest URL set.
            // StartPlaybackAsync still needs the DASH-CDM proxy (next slice);
            // the quality entry carries the manifest + envelope for it.
            if (!string.IsNullOrEmpty(_bearer))
            {
                var manifest = await FetchManifestAsync(itemId, ct).ConfigureAwait(false);
                if (manifest is { } m)
                {
                    var payload = JsonSerializer.Serialize(new Dictionary<string, object?>
                    {
                        ["titleId"] = itemId, ["manifestUrl"] = m.Set.Url,
                        ["protocol"] = m.Protocol, ["envelope"] = m.Envelope,
                    });
                    qualities = new[] { new ProviderQualityOption("Auto (DASH)", 0, 0, payload) };
                }
            }
            return new ProviderContentDetails(
                Title: title,
                Author: author,
                LengthSeconds: length,
                IsLive: false,
                Description: desc,
                Qualities: qualities,
                Audios: Array.Empty<ProviderAudioOption>(),
                Subtitles: Array.Empty<ProviderSubtitleOption>(),
                SkipSegments: Array.Empty<ProviderSkipSegment>());
        }
        catch { return null; }
    }

    /// <summary>Parse a Prime runtime string ("46min", "1 h 53 min", "2h4min")
    /// into seconds; 0 for empty/series values.</summary>
    private static long ParseRuntimeSeconds(string value)
    {
        if (string.IsNullOrWhiteSpace(value)) return 0;
        long hours = 0, mins = 0;
        var hm = Regex.Match(value, "(\\d+)\\s*h");
        if (hm.Success) hours = long.Parse(hm.Groups[1].Value);
        var mm = Regex.Match(value, "(\\d+)\\s*min");
        if (mm.Success) mins = long.Parse(mm.Groups[1].Value);
        if (!hm.Success && !mm.Success) return 0;
        return hours * 3600 + mins * 60;
    }

    public async Task<ProviderPlaybackSession?> StartPlaybackAsync(
        string itemId, ProviderQualityOption quality, ProviderAudioOption? audio,
        ProviderSubtitleOption? subtitle, CancellationToken ct)
    {
        // Playback needs the QR bearer + a manifest fetched in GetContentAsync
        // (quality.Payload = {titleId, manifestUrl, envelope, protocol}).
        if (string.IsNullOrEmpty(_bearer) || string.IsNullOrEmpty(quality.Payload)) return null;
        JsonDocument? doc;
        try { doc = JsonDocument.Parse(quality.Payload); } catch { return null; }
        using (doc)
        {
            var manifestUrl = Str(doc.RootElement, "manifestUrl");
            var envelope = Str(doc.RootElement, "envelope");
            if (string.IsNullOrEmpty(manifestUrl) || string.IsNullOrEmpty(envelope)) return null;

            async Task<byte[]> Download(string url, CancellationToken c)
            {
                using var http = MakeHttp();
                using var resp = await http.GetAsync(url, c).ConfigureAwait(false);
                resp.EnsureSuccessStatusCode();
                return await resp.Content.ReadAsByteArrayAsync(c).ConfigureAwait(false);
            }
            async Task<byte[]?> FetchLicense(byte[] challenge, string? kidHex, CancellationToken c)
            {
                try
                {
                    using var http = MakeHttp();
                    var url = $"https://{PrimePlaybackClient.ManifestHostUs}/playback/drm-vod/GetWidevineLicense" +
                              $"?deviceID={DeviceId}&deviceTypeID={Device["device_type"]}&firmware=1" +
                              $"&marketplaceID={PrimePlaybackClient.MarketplaceUs}&titleId={Uri.EscapeDataString(itemId)}&uxLocale=en_US";
                    using var req = new HttpRequestMessage(HttpMethod.Post, url)
                    {
                        Content = new StringContent(
                            PrimePlaybackClient.BuildLicensePayload(envelope, Convert.ToBase64String(challenge), kidHex)
                                .ToJsonString(), Encoding.UTF8, "application/json"),
                    };
                    req.Headers.TryAddWithoutValidation("Authorization", "Bearer " + _bearer);
                    using var resp = await http.SendAsync(req, c).ConfigureAwait(false);
                    if (!resp.IsSuccessStatusCode) return null;
                    var lic = PrimePlaybackClient.ParseLicense(
                        JsonDocument.Parse(await resp.Content.ReadAsStringAsync(c).ConfigureAwait(false)).RootElement);
                    return lic is null ? null : Convert.FromBase64String(lic);
                }
                catch { return null; }
            }

            var maxHeight = quality.Height > 0 ? quality.Height : 1080;
            var source = new PrimeDashCdm.PrimePlaybackSource(itemId, manifestUrl, envelope, Download, FetchLicense);
            var resolved = await PrimeDashCdm.ResolveAsync(source, maxHeight, ct).ConfigureAwait(false);
            if (resolved is null) return null;
            return PrimeDashCdm.Start(resolved);
        }
    }

    public void Dispose() { }
}

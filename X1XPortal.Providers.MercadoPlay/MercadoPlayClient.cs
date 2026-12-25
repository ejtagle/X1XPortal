using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using X1XPortalClient.Abstractions;

namespace X1XPortalClient.MercadoPlay;

/// <summary>One Mercado Play catalog item (movie or show).</summary>
public sealed record MpHit(
    string Id, string Type, string Title, string? Synopsis,
    int Year, int RuntimeSeconds, string? Genre, string? Poster,
    bool HasTrailer, bool IsFullPlayback);

/// <summary>Full metadata for one Mercado Play item, incl. DRM sources.</summary>
public sealed record MpItem(
    string Id, string Type, string Title, string? Description,
    int Year, int RuntimeSeconds, string? Genre, IReadOnlyList<string> Directors,
    IReadOnlyList<string> Cast, string? Rating, string? Poster,
    string? TrailerHls, string? LicenseFrom, string? LicenseTo,
    bool IsFullPlayback, string? DrmProvider,
    IReadOnlyList<MpSource> Sources);

/// <summary>One playback source (hls/dash); null when DRM-gated.</summary>
public sealed record MpSource(string Kind, string Url);

/// <summary>One subtitle track from the web playback payload.</summary>
public sealed record MpSubtitle(string Label, string Lang, string Url);

/// <summary>Full web playback resolution: the DASH manifest plus DRM license
/// info and subtitles. ManifestUrl is null when the content is trailer-only or
/// the SSAI handshake failed. LicenseHeaders carry the x-dt-auth-token etc.</summary>
public sealed record MpWebPlayback(
    string? ManifestUrl,
    string? LicenseUrl,
    IReadOnlyDictionary<string, string> LicenseHeaders,
    IReadOnlyList<MpSubtitle> Subtitles,
    string? SessionId,
    string? Title);

/// <summary>
/// Mercado Play (Mercado Libre's free streaming service, play.mercadolibre.com).
/// Reverse-engineered from the public Android TV app (1.47.0) and verified live
/// in December 2026. The catalog API is anonymous but the PolicyAgent only lets
/// "device" clients through: requests must carry an X-Device-Id header (any
/// stable string works) plus a browser User-Agent; without them the API answers
/// 400 G0004 / 403 PA_UNAUTHORIZED_RESULT_FROM_POLICIES.
///
/// Endpoints (base https://api.mercadolibre.com):
///   search    GET  /mplay/v2/contents/search?keyword=&lt;q&gt;&amp;site_id=MLA&amp;limit=&amp;offset=
///              → {exact_matches, items:[{data:{content:{id,type,title,description,
///                year,duration,genres,monetization_types,images,…}}}]}
///   detail    GET  /mplay/contents/{id}?site_id=MLA   → {content:{…}}
///   related   GET  /mplay/contents/{id}/related?site_id=MLA → [content,…]
///   playback  POST /mplay/contents/{id}/playback?site_id=MLA  (body {})
///              → {content:{…,playback_context:{sources:{hls,dash},drm,…}},
///                 progress, restricted_by}
///
/// Content is AVOD (free with ads). Full playback is DRM-gated: the playback
/// response returns sources hls/dash = "N/A" plus a DRM_TODAY block
/// (Widevine/PlayReady/FairPlay license servers). Only the trailer/preview HLS
/// (trailer-mpkg-mms-01-vod.play.mlstatic.com) is clear and anonymously
/// playable, so this provider exposes trailers for now.
/// </summary>
public sealed class MercadoPlayClient : IDisposable
{
    private const string ApiBase = "https://api.mercadolibre.com";
    private const string SiteId = "MLA";
    private const string DeviceId = "x1xportal-device";
    private const string UserAgent =
        "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/122.0.0.0 Safari/537.36";

    private readonly HttpClient Http;

    private readonly CookieContainer WebCookies = new();
    private readonly HttpClient WebHttp;
    private string? _webCsrf;
    private readonly SemaphoreSlim WebGate = new(1, 1);

    public MercadoPlayClient() : this(null) { }

    public MercadoPlayClient(ProxyConfig? proxy)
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
        Http.DefaultRequestHeaders.Add("X-Device-Id", DeviceId);
        Http.DefaultRequestHeaders.Add("X-D2id", DeviceId);
        Http.DefaultRequestHeaders.Add("x-client-name", "engage-tv");
        Http.DefaultRequestHeaders.Add("X-Client-Info", "engage-tv");

        WebHttp = ProxySupport.CreateClient(proxy, h =>
        {
            h.UseCookies = true;
            h.CookieContainer = WebCookies;
            h.AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate | DecompressionMethods.Brotli;
        });
        WebHttp.DefaultRequestHeaders.UserAgent.ParseAdd(UserAgent);
        WebHttp.DefaultRequestHeaders.Accept.ParseAdd("application/json, text/plain, */*");
    }

    /// <summary>Search the Mercado Play catalog (movies and shows).</summary>
    public async Task<List<MpHit>> SearchAsync(string query, int limit, CancellationToken ct)
    {
        var url = $"{ApiBase}/mplay/v2/contents/search?keyword={Uri.EscapeDataString(query)}" +
                  $"&site_id={SiteId}&limit={limit}&offset=0";
        using var doc = await GetJsonAsync(url, ct).ConfigureAwait(false);
        var list = new List<MpHit>();
        if (!doc.RootElement.TryGetProperty("items", out var items) || items.ValueKind != JsonValueKind.Array)
            return list;

        foreach (var it in items.EnumerateArray())
        {
            if (!TryGetContent(it, out var content)) continue;
            var id = GetString(content, "id");
            if (string.IsNullOrEmpty(id)) continue;
            var type = GetString(content, "type") ?? "MOVIE";
            var title = GetString(content, "title") ?? GetString(content, "name") ?? GetString(content, "original_name") ?? id;
            var synopsis = GetString(content, "overview") ?? GetString(content, "description");
            var year = GetInt(content, "year") ?? 0;
            var runtime = GetInt(content, "duration") ?? 0;
            var genre = string.Join(", ", GetStrings(content, "genres"));
            var poster = GetImage(content, "POSTER") ?? GetImage(content, "LANDSCAPE");
            var hasTrailer = GetTrailer(content) is { Length: > 0 };
            list.Add(new MpHit(id, type, title, synopsis, year, runtime,
                genre.Length > 0 ? genre : null, poster, hasTrailer, false));
            if (list.Count >= limit) break;
        }
        return list;
    }

    /// <summary>Fetch one item's detail (plus playback authorization when asked).</summary>
    public async Task<MpItem?> GetItemAsync(string id, bool withPlayback, CancellationToken ct)
    {
        var url = $"{ApiBase}/mplay/contents/{Uri.EscapeDataString(id)}?site_id={SiteId}";
        using var doc = await GetJsonAsync(url, ct).ConfigureAwait(false);
        if (!TryGetContentRoot(doc.RootElement, out var content)) return null;
        return await BuildItemAsync(content, withPlayback, ct).ConfigureAwait(false);
    }

    /// <summary>Authorize playback and merge the sources into the item.</summary>
    private async Task<MpItem?> BuildItemAsync(JsonElement content, bool withPlayback, CancellationToken ct)
    {
        var id = GetString(content, "id") ?? "";
        var type = GetString(content, "type") ?? "MOVIE";
        var title = GetString(content, "name") ?? GetString(content, "original_name") ?? id;
        var description = GetString(content, "description") ?? GetString(content, "overview");
        var year = GetInt(content, "year") ?? 0;
        var runtime = GetInt(content, "duration") ?? 0;
        var genre = string.Join(", ", GetStrings(content, "genres"));
        var directors = GetStrings(content, "directors");
        var cast = GetStrings(content, "cast");
        var rating = GetString(content, "rating");
        var poster = GetImage(content, "POSTER") ?? GetImage(content, "LANDSCAPE");
        var trailer = GetTrailer(content);
        var licenseFrom = GetString(GetElement(content, "license"), "from");
        var licenseTo = GetString(GetElement(content, "license"), "to");

        var sources = new List<MpSource>();
        var drmProvider = (string?)null;
        var isFull = false;

        if (withPlayback)
        {
            var resp = await PostJsonAsync($"{ApiBase}/mplay/contents/{Uri.EscapeDataString(id)}/playback?site_id={SiteId}", "{}", ct).ConfigureAwait(false);
            if (resp is not null)
            {
                using var pdoc = JsonDocument.Parse(resp);
                if (TryGetContentRoot(pdoc.RootElement, out var pcontent))
                {
                    var ctx = GetElement(pcontent, "playback_context");
                    var srcs = GetElement(ctx, "sources");
                    var hls = GetString(srcs, "hls");
                    var dash = GetString(srcs, "dash");
                    if (!string.IsNullOrEmpty(hls) && hls != "N/A") { sources.Add(new MpSource("hls", hls)); isFull = true; }
                    if (!string.IsNullOrEmpty(dash) && dash != "N/A") sources.Add(new MpSource("dash", dash));
                    var drm = GetElement(ctx, "drm");
                    if (drm.ValueKind == JsonValueKind.Object) drmProvider = GetString(drm, "provider");
                }
            }
        }

        return new MpItem(id, type, title, description, year, runtime,
            genre.Length > 0 ? genre : null, directors, cast, rating, poster,
            trailer, licenseFrom, licenseTo, isFull, drmProvider, sources);
    }

    // ── helpers ──────────────────────────────────────────────────────────

    private async Task<JsonDocument> GetJsonAsync(string url, CancellationToken ct)
    {
        using var resp = await Http.GetAsync(url, ct).ConfigureAwait(false);
        resp.EnsureSuccessStatusCode();
        return JsonDocument.Parse(await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false));
    }

    private async Task<string?> PostJsonAsync(string url, string body, CancellationToken ct)
    {
        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Post, url)
            {
                Content = new StringContent(body, System.Text.Encoding.UTF8, "application/json"),
            };
            using var resp = await Http.SendAsync(req, ct).ConfigureAwait(false);
            if (!resp.IsSuccessStatusCode) return null;
            return await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
        }
        catch { return null; }
    }

    private static bool TryGetContent(JsonElement wrapper, out JsonElement content)
    {
        content = default;
        if (wrapper.ValueKind != JsonValueKind.Object || !wrapper.TryGetProperty("data", out var data))
            return false;
        if (data.ValueKind != JsonValueKind.Object || !data.TryGetProperty("content", out content))
            return false;
        return content.ValueKind == JsonValueKind.Object;
    }

    private static bool TryGetContentRoot(JsonElement root, out JsonElement content)
    {
        content = default;
        if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("content", out content))
            return false;
        return content.ValueKind == JsonValueKind.Object;
    }

    private static string? GetTrailer(JsonElement content)
    {
        var trailer = GetElement(content, "trailer");
        if (trailer.ValueKind == JsonValueKind.Object)
            return GetString(trailer, "hls");
        var preview = GetElement(content, "preview");
        if (preview.ValueKind == JsonValueKind.Object)
            return GetString(preview, "hls");
        return null;
    }

    private static string? GetImage(JsonElement content, string type)
    {
        if (content.ValueKind != JsonValueKind.Object ||
            !content.TryGetProperty("images", out var arr) || arr.ValueKind != JsonValueKind.Array)
            return null;
        foreach (var im in arr.EnumerateArray())
        {
            if (im.ValueKind != JsonValueKind.Object) continue;
            if (!string.Equals(GetString(im, "type"), type, StringComparison.OrdinalIgnoreCase)) continue;
            return GetString(im, "url");
        }
        return null;
    }

    private static List<string> GetStrings(JsonElement e, string name)
    {
        var list = new List<string>();
        if (e.ValueKind != JsonValueKind.Object || !e.TryGetProperty(name, out var arr) || arr.ValueKind != JsonValueKind.Array)
            return list;
        foreach (var v in arr.EnumerateArray())
        {
            if (v.ValueKind == JsonValueKind.String)
            {
                var s = v.GetString();
                if (!string.IsNullOrEmpty(s)) list.Add(s);
            }
        }
        return list;
    }

    private static JsonElement GetElement(JsonElement e, string name)
    {
        if (e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v)) return v;
        return default;
    }

    private static string? GetString(JsonElement e, string name)
    {
        if (e.ValueKind != JsonValueKind.Object || !e.TryGetProperty(name, out var v)) return null;
        return v.ValueKind == JsonValueKind.String ? v.GetString() : null;
    }

    private static int? GetInt(JsonElement e, string name)
    {
        if (e.ValueKind != JsonValueKind.Object || !e.TryGetProperty(name, out var v)) return null;
        if (v.ValueKind == JsonValueKind.Number)
            return v.TryGetInt32(out var i) ? i : v.TryGetInt64(out var l) ? (int)l : null;
        return null;
    }

    // ── web frontend flow (play.mercadolibre.com) ────────────────────────────
    // The reference plugin (plugin.video.mercadoplay) resolves full playback
    // through the WEB frontend, not the mobile API: cookie session + csrf-token,
    // the /ver/{id}/player page carries playbackContent.source (sessionInitUrl +
    // bodyPayload + drm.widevine), and an SSAI POST to sessionInitUrl yields the
    // DASH manifestUrl. The mobile API only returns the clear trailer.

    private const string WebBase = "https://play.mercadolibre.com.ar";

    /// <summary>Ensures the web session: GET the base URL to absorb cookies and
    /// read the csrf-token meta tag. Lazy + once per process.</summary>
    private async Task EnsureWebSessionAsync(CancellationToken ct)
    {
        if (_webCsrf is not null) return;
        await WebGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (_webCsrf is not null) return;
            using var resp = await WebHttp.GetAsync(WebBase + "/", ct).ConfigureAwait(false);
            var html = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            _webCsrf = ExtractCsrf(html);
        }
        finally { WebGate.Release(); }
    }

    private static string? ExtractCsrf(string html)
    {
        var m = System.Text.RegularExpressions.Regex.Match(html,
            "<meta[^>]+name=\"csrf-token\"[^>]+content=\"([^\"]+)\"");
        return m.Success ? m.Groups[1].Value : null;
    }

    /// <summary>Resolve full web playback for one item: player page →
    /// playbackContent → SSAI handshake → DASH manifest URL, plus the DRM
    /// license info and subtitles. Null when no playback content is found.</summary>
    public async Task<MpWebPlayback?> GetWebPlaybackAsync(string id, int maxHeight, CancellationToken ct)
    {
        await EnsureWebSessionAsync(ct).ConfigureAwait(false);
        var playerUrl = $"{WebBase}/ver/{Uri.EscapeDataString(id)}/player?origin=organic";
        string html;
        using (var resp = await WebHttp.GetAsync(playerUrl, ct).ConfigureAwait(false))
        {
            if (!resp.IsSuccessStatusCode) return null;
            html = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
        }
        var json = ExtractPagePropsJson(html);
        if (json is null) return null;

        JsonDocument doc;
        try { doc = JsonDocument.Parse(json); }
        catch { return null; }
        using (doc)
        {
            var pb = FindProperty(doc.RootElement, "playbackContent");
            if (pb is null) return null;
            var source = GetElement(pb.Value, "source");
            var dash = GetString(source, "dash");
            var sessionInit = GetString(source, "sessionInitUrl");
            var bodyPayload = GetElement(source, "bodyPayload");

            string? manifestUrl = null;
            if (!string.IsNullOrEmpty(dash) && dash != "N/A")
            {
                manifestUrl = dash;
            }
            else if (!string.IsNullOrEmpty(sessionInit) && bodyPayload.ValueKind == JsonValueKind.Object)
            {
                manifestUrl = await RunSsaiHandshakeAsync(sessionInit!, bodyPayload, maxHeight, ct).ConfigureAwait(false);
            }

            // DRM: source.drm.widevine.{LA_URL, headers}
            var drmWidevine = GetElement(GetElement(source, "drm"), "widevine");
            var licenseUrl = GetString(drmWidevine, "LA_URL");
            var licenseHeaders = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            var headers = GetElement(drmWidevine, "headers");
            if (headers.ValueKind == JsonValueKind.Object)
                foreach (var h in headers.EnumerateObject())
                    if (h.Value.ValueKind == JsonValueKind.String)
                        licenseHeaders[h.Name] = h.Value.GetString()!;

            var subs = new List<MpSubtitle>();
            if (pb.Value.TryGetProperty("subtitles", out var subArr) && subArr.ValueKind == JsonValueKind.Array)
                foreach (var s in subArr.EnumerateArray())
                {
                    var label = GetString(s, "label");
                    var lang = GetString(s, "lang");
                    var url = GetString(s, "url");
                    if (!string.IsNullOrEmpty(url) && lang != "disabled")
                        subs.Add(new MpSubtitle(label ?? lang ?? "sub", lang ?? "", url));
                }

            var sessionId = GetString(pb.Value, "playbackSessionId");
            var title = GetString(pb.Value, "title");
            return new MpWebPlayback(manifestUrl, licenseUrl, licenseHeaders, subs, sessionId, title);
        }
    }

    /// <summary>POST the (verbatim) body payload to the SSAI session-init URL
    /// and return the absolute manifest URL. The HMAC signature covers the
    /// original body, so it is sent unmodified. Null on failure.</summary>
    private async Task<string?> RunSsaiHandshakeAsync(string sessionInitUrl, JsonElement bodyPayload, int maxHeight, CancellationToken ct)
    {
        try
        {
            // apply the height filter the way the reference does
            if (sessionInitUrl.Contains("aws.manifestfilter", StringComparison.Ordinal))
                sessionInitUrl = System.Text.RegularExpressions.Regex.Replace(
                    sessionInitUrl, @"video_height%3A0-\d+", $"video_height%3A0-{maxHeight}");
            else
                sessionInitUrl += (sessionInitUrl.Contains('?') ? "&" : "?") + $"aws.manifestfilter=video_height%3A0-{maxHeight}";

            var body = bodyPayload.GetRawText();
            using var req = new HttpRequestMessage(HttpMethod.Post, sessionInitUrl)
            {
                Content = new StringContent(body, System.Text.Encoding.UTF8, "text/plain"),
            };
            req.Headers.Add("Origin", WebBase);
            req.Headers.Add("Referer", WebBase + "/");
            using var resp = await WebHttp.SendAsync(req, ct).ConfigureAwait(false);
            if (!resp.IsSuccessStatusCode) return null;
            var txt = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            using var doc = JsonDocument.Parse(txt);
            var manifestPath = GetString(doc.RootElement, "manifestUrl");
            if (string.IsNullOrEmpty(manifestPath)) return null;
            var authority = new Uri(sessionInitUrl).GetLeftPart(UriPartial.Authority);
            return new Uri(new Uri(authority), manifestPath).ToString();
        }
        catch { return null; }
    }

    /// <summary>Extracts the pageProps JSON object from the player page HTML,
    /// replicating the reference plugin's _extract_json_from_html.</summary>
    private static string? ExtractPagePropsJson(string html)
    {
        string? raw = null;
        foreach (var pattern in new[]
        {
            "_n\\.ctx\\.s\\[\"nr\"\\]\\.q\\(\\s*\"([\\s\\S]*?)\"\\s*\\)",
            "_n\\.ctx\\.s\\.q\\(\\s*\"([\\s\\S]*?)\"\\s*\\)",
        })
        {
            var m = System.Text.RegularExpressions.Regex.Match(html, pattern);
            if (m.Success) { raw = m.Groups[1].Value; break; }
        }
        if (raw is null) return null;

        var un = raw.Replace("\\n", "\n").Replace("\\r", "\r");
        try { un = JsonSerializer.Deserialize<string>("\"" + un + "\"")!; }
        catch { un = un.Replace("\\\"", "\"").Replace("\\\\", "\\"); }

        var start = un.IndexOf("{\"pageProps\"", StringComparison.Ordinal);
        if (start < 0) start = un.IndexOf('{');
        if (start < 0) return null;
        var end = BraceMatch(un, start);
        if (end <= start) return null;
        return CleanBareIdentifiers(un.Substring(start, end - start));
    }

    /// <summary>Index just past the balanced brace starting at <paramref name="start"/>.</summary>
    private static int BraceMatch(string s, int start)
    {
        var depth = 0; var inStr = false; var esc = false;
        for (var i = start; i < s.Length; i++)
        {
            var ch = s[i];
            if (esc) { esc = false; continue; }
            if (ch == '\\') { esc = true; continue; }
            if (ch == '"') { inStr = !inStr; continue; }
            if (inStr) continue;
            if (ch == '{') depth++;
            else if (ch == '}') { depth--; if (depth == 0) return i + 1; }
        }
        return -1;
    }

    /// <summary>Replaces bare JS identifiers (u, $0, @1, …) after : , [ with
    /// null, keeping true/false/null. Replicates the reference clean_val.</summary>
    private static string CleanBareIdentifiers(string json)
    {
        json = System.Text.RegularExpressions.Regex.Replace(json, @"([:,\[])\s*([a-zA-Z$@][\w$@]*)", m =>
        {
            var v = m.Groups[2].Value;
            return (v == "true" || v == "false" || v == "null") ? m.Value : m.Groups[1].Value + "null";
        });
        json = System.Text.RegularExpressions.Regex.Replace(json, @",\s*}", "}");
        json = System.Text.RegularExpressions.Regex.Replace(json, @",\s*]", "]");
        return json;
    }

    /// <summary>Depth-first search for the first property with the given name.</summary>
    private static JsonElement? FindProperty(JsonElement root, string name)
    {
        if (root.ValueKind == JsonValueKind.Object)
        {
            if (root.TryGetProperty(name, out var v)) return v;
            foreach (var prop in root.EnumerateObject())
            {
                var r = FindProperty(prop.Value, name);
                if (r is not null) return r;
            }
        }
        else if (root.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in root.EnumerateArray())
            {
                var r = FindProperty(item, name);
                if (r is not null) return r;
            }
        }
        return null;
    }

    /// <summary>Download a manifest (DASH MPD) as text.</summary>
    public async Task<string> DownloadManifestAsync(string url, CancellationToken ct)
    {
        using var resp = await WebHttp.GetAsync(url, ct).ConfigureAwait(false);
        resp.EnsureSuccessStatusCode();
        return await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
    }

    /// <summary>Download a binary resource (init/media segment) as bytes.</summary>
    public async Task<byte[]> DownloadAsync(string url, CancellationToken ct)
    {
        using var resp = await WebHttp.GetAsync(url, ct).ConfigureAwait(false);
        resp.EnsureSuccessStatusCode();
        return await resp.Content.ReadAsByteArrayAsync(ct).ConfigureAwait(false);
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

    /// <summary>Optional trace hook for license-request diagnostics.</summary>
    public static Action<string>? Log;

    /// <summary>POST the CDM challenge to the license server with the given
    /// headers and return the raw license response (null on failure).</summary>
    public async Task<byte[]?> FetchLicenseAsync(string url, IReadOnlyDictionary<string, string> headers, byte[] challenge, CancellationToken ct)
    {
        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Post, url)
            {
                Content = new ByteArrayContent(challenge),
            };
            req.Content.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
            foreach (var (k, v) in headers)
                if (!string.Equals(k, "Content-Type", StringComparison.OrdinalIgnoreCase))
                    req.Headers.TryAddWithoutValidation(k, v);
            using var resp = await WebHttp.SendAsync(req, ct).ConfigureAwait(false);
            if (!resp.IsSuccessStatusCode)
            {
                var body = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
                var hdrs = string.Join(" | ", resp.Headers.Select(h => h.Key + "=" + string.Join(",", h.Value)));
                Log?.Invoke($"FetchLicense: HTTP {(int)resp.StatusCode} {resp.ReasonPhrase} challenge={challenge.Length} headers=[{hdrs}] body={body[..Math.Min(500, body.Length)]}");
                return null;
            }
            return await resp.Content.ReadAsByteArrayAsync(ct).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            Log?.Invoke($"FetchLicense: exception challenge={challenge.Length}: {ex.GetType().Name}: {ex.Message}");
            return null;
        }
    }

    // ─────────────────── QR login (Mercado Play Android TV app 1.47.0) ───────────────────
    // Reverse-engineered from the Android TV APK:
    //   1. POST https://login-tv.mercadolibre.com/login/transactions  {navigation, context}
    //        → _embedded.next.challenges[0].data.transaction_id + _embedded.next.links.self.href
    //   2. POST https://api.mercadolibre.com/mplay/login/qr_challenge  {transaction_id}
    //        (headers site_id, version) → {challenge_id, challenge_code, qr_code, interval, ttl}
    //   3. POST …/mplay/login/qr_challenge/{challenge_id}/status  {}
    //        → {status:"pending"|"approved"|"expired", transaction_code}
    //   4. PATCH https://login-tv.mercadolibre.com{href}  {responses:[{answer:{transaction_code}, code:"qr_identification", …}]}
    //        → the authenticated session data (access_token / refresh_token) somewhere in the challenge response.

    public sealed record MercadoQrStart(string LoginId, string QrCode, string? ChallengeCode, int IntervalSeconds, int TtlSeconds);

    private const string LoginTvBase = "https://login-tv.mercadolibre.com";
    private const string LoginAppVersion = "1.47.0";

    private static Dictionary<string, object?> QrNavigation() => new()
    {
        ["application_id"] = "3563883489514486",
        ["login_type"] = "mplay",
        ["platform_id"] = "mplay",
        ["site_id"] = SiteId,
    };

    private static Dictionary<string, object?> QrContext() => new()
    {
        ["app_version"] = LoginAppVersion,
        ["client_type"] = "tv",
        ["device_model"] = "Android TV",
        ["device_name"] = "Android TV",
        ["client_state"] = new Dictionary<string, object?> { ["device_id"] = DeviceId },
        ["http_headers"] = new Dictionary<string, object?> { ["user-agent"] = "okhttp/4.12.0" },
    };

    private static HttpRequestMessage QrRequest(HttpMethod method, string url, string? json = null)
    {
        var req = new HttpRequestMessage(method, url);
        if (json is not null) req.Content = new StringContent(json, Encoding.UTF8, "application/json");
        req.Headers.TryAddWithoutValidation("site_id", SiteId);
        req.Headers.TryAddWithoutValidation("version", LoginAppVersion);
        return req;
    }

    private static string? QrStr(JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String
            ? v.GetString() : null;

    /// <summary>Starts the Mercado Play QR login: returns the qr_code payload and
    /// a LoginId that packs the challenge id + the transaction challenge href.</summary>
    public async Task<MercadoQrStart?> StartQrLoginAsync(CancellationToken ct)
    {
        try
        {
            var txJson = JsonSerializer.Serialize(new Dictionary<string, object?>
            {
                ["navigation"] = QrNavigation(),
                ["context"] = QrContext(),
            });
            using var txReq = new HttpRequestMessage(HttpMethod.Post, LoginTvBase + "/login/transactions")
            {
                Content = new StringContent(txJson, Encoding.UTF8, "application/json"),
            };
            using var txResp = await Http.SendAsync(txReq, ct).ConfigureAwait(false);
            if (!txResp.IsSuccessStatusCode) return null;
            using var txDoc = JsonDocument.Parse(await txResp.Content.ReadAsStringAsync(ct).ConfigureAwait(false));
            var txRoot = txDoc.RootElement;
            string? transactionId = null, href = null;
            if (txRoot.TryGetProperty("_embedded", out var emb) && emb.TryGetProperty("next", out var next))
            {
                if (next.TryGetProperty("challenges", out var chs) && chs.ValueKind == JsonValueKind.Array && chs.GetArrayLength() > 0)
                {
                    var c0 = chs[0];
                    if (c0.TryGetProperty("data", out var data)) transactionId = QrStr(data, "transaction_id");
                }
                if (next.TryGetProperty("_links", out var links) && links.TryGetProperty("self", out var self))
                    href = QrStr(self, "href");
            }
            if (string.IsNullOrEmpty(transactionId) || string.IsNullOrEmpty(href)) return null;

            using var qrReq = QrRequest(HttpMethod.Post, ApiBase + "/mplay/login/qr_challenge",
                JsonSerializer.Serialize(new Dictionary<string, object?> { ["transaction_id"] = transactionId }));
            using var qrResp = await Http.SendAsync(qrReq, ct).ConfigureAwait(false);
            if (!qrResp.IsSuccessStatusCode) return null;
            using var qrDoc = JsonDocument.Parse(await qrResp.Content.ReadAsStringAsync(ct).ConfigureAwait(false));
            var qr = qrDoc.RootElement;
            var challengeId = QrStr(qr, "challenge_id");
            var qrCode = QrStr(qr, "qr_code");
            if (string.IsNullOrEmpty(challengeId) || string.IsNullOrEmpty(qrCode)) return null;
            int interval = qr.TryGetProperty("interval", out var iv) && iv.TryGetInt32(out var i) ? i : 2;
            int ttl = qr.TryGetProperty("ttl", out var tv) && tv.TryGetInt32(out var t) ? t : 300;
            // LoginId carries both the poll challenge id and the completion href.
            return new MercadoQrStart(challengeId + "|" + href, qrCode, QrStr(qr, "challenge_code"), interval, ttl);
        }
        catch { return null; }
    }

    /// <summary>Polls the QR challenge. When approved, completes the
    /// qr_identification challenge and returns the access token as credentials.</summary>
    public async Task<QrLoginResult> PollQrLoginAsync(string loginId, CancellationToken ct)
    {
        var sep = loginId.IndexOf('|');
        if (sep <= 0) return QrLoginResult.Failed("invalid login id");
        var challengeId = loginId[..sep];
        var href = loginId[(sep + 1)..];
        try
        {
            using var statusReq = QrRequest(HttpMethod.Post,
                $"{ApiBase}/mplay/login/qr_challenge/{Uri.EscapeDataString(challengeId)}/status", "{}");
            using var statusResp = await Http.SendAsync(statusReq, ct).ConfigureAwait(false);
            if (!statusResp.IsSuccessStatusCode) return QrLoginResult.Failed("status HTTP " + (int)statusResp.StatusCode);
            using var statusDoc = JsonDocument.Parse(await statusResp.Content.ReadAsStringAsync(ct).ConfigureAwait(false));
            var st = QrStr(statusDoc.RootElement, "status");
            if (st == "pending") return QrLoginResult.Pending();
            if (st == "expired") return QrLoginResult.Expired();
            if (st != "approved") return QrLoginResult.Pending("status " + st);

            var code = QrStr(statusDoc.RootElement, "transaction_code");
            if (string.IsNullOrEmpty(code)) return QrLoginResult.Failed("approved without transaction_code");

            var completeJson = JsonSerializer.Serialize(new Dictionary<string, object?>
            {
                ["responses"] = new object[]
                {
                    new Dictionary<string, object?>
                    {
                        ["answer"] = new Dictionary<string, object?> { ["transaction_code"] = code },
                        ["code"] = "qr_identification",
                        ["context"] = QrContext(),
                        ["navigation"] = QrNavigation(),
                    },
                },
            });
            var url = href.StartsWith("http", StringComparison.OrdinalIgnoreCase) ? href : LoginTvBase + href;
            using var completeReq = new HttpRequestMessage(HttpMethod.Patch, url)
            {
                Content = new StringContent(completeJson, Encoding.UTF8, "application/json"),
            };
            using var completeResp = await Http.SendAsync(completeReq, ct).ConfigureAwait(false);
            var raw = await completeResp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            if (!completeResp.IsSuccessStatusCode) return QrLoginResult.Failed("complete HTTP " + (int)completeResp.StatusCode);
            using var doc = JsonDocument.Parse(raw);
            var access = FindString(doc.RootElement, "access_token");
            var refresh = FindString(doc.RootElement, "refresh_token");
            if (string.IsNullOrEmpty(access)) return QrLoginResult.Failed("no access_token in challenge response");
            var tokenJson = JsonSerializer.Serialize(new Dictionary<string, object?>
            {
                ["access_token"] = access,
                ["refresh_token"] = refresh,
            });
            return QrLoginResult.Confirmed(new ProviderCredentials { Token = tokenJson });
        }
        catch (Exception ex) { return QrLoginResult.Failed(ex.Message); }
    }

    private static string? FindString(JsonElement e, string name)
    {
        switch (e.ValueKind)
        {
            case JsonValueKind.Object:
                foreach (var p in e.EnumerateObject())
                {
                    if (p.Name == name && p.Value.ValueKind == JsonValueKind.String) return p.Value.GetString();
                    var v = FindString(p.Value, name);
                    if (v is not null) return v;
                }
                break;
            case JsonValueKind.Array:
                foreach (var item in e.EnumerateArray())
                {
                    var v = FindString(item, name);
                    if (v is not null) return v;
                }
                break;
        }
        return null;
    }

    /// <summary>Adopts a QR-login token blob ({"access_token":…,"refresh_token":…}).</summary>
    public void UseAccessToken(string? token)
    {
        if (string.IsNullOrWhiteSpace(token)) return;
        try
        {
            using var d = JsonDocument.Parse(token);
            var access = FindString(d.RootElement, "access_token");
            if (!string.IsNullOrEmpty(access))
                Http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", access);
        }
        catch { }
    }

    public void Dispose() { }
}

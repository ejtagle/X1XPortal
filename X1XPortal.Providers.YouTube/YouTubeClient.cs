using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json.Nodes;
using X1XPortalClient.Abstractions;
namespace X1XPortalClient.YouTube;

/// <summary>
/// Anonymous YouTube access (no login), ported from yuliskov/MediaServiceCore
/// (the YouTube library behind SmartTube):
///  - session bootstrap: GET https://www.youtube.com/sw.js_data with a random
///    VISITOR_INFO1_LIVE cookie → visitorData + device data,
///  - innertube player endpoint → streamingData.formats / adaptiveFormats
///    (plain stream URLs used as-is) + caption tracks,
///  - innertube search endpoint (TVHTML5 client, like SmartTube's search),
///  - SponsorBlock API for ad/sponsor skip segments.
/// Anonymous guest access only — no account, no cookies beyond VISITOR_INFO1_LIVE.
/// </summary>
public sealed class YouTubeClient : IDisposable
{
    // ── innertube constants (MediaServiceCore innertube/utils/Constants.kt) ──
    public const string WebApiKey = "AIzaSyAO_FJ2SlqU8Q4STEHLGCilw_Y9_11qcW8";
    public const string WebClientVersion = "2.20260907.06.00";
    public const string WebEmbeddedClientVersion = "2.20260908.01.00";
    public const string TvEmbeddedClientName = "TVHTML5_SIMPLY_EMBEDDED_PLAYER";
    public const string TvEmbeddedClientVersion = "2.0";
    public const string TvClientName = "TVHTML5";
    public const string TvClientVersion = "7.20260901.15.00";

    private const string UserAgentWeb =
        "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/124.0.0.0 Safari/537.36";
    private const string UserAgentWebEmbedded =
        "Mozilla/5.0 (Macintosh; Intel Mac OS X 10_15_7) AppleWebKit/605.1.15 (KHTML, like Gecko) Version/15.5 Safari/605.1.15,gzip(gfe)";
    private const string UserAgentTv =
        "Mozilla/5.0 (Linux armeabi-v7a; Android 7.1.2; Fire OS 6.0) Cobalt/22.lts.3.306369-gold (unlike Gecko) v8/8.8.278.8-jit gles Starboard/13, Amazon_ATV_mediatek8695_2019/NS6294 (Amazon, AFTMM, Wireless) com.amazon.firetv.youtube/22.3.r2.v66.0";

    private readonly HttpClient Http;

    public YouTubeClient() : this(null) { }

    public YouTubeClient(ProxyConfig? proxy)
    {
        Http = ProxySupport.CreateClient(proxy, h =>
        {
            h.AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate | DecompressionMethods.Brotli;
            h.UseCookies = true;
            h.CookieContainer = new CookieContainer();
            h.ServerCertificateCustomValidationCallback = (_, _, _, _) => true;
        });
    }

    private const string UserAgentAndroid = "com.google.android.youtube/21.26.364 (Linux; U; Android 11) gzip";
    private const string UserAgentIos = "com.google.ios.youtube/21.26.4 (iPhone16,2; U; CPU iOS 18_3_2 like Mac OS X;)";
    private const string UserAgentVisionos = "Mozilla/5.0 (Macintosh; Intel Mac OS X 15_7_3) AppleWebKit/605.1.15 (KHTML, like Gecko) Version/26.0 Safari/605.1.15";
    // VISIONOS needs its own innertube key (pytubefix) and returns plain (non-SABR)
    // stream URLs for anonymous sessions — the only anonymous client that does.
    private const string VisionosApiKey = "AIzaSyB-63vPrdThhKuerbB2N_l7Kwwcxj6yUAc";
    // ANDROID_VR (PipePipeExtractor client): anonymous, returns plain (non-SABR)
    // adaptive stream URLs that play as-is. A robust fallback when VISIONOS stops
    // working. No PO token / n-sig needed for its URLs.
    private const string UserAgentAndroidVr = "com.google.android.youtube/1.66.1 (Linux; U; Android 11) gzip";

    /// <summary>Client identity sent to innertube; picked per video by the resolver.</summary>
    private sealed record ClientProfile(string Name, string Version, string UserAgent, int ClientNameId, string? Referer, string? ApiKey = null);

    private static ClientProfile ProfileFor(string clientKey) => clientKey switch
    {
        "visionos" => new ClientProfile("VISIONOS", "1.04", UserAgentVisionos, 101, null, VisionosApiKey),
        "android_vr" => new ClientProfile("ANDROID_VR", "1.66.1", UserAgentAndroidVr, 28, null),
        "android" => new ClientProfile("ANDROID", "21.26.364", UserAgentAndroid, 3, null),
        "ios" => new ClientProfile("IOS", "21.26.4", UserAgentIos, 5, null),
        "tv_embedded" => new ClientProfile(TvEmbeddedClientName, TvEmbeddedClientVersion, UserAgentTv, 85, "https://www.youtube.com/tv"),
        "tv" => new ClientProfile(TvClientName, TvClientVersion, UserAgentTv, 7, "https://www.youtube.com/tv"),
        "web_embedded" => new ClientProfile("WEB_EMBEDDED_PLAYER", WebEmbeddedClientVersion, UserAgentWebEmbedded, 56, "https://www.youtube.com"),
        _ => new ClientProfile("WEB", WebClientVersion, UserAgentWeb, 1, "https://www.youtube.com"),
    };

    // ── session (visitorData) ──
    private string? _visitorData;
    private readonly SemaphoreSlim _sessionLock = new(1, 1);

    private static string RandomVisitorId()
    {
        const string alphabet = "ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789-_";
        Span<char> buf = stackalloc char[11];
        for (var i = 0; i < buf.Length; i++) buf[i] = alphabet[Random.Shared.Next(alphabet.Length)];
        return new string(buf);
    }

    /// <summary>Random nonce, same generator as the visitor id (used for the gapis ?t= parameter).</summary>
    private static string RandomNonce(int length)
    {
        const string alphabet = "ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789-_";
        Span<char> buf = stackalloc char[length];
        for (var i = 0; i < buf.Length; i++) buf[i] = alphabet[Random.Shared.Next(alphabet.Length)];
        return new string(buf);
    }

    private async Task EnsureSessionAsync(CancellationToken ct, ClientProfile? profile = null)
    {
        if (!string.IsNullOrEmpty(_visitorData)) return;
        await _sessionLock.WaitAsync(ct);
        try
        {
            if (!string.IsNullOrEmpty(_visitorData)) return;
            // 1) official visitor_id endpoint (what NewPipeExtractor does for every
            //    client): returns a REAL visitorData in responseContext.visitorData.
            _visitorData = await TryVisitorIdAsync(profile ?? ProfileFor("web"), ct);
            if (!string.IsNullOrEmpty(_visitorData)) return;
            // 2) sw.js_data bootstrap (SmartTube/MediaServiceCore style)
            var req = new HttpRequestMessage(HttpMethod.Get, "https://www.youtube.com/sw.js_data")
            {
                Headers =
                {
                    { "Accept-Language", "en-US" },
                    { "Referer", "https://www.youtube.com/sw.js" },
                    { "Accept", "*/*" },
                },
            };
            req.Headers.TryAddWithoutValidation("User-Agent", UserAgentWeb);
            req.Headers.TryAddWithoutValidation("Cookie", $"PREF=tz=Europe.Kiev;VISITOR_INFO1_LIVE={RandomVisitorId()};");
            try
            {
                using var resp = await Http.SendAsync(req, ct);
                resp.EnsureSuccessStatusCode();
                var json = await resp.Content.ReadAsStringAsync(ct);
                // sw.js_data = )]}' prefix + [["yt.sw.adr",null,[[ytcfg...]]]] —
                // deviceInfo = $[0][2][0][0], visitorData = deviceInfo[13] (positional,
                // exactly as MediaServiceCore's Session.getSessionData reads it).
                var trimmed = json.TrimStart();
                if (trimmed.StartsWith(")]}'", StringComparison.Ordinal)) trimmed = trimmed[4..];
                _visitorData = ExtractVisitorData(trimmed) ?? RandomVisitorId();
            }
            catch
            {
                _visitorData = RandomVisitorId();   // best effort — innertube still works with a fresh visitor id
            }
        }
        finally { _sessionLock.Release(); }
    }

    /// <summary>POST youtubei/v1/visitor_id — the official anonymous visitor endpoint
    /// (NewPipeExtractor.getVisitorDataFromInnertube). Returns a real visitorData or null.</summary>
    private async Task<string?> TryVisitorIdAsync(ClientProfile profile, CancellationToken ct)
    {
        try
        {
            var body = new JsonObject { ["context"] = BuildContext(profile) };
            using var req = new HttpRequestMessage(HttpMethod.Post,
                "https://www.youtube.com/youtubei/v1/visitor_id?prettyPrint=false")
            {
                Content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json"),
            };
            req.Headers.TryAddWithoutValidation("User-Agent", profile.UserAgent);
            req.Headers.TryAddWithoutValidation("Origin", "https://www.youtube.com");
            req.Headers.TryAddWithoutValidation("Cookie", "SOCS=CAE=");
            using var resp = await Http.SendAsync(req, ct);
            if (!resp.IsSuccessStatusCode) return null;
            var root = JsonNode.Parse(await resp.Content.ReadAsStringAsync(ct));
            return FindVisitorData(root);
        }
        catch { return null; }
    }

    private static string? ExtractVisitorData(string json)
    {
        try
        {
            var root = JsonNode.Parse(json);
            // positional: $[0][2][0][0] = deviceInfo, [13] = visitorData
            if (root is JsonArray top && top.Count > 0 && top[0] is JsonArray lvl0 && lvl0.Count > 2 && lvl0[2] is JsonArray ytcfg && ytcfg.Count > 0 && ytcfg[0] is JsonArray dev0 && dev0.Count > 0 && dev0[0] is JsonArray devInfo && devInfo.Count > 13)
            {
                if (devInfo[13] is JsonValue v && v.TryGetValue<string>(out var vd) && !string.IsNullOrEmpty(vd))
                    return vd;
            }
            // fallback: any named visitorData key
            return FindVisitorData(root);
        }
        catch { return null; }
    }

    private static string? FindVisitorData(JsonNode? node)
    {
        if (node is null) return null;
        if (node is JsonObject o)
        {
            if (o["visitorData"] is JsonValue v && v.TryGetValue<string>(out var vd) && !string.IsNullOrEmpty(vd))
                return vd;
            foreach (var kv in o)
            {
                if (kv.Value is null) continue;
                var r = FindVisitorData(kv.Value);
                if (r is not null) return r;
            }
        }
        else if (node is JsonArray a)
        {
            foreach (var child in a)
            {
                var r = FindVisitorData(child);
                if (r is not null) return r;
            }
        }
        return null;
    }

    private async Task<JsonObject> PostInnertubeAsync(string endpoint, JsonObject body, ClientProfile profile, CancellationToken ct,
        bool useGapis = false, string? extraQuery = null, string? formatVersion = null)
    {
        await EnsureSessionAsync(ct, profile);
        // NewPipe routes non-web clients through the gapis host (youtubei.googleapis.com)
        // with ?t=<nonce>&id=<videoId>; web clients use www.youtube.com with the api key.
        var url = useGapis
            ? $"https://youtubei.googleapis.com/youtubei/v1/{endpoint}?prettyPrint=false{(string.IsNullOrEmpty(extraQuery) ? "" : "&" + extraQuery)}"
            : $"https://www.youtube.com/youtubei/v1/{endpoint}?{(string.IsNullOrEmpty(profile.ApiKey) ? "" : $"key={profile.ApiKey}&")}prettyPrint=false";
        using var req = new HttpRequestMessage(HttpMethod.Post, url);
        req.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("*/*"));
        req.Headers.TryAddWithoutValidation("User-Agent", profile.UserAgent);
        req.Headers.TryAddWithoutValidation("Origin", "https://www.youtube.com");
        // consent cookie on every innertube call (NewPipe sends SOCS=CAE= everywhere)
        req.Headers.TryAddWithoutValidation("Cookie", "SOCS=CAE=");
        if (!string.IsNullOrEmpty(formatVersion))
            req.Headers.TryAddWithoutValidation("X-Goog-Api-Format-Version", formatVersion);
        req.Headers.TryAddWithoutValidation("X-Goog-Visitor-Id", _visitorData);
        req.Headers.TryAddWithoutValidation("X-Youtube-Client-Name", profile.ClientNameId.ToString());
        req.Headers.TryAddWithoutValidation("X-Youtube-Client-Version", profile.Version);
        req.Content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json");
        var json = await Http.SendAsync(req, ct);
        var text = await json.Content.ReadAsStringAsync(ct);
        if (!json.IsSuccessStatusCode)
            throw new HttpRequestException($"innertube {endpoint} HTTP {(int)json.StatusCode}");
        return JsonNode.Parse(text)?.AsObject() ?? throw new HttpRequestException("innertube empty response");
    }

    private JsonObject BuildContext(ClientProfile profile, string? screen = null, string clientKey = "")
    {
        var isAndroid = clientKey == "android" || profile.Name == "ANDROID";
        var isIos = clientKey == "ios" || profile.Name == "IOS";
        var isTv = clientKey.StartsWith("tv") || profile.Name.StartsWith("TV");
        var isVisionos = clientKey == "visionos" || profile.Name == "VISIONOS";
        var client = new JsonObject
        {
            ["hl"] = "en",
            ["gl"] = "US",
            ["visitorData"] = _visitorData ?? RandomVisitorId(),
            ["clientName"] = profile.Name,
            ["clientVersion"] = profile.Version,
            ["osName"] = isVisionos ? "visionOS" : isAndroid ? "Android" : isIos ? "iPhone" : isTv ? "Android" : "Macintosh",
            ["osVersion"] = isVisionos ? "26.5.23O471" : isAndroid ? "11" : isIos ? "18.3.2.22D82" : isTv ? "11" : "10_15_7",
            ["userAgent"] = profile.UserAgent,
            ["platform"] = isVisionos ? "MOBILE" : isTv ? "TV" : isAndroid || isIos ? "MOBILE" : "DESKTOP",
            ["clientFormFactor"] = "UNKNOWN_FORM_FACTOR",
            ["userInterfaceTheme"] = "USER_INTERFACE_THEME_LIGHT",
            ["timeZone"] = "Europe/Kiev",
            ["originalUrl"] = "https://www.youtube.com",
            ["browserName"] = isTv ? "Cobalt" : isAndroid || isIos ? profile.Name : "Chrome",
            ["browserVersion"] = isTv ? "22.lts.3.306369-gold" : isAndroid || isIos ? profile.Version : "124.0.0.0",
            ["utcOffsetMinutes"] = -(int)TimeZoneInfo.Local.BaseUtcOffset.TotalMinutes,
            ["memoryTotalKbytes"] = "8000000",
            ["mainAppWebInfo"] = new JsonObject
            {
                ["graftUrl"] = "https://www.youtube.com",
                ["pwaInstallabilityStatus"] = "PWA_INSTALLABILITY_STATUS_UNKNOWN",
                ["webDisplayMode"] = "WEB_DISPLAY_MODE_BROWSER",
                ["isWebNativeShareAvailable"] = true,
            },
        };
        if (isAndroid) client["androidSdkVersion"] = 30;
        if (isVisionos) { client["deviceMake"] = "Apple"; client["deviceModel"] = "RealityDevice17,1"; }
        if (screen is not null) client["clientScreen"] = screen;
        return new JsonObject
        {
            ["client"] = client,
            ["user"] = new JsonObject { ["enableSafetyMode"] = false, ["lockedSafetyMode"] = false },
            ["request"] = new JsonObject { ["useSsl"] = true, ["internalExperimentFlags"] = new JsonArray() },
        };
    }

    // ── search ──

    /// <summary>Search YouTube (innertube search, TV client as SmartTube uses).
    /// Results are video items only.</summary>
    public async Task<List<YouTubeSearchResult>> SearchAsync(string query, int limit = 25, CancellationToken ct = default)
    {
        var profile = ProfileFor("tv");
        var body = new JsonObject
        {
            ["context"] = BuildContext(profile, screen: "WATCH"),
            ["query"] = query,
            ["racyCheckOk"] = true,
            ["contentCheckOk"] = true,
        };
        var root = await PostInnertubeAsync("search", body, profile, ct);
        return ParseSearchResults(root, limit);
    }

    /// <summary>Trending videos: the innertube browse endpoint with the
    /// FEtrending browseId is unreliable for anonymous sessions (400 without a
    /// warmed visitor id), so the feed is built from the search endpoint with
    /// broad terms — same shape as any search, always works.</summary>
    public async Task<List<YouTubeSearchResult>> GetTrendingAsync(int limit = 25, CancellationToken ct = default)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var results = new List<YouTubeSearchResult>();
        foreach (var q in new[] { "trending", "top 10", "new", "trailer", "movie" })
        {
            if (results.Count >= limit) break;
            try
            {
                foreach (var r in await SearchAsync(q, 10, ct).ConfigureAwait(false))
                    if (seen.Add(r.VideoId)) results.Add(r);
            }
            catch { /* a failing term just yields nothing */ }
        }
        return results.Take(limit).ToList();
    }

    private List<YouTubeSearchResult> ParseSearchResults(JsonNode root, int limit)
    {
        var results = new List<YouTubeSearchResult>();
        WalkForRenderers(root, rendererNames, (r) =>
        {
            if (results.Count >= limit) return false;
            // legacy renderers (compactVideoRenderer / gridVideoRenderer)
            if (YouTubeJson.GetStr(r, "videoId") is { } vid)
            {
                var title = YouTubeJson.TextItem(r, "title") ?? "";
                var author = YouTubeJson.TextItem(r, "shortBylineText") ?? YouTubeJson.TextItem(r, "longBylineText") ?? "";
                var duration = YouTubeJson.GetStr(r, "lengthText");
                var views = YouTubeJson.GetStr(r, "viewCountText") ?? YouTubeJson.GetStr(r, "shortViewCountText");
                var thumbArr = YouTubeJson.GetArr(r, "thumbnail", "thumbnails");
                var thumb = thumbArr is { Count: > 0 } && thumbArr[^1]?["url"] is JsonNode tu ? tu.ToString() : null;
                results.Add(new YouTubeSearchResult(vid, title, author, duration, views, thumb));
                return true;
            }
            // lockupViewModel (current YouTube TV/web search layout)
            if (YouTubeJson.GetStr(r, "contentType") == "LOCKUP_CONTENT_TYPE_VIDEO" &&
                YouTubeJson.GetStr(r, "contentId") is { } lvid)
            {
                var meta = YouTubeJson.GetObj(r, "metadata", "lockupMetadataViewModel");
                var title = YouTubeJson.GetStr(meta, "title", "content") ?? "";
                var author = "";
                var views = "";
                var rows = YouTubeJson.GetArr(meta, "metadata", "contentMetadataViewModel", "metadataRows");
                if (rows is { Count: > 0 } && rows[0]?["metadataParts"] is JsonArray parts)
                {
                    foreach (var p in parts.OfType<JsonObject>())
                    {
                        var t = YouTubeJson.GetStr(p, "text", "content");
                        if (string.IsNullOrEmpty(t)) continue;
                        if (author.Length == 0) author = t;
                        else if (views.Length == 0) views = t;
                    }
                }
                var duration = FirstBadgeText(r);
                var thumbArr = YouTubeJson.GetArr(r, "contentImage", "thumbnailViewModel", "image", "sources");
                var thumb = thumbArr is { Count: > 0 } && thumbArr[^1]?["url"] is JsonNode tu2 ? tu2.ToString() : null;
                results.Add(new YouTubeSearchResult(lvid, title, author, duration, views, thumb));
                return true;
            }
            return true;
        });
        return results;
    }

    private static string? FirstBadgeText(JsonNode r)
    {
        var overlays = YouTubeJson.GetArr(r, "contentImage", "thumbnailViewModel", "overlays");
        if (overlays is null) return null;
        foreach (var ov in overlays.OfType<JsonObject>())
        {
            var badges = YouTubeJson.GetArr(ov, "thumbnailBottomOverlayViewModel", "badges");
            if (badges is null) continue;
            foreach (var b in badges.OfType<JsonObject>())
            {
                var t = YouTubeJson.GetStr(b, "thumbnailBadgeViewModel", "text");
                if (!string.IsNullOrEmpty(t)) return t;
            }
        }
        return null;
    }

    private static readonly HashSet<string> rendererNames = new(StringComparer.Ordinal)
    {
        "compactVideoRenderer", "gridVideoRenderer", "pivotVideoRenderer", "lockupViewModel",
    };

    private static void WalkForRenderers(JsonNode? node, HashSet<string> names, Func<JsonObject, bool> visit)
    {
        switch (node)
        {
            case JsonObject o:
                foreach (var (k, v) in o)
                {
                    if (names.Contains(k) && v is JsonObject renderer && visit(renderer)) return;
                    WalkForRenderers(v, names, visit);
                }
                break;
            case JsonArray a:
                foreach (var item in a) WalkForRenderers(item, names, visit);
                break;
        }
    }

    // ── player / stream extraction ──

    /// <summary>Fetch the innertube player response for a video with one client profile.
    /// Returns null when the response is unplayable for that client.</summary>
    public async Task<YouTubeVideoInfo?> GetVideoInfoAsync(string videoId, string clientKey, CancellationToken ct = default, string? reloadContextJson = null)
    {
        var profile = ProfileFor(clientKey);
        var body = new JsonObject
        {
            ["videoId"] = videoId,
            ["contentCheckOk"] = true,
            ["racyCheckOk"] = true,
            ["context"] = BuildContext(profile, screen: "WATCH", clientKey: clientKey),
        };
        // SABR RELOAD_PLAYER_RESPONSE: send the server's reload context back so the
        // player response is re-issued for the current SABR session. Without it the
        // server keeps answering RELOAD and sends no media. (Same shape as
        // LuanRT/googlevideo: playbackContext.reloadPlaybackContext = the part-46
        // ReloadPlaybackContext — token included.)
        if (reloadContextJson is not null)
        {
            body["playbackContext"] = new JsonObject
            {
                ["reloadPlaybackContext"] = JsonNode.Parse(reloadContextJson)!,
            };
        }
        JsonObject root;
        // NewPipe shape: VISIONOS player requests go to the gapis host with
        // ?t=<random nonce>&id=<videoId> and header X-Goog-Api-Format-Version: 2.
        var isVisionos = clientKey == "visionos";
        try
        {
            root = await PostInnertubeAsync("player", body, profile, ct,
                useGapis: isVisionos,
                extraQuery: isVisionos ? $"t={RandomNonce(12)}&id={videoId}" : null,
                formatVersion: isVisionos ? "2" : null);
        }
        catch
        {
            return null;
        }

        var playStatus = YouTubeJson.GetStr(root, "playabilityStatus", "status") ?? "UNKNOWN";
        if (playStatus != "OK")
            return new YouTubeVideoInfo(videoId, YouTubeJson.GetStr(root, "videoDetails", "title") ?? "",
                YouTubeJson.GetStr(root, "videoDetails", "author") ?? "", 0, false, playStatus,
                YouTubeJson.GetStr(root, "playabilityStatus", "reason"), null,
                [], [], null, null, []);

        var formats = ParseFormats(YouTubeJson.GetArr(root, "streamingData", "formats"));
        var adaptive = ParseFormats(YouTubeJson.GetArr(root, "streamingData", "adaptiveFormats"));
        var captions = ParseCaptions(root);
        var info = new YouTubeVideoInfo(
            videoId,
            YouTubeJson.GetStr(root, "videoDetails", "title") ?? "",
            YouTubeJson.GetStr(root, "videoDetails", "author") ?? "",
            YouTubeJson.GetLong(root, "videoDetails", "lengthSeconds"),
            YouTubeJson.GetBool(root, "videoDetails", "isLiveContent"),
            playStatus, null,
            YouTubeJson.GetStr(root, "videoDetails", "shortDescription"),
            formats, adaptive,
            YouTubeJson.GetStr(root, "streamingData", "hlsManifestUrl"),
            YouTubeJson.GetStr(root, "streamingData", "dashManifestUrl"),
            captions,
            YouTubeJson.GetStr(root, "streamingData", "serverAbrStreamingUrl"),
            YouTubeJson.GetStr(root, "playerConfig", "mediaCommonConfig", "mediaUstreamerRequestConfig", "videoPlaybackUstreamerConfig"),
            clientKey);
        // WEB-family clients serve stream URLs whose `n=` must be decoded before the
        // URL works. When the n-sig solver has a transform, decache those URLs in
        // place; otherwise the URLs are returned as-is (and simply won't play).
        if (IsWebFamily(clientKey))
            info = DecacheNUrls(info);
        return info.HasPlayableData ? info : null;
    }

    private static bool IsWebFamily(string clientKey) =>
        clientKey is "web" or "web_embedded" or "tv_embedded" or "tv";

    /// <summary>Decode the `n=` parameter of every plain stream URL with the n-sig
    /// solver (best-effort: URLs whose n cannot be decoded are left untouched).</summary>
    private static YouTubeVideoInfo DecacheNUrls(YouTubeVideoInfo info)
    {
        if (!NsigSolver.Available) return info;
        YtFormat Decache(YtFormat f)
        {
            if (!f.HasPlainUrl || f.Url is null || !f.Url.Contains("n=")) return f;
            var decoded = TryDecacheUrl(f.Url);
            return decoded is null ? f : f with { Url = decoded };
        }
        var formats = info.Formats.Select(Decache).ToList();
        var adaptive = info.AdaptiveFormats.Select(Decache).ToList();
        return info with { Formats = formats, AdaptiveFormats = adaptive };
    }

    /// <summary>Extract the `n=` value from a googlevideo URL, run it through the
    /// n-sig solver and rebuild the URL with the decoded n. Returns null when the
    /// solver has no transform or the URL has no n.</summary>
    private static string? TryDecacheUrl(string url)
    {
        var q = url.IndexOf('?');
        if (q < 0) return null;
        var query = url[(q + 1)..];
        string? nValue = null;
        foreach (var part in query.Split('&'))
        {
            var eq = part.IndexOf('=');
            if (eq > 0 && part[..eq] == "n") { nValue = part[(eq + 1)..]; break; }
        }
        if (string.IsNullOrEmpty(nValue)) return null;
        var decoded = NsigSolver.Transform(nValue);
        if (string.IsNullOrEmpty(decoded) || decoded == nValue) return null;
        return url.Replace($"n={nValue}", $"n={decoded}", StringComparison.Ordinal);
    }

    /// <summary>Android reel fallback (PipePipeExtractor: POST reel/reel_item_watch with
    /// the ANDROID client on gapis). Returns a SABR-capable info (streamer URL + itags,
    /// no plain urls) or null. Last-resort path for videos where the player endpoint
    /// gives nothing usable.</summary>
    public async Task<YouTubeVideoInfo?> GetReelVideoInfoAsync(string videoId, CancellationToken ct = default)
    {
        var profile = ProfileFor("android");
        var body = new JsonObject
        {
            ["playerRequest"] = new JsonObject
            {
                ["videoId"] = videoId,
                ["cpn"] = RandomNonce(16),
                ["contentCheckOk"] = true,
                ["racyCheckOk"] = true,
            },
            ["disablePlayerResponse"] = false,
            ["context"] = BuildContext(profile, screen: "WATCH", clientKey: "android"),
        };
        JsonObject root;
        try
        {
            root = await PostInnertubeAsync("reel/reel_item_watch", body, profile, ct,
                useGapis: true, extraQuery: $"t={RandomNonce(12)}&id={videoId}&$fields=playerResponse");
        }
        catch
        {
            return null;
        }
        // the response nests the player response under playerResponse
        root = YouTubeJson.GetObj(root, "playerResponse") ?? root;

        var playStatus = YouTubeJson.GetStr(root, "playabilityStatus", "status") ?? "UNKNOWN";
        if (playStatus != "OK") return null;

        var formats = ParseFormats(YouTubeJson.GetArr(root, "streamingData", "formats"));
        var adaptive = ParseFormats(YouTubeJson.GetArr(root, "streamingData", "adaptiveFormats"));
        var info = new YouTubeVideoInfo(
            videoId,
            YouTubeJson.GetStr(root, "videoDetails", "title") ?? "",
            YouTubeJson.GetStr(root, "videoDetails", "author") ?? "",
            YouTubeJson.GetLong(root, "videoDetails", "lengthSeconds"),
            YouTubeJson.GetBool(root, "videoDetails", "isLiveContent"),
            playStatus, null,
            YouTubeJson.GetStr(root, "videoDetails", "shortDescription"),
            formats, adaptive,
            YouTubeJson.GetStr(root, "streamingData", "hlsManifestUrl"),
            YouTubeJson.GetStr(root, "streamingData", "dashManifestUrl"),
            [],
            YouTubeJson.GetStr(root, "streamingData", "serverAbrStreamingUrl"),
            YouTubeJson.GetStr(root, "playerConfig", "mediaCommonConfig", "mediaUstreamerRequestConfig", "videoPlaybackUstreamerConfig"),
            "android");
        return info.HasPlayableData ? info : null;
    }

    private static List<YtFormat> ParseFormats(JsonArray? arr)
    {
        var list = new List<YtFormat>();
        if (arr is null) return list;
        foreach (var item in arr.OfType<JsonObject>())
        {
            // Keep url-less entries too: in SABR-only responses (ANDROID/IOS
            // anonymous) adaptiveFormats entries carry itag/mimeType/bitrate/height
            // but no url — playback goes through the SABR streamer. Consumers that
            // need a plain url filter on HasPlainUrl themselves.
            var url = YouTubeJson.GetStr(item, "url");
            var mime = YouTubeJson.GetStr(item, "mimeType") ?? "";
            var isVideo = mime.StartsWith("video/", StringComparison.OrdinalIgnoreCase);
            var isAudio = mime.StartsWith("audio/", StringComparison.OrdinalIgnoreCase);
            list.Add(new YtFormat(
                YouTubeJson.GetStr(item, "itag") ?? "",
                string.IsNullOrWhiteSpace(url) ? null : url,
                mime,
                YouTubeJson.GetInt(item, "width"),
                YouTubeJson.GetInt(item, "height"),
                YouTubeJson.GetLong(item, "bitrate") != 0 ? YouTubeJson.GetLong(item, "bitrate") : YouTubeJson.GetLong(item, "averageBitrate"),
                YouTubeJson.GetLong(item, "contentLength"),
                YouTubeJson.GetStr(item, "qualityLabel"),
                isVideo,
                isAudio,
                YouTubeJson.GetStr(item, "audioTrack", "id"),
                (YouTubeJson.GetObj(item, "audioTrack") is { } atObj ? YouTubeJson.TextItem(atObj, "displayName") : null)
                    ?? YouTubeJson.GetStr(item, "audioTrack", "id"),
                YouTubeJson.GetBool(item, "audioTrack", "audioIsDefault")));
        }
        return list;
    }

    private static List<YtCaption> ParseCaptions(JsonNode root)
    {
        var list = new List<YtCaption>();
        var tracks = YouTubeJson.GetArr(root, "captions", "playerCaptionsTracklistRenderer", "captionTracks");
        if (tracks is null) return list;
        foreach (var t in tracks.OfType<JsonObject>())
        {
            var baseUrl = YouTubeJson.GetStr(t, "baseUrl");
            if (string.IsNullOrWhiteSpace(baseUrl)) continue;
            if (baseUrl.StartsWith("/", StringComparison.Ordinal)) baseUrl = "https://www.youtube.com" + baseUrl;
            // ask YouTube for WebVTT (the portal hands VTT/SRT files to the players).
            // the baseUrl may already carry fmt=srv3 (XML) — replace, don't duplicate.
            baseUrl = System.Text.RegularExpressions.Regex.Replace(baseUrl, "[?&]fmt=[^&]*", "");
            baseUrl += baseUrl.Contains('?') ? "&fmt=vtt" : "?fmt=vtt";
            var name = YouTubeJson.TextItem(t, "name") ?? "";
            var isAuto = string.Equals(YouTubeJson.GetStr(t, "kind"), "asr", StringComparison.OrdinalIgnoreCase)
                         || name.EndsWith("*", StringComparison.Ordinal);
            var lang = YouTubeJson.GetStr(t, "languageCode") ?? "";
            if (string.IsNullOrEmpty(name)) name = lang;
            list.Add(new YtCaption(lang, name, baseUrl, isAuto));
        }
        return list;
    }

    // ── SponsorBlock (ad/sponsor skipping) ──

    /// <summary>Fetch community skip segments. Failures are silent (skip is best-effort).</summary>
    public async Task<List<SbSegment>> GetSponsorSegmentsAsync(string videoId, CancellationToken ct = default)
    {
        try
        {
            var req = new HttpRequestMessage(HttpMethod.Get,
                $"https://sponsor.ajay.app/api/skipSegments?videoID={Uri.EscapeDataString(videoId)}")
            {
                Headers = { { "Accept", "application/json" } },
            };
            req.Headers.TryAddWithoutValidation("User-Agent", UserAgentWeb);
            var json = await Http.SendAsync(req, ct);
            if (!json.IsSuccessStatusCode) return [];
            var arr = JsonNode.Parse(await json.Content.ReadAsStringAsync(ct)) as JsonArray;
            if (arr is null) return [];
            var result = new List<SbSegment>();
            foreach (var seg in arr.OfType<JsonObject>())
            {
                var segArr = seg["segment"] as JsonArray;
                if (segArr is not { Count: >= 2 }) continue;
                if (segArr[0] is not JsonValue s0 || !s0.TryGetValue<double>(out var start)) continue;
                if (segArr[1] is not JsonValue s1 || !s1.TryGetValue<double>(out var end)) continue;
                var category = YouTubeJson.GetStr(seg, "category") ?? "unknown";
                result.Add(new SbSegment(category, start, end));
            }
            return result;
        }
        catch { return []; }
    }

    public void Dispose() { }
}

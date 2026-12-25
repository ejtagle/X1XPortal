using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using X1XPortalClient.Abstractions;

namespace X1XPortalClient.CanelaTV;

/// <summary>One Canela TV search hit.</summary>
public sealed record CanelaHit(
    string ItemId, string ContentType, string Title, string? Synopsis,
    int Year, int RuntimeSeconds, string? Genre, string? Thumb);

/// <summary>One HLS rendition of a Canela stream (master playlist variant).</summary>
public sealed record CanelaVariant(long Bandwidth, int Height, string Url);

/// <summary>Skip marker ("mar") entry: intro / credits ranges in seconds.</summary>
public sealed record CanelaMarker(string Kind, double Start, double End);

/// <summary>First episode resolved for a series (playback target).</summary>
public sealed record CanelaEpisode(
    string Id, string Title, int SeasonNumber, int EpisodeNumber, int RuntimeSeconds,
    IReadOnlyList<CanelaMarker> Markers);

/// <summary>One scheduled TV program inside a channel's airing list.</summary>
public sealed record CanelaProgram(string Title, DateTimeOffset Start, DateTimeOffset End);

/// <summary>One Canela TV live channel (free EPG feed + signed live stream).</summary>
public sealed record CanelaLiveChannel(
    string Id, string Name, string? Thumb, IReadOnlyList<CanelaProgram> Programs);

/// <summary>Full metadata for one Canela TV catalog item.</summary>
public sealed record CanelaItem(
    string Id, string ContentType, string Title, string? Description,
    int Year, int RuntimeSeconds, string? Genre, string? Director,
    IReadOnlyList<CanelaMarker> Markers);

/// <summary>
/// Canela TV client. Reverse-engineered from the public web app
/// (canela.tv, Angular bundle) and verified live in December 2026. Canela
/// runs on the QuickPlay platform; all content is free (SVOD, package
/// "urn:package:free") and needs NO account. The anonymous login chain is:
///
///   1. platform token   POST auth-platform.edge.api.canela.tv/oauth2/token
///                       form: client_id=webclient-ui-app &amp; client_secret=…
///                       &amp; grant_type=client_credentials &amp; audience=edge-service
///   2. guest QPAT       POST auth-gw.edge.api.canela.tv/platform/access/token
///                       {deviceId, deviceName:"web"}  (Bearer platform token
///                       + X-Client-Id: canela-canela-web)
///   3. device register  POST device-register-service.edge.api.canela.tv/device/app/register
///                       {uniqueId}  →  {deviceId, secret, expiry}
///   4. device JWT       HS256(secret) with {deviceId, aud:"playback-auth-service",
///                       iat, exp:iat+expiry}  (expiry is only ~30 s)
///   5. playback auth    POST playback-auth-service.edge.api.canela.tv/media/content/authorize
///                       Bearer + X-Client-Id + X-Authorization(guest) + X-Device-Id(device JWT)
///                       body {contentId, contentTypeId:"vod", catalogType, mediaFormat:"hls",
///                             drm:"none", delivery:"streaming", device…}
///                       →  data.contentUrl = signed Brightcove/SSAI HLS master
///
/// Catalog endpoints all take the web policy query string
/// (reg=&lt;country&gt;&amp;acl=en&amp;dt=web&amp;ipr=true&amp;client=canela-canela-web&amp;pf=main):
///
///   search   GET search-cdn…/content/search?mode=detail&amp;st=published&amp;term=…
///   detail   GET data-store-cdn…/content/urn/resource/catalog/{cty}/{id}
///   seasons  GET data-store-cdn…/content/series/{id}/seasons?…
///   episodes GET data-store-cdn…/content/series/{id}/episodes?seasonId=…
///
/// Item ids are "{contentType}/{guid}" (movie / tvseries / tvepisode).
/// Series are played through their first episode.
/// </summary>
public sealed class CanelaClient : IDisposable
{
    private const string OAuthUrl = "https://auth-platform.edge.api.canela.tv/oauth2/token";
    private const string GuestQpatUrl = "https://auth-gw.edge.api.canela.tv/platform/access/token";
    private const string DeviceRegisterUrl = "https://device-register-service.edge.api.canela.tv/device/app/register";
    private const string ContentAuthUrl = "https://playback-auth-service.edge.api.canela.tv/media/content/authorize";
    private const string SearchUrl = "https://search-cdn.cms.api.canela.tv";
    private const string MetadataUrl = "https://data-store-cdn.cms.api.canela.tv";
    private const string EpgUrl = "https://data-store-cdn.cms.api.canela.tv/content/epg";
    private const string ImageResizerUrl = "https://image-resizer-cloud-cdn.cms.api.canela.tv";
    private const string LaunchConfigUrl = "https://config-service-cdn.cms.api.canela.tv/launch/config?device=web&client=canela-canela-web";

    private const string ClientId = "webclient-ui-app";
    private const string ClientSecret = "59b587d5-efe2-481f-a687-51042bb87bad";
    private const string XClientId = "canela-canela-web";
    private const string DeviceName = "web";
    private const string UserAgent =
        "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/122.0.0.0 Safari/537.36";

    private readonly HttpClient Http;

    public CanelaClient() : this(null) { }

    public CanelaClient(ProxyConfig? proxy)
    {
        // PooledConnectionLifetime is a SocketsHttpHandler setting; the shared
        // bridge handler cannot expose it, so only the handler-valid settings
        // are applied here.
        Http = ProxySupport.CreateClient(proxy, h =>
        {
            h.AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate | DecompressionMethods.Brotli;
        });
        Http.DefaultRequestHeaders.UserAgent.ParseAdd(UserAgent);
    }

    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly string _deviceId = Guid.NewGuid().ToString();
    private string _oauth = "";
    private DateTimeOffset _oauthExpiry = DateTimeOffset.MinValue;
    private string _region = "";

    // ── catalog ──────────────────────────────────────────────────────────

    /// <summary>Search movies and series. Item ids are "{cty}/{guid}".</summary>
    public async Task<List<CanelaHit>> SearchAsync(string query, int limit, CancellationToken ct)
    {
        var region = await GetRegionAsync(ct).ConfigureAwait(false);
        var url = $"{SearchUrl}/content/search?mode=detail&st=published&term={Uri.EscapeDataString(query)}" +
                  $"&cty=&pageNumber=1&pageSize={limit}&{Policy(region)}";
        using var doc = await GetJsonAsync(url, ct).ConfigureAwait(false);
        var list = new List<CanelaHit>();
        if (!doc.RootElement.TryGetProperty("data", out var data) || data.ValueKind != JsonValueKind.Array)
            return list;

        foreach (var it in data.EnumerateArray())
        {
            if (it.ValueKind != JsonValueKind.Object) continue;
            var id = GetString(it, "id");
            if (string.IsNullOrEmpty(id)) continue;
            var cty = GetString(it, "cty") ?? "movie";
            var title = GetLocalizedName(it, "lon", "lodn") ?? id;
            var synopsis = GetLocalizedName(it, "lod", "losd", "lold");
            var year = GetInt(it, "r") ?? 0;
            var runtime = GetInt(it, "rt") ?? 0;
            var genre = string.Join(", ", GetLocalizedNames(it, "log"));
            var thumb = ImageUrl(id, "0-7x10", GetString(it, "ut"));
            list.Add(new CanelaHit(
                ItemId: $"{cty}/{id}",
                ContentType: cty,
                Title: title,
                Synopsis: synopsis,
                Year: year,
                RuntimeSeconds: runtime,
                Genre: genre.Length > 0 ? genre : null,
                Thumb: thumb));
            if (list.Count >= limit) break;
        }
        return list;
    }

    /// <summary>Fetch one item's full metadata (movie / tvseries / tvepisode).</summary>
    public async Task<CanelaItem?> GetItemAsync(string itemId, CancellationToken ct)
    {
        if (!TrySplitId(itemId, out var cty, out var id)) return null;
        try
        {
            var region = await GetRegionAsync(ct).ConfigureAwait(false);
            var url = $"{MetadataUrl}/content/urn/resource/catalog/{Uri.EscapeDataString(cty)}/" +
                      $"{Uri.EscapeDataString(id)}?{Policy(region)}";
            using var doc = await GetJsonAsync(url, ct).ConfigureAwait(false);
            if (!doc.RootElement.TryGetProperty("data", out var data) || data.ValueKind != JsonValueKind.Object)
                return null;
            return ParseItem(data, cty);
        }
        catch { return null; }
    }

    /// <summary>Resolve the first episode (season ascending, episode ascending) of a series.</summary>
    public async Task<CanelaEpisode?> GetFirstEpisodeAsync(string seriesId, CancellationToken ct)
    {
        try
        {
            var region = await GetRegionAsync(ct).ConfigureAwait(false);
            var pol = Policy(region);
            var seasonsUrl = $"{MetadataUrl}/content/series/{Uri.EscapeDataString(seriesId)}/seasons" +
                             $"?pageNumber=1&pageSize=30&sortBy=snum&sortOrder=asc&{pol}";
            using var sdoc = await GetJsonAsync(seasonsUrl, ct).ConfigureAwait(false);

            string seasonId = "";
            int seasonNumber = 1;
            if (sdoc.RootElement.TryGetProperty("data", out var seasons) && seasons.ValueKind == JsonValueKind.Array)
                foreach (var s in seasons.EnumerateArray())
                {
                    seasonId = GetString(s, "id") ?? "";
                    seasonNumber = GetInt(s, "snum") ?? 1;
                    break;
                }

            var epsUrl = $"{MetadataUrl}/content/series/{Uri.EscapeDataString(seriesId)}/episodes" +
                         $"?seasonId={Uri.EscapeDataString(seasonId)}&pageNumber=1&pageSize=15" +
                         $"&sortBy=epz&sortOrder=asc&{pol}";
            using var edoc = await GetJsonAsync(epsUrl, ct).ConfigureAwait(false);
            if (!edoc.RootElement.TryGetProperty("data", out var eps) || eps.ValueKind != JsonValueKind.Array)
                return null;

            foreach (var ep in eps.EnumerateArray())
            {
                var epId = GetString(ep, "id");
                if (string.IsNullOrEmpty(epId)) continue;
                return new CanelaEpisode(
                    Id: epId,
                    Title: GetLocalizedName(ep, "lon", "lodn") ?? epId,
                    SeasonNumber: GetInt(ep, "snum") ?? seasonNumber,
                    EpisodeNumber: GetInt(ep, "epnum") ?? 1,
                    RuntimeSeconds: GetInt(ep, "rt") ?? 0,
                    Markers: GetMarkers(ep));
            }
        }
        catch { /* fall through */ }
        return null;
    }

    // ── live channels ─────────────────────────────────────────────────────

    /// <summary>Free EPG feed → live channels with their scheduled programs.
    /// The service wants UTC ISO-8601 datetimes (Z); other offsets are rejected.
    /// Returns an empty list when the feed is unavailable.</summary>
    public async Task<List<CanelaLiveChannel>> GetLiveChannelsAsync(int limit, CancellationToken ct)
    {
        try
        {
            var region = await GetRegionAsync(ct).ConfigureAwait(false);
            var start = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            // The service accepts strict UTC ISO-8601 with the Z suffix only.
            var startIso = DateTimeOffset.FromUnixTimeSeconds(start).UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture);
            var endIso = DateTimeOffset.FromUnixTimeSeconds(start + 86400).UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture);
            var url = $"{EpgUrl}?start={startIso}&end={endIso}&{Policy(region)}";
            using var doc = await GetJsonAsync(url, ct).ConfigureAwait(false);
            var list = new List<CanelaLiveChannel>();
            if (!doc.RootElement.TryGetProperty("data", out var data) || data.ValueKind != JsonValueKind.Array)
                return list;
            foreach (var ch in data.EnumerateArray())
            {
                var id = GetString(ch, "cid");
                if (string.IsNullOrEmpty(id)) continue;
                var name = GetLocalizedName(ch, "lon") ?? id;
                var thumb = ImageUrl(id, "0-16x9", GetString(ch, "ut"));
                var programs = new List<CanelaProgram>();
                if (ch.TryGetProperty("airing", out var air) && air.ValueKind == JsonValueKind.Array)
                {
                    foreach (var a in air.EnumerateArray())
                    {
                        var title = (a.TryGetProperty("pgm", out var pgm) && pgm.ValueKind == JsonValueKind.Object
                                ? GetLocalizedName(pgm, "lon")
                                : null)
                                    ?? GetLocalizedName(a, "lon")
                                    ?? GetString(a, "id") ?? "";
                        if (TryGetIso(a, "sc_st_dt", out var st) && TryGetIso(a, "sc_ed_dt", out var en))
                            programs.Add(new CanelaProgram(title, st, en));
                    }
                    programs.Sort((x, y) => x.Start.CompareTo(y.Start));
                }
                list.Add(new CanelaLiveChannel(id, name, thumb, programs));
                if (list.Count >= limit) break;
            }
            return list;
        }
        catch { return new List<CanelaLiveChannel>(); }
    }

    private static bool TryGetIso(JsonElement e, string name, out DateTimeOffset value)
    {
        value = default;
        var s = GetString(e, name);
        return !string.IsNullOrEmpty(s) && DateTimeOffset.TryParse(
            s, CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out value);
    }

    // ── playback ─────────────────────────────────────────────────────────

    /// <summary>Authorize anonymous VOD playback and return the signed HLS master URL.
    /// <paramref name="catalogType"/> is "movie" or "tvepisode".</summary>
    public Task<string?> AuthorizePlaybackAsync(string contentId, string catalogType, CancellationToken ct)
        => AuthorizeCoreAsync(contentId, "vod", catalogType, playbackMode: null, ct);

    /// <summary>Authorize a live channel (anonymous) and return the signed HLS
    /// live master URL. The service requires playbackMode=live for channels.</summary>
    public Task<string?> AuthorizeLiveAsync(string contentId, CancellationToken ct)
        => AuthorizeCoreAsync(contentId, "live", "channel", playbackMode: "live", ct);

    private async Task<string?> AuthorizeCoreAsync(
        string contentId, string contentTypeId, string catalogType, string? playbackMode, CancellationToken ct)
    {
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var oauth = await EnsureOAuthAsync(ct).ConfigureAwait(false);
            if (oauth.Length == 0) return null;

            var guest = await GetGuestQpatAsync(oauth, ct).ConfigureAwait(false);
            if (string.IsNullOrEmpty(guest)) return null;

            var reg = await RegisterDeviceAsync(oauth, guest, ct).ConfigureAwait(false);
            if (reg is null) return null;

            var deviceToken = BuildDeviceToken(reg.Value.DeviceId, reg.Value.Secret, reg.Value.Expiry);
            var body = new Dictionary<string, object?>
            {
                ["deviceName"] = DeviceName,
                ["deviceId"] = reg.Value.DeviceId,
                ["contentId"] = contentId,
                ["contentTypeId"] = contentTypeId,
                ["catalogType"] = catalogType,
                ["mediaFormat"] = "hls",
                ["drm"] = "none",
                ["delivery"] = "streaming",
                ["disableSsai"] = "false",
                ["deviceManufacturer"] = "web",
                ["deviceModelName"] = "chrome",
                ["deviceModelNumber"] = "chrome",
                ["deviceOs"] = UserAgent,
                ["deviceOsVersion"] = "122.0.0.0",
                ["supportedResolution"] = "HD",
                ["supportedAudio"] = "stereo",
                ["supportedAudioCodecs"] = "ac-3,ec-3,mp4a.40.2",
                ["supportedVideoCodecs"] = "avc1.64001E,hev1.1.6.L93.90,vp8,vp9,av01.0.01M.08",
                ["supportedMaxWVSecurityLevel"] = "L3",
                ["deviceToken"] = deviceToken,
            };
            if (playbackMode is not null) body["playbackMode"] = playbackMode;

            using var req = new HttpRequestMessage(HttpMethod.Post, ContentAuthUrl)
            {
                Content = JsonContent(body),
            };
            req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", oauth);
            req.Headers.TryAddWithoutValidation("X-Client-Id", XClientId);
            req.Headers.TryAddWithoutValidation("X-Authorization", guest);
            req.Headers.TryAddWithoutValidation("X-Device-Id", deviceToken);

            using var resp = await Http.SendAsync(req, ct).ConfigureAwait(false);
            if (!resp.IsSuccessStatusCode) return null;
            using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false));
            if (!doc.RootElement.TryGetProperty("data", out var data) || data.ValueKind != JsonValueKind.Object)
                return null;
            return GetString(data, "contentUrl");
        }
        catch { return null; }
        finally { _gate.Release(); }
    }

    /// <summary>Parse an HLS master playlist into variants (bandwidth desc).</summary>
    public static List<CanelaVariant> ParseMaster(string m3u8)
    {
        var variants = new List<CanelaVariant>();
        long bandwidth = 0;
        var height = 0;
        foreach (var raw in m3u8.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n'))
        {
            var line = raw.Trim();
            if (line.StartsWith("#EXT-X-STREAM-INF", StringComparison.OrdinalIgnoreCase))
            {
                bandwidth = 0; height = 0;
                var bm = Regex.Match(line, @"BANDWIDTH=(\d+)");
                if (bm.Success) bandwidth = long.Parse(bm.Groups[1].Value, CultureInfo.InvariantCulture);
                var rm = Regex.Match(line, @"RESOLUTION=(\d+)x(\d+)");
                if (rm.Success) height = int.Parse(rm.Groups[2].Value, CultureInfo.InvariantCulture);
            }
            else if (line.Length > 0 && !line.StartsWith('#'))
            {
                if (bandwidth > 0) variants.Add(new CanelaVariant(bandwidth, height, line));
                bandwidth = 0;
            }
        }
        return variants.OrderByDescending(v => v.Bandwidth).ToList();
    }

    // ── anonymous session chain ──────────────────────────────────────────

    private async Task<string> EnsureOAuthAsync(CancellationToken ct)
    {
        if (_oauth.Length > 0 && DateTimeOffset.UtcNow < _oauthExpiry) return _oauth;

        const string form =
            "client_id=" + ClientId +
            "&client_secret=" + ClientSecret +
            "&grant_type=client_credentials&audience=edge-service&scope=offline%20openid";
        using var req = new HttpRequestMessage(HttpMethod.Post, OAuthUrl)
        {
            Content = new StringContent(form, Encoding.UTF8, "application/x-www-form-urlencoded"),
        };
        req.Headers.Accept.ParseAdd("application/json");
        using var resp = await Http.SendAsync(req, ct).ConfigureAwait(false);
        resp.EnsureSuccessStatusCode();
        using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false));
        var token = GetString(doc.RootElement, "access_token") ?? "";
        var expires = GetInt(doc.RootElement, "expires_in") ?? 0;
        if (token.Length == 0) return "";
        _oauth = token;
        _oauthExpiry = expires > 120
            ? DateTimeOffset.UtcNow.AddSeconds(expires - 60)
            : DateTimeOffset.UtcNow.AddMinutes(10);
        return _oauth;
    }

    private async Task<string?> GetGuestQpatAsync(string oauth, CancellationToken ct)
    {
        using var req = new HttpRequestMessage(HttpMethod.Post, GuestQpatUrl)
        {
            Content = JsonContent(new { deviceId = _deviceId, deviceName = DeviceName }),
        };
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", oauth);
        req.Headers.TryAddWithoutValidation("X-Client-Id", XClientId);
        req.Headers.Accept.ParseAdd("application/json");
        using var resp = await Http.SendAsync(req, ct).ConfigureAwait(false);
        if (!resp.IsSuccessStatusCode) return null;
        using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false));
        if (!doc.RootElement.TryGetProperty("data", out var data) || data.ValueKind != JsonValueKind.Object)
            return null;
        return GetString(data, "token");
    }

    private readonly record struct DeviceRegistration(string DeviceId, string Secret, int Expiry);

    private async Task<DeviceRegistration?> RegisterDeviceAsync(string oauth, string guest, CancellationToken ct)
    {
        using var req = new HttpRequestMessage(HttpMethod.Post, DeviceRegisterUrl)
        {
            Content = JsonContent(new { uniqueId = _deviceId }),
        };
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", oauth);
        req.Headers.TryAddWithoutValidation("X-Client-Id", XClientId);
        req.Headers.TryAddWithoutValidation("X-Authorization", guest);
        req.Headers.Accept.ParseAdd("application/json");
        using var resp = await Http.SendAsync(req, ct).ConfigureAwait(false);
        if (!resp.IsSuccessStatusCode) return null;
        using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false));
        if (!doc.RootElement.TryGetProperty("data", out var data) || data.ValueKind != JsonValueKind.Object)
            return null;
        var deviceId = GetString(data, "deviceId") ?? "";
        var secret = GetString(data, "secret") ?? "";
        var expiry = GetInt(data, "expiry") ?? 30;
        if (deviceId.Length == 0 || secret.Length == 0) return null;
        return new DeviceRegistration(deviceId, secret, expiry);
    }

    private static string BuildDeviceToken(string deviceId, string secret, int expirySeconds)
    {
        var now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        var header = Base64Url(Encoding.UTF8.GetBytes("{\"alg\":\"HS256\",\"typ\":\"JWT\"}"));
        var payloadJson = JsonSerializer.Serialize(new
        {
            deviceId,
            aud = "playback-auth-service",
            iat = now,
            exp = now + expirySeconds,
        });
        var payload = Base64Url(Encoding.UTF8.GetBytes(payloadJson));
        var key = Convert.FromBase64String(secret);
        using var hmac = new HMACSHA256(key);
        var signature = Base64Url(hmac.ComputeHash(Encoding.UTF8.GetBytes($"{header}.{payload}")));
        return $"{header}.{payload}.{signature}";
    }

    private string Policy(string region) =>
        $"reg={region}&acl=en&dt=web&ipr=true&client={XClientId}&pf=main";

    private async Task<string> GetRegionAsync(CancellationToken ct)
    {
        if (_region.Length > 0) return _region;
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (_region.Length > 0) return _region;
            try
            {
                using var doc = await GetJsonAsync(LaunchConfigUrl, ct).ConfigureAwait(false);
                if (doc.RootElement.TryGetProperty("geo", out var geo) && geo.ValueKind == JsonValueKind.Object)
                {
                    var country = GetString(geo, "country");
                    if (!string.IsNullOrEmpty(country)) _region = country.ToLowerInvariant();
                }
            }
            catch { /* default region */ }
            if (_region.Length == 0) _region = "ar";
            return _region;
        }
        finally { _gate.Release(); }
    }

    private async Task<JsonDocument> GetJsonAsync(string url, CancellationToken ct)
    {
        using var req = new HttpRequestMessage(HttpMethod.Get, url);
        req.Headers.Accept.ParseAdd("application/json");
        using var resp = await Http.SendAsync(req, ct).ConfigureAwait(false);
        resp.EnsureSuccessStatusCode();
        return JsonDocument.Parse(await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false));
    }

    // ── JSON / text helpers ──────────────────────────────────────────────

    private static CanelaItem ParseItem(JsonElement data, string cty)
    {
        var id = GetString(data, "id") ?? "";
        var title = GetLocalizedName(data, "lon", "lodn") ?? id;
        var description = GetLocalizedName(data, "lold", "losd", "lod");
        var year = GetInt(data, "r") ?? 0;
        var runtime = GetInt(data, "rt") ?? 0;
        var genre = string.Join(" · ", GetLocalizedNames(data, "log"));
        return new CanelaItem(
            Id: id,
            ContentType: cty,
            Title: title,
            Description: description,
            Year: year,
            RuntimeSeconds: runtime,
            Genre: genre.Length > 0 ? genre : null,
            Director: GetDirector(data),
            Markers: GetMarkers(data));
    }

    private static string? GetDirector(JsonElement item)
    {
        if (item.ValueKind != JsonValueKind.Object ||
            !item.TryGetProperty("lodr", out var arr) || arr.ValueKind != JsonValueKind.Array)
            return null;
        foreach (var p in arr.EnumerateArray())
        {
            var name = GetLocalizedName(p, "lon");
            if (!string.IsNullOrEmpty(name)) return name;
        }
        return null;
    }

    private static List<CanelaMarker> GetMarkers(JsonElement item)
    {
        var list = new List<CanelaMarker>();
        if (item.ValueKind != JsonValueKind.Object ||
            !item.TryGetProperty("mar", out var arr) || arr.ValueKind != JsonValueKind.Array)
            return list;
        foreach (var m in arr.EnumerateArray())
        {
            var t = GetString(m, "t") ?? "";
            var start = GetDouble(m, "m_st") ?? 0;
            var end = GetDouble(m, "m_ed") ?? 0;
            if (end <= start) continue;
            var kind = t switch
            {
                "skipintro" => "Intro",
                "skipcredit" => "Credits",
                _ => t.Length > 0 ? t : "Marker",
            };
            list.Add(new CanelaMarker(kind, start, end));
        }
        return list;
    }

    private static string? ImageUrl(string id, string aspect, string? updated)
    {
        var url = $"{ImageResizerUrl}/image/{Uri.EscapeDataString(id)}/{aspect}.jpg?width=300";
        if (!string.IsNullOrEmpty(updated)) url += $"&updatedTime={Uri.EscapeDataString(updated)}";
        return url;
    }

    private static bool TrySplitId(string itemId, out string cty, out string id)
    {
        cty = ""; id = "";
        var parts = itemId.Split('/', 2);
        if (parts.Length == 2 && parts[0].Length > 0 && parts[1].Length > 0)
        {
            cty = parts[0].ToLowerInvariant();
            id = parts[1];
            return true;
        }
        return false;
    }

    private static string? GetLocalizedName(JsonElement item, params string[] props)
    {
        foreach (var prop in props)
        {
            if (item.ValueKind != JsonValueKind.Object ||
                !item.TryGetProperty(prop, out var arr) || arr.ValueKind != JsonValueKind.Array)
                continue;
            foreach (var pref in new[] { "es-MX", "es-AR", "es", "en-US" })
                foreach (var entry in arr.EnumerateArray())
                {
                    if (entry.ValueKind != JsonValueKind.Object) continue;
                    if (!string.Equals(GetString(entry, "lang"), pref, StringComparison.OrdinalIgnoreCase)) continue;
                    var n = GetString(entry, "n");
                    if (!string.IsNullOrEmpty(n)) return n;
                }
            foreach (var entry in arr.EnumerateArray())
            {
                var n = GetString(entry, "n");
                if (!string.IsNullOrEmpty(n)) return n;
            }
        }
        return null;
    }

    private static List<string> GetLocalizedNames(JsonElement item, string prop)
    {
        var list = new List<string>();
        if (item.ValueKind != JsonValueKind.Object ||
            !item.TryGetProperty(prop, out var arr) || arr.ValueKind != JsonValueKind.Array)
            return list;
        foreach (var entry in arr.EnumerateArray())
        {
            if (entry.ValueKind != JsonValueKind.Object ||
                !entry.TryGetProperty("n", out var names) || names.ValueKind != JsonValueKind.Array)
                continue;
            foreach (var n in names.EnumerateArray())
            {
                var s = n.ValueKind == JsonValueKind.String ? n.GetString() : null;
                if (!string.IsNullOrEmpty(s)) list.Add(s);
            }
            if (list.Count > 0) break;
        }
        return list;
    }

    // ── QR / device-code login (as used by the Canela TV Android TV app) ──
    // Reverse-engineered from the Android TV APK (OAuth device grant, RFC 8628):
    //   POST https://auth.canela.tv/oauth/device/code  {client_id, scope, audience}
    //   → {device_code, user_code, verification_uri, verification_uri_complete, expires_in, interval}
    //   POST https://auth.canela.tv/oauth/token  {client_id, grant_type=device_code, device_code}
    //   → {access_token, id_token, refresh_token, …}  (or {error:"authorization_pending"})

    public sealed record CanelaDeviceCode(string DeviceCode, string UserCode, string? VerificationUri,
        string? VerificationUriComplete, int ExpiresIn, int Interval);
    public sealed record CanelaDeviceToken(string? AccessToken, string? Error, string? ErrorDescription, string RawJson);

    private const string DeviceCodeUrl = "https://auth.canela.tv/oauth/device/code";
    private const string DeviceTokenUrl = "https://auth.canela.tv/oauth/token";
    private const string DeviceClientId = "SjP9KAJ0Pr6HgvFjyCDh8L9Fc4xpUz17";
    private const string DeviceScope = "openid email profile offline_access";
    private const string DeviceAudience = "https://canela-auth-prod.us.auth0.com/api/v2/";
    private const string DeviceGrantType = "urn:ietf:params:oauth:grant-type:device_code";

    private string _userAccessToken = "";
    public bool HasUserToken => _userAccessToken.Length > 0;

    /// <summary>Adopt the token blob returned by PollDeviceTokenAsync (its JSON,
    /// or a raw access token). No validation here.</summary>
    public void UseUserToken(string? token)
    {
        if (string.IsNullOrWhiteSpace(token)) { _userAccessToken = ""; return; }
        try
        {
            using var d = JsonDocument.Parse(token);
            if (d.RootElement.ValueKind == JsonValueKind.Object
                && d.RootElement.TryGetProperty("access_token", out var a) && a.ValueKind == JsonValueKind.String)
                _userAccessToken = a.GetString() ?? "";
            else _userAccessToken = token.Trim();
        }
        catch { _userAccessToken = token.Trim(); }
    }

    /// <summary>Step 1 of the Canela Android TV QR login: ask the Auth0 device
    /// endpoint for a code pair. Null on transport/HTTP error.</summary>
    public async Task<CanelaDeviceCode?> RequestDeviceCodeAsync(CancellationToken ct)
    {
        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Post, DeviceCodeUrl)
            {
                Content = JsonContent(new { client_id = DeviceClientId, scope = DeviceScope, audience = DeviceAudience }),
            };
            req.Headers.Accept.ParseAdd("application/json");
            using var resp = await Http.SendAsync(req, ct).ConfigureAwait(false);
            if (!resp.IsSuccessStatusCode) return null;
            using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false));
            var r = doc.RootElement;
            var dc = GetString(r, "device_code");
            var uc = GetString(r, "user_code");
            if (string.IsNullOrEmpty(dc) || string.IsNullOrEmpty(uc)) return null;
            return new CanelaDeviceCode(dc, uc, GetString(r, "verification_uri"), GetString(r, "verification_uri_complete"),
                GetInt(r, "expires_in") ?? 900, GetInt(r, "interval") ?? 5);
        }
        catch { return null; }
    }

    /// <summary>Step 2: poll the token endpoint with the device_code.
    /// AccessToken non-null = approved; Error "authorization_pending"/"slow_down"
    /// = keep polling; null result = transport error.</summary>
    public async Task<CanelaDeviceToken?> PollDeviceTokenAsync(string deviceCode, CancellationToken ct)
    {
        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Post, DeviceTokenUrl)
            {
                Content = JsonContent(new { client_id = DeviceClientId, grant_type = DeviceGrantType, device_code = deviceCode }),
            };
            req.Headers.Accept.ParseAdd("application/json");
            using var resp = await Http.SendAsync(req, ct).ConfigureAwait(false);
            var raw = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            using var doc = JsonDocument.Parse(raw);
            var r = doc.RootElement;
            var access = GetString(r, "access_token");
            return new CanelaDeviceToken(access, GetString(r, "error"), GetString(r, "error_description"), raw);
        }
        catch { return null; }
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

    private static double? GetDouble(JsonElement e, string name)
    {
        if (e.ValueKind != JsonValueKind.Object || !e.TryGetProperty(name, out var v)) return null;
        if (v.ValueKind == JsonValueKind.Number) return v.GetDouble();
        return null;
    }

    private static string Base64Url(byte[] data) =>
        Convert.ToBase64String(data).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    private static StringContent JsonContent(object body) =>
        new(JsonSerializer.Serialize(body), Encoding.UTF8, "application/json");

    public void Dispose() => _gate.Dispose();
}

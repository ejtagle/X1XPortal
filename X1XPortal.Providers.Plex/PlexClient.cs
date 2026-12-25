using System.Net;
using System.Text;
using System.Text.Json;
using X1XPortalClient.Abstractions;

namespace X1XPortalClient.Plex;

/// <summary>One Plex search result (movie or show).</summary>
public sealed record PlexHit(
    string RatingKey, string Title, string Type, string? Year, string? Summary,
    string? Thumb, string? Art, long? DurationMs, string? StreamKey, string? StreamingMediaId,
    IReadOnlyList<PlexMedia> Media);

/// <summary>One media rendition of a Plex item (VOD or live).</summary>
public sealed record PlexMedia(
    string PartKey, int? Height, long? Bitrate, string? VideoCodec, string? Container, bool Drm);

/// <summary>
/// Anonymous Plex access, verified against the live API (Dec 2026):
///   • POST plex.tv/api/v2/users/anonymous → authToken (free account, no
///     credentials — Plex's free ad-supported tier is account-optional);
///   • search: discover.provider.plex.tv/library/search?query=&limit=
///     &searchProviders=discover,PLEXTVOD&searchTypes=movie,tv (BOTH params
///     are required — 400 otherwise; the API says so in the error body);
///   • VOD metadata: vod.provider.plex.tv/library/metadata/{ratingKey}
///     (?includeMedia=1) → Media[].Part[].Key = /library/parts/{id}.m3u8
///     (plain HLS, drm:false);
///   • live: epg.provider.plex.tv/lineups/plex/channels/featured →
///     /library/parts/{partKey}.m3u8.
/// Every request carries the X-Plex-* identity headers + X-Plex-Token.
/// </summary>
public sealed class PlexClient : IDisposable
{
    private const string AnonymousUrl = "https://plex.tv/api/v2/users/anonymous";
    private const string SearchUrl = "https://discover.provider.plex.tv/library/search";
    // metadata for discover keys is served by the discover host (the vod host
    // 404s them — verified live Dec 2026)
    private const string VodUrl = "https://discover.provider.plex.tv/library/metadata/";
    private const string FeaturedUrl = "https://epg.provider.plex.tv/lineups/plex/channels/featured";

    private readonly HttpClient Http;

    public PlexClient() : this(null) { }

    public PlexClient(ProxyConfig? proxy)
    {
        // PooledConnectionLifetime is a SocketsHttpHandler setting; the shared
        // bridge handler cannot expose it, so only the handler-valid settings
        // are applied here.
        Http = ProxySupport.CreateClient(proxy, h =>
        {
            h.AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate | DecompressionMethods.Brotli;
        });
        Http.DefaultRequestHeaders.UserAgent.ParseAdd(
            "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/122.0 Safari/537.36");
    }

    private string _token = "";
    private bool _userToken;
    private readonly string _clientId = Guid.NewGuid().ToString();
    private readonly SemaphoreSlim _authGate = new(1, 1);

    /// <summary>Anonymous user token (cached; re-created on 401).</summary>
    private async Task<string> EnsureTokenAsync(CancellationToken ct)
    {
        if (_token.Length > 0) return _token;
        await _authGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (_token.Length > 0) return _token;
            using var req = new HttpRequestMessage(HttpMethod.Post, AnonymousUrl)
            {
                Content = new StringContent("{}", Encoding.UTF8, "application/json"),
            };
            ApplyIdentity(req);
            using var resp = await Http.SendAsync(req, ct).ConfigureAwait(false);
            resp.EnsureSuccessStatusCode();
            using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false));
            _token = doc.RootElement.GetProperty("authToken").GetString() ?? "";
            return _token;
        }
        finally { _authGate.Release(); }
    }

    /// <summary>Adopt a user-supplied X-Plex-Token (from a plex.tv account or
    /// a pasted token). No pre-validation: an invalid token trips the 401
    /// handler in <see cref="GetJsonAsync"/>, which reports the failure — the
    /// provider then falls back to the anonymous route itself.</summary>
    public void UseToken(string token)
    {
        var t = token.Trim();
        if (t.Length > 0) { _token = t; _userToken = true; }
    }

    /// <summary>Sign in with plex.tv email + password (POST
    /// /api/v2/users/signin — verified live: 400 for bad credentials, not 404).
    /// Returns the account's authToken, or null when the sign-in fails.</summary>
    public async Task<string?> SigninAsync(string email, string password, CancellationToken ct)
    {
        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Post, "https://plex.tv/api/v2/users/signin")
            {
                Content = new StringContent(
                    JsonSerializer.Serialize(new { email, password }),
                    Encoding.UTF8, "application/json"),
            };
            ApplyIdentity(req);
            using var resp = await Http.SendAsync(req, ct).ConfigureAwait(false);
            if (!resp.IsSuccessStatusCode) return null;
            using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false));
            var token = doc.RootElement.TryGetProperty("authToken", out var t) && t.ValueKind == JsonValueKind.String
                ? t.GetString()
                : null;
            return string.IsNullOrEmpty(token) ? null : token;
        }
        catch { return null; }
    }

    /// <summary>Plex PIN ("link code") login: POST /api/v2/pins returns a short
    /// code to enter at https://plex.tv/link plus the PIN id to poll.  This is
    /// the flow Plex TV apps use for sign-in from a phone/browser (works with
    /// Google/Apple accounts and 2FA, which the password sign-in cannot).</summary>
    public async Task<(int Id, string Code, DateTimeOffset ExpiresAt)?> CreatePinAsync(CancellationToken ct)
    {
        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Post, "https://plex.tv/api/v2/pins")
            {
                Content = new StringContent("{}", Encoding.UTF8, "application/json"),
            };
            ApplyIdentity(req);
            using var resp = await Http.SendAsync(req, ct).ConfigureAwait(false);
            if (!resp.IsSuccessStatusCode) return null;
            using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false));
            var root = doc.RootElement;
            if (!root.TryGetProperty("id", out var idEl) || !root.TryGetProperty("code", out var codeEl)) return null;
            var id = idEl.GetInt32();
            var code = codeEl.GetString() ?? "";
            if (string.IsNullOrEmpty(code)) return null;
            var expires = DateTimeOffset.UtcNow.AddMinutes(5);
            if (root.TryGetProperty("expiresAt", out var ea) && ea.ValueKind == JsonValueKind.String
                && DateTimeOffset.TryParse(ea.GetString(), out var parsed))
                expires = parsed;
            else if (root.TryGetProperty("expiresIn", out var ei) && ei.TryGetInt32(out var secs))
                expires = DateTimeOffset.UtcNow.AddSeconds(secs);
            return (id, code, expires);
        }
        catch { return null; }
    }

    /// <summary>Polls a Plex PIN: returns the account authToken once the user has
    /// approved it at https://plex.tv/link, else null (still waiting / expired).</summary>
    public async Task<string?> PollPinAsync(int id, CancellationToken ct)
    {
        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Get, $"https://plex.tv/api/v2/pins/{id}");
            ApplyIdentity(req);
            using var resp = await Http.SendAsync(req, ct).ConfigureAwait(false);
            if (!resp.IsSuccessStatusCode) return null;
            using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false));
            return doc.RootElement.TryGetProperty("authToken", out var t) && t.ValueKind == JsonValueKind.String
                ? t.GetString()
                : null;
        }
        catch { return null; }
    }

    private void ApplyIdentity(HttpRequestMessage req)
    {
        req.Headers.TryAddWithoutValidation("X-Plex-Client-Identifier", _clientId);
        req.Headers.TryAddWithoutValidation("X-Plex-Product", "Plex Mediaverse");
        req.Headers.TryAddWithoutValidation("X-Plex-Platform", "Chrome");
        req.Headers.TryAddWithoutValidation("X-Plex-Version", "4.158.0");
        req.Headers.TryAddWithoutValidation("X-Plex-Provider-Version", "6.6.0");
        req.Headers.TryAddWithoutValidation("X-Plex-Language", "en-US");
        req.Headers.Accept.ParseAdd("application/json");
    }

    private async Task<JsonDocument> GetJsonAsync(string url, CancellationToken ct)
    {
        var token = await EnsureTokenAsync(ct).ConfigureAwait(false);
        using var req = new HttpRequestMessage(HttpMethod.Get, url);
        ApplyIdentity(req);
        req.Headers.TryAddWithoutValidation("X-Plex-Token", token);
        using var resp = await Http.SendAsync(req, ct).ConfigureAwait(false);
        if (resp.StatusCode == HttpStatusCode.Unauthorized)
        {
            // token expired/revoked: user tokens stay sticky (the provider
            // decides how to fall back); anonymous tokens are re-created.
            if (_userToken) throw new InvalidOperationException("plex user token rejected (401)");
            _token = "";
            token = await EnsureTokenAsync(ct).ConfigureAwait(false);
        }
        else
        {
            resp.EnsureSuccessStatusCode();
            return JsonDocument.Parse(await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false));
        }
        using var req2 = new HttpRequestMessage(HttpMethod.Get, url);
        ApplyIdentity(req2);
        req2.Headers.TryAddWithoutValidation("X-Plex-Token", token);
        using var resp2 = await Http.SendAsync(req2, ct).ConfigureAwait(false);
        resp2.EnsureSuccessStatusCode();
        return JsonDocument.Parse(await resp2.Content.ReadAsStringAsync(ct).ConfigureAwait(false));
    }

    /// <summary>Free VOD search (movies + shows).</summary>
    public async Task<List<PlexHit>> SearchAsync(string query, int limit = 30, CancellationToken ct = default)
    {
        var url = SearchUrl + $"?query={Uri.EscapeDataString(query)}&limit={limit}" +
                  "&searchProviders=discover,PLEXTVOD&searchTypes=movies,tv";
        using var doc = await GetJsonAsync(url, ct).ConfigureAwait(false);
        var list = new List<PlexHit>();
        if (!doc.RootElement.TryGetProperty("MediaContainer", out var mc) ||
            !mc.TryGetProperty("SearchResults", out var groups) || groups.ValueKind != JsonValueKind.Array)
            return list;
        foreach (var group in groups.EnumerateArray())
        {
            if (!group.TryGetProperty("SearchResult", out var results)) continue;
            foreach (var r in results.EnumerateArray())
            {
                if (!r.TryGetProperty("Metadata", out var m)) continue;
                var key = m.TryGetProperty("ratingKey", out var rk) ? rk.GetString() : null;
                if (string.IsNullOrEmpty(key)) continue;
                list.Add(ReadHit(m, key));
            }
        }
        return list;
    }

    private static PlexHit ReadHit(JsonElement m, string key) => new(
        RatingKey: key,
        Title: m.TryGetProperty("title", out var t) ? t.GetString() ?? "" : "",
        Type: m.TryGetProperty("type", out var ty) ? ty.GetString() ?? "" : "",
        Year: m.TryGetProperty("year", out var y) && y.ValueKind == JsonValueKind.Number ? y.GetInt32().ToString() : null,
        Summary: m.TryGetProperty("summary", out var s) ? s.GetString() : null,
        Thumb: m.TryGetProperty("thumb", out var th) ? th.GetString() : null,
        Art: m.TryGetProperty("art", out var ar) ? ar.GetString() : null,
        DurationMs: m.TryGetProperty("duration", out var d) && d.ValueKind == JsonValueKind.Number ? d.GetInt64() : null,
        StreamKey: m.TryGetProperty("key", out var k) ? k.GetString() : null,
        StreamingMediaId: m.TryGetProperty("streamingMediaId", out var sm) ? sm.GetString() : null,
        Media: ReadMedia(m));

    private static IReadOnlyList<PlexMedia> ReadMedia(JsonElement m)
    {
        var list = new List<PlexMedia>();
        if (m.TryGetProperty("Media", out var media) && media.ValueKind == JsonValueKind.Array)
        {
            foreach (var md in media.EnumerateArray())
            {
                if (!md.TryGetProperty("Part", out var parts)) continue;
                foreach (var p in parts.EnumerateArray())
                {
                    var partKey = p.TryGetProperty("key", out var pk) ? pk.GetString() : null;
                    if (string.IsNullOrEmpty(partKey)) continue;
                    list.Add(new PlexMedia(
                        PartKey: partKey,
                        Height: p.TryGetProperty("height", out var h) && h.ValueKind == JsonValueKind.Number ? h.GetInt32() : null,
                        Bitrate: p.TryGetProperty("bitrate", out var b) && b.ValueKind == JsonValueKind.Number ? b.GetInt64() : null,
                        VideoCodec: p.TryGetProperty("videoCodec", out var vc) ? vc.GetString() : null,
                        Container: p.TryGetProperty("container", out var c) ? c.GetString() : null,
                        Drm: md.TryGetProperty("drm", out var dr) && dr.ValueKind == JsonValueKind.True));
                }
            }
        }
        return list;
    }

    /// <summary>VOD item metadata (with media renditions).</summary>
    public async Task<PlexHit?> GetItemAsync(string ratingKey, CancellationToken ct = default)
    {
        using var doc = await GetJsonAsync(VodUrl + ratingKey + "?includeMedia=1", ct).ConfigureAwait(false);
        if (!doc.RootElement.TryGetProperty("MediaContainer", out var mc) ||
            !mc.TryGetProperty("Metadata", out var meta) || meta.ValueKind != JsonValueKind.Array || meta.GetArrayLength() == 0)
            return null;
        return ReadHit(meta[0], ratingKey);
    }

    /// <summary>Featured live channels (Plex's free FAST tier). The part key
    /// is a full path (/library/parts/{id}.m3u8) served by the EPG host.</summary>
    public async Task<List<(string Id, string Title, string PartKey, string? Thumb)>> GetLiveChannelsAsync(CancellationToken ct = default)
    {
        using var doc = await GetJsonAsync(FeaturedUrl, ct).ConfigureAwait(false);
        var list = new List<(string, string, string, string?)>();
        if (!doc.RootElement.TryGetProperty("MediaContainer", out var mc) ||
            !mc.TryGetProperty("Channel", out var channels) || channels.ValueKind != JsonValueKind.Array)
            return list;
        foreach (var c in channels.EnumerateArray())
        {
            var id = c.TryGetProperty("id", out var i) ? i.GetString() : null;
            var title = c.TryGetProperty("title", out var t) ? t.GetString() ?? "" : "";
            var thumb = c.TryGetProperty("thumb", out var th) ? th.GetString() : null;
            if (string.IsNullOrEmpty(id) || !c.TryGetProperty("Media", out var media) || media.ValueKind != JsonValueKind.Array)
                continue;
            foreach (var md in media.EnumerateArray())
            {
                if (!md.TryGetProperty("Part", out var parts)) continue;
                foreach (var p in parts.EnumerateArray())
                {
                    var key = p.TryGetProperty("key", out var pk) ? pk.GetString() : null;
                    if (string.IsNullOrEmpty(key)) continue;
                    list.Add((id, title, key, thumb));
                    break;   // one rendition per channel
                }
                if (list.Count > 0 && list[^1].Item1 == id) break;
            }
        }
        return list;
    }

    /// <summary>Full stream URL for a part key (VOD: vod host, live: epg host
    /// is encoded in the key itself — both are absolute paths under their
    /// provider host; the caller knows which).</summary>
    public static string PartUrl(string host, string partKey) => host.TrimEnd('/') + partKey;

    /// <summary>Fetch a part m3u8 (with the anonymous token) and return its
    /// video variants sorted by bandwidth, highest first. VOD variants live on
    /// vod-content.plexvideos.com and are open; live variants embed the token
    /// in the query string — both are playable without extra headers, which
    /// is what mpv/VLC need.</summary>
    public async Task<List<(long Bandwidth, string Url)>> ResolveVariantsAsync(string partUrl, CancellationToken ct = default)
    {
        var token = await EnsureTokenAsync(ct).ConfigureAwait(false);
        using var req = new HttpRequestMessage(HttpMethod.Get, partUrl);
        ApplyIdentity(req);
        req.Headers.TryAddWithoutValidation("X-Plex-Token", token);
        using var resp = await Http.SendAsync(req, ct).ConfigureAwait(false);
        resp.EnsureSuccessStatusCode();
        var text = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
        var variants = new List<(long Bandwidth, string Url)>();
        long pendingBandwidth = 0;
        foreach (var raw in text.Split('\n'))
        {
            var l = raw.Trim();
            if (l.StartsWith("#EXT-X-STREAM-INF"))
            {
                var m = System.Text.RegularExpressions.Regex.Match(l, @"BANDWIDTH=(\d+)");
                pendingBandwidth = m.Success ? long.Parse(m.Groups[1].Value) : 0;
                continue;
            }
            if (l.StartsWith("#") || l.Length == 0) continue;
            if (!l.StartsWith("https://") && !l.StartsWith("http://")) continue;
            variants.Add((pendingBandwidth, l));
            pendingBandwidth = 0;
        }
        return variants.OrderByDescending(v => v.Bandwidth).ToList();
    }

    public void Dispose() { }
}

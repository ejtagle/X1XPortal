using System.Net;
using System.Text.Json;
using X1XPortalClient.Abstractions;

namespace X1XPortalClient.PlutoTV;

/// <summary>One Pluto live channel from the guide API.</summary>
public sealed record PlutoChannel(string Id, string Slug, string Name, int Number, string Summary, string? Logo);

/// <summary>One Pluto VOD item from the search/items API.</summary>
public sealed record PlutoItem(string Id, string Slug, string Name, string Type, string Language, string Rating, string? Genre, long DurationMs);

/// <summary>
/// Anonymous Pluto TV access: boot session (JWT + stitcher routing), media
/// search, VOD item lookup and the live-channel guide. Verified against the
/// live API (Dec 2026): boot.pluto.tv/v4/start issues a ~24 h sessionToken
/// plus the per-country stitcher host and its query params; search lives on
/// service-media-search (q/from/size + Bearer), VOD items on
/// api.pluto.tv/v3/vod/items?ids= (Bearer), the channel guide on
/// service-channels/v2/guide/channels (Bearer). Stream URLs are stitched HLS:
/// channel → {stitcher}/v2/stitch/hls/channel/{id}/master.m3u8?jwt=…,
/// episode → the items' stitched.urls rewritten to the boot stitcher with
/// /v2 prefix + jwt (the API returns stale-host URLs).
/// </summary>
public sealed class PlutoTvClient : IDisposable
{
    private const string BootUrl = "https://boot.pluto.tv/v4/start";
    private const string SearchUrl = "https://service-media-search.clusters.pluto.tv/v1/search";
    private const string ItemsUrl = "https://api.pluto.tv/v3/vod/items";
    private const string GuideUrl = "https://service-channels.clusters.pluto.tv/v2/guide/channels";

    private readonly HttpClient Http;

    public PlutoTvClient() : this(null) { }

    public PlutoTvClient(ProxyConfig? proxy)
    {
        // PooledConnectionLifetime is a SocketsHttpHandler setting; the shared
        // bridge handler cannot expose it, so only the handler-valid settings
        // are applied here (the connection pool keeps its defaults).
        Http = ProxySupport.CreateClient(proxy, h =>
        {
            h.AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate | DecompressionMethods.Brotli;
        });
        Http.DefaultRequestHeaders.UserAgent.ParseAdd(
            "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/122.0 Safari/537.36");
        Http.DefaultRequestHeaders.Referrer = new Uri("https://pluto.tv/");
    }

    private readonly string _clientId = Guid.NewGuid().ToString();
    private string? _token;
    private DateTime _tokenExp;
    private string _stitcher = "";
    private string _stitcherParams = "";
    private readonly SemaphoreSlim _bootGate = new(1, 1);

    /// <summary>Boot (or reuse the cached session): JWT + stitcher host/params.
    /// Refreshed 60 s before expiry.</summary>
    private async Task EnsureSessionAsync(CancellationToken ct)
    {
        if (_token is { } t && DateTime.UtcNow < _tokenExp.AddSeconds(-60)) return;
        await _bootGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (_token is { } t2 && DateTime.UtcNow < _tokenExp.AddSeconds(-60)) return;
            var url = BootUrl + $"?appName=web&appVersion=9.0.0&deviceVersion=122.0.0&deviceModel=web" +
                      $"&deviceMake=chrome&deviceType=web&clientID={_clientId}&clientModelNumber=1.0&serverSideAds=false";
            using var resp = await Http.GetAsync(url, ct).ConfigureAwait(false);
            resp.EnsureSuccessStatusCode();
            using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false));
            _token = doc.RootElement.GetProperty("sessionToken").GetString();
            _stitcher = doc.RootElement.GetProperty("servers").GetProperty("stitcher").GetString() ?? "";
            _stitcherParams = doc.RootElement.TryGetProperty("stitcherParams", out var sp) ? sp.GetString() ?? "" : "";
            // decode exp from the JWT payload (base64url, no verify)
            _tokenExp = DateTime.UtcNow.AddHours(1);
            try
            {
                var parts = _token!.Split('.');
                if (parts.Length >= 2)
                {
                    var payload = parts[1].Replace('-', '+').Replace('_', '/');
                    payload = payload.PadRight(payload.Length + (4 - payload.Length % 4) % 4, '=');
                    var exp = JsonDocument.Parse(Convert.FromBase64String(payload)).RootElement
                        .GetProperty("exp").GetInt64();
                    _tokenExp = DateTimeOffset.FromUnixTimeSeconds(exp).UtcDateTime;
                }
            }
            catch { /* keep the 1 h default */ }
        }
        finally { _bootGate.Release(); }
    }

    private async Task<JsonDocument> GetJsonAsync(string url, CancellationToken ct)
    {
        await EnsureSessionAsync(ct).ConfigureAwait(false);
        using var req = new HttpRequestMessage(HttpMethod.Get, url);
        req.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", _token);
        using var resp = await Http.SendAsync(req, ct).ConfigureAwait(false);
        resp.EnsureSuccessStatusCode();
        return JsonDocument.Parse(await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false));
    }

    /// <summary>VOD search (movies/series/episodes). Live channels are not
    /// part of search — they come from the guide (PlutoTvLiveProvider).</summary>
    public async Task<List<PlutoItem>> SearchAsync(string query, int limit = 30, CancellationToken ct = default)
    {
        var url = SearchUrl + $"?q={Uri.EscapeDataString(query)}&from=0&size={limit}";
        using var doc = await GetJsonAsync(url, ct).ConfigureAwait(false);
        var list = new List<PlutoItem>();
        if (doc.RootElement.TryGetProperty("data", out var data) && data.ValueKind == JsonValueKind.Array)
        {
            foreach (var it in data.EnumerateArray())
            {
                var id = it.TryGetProperty("id", out var i) ? i.GetString() : null;
                if (string.IsNullOrEmpty(id)) continue;
                list.Add(new PlutoItem(
                    id,
                    it.TryGetProperty("slug", out var sl) ? sl.GetString() ?? "" : "",
                    it.TryGetProperty("name", out var n) ? n.GetString() ?? "" : "",
                    it.TryGetProperty("type", out var ty) ? ty.GetString() ?? "" : "",
                    it.TryGetProperty("language", out var l) ? l.GetString() ?? "" : "",
                    it.TryGetProperty("rating", out var r) ? r.GetString() ?? "" : "",
                    it.TryGetProperty("genre", out var g) ? g.GetString() : null,
                    it.TryGetProperty("duration", out var d) && d.ValueKind == JsonValueKind.Number ? d.GetInt64() : 0));
            }
        }
        return list;
    }

    /// <summary>VOD item detail (stream info lives in stitched.urls).</summary>
    public async Task<PlutoItem?> GetItemAsync(string itemId, CancellationToken ct = default)
    {
        using var doc = await GetJsonAsync(ItemsUrl + $"?deviceType=web&ids={itemId}", ct).ConfigureAwait(false);
        if (doc.RootElement.ValueKind != JsonValueKind.Array || doc.RootElement.GetArrayLength() == 0) return null;
        var it = doc.RootElement[0];
        return new PlutoItem(
            it.TryGetProperty("_id", out var i) ? i.GetString() ?? itemId : itemId,
            it.TryGetProperty("slug", out var sl) ? sl.GetString() ?? "" : "",
            it.TryGetProperty("name", out var n) ? n.GetString() ?? "" : "",
            it.TryGetProperty("type", out var ty) ? ty.GetString() ?? "" : "",
            "",
            it.TryGetProperty("rating", out var r) ? r.GetString() ?? "" : "",
            it.TryGetProperty("genre", out var g) ? g.GetString() : null,
            it.TryGetProperty("duration", out var d) && d.ValueKind == JsonValueKind.Number ? d.GetInt64() : 0);
    }

    /// <summary>Stitched HLS URL for a VOD item (episode/movie). The API
    /// returns the item's stitched.urls[0] on a stale host with dead query
    /// params; rewrite to the boot stitcher with /v2 prefix + JWT.</summary>
    public async Task<string?> GetVodStreamUrlAsync(string itemId, CancellationToken ct = default)
    {
        await EnsureSessionAsync(ct).ConfigureAwait(false);
        using var doc = await GetJsonAsync(ItemsUrl + $"?deviceType=web&ids={itemId}", ct).ConfigureAwait(false);
        if (doc.RootElement.ValueKind != JsonValueKind.Array || doc.RootElement.GetArrayLength() == 0) return null;
        var it = doc.RootElement[0];
        if (!it.TryGetProperty("stitched", out var st) ||
            !st.TryGetProperty("urls", out var urls) || urls.GetArrayLength() == 0) return null;
        var raw = urls[0].TryGetProperty("url", out var u) ? u.GetString() : null;
        if (string.IsNullOrEmpty(raw)) return null;
        return RewriteStitcherUrl(raw);
    }

    /// <summary>Live channels from the guide (country-routed by the boot
    /// session). Logos come from the images[] array (colorLogoPNG).</summary>
    public async Task<List<PlutoChannel>> GetChannelsAsync(int limit = 1000, CancellationToken ct = default)
    {
        var url = GuideUrl + $"?channelIds=&offset=0&limit={limit}&sort=number:asc";
        using var doc = await GetJsonAsync(url, ct).ConfigureAwait(false);
        var list = new List<PlutoChannel>();
        if (doc.RootElement.TryGetProperty("data", out var data) && data.ValueKind == JsonValueKind.Array)
        {
            foreach (var ch in data.EnumerateArray())
            {
                var id = ch.TryGetProperty("id", out var i) ? i.GetString() : null;
                if (string.IsNullOrEmpty(id)) continue;
                string? logo = null;
                if (ch.TryGetProperty("images", out var imgs) && imgs.ValueKind == JsonValueKind.Array)
                {
                    foreach (var im in imgs.EnumerateArray())
                        if (im.TryGetProperty("type", out var t) && t.GetString() == "colorLogoPNG" &&
                            im.TryGetProperty("url", out var lu)) { logo = lu.GetString(); break; }
                }
                list.Add(new PlutoChannel(
                    id,
                    ch.TryGetProperty("slug", out var sl) ? sl.GetString() ?? "" : "",
                    ch.TryGetProperty("name", out var n) ? n.GetString() ?? "" : "",
                    ch.TryGetProperty("number", out var nm) && nm.ValueKind == JsonValueKind.Number ? nm.GetInt32() : 0,
                    ch.TryGetProperty("summary", out var s) ? s.GetString() ?? "" : "",
                    logo));
            }
        }
        return list;
    }

    /// <summary>Authenticated stitcher URL for a live channel.</summary>
    public string BuildChannelStreamUrl(string channelId) =>
        $"{_stitcher}/v2/stitch/hls/channel/{channelId}/master.m3u8?jwt={_token}&masterJWTPassthrough=true" +
        (_stitcherParams.Length > 0 ? "&" + _stitcherParams : "");

    /// <summary>Rewrite a stitched URL (any host) to the boot stitcher with
    /// /v2 prefix + JWT auth.</summary>
    private string RewriteStitcherUrl(string raw)
    {
        var path = raw.Split('?')[0];
        var q = path.IndexOf("://", StringComparison.Ordinal);
        if (q >= 0)
        {
            var slash = path.IndexOf('/', q + 3);
            path = slash >= 0 ? path[slash..] : "/";
        }
        if (path.StartsWith("/stitch/", StringComparison.Ordinal)) path = "/v2" + path;
        return $"{_stitcher}{path}?jwt={_token}&masterJWTPassthrough=true" +
               (_stitcherParams.Length > 0 ? "&" + _stitcherParams : "");
    }

    public void Dispose() { }
}

using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using X1XPortalClient.Abstractions;

namespace X1XPortalClient.CineAr;

/// <summary>One Cine.ar search hit (movie/series title).</summary>
public sealed record CineArHit(
    string Id, string Title, string? Synopsis, string? Year, int DurationMinutes,
    string? Genre, string? Thumb);

/// <summary>One playable rendition of a Cine.ar title.</summary>
public sealed record CineArVariant(long Bandwidth, int Height, string Url);

/// <summary>
/// Cine.ar Play client. Reverse-engineered from the official Android app
/// (com.arsat.odeon v1.8.2, DEX decompiled with jadx) and verified live
/// against the production API in December 2026:
///
///   • login:  POST https://id.cine.ar/v1.5/auth/login {email,password}
///             → {"token": JWT}  (account required; free registration)
///   • perfil: GET  /api/v1.7/user  (Bearer JWT) → perfiles[].id — every
///             content endpoint carries ?perfil=&lt;id&gt;
///   • search: GET  /api/v1.7/search/{query}?cant=&amp;orden=desta&amp;pag=1&amp;perfil=
///             → {prods:[{tit, an, sino, dura(min), gens[].nom, id{source,sid}, afi}]}
///   • detail: GET  /api/v1.7/{source}/prod/{sid}?perfil=
///   • stream: GET  https://player.cine.ar/odeon/?i={sid}&amp;p={perfil}&amp;s={source}&amp;t={JWT}
///             → inline obfuscated _manifestUri() builds a relative
///               "convert/?b=&lt;zlib-b64&gt;&amp;p=&lt;zlib-b64&gt;" URI; fetching it returns the
///               HLS master playlist whose variant URLs are individually
///               signed (edge*.arsat.com.ar …?t=JWT, ~2h expiry) and play
///               without extra headers.
///
/// The item id used across the provider is "{source}/{sid}" (e.g. "INCAA/494").
/// </summary>
public sealed partial class CineArClient : IDisposable
{
    private const string LoginUrl = "https://id.cine.ar/v1.5/auth/login";
    private const string Api = "https://play.cine.ar/api/v1.7";
    private const string PlayerBase = "https://player.cine.ar/odeon/";

    private readonly HttpClient Http;

    public CineArClient() : this(null) { }

    public CineArClient(ProxyConfig? proxy)
    {
        // PooledConnectionLifetime is a SocketsHttpHandler setting; the shared
        // bridge handler cannot expose it, so only the handler-valid settings
        // are applied here.
        Http = ProxySupport.CreateClient(proxy, h =>
        {
            h.AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate | DecompressionMethods.Brotli;
        });
        Http.DefaultRequestHeaders.UserAgent.ParseAdd("Android App");
    }

    private string _token = "";
    private string _perfilId = "";

    public bool HasToken => _token.Length > 0;
    public string Token => _token;
    public string PerfilId => _perfilId;

    /// <summary>Exchange email+password for a session token, then load the
    /// account's first profile id (required by every content endpoint).</summary>
    public async Task<bool> LoginAsync(string email, string password, CancellationToken ct)
    {
        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Post, LoginUrl)
            {
                Content = new StringContent(
                    JsonSerializer.Serialize(new { email, password }),
                    Encoding.UTF8, "application/json"),
            };
            using var resp = await Http.SendAsync(req, ct).ConfigureAwait(false);
            if (!resp.IsSuccessStatusCode) return false;
            using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false));
            _token = FindString(doc.RootElement, "token", "authToken", "jwt", "access_token") ?? "";
            if (_token.Length == 0) return false;
            await LoadPerfilAsync(ct).ConfigureAwait(false);
            return true;
        }
        catch { return false; }
    }

    /// <summary>Use a pre-obtained session token directly (skips login).</summary>
    public async Task<bool> UseTokenAsync(string token, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(token)) return false;
        _token = token.Trim();
        await LoadPerfilAsync(ct).ConfigureAwait(false);
        return true;
    }

    /// <summary>Fetch /user and keep the first profile id.</summary>
    private async Task LoadPerfilAsync(CancellationToken ct)
    {
        try
        {
            using var doc = await GetJsonAsync(Api + "/user", ct).ConfigureAwait(false);
            var root = doc.RootElement;
            if (TryFindProfiles(root, out var perfiles))
                foreach (var p in perfiles.EnumerateArray())
                {
                    var id = FindString(p, "id", "ID", "perfilId");
                    if (!string.IsNullOrEmpty(id)) { _perfilId = id; return; }
                }
            var single = FindString(root, "perfil", "perfilId", "id");
            if (!string.IsNullOrEmpty(single)) _perfilId = single;
        }
        catch { /* some endpoints tolerate a missing perfil */ }
    }

    private static bool TryFindProfiles(JsonElement root, out JsonElement perfiles)
    {
        foreach (var name in new[] { "perfiles", "profiles", "perfil", "data" })
            if (root.ValueKind == JsonValueKind.Object &&
                root.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Array)
            { perfiles = v; return true; }
        if (root.ValueKind == JsonValueKind.Array) { perfiles = root; return true; }
        perfiles = default;
        return false;
    }

    /// <summary>Search titles (requires auth). Item ids are "{source}/{sid}".</summary>
    public async Task<List<CineArHit>> SearchAsync(string query, int limit = 30, CancellationToken ct = default)
    {
        if (_token.Length == 0) return new();
        var url = $"{Api}/search/{Uri.EscapeDataString(query)}?cant={limit}&orden=desta&pag=1" +
                  (_perfilId.Length > 0 ? $"&perfil={Uri.EscapeDataString(_perfilId)}" : "");
        using var doc = await GetJsonAsync(url, ct).ConfigureAwait(false);
        return ReadHits(doc.RootElement, limit);
    }

    /// <summary>Fetch one title's detail JSON ("/{source}/prod/{sid}").</summary>
    public async Task<JsonDocument?> GetTitleAsync(string itemId, CancellationToken ct)
    {
        if (_token.Length == 0 || !TrySplitId(itemId, out var source, out var sid)) return null;
        try
        {
            return await GetJsonAsync($"{Api}/{source}/prod/{sid}" +
                (_perfilId.Length > 0 ? $"?perfil={Uri.EscapeDataString(_perfilId)}" : ""), ct).ConfigureAwait(false);
        }
        catch { return null; }
    }

    /// <summary>Resolve the master playlist URL and download its text
    /// (null on failure). Uses the shared client so the Android App UA and
    /// connection pool apply.</summary>
    public async Task<string?> GetMasterTextAsync(string itemId, CancellationToken ct)
    {
        var masterUrl = await ResolveMasterUrlAsync(itemId, ct).ConfigureAwait(false);
        if (masterUrl is null) return null;
        try
        {
            using var resp = await Http.GetAsync(masterUrl, ct).ConfigureAwait(false);
            if (!resp.IsSuccessStatusCode) return null;
            return await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
        }
        catch { return null; }
    }

    /// <summary>Resolve the HLS master playlist URL for a title by replaying
    /// the player page's obfuscated _manifestUri() builder. Returns the
    /// absolute "convert/?b=…&amp;p=…" URL (mpv/VLC play it directly), or null.</summary>
    public async Task<string?> ResolveMasterUrlAsync(string itemId, CancellationToken ct)
    {
        if (_token.Length == 0 || !TrySplitId(itemId, out var source, out var sid)) return null;
        try
        {
            var pageUrl = $"{PlayerBase}?i={sid}&p={Uri.EscapeDataString(_perfilId)}&s={source}&t={_token}";
            using var resp = await Http.GetAsync(pageUrl, ct).ConfigureAwait(false);
            if (!resp.IsSuccessStatusCode) return null;
            var html = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);

            var start = html.IndexOf("function _manifestUri_", StringComparison.Ordinal);
            if (start < 0) return null;
            var end = html.IndexOf("</script>", start, StringComparison.Ordinal);
            if (end < 0) return null;
            var fnSrc = html[start..end];

            var xMatch = Regex.Match(fnSrc, "x='([^']*)'");
            if (!xMatch.Success) return null;
            var x = xMatch.Groups[1].Value;

            var sb = new StringBuilder();
            foreach (Match m in Regex.Matches(fnSrc, @"x\[(\d+)\]"))
            {
                var i = int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture);
                if (i < x.Length) sb.Append(x[i]);
            }
            var rel = sb.ToString();
            if (!rel.Contains("convert/")) return null;
            return new Uri(new Uri(PlayerBase), rel).ToString();
        }
        catch { return null; }
    }

    /// <summary>Parse an HLS master playlist into variants (bandwidth desc).</summary>
    public static List<CineArVariant> ParseMaster(string m3u8)
    {
        var variants = new List<CineArVariant>();
        long bandwidth = 0;
        int height = 0;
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
            else if (line.Length > 0 && !line.StartsWith('#') && bandwidth > 0)
            {
                variants.Add(new CineArVariant(bandwidth, height, line));
                bandwidth = 0;
            }
        }
        return variants.OrderByDescending(v => v.Bandwidth).ToList();
    }

    private async Task<JsonDocument> GetJsonAsync(string url, CancellationToken ct)
    {
        using var req = new HttpRequestMessage(HttpMethod.Get, url);
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _token);
        req.Headers.Accept.ParseAdd("application/json");
        using var resp = await Http.SendAsync(req, ct).ConfigureAwait(false);
        resp.EnsureSuccessStatusCode();
        return JsonDocument.Parse(await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false));
    }

    private static bool TrySplitId(string itemId, out string source, out string sid)
    {
        source = ""; sid = "";
        var parts = itemId.Split('/', 2);
        if (parts.Length == 2 && parts[0].Length > 0 && parts[1].Length > 0)
        { source = parts[0]; sid = parts[1]; return true; }
        return false;
    }

    private static List<CineArHit> ReadHits(JsonElement root, int limit)
    {
        var list = new List<CineArHit>();
        if (root.ValueKind != JsonValueKind.Object) return list;
        var objsturi = FindString(root, "objsturi") ?? "https://img.cine.ar/image";
        if (!root.TryGetProperty("prods", out var prods) || prods.ValueKind != JsonValueKind.Array)
            return list;

        foreach (var it in prods.EnumerateArray())
        {
            if (it.ValueKind != JsonValueKind.Object) continue;
            var title = FindString(it, "tit", "titulo", "title", "nombre");
            var id = FindId(it);
            if (string.IsNullOrEmpty(title) || string.IsNullOrEmpty(id)) continue;

            string? genre = null;
            if (it.TryGetProperty("gens", out var gens) && gens.ValueKind == JsonValueKind.Array)
                foreach (var g in gens.EnumerateArray())
                {
                    var nom = FindString(g, "nom", "name");
                    if (!string.IsNullOrEmpty(nom)) { genre = nom; break; }
                }

            int duraMin = 0;
            if (it.TryGetProperty("dura", out var dura) && dura.ValueKind == JsonValueKind.Number)
                duraMin = dura.GetInt32();

            var afi = FindString(it, "afi", "imagen", "img", "thumb", "poster");
            var thumb = !string.IsNullOrEmpty(afi) ? $"{objsturi.TrimEnd('/')}/{afi}" : null;

            list.Add(new CineArHit(
                id, title,
                FindString(it, "sino", "sinopsis", "description", "resumen"),
                FindString(it, "an", "anio", "year"),
                duraMin, genre, thumb));
            if (list.Count >= limit) break;
        }
        return list;
    }

    /// <summary>The video id is a map {source, sid} in the app model; build
    /// the composite "{source}/{sid}" item id. Plain-string ids pass through.</summary>
    private static string? FindId(JsonElement it)
    {
        if (it.TryGetProperty("id", out var id))
        {
            if (id.ValueKind == JsonValueKind.String) return id.GetString();
            if (id.ValueKind == JsonValueKind.Object)
            {
                var source = FindString(id, "source");
                var sid = FindString(id, "sid") ??
                    (id.TryGetProperty("sid", out var sv) && sv.ValueKind == JsonValueKind.Number
                        ? sv.GetInt64().ToString(CultureInfo.InvariantCulture) : null);
                if (!string.IsNullOrEmpty(source) && !string.IsNullOrEmpty(sid))
                    return source + "/" + sid;
            }
        }
        return FindString(it, "codigo", "slug", "ID");
    }

    // ── defensive JSON helpers ──
    private static string? FindString(JsonElement e, params string[] names)
    {
        foreach (var n in names)
            if (e.ValueKind == JsonValueKind.Object && e.TryGetProperty(n, out var v) && v.ValueKind == JsonValueKind.String)
                return v.GetString();
        return null;
    }

    public void Dispose() { }
}

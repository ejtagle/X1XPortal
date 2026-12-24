using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using X1XPortalClient.Abstractions;

namespace X1XPortalClient.Socks5;

/// <summary>
/// VPN.lat (Android v3.9.70) WireGuard source. Talks to the app's API
/// (busystane.com), decrypts the per-server WireGuard config and returns it as
/// a wg-quick config text on <see cref="Socks5Server.WireGuardConfig"/>. No
/// process is started and no file is written: the main app builds its own
/// in-process WireGuard tunnel + loopback SOCKS5 proxy only when the video
/// player actually needs it.
///   GET /server                       → [{country,shortcountry,category}]
///   GET /country/{cc}/server          → [{id,hostname,ip,city,wireguard,isAvailable,...}]
///   GET /wire/server/{id}?cx=2        → {..., vpn_config: base64(AES-256-GCM)}
/// The "info" header is AES-256-GCM (nonce||ciphertext||tag) over
/// "VPN.lat - com.vpn.lat_android - 3.9.70 - 7801 - &lt;epoch ms&gt;".
/// </summary>
internal sealed class VpnLatService : IDisposable
{
    private const string BaseUrl = "https://busystane.com";
    private const string VpnLatHeader =
        "YlhWNUlIQmxjbThnYlhWNUlIQmxibVJsYW04TkNuUmhiblJ2SUhSeVlXSmhhbThnY0dGeVlTQnNaV1Z5SUdWemRHOE5DbTExZVNCd1pYSnZJRzExZVNCd1pXNWtaV3B2/_VPN.lat-/-com.vpn.lat-/wg/-0003";
    private const string AuthHeader = "Bearer V1ZOQ01HRlRRakJhVTBKdVpGaE9NRmxUUW5oa1YxVm5aRWRWWjFwSFZuVT0=";

    // Runtime keys recovered from the app (Frida): the asm constants are decoys.
    private static readonly byte[] EncKey = Encoding.UTF8.GetBytes("r5O5RY2Eyegw0J@tn@i1gPoviT@c!$lW");
    private static readonly byte[] DecKey = Encoding.UTF8.GetBytes("hvpbjKQJRCxLRMHxK^8&rLTj&vbCIT0%");

    private readonly HttpClient _http;

    public VpnLatService()
    {
        var handler = new SocketsHttpHandler
        {
            AutomaticDecompression = DecompressionMethods.None,
            ConnectTimeout = TimeSpan.FromSeconds(15),
            PooledConnectionLifetime = TimeSpan.FromMinutes(5),
        };
        _http = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(25) };
    }

    public List<string> Errors { get; } = new();

    // ---------- crypto ----------
    private static string Encrypt(string plain)
    {
        var nonce = RandomNumberGenerator.GetBytes(12);
        var pt = Encoding.UTF8.GetBytes(plain);
        var ct = new byte[pt.Length];
        var tag = new byte[16];
        using (var g = new AesGcm(EncKey, 16)) g.Encrypt(nonce, pt, ct, tag);
        var outb = new byte[12 + ct.Length + 16];
        nonce.CopyTo(outb, 0);
        ct.CopyTo(outb, 12);
        tag.CopyTo(outb, 12 + ct.Length);
        return Convert.ToBase64String(outb);
    }

    private static string Decrypt(string b64)
    {
        var d = Convert.FromBase64String(b64);
        if (d.Length < 28) return "";
        var nonce = d.AsSpan(0, 12);
        var ct = d.AsSpan(12, d.Length - 28);
        var tag = d.AsSpan(d.Length - 16, 16);
        var pt = new byte[ct.Length];
        using (var g = new AesGcm(DecKey, 16)) g.Decrypt(nonce, ct, tag, pt);
        return Encoding.UTF8.GetString(pt);
    }

    // ---------- API ----------
    private HttpRequestMessage Build(string path)
    {
        var ms = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        var info = Encrypt("VPN.lat - com.vpn.lat_android - 3.9.70 - 7801 - " + ms);
        var req = new HttpRequestMessage(HttpMethod.Get, BaseUrl + path);
        req.Headers.TryAddWithoutValidation("vpn-lat", VpnLatHeader);
        req.Headers.TryAddWithoutValidation("accept-language", "spa");
        req.Headers.TryAddWithoutValidation("info", info);
        req.Headers.TryAddWithoutValidation("mx", "");
        req.Headers.TryAddWithoutValidation("corp", "2");
        req.Headers.TryAddWithoutValidation("authorization", AuthHeader);
        req.Headers.TryAddWithoutValidation("user-agent", "Dart/3.10 (dart:io)");
        req.Content = new ByteArrayContent(Array.Empty<byte>());
        req.Content.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("application/json");
        return req;
    }

    private async Task<JsonDocument?> GetJsonAsync(string path, CancellationToken ct)
    {
        using var req = Build(path);
        using var resp = await _http.SendAsync(req, ct).ConfigureAwait(false);
        if (!resp.IsSuccessStatusCode)
        {
            Errors.Add($"vpn.lat {path}: HTTP {(int)resp.StatusCode}");
            return null;
        }
        var bytes = await resp.Content.ReadAsByteArrayAsync(ct).ConfigureAwait(false);
        try { return JsonDocument.Parse(bytes); }
        catch { return null; }
    }

    /// <summary>Country codes exposed by the VPN.lat API (ISO alpha-2).</summary>
    public async Task<IReadOnlyList<string>> GetCountriesAsync(CancellationToken ct)
    {
        var list = new List<string>();
        try
        {
            using var doc = await GetJsonAsync("/server", ct).ConfigureAwait(false);
            if (doc is null) return list;
            foreach (var e in doc.RootElement.EnumerateArray())
            {
                var cc = e.TryGetProperty("shortcountry", out var sc) ? sc.GetString() : null;
                if (!string.IsNullOrWhiteSpace(cc)) list.Add(cc.Trim().ToUpperInvariant());
            }
        }
        catch (Exception ex) { Errors.Add("vpn.lat countries: " + ex.Message); }
        return list.Distinct().ToList();
    }

    /// <summary>Fetches the WireGuard servers of a country as wg-quick profiles
    /// (up to <paramref name="max"/>). Entries carry WireGuardConfig; Host is a
    /// label only and Port is 0 — they are NOT dialable SOCKS5 servers.</summary>
    public async Task<IReadOnlyList<Socks5Server>> GetServersAsync(string country, CancellationToken ct, int max = 4)
    {
        var result = new List<Socks5Server>();
        try
        {
            var cc = (country ?? "").Trim().ToUpperInvariant();
            if (cc.Length != 2) return result;
            using var doc = await GetJsonAsync($"/country/{cc}/server", ct).ConfigureAwait(false);
            if (doc is null) return result;

            var cities = new List<(int Id, string Hostname, string City)>();
            foreach (var e in doc.RootElement.EnumerateArray())
            {
                if (e.TryGetProperty("wireguard", out var wg) && wg.ValueKind == JsonValueKind.False) continue;
                if (e.TryGetProperty("isAvailable", out var av) && av.ValueKind == JsonValueKind.False) continue;
                if (!e.TryGetProperty("id", out var idEl) || !idEl.TryGetInt32(out var id)) continue;
                var hostname = e.TryGetProperty("hostname", out var hn) ? hn.GetString() ?? "" : "";
                var city = e.TryGetProperty("city", out var cty) ? cty.GetString() ?? "" : "";
                cities.Add((id, hostname, city));
            }

            foreach (var c in cities.Take(max))
            {
                var wgConfig = await GetWireConfigAsync(c.Id, ct).ConfigureAwait(false);
                if (string.IsNullOrWhiteSpace(wgConfig)) continue;
                var label = string.IsNullOrWhiteSpace(c.Hostname) ? c.City : c.Hostname;
                result.Add(new Socks5Server(label, 0, null, null, cc, "vpn.lat") { WireGuardConfig = wgConfig });
            }
        }
        catch (Exception ex) { Errors.Add("vpn.lat " + country + ": " + ex.Message); }
        return result;
    }

    private async Task<string?> GetWireConfigAsync(int id, CancellationToken ct)
    {
        using var doc = await GetJsonAsync($"/wire/server/{id}?cx=2", ct).ConfigureAwait(false);
        if (doc is null) return null;
        if (!doc.RootElement.TryGetProperty("vpn_config", out var vc)) return null;
        var b64 = vc.GetString();
        if (string.IsNullOrEmpty(b64)) return null;
        try { return Decrypt(b64); }
        catch (Exception ex) { Errors.Add($"vpn.lat decrypt {id}: {ex.Message}"); return null; }
    }

    public void Dispose() => _http.Dispose();
}

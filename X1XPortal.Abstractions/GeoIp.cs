using System.Text.Json;

namespace X1XPortalClient.Abstractions;

/// <summary>
/// Best-effort geolocation of the machine's public IP (the direct egress),
/// used to preselect the home country in the settings dialog. Tries several
/// free IP-geolocation endpoints; returns null when all fail.
/// </summary>
public static class GeoIp
{
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(6) };

    public static async Task<string?> DetectCountryAsync(CancellationToken ct = default)
    {
        foreach (var (url, extract) in Endpoints)
        {
            try
            {
                using var resp = await Http.GetAsync(url, ct).ConfigureAwait(false);
                if (!resp.IsSuccessStatusCode) continue;
                var json = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
                using var doc = JsonDocument.Parse(json);
                var cc = extract(doc.RootElement);
                if (!string.IsNullOrWhiteSpace(cc) && cc.Length == 2)
                    return cc.ToUpperInvariant();
            }
            catch { /* next endpoint */ }
        }
        return null;
    }

    private static readonly (string Url, Func<JsonElement, string?> Extract)[] Endpoints =
    {
        ("https://ipapi.co/json/", r => r.TryGetProperty("country_code", out var v) ? v.GetString() : null),
        ("http://ip-api.com/json/", r => r.TryGetProperty("countryCode", out var v) ? v.GetString() : null),
        ("https://api.ip.sb/geoip", r => r.TryGetProperty("country_code", out var v) ? v.GetString() : null),
    };
}
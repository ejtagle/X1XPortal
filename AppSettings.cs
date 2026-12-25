using System.Text.Json;
using System.Text.Json.Serialization;
using X1XPortalClient.Abstractions;
using X1XPortalClient.Portal;

namespace X1XPortalClient;

/// <summary>
/// Settings persisted to %APPDATA%\X1XPortalClient\settings.json.
/// NOTE — like the original app ("user_password_new" in the "config"
/// preferences file), remembered credentials are stored locally in the clear.
/// </summary>
public sealed class AppSettings
{
    public string PrimaryServer { get; set; } = PortalDefaults.Servers[0];
    public string BackupServer { get; set; } = PortalDefaults.Servers[1];

    public string? VlcPath { get; set; }
	
	/// <summary>Player to use for playback: "vlc" or "mpv". Defaults to mpv when available.</summary>
	public string PlayerKind { get; set; } = "mpv";

	/// <summary>Path to mpv.exe. Null = not configured yet (auto-detect / prompt).</summary>
	public string? MpvPath { get; set; }

    /// <summary>Mirror the original client's trust-all TLS (see README — the panel certs may not validate).</summary>
    public bool AcceptAllCertificates { get; set; } = true;

    /// <summary>Persisted synthetic-device seed (the profile is regenerated identically from it).</summary>
    public string? DeviceSeed { get; set; }

    /// <summary>Use anonymous access (device activation + shared account + seed pool)
    /// instead of user credentials. When true, username/password are ignored.</summary>
    public bool AnonymousMode { get; set; }

    /// <summary>Kino seed backend bearer token. Default matches magis.js
    /// KINO_BEARER_DEFAULT; can be overridden if the endpoint rotates.</summary>
    public string KinoBearer { get; set; } = Portal.AnonymousConstants.KinoBearerDefault;

    /// <summary>Search tab scope: "Portal", one of the discovered provider plugin
    /// ids (e.g. "youtube"), or "Ambas" (portal + all providers). Defaults to
    /// "Portal" when the stored value no longer exists (plugin removed).</summary>
    public string SearchSource { get; set; } = "Portal";

    /// <summary>Legacy setting name (YouTube-only era). Ignored on load; kept so
    /// old settings files deserialize without error.</summary>
    [Obsolete] public string? SearchSources { get; set; }

    /// <summary>YouTube: skip every SponsorBlock category (sponsor, selfpromo, interaction, …).</summary>
    public bool SbSkipAll { get; set; } = true;

    /// <summary>Per-component credentials keyed by component id ("portal" for
    /// the X1X account, "plutotv", …), for components implementing
    /// IAuthConfigurable. Stored in the clear.</summary>
    public Dictionary<string, ProviderCredentials> ProviderCredentials { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>UI-managed per-provider persistence (IProviderStore backing
    /// data): provider id → key → value. Used by providers that implement
    /// IStoreAwareProvider to remember derived state such as session tokens.
    /// Providers never persist anything themselves.</summary>
    public Dictionary<string, Dictionary<string, string>> ProviderData { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>ISO 3166-1 alpha-2 country the user lives in: the direct
    /// (no-proxy) egress region. Auto-detected from the public IP; editable.</summary>
    public string HomeCountry { get; set; } = "";

    /// <summary>SOCKS5 proxies the user configured, one per country egress.
    /// The host instantiates regional provider instances for the countries
    /// listed here (see <see cref="ProxySupport"/>).</summary>
    [JsonPropertyName("proxies")]
    public List<ProxyConfig> Proxies { get; set; } = new();

    /// <summary>Playback-only WireGuard egress profiles (e.g. from the VPN.lat
    /// source). They are NEVER used for provider API calls: the app opens an
    /// in-process WireGuard tunnel + loopback SOCKS5 proxy only for the video
    /// player, per country.</summary>
    [JsonPropertyName("wireGuardProxies")]
    public List<WireGuardProxyConfig> WireGuardProxies { get; set; } = new();

    /// <summary>Play community IPTV channels through the proxy of the channel's
    /// own country ("community:cc") instead of the direct egress — the way to
    /// reach geo-restricted community streams. On by default; channels whose
    /// country has no configured proxy always play direct.</summary>
    [JsonPropertyName("useProxyForCommunity")]
    public bool UseProxyForCommunity { get; set; } = true;

    /// <summary>One-time autodetection result for the mpv binary: true when it has
    /// the libcurl network backend, whose --http-proxy accepts socks5:// URLs
    /// natively (no loopback HTTP→SOCKS5 bridge needed). null = not probed yet.</summary>
    [JsonPropertyName("mpvSupportsSocks5")]
    public bool? MpvSupportsSocks5 { get; set; }

    /// <summary>Identity (path|size|mtime) of the mpv binary the probe result
    /// belongs to; a changed mpv re-runs the probe.</summary>
    [JsonPropertyName("mpvProbeId")]
    public string MpvProbeId { get; set; } = "";

    /// <summary>User override: always use the loopback HTTP→SOCKS5 bridge for
    /// mpv, even when it supports native SOCKS5 (compatibility over speed).</summary>
    [JsonPropertyName("forcePlayerProxyBridge")]
    public bool ForcePlayerProxyBridge { get; set; }

    private static string SettingsPath()
    {
        var dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "X1XPortalClient");
        return Path.Combine(dir, "settings.json");
    }

    private static readonly JsonSerializerOptions JsonOpts = new() { WriteIndented = true };

    public static AppSettings Load()
    {
        try
        {
            var path = SettingsPath();
            if (!File.Exists(path)) return new AppSettings();
            return JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(path)) ?? new AppSettings();
        }
        catch
        {
            return new AppSettings();
        }
    }

    public void Save()
    {
        try
        {
            var path = SettingsPath();
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, JsonSerializer.Serialize(this, JsonOpts));
        }
        catch
        {
            // settings are a convenience — never crash the app over them
        }
    }
}

/// <summary>Playback-only WireGuard egress profile: a wg-quick config text for
/// one country, started (in-process tunnel + loopback SOCKS5 proxy) only while
/// the video player runs. Not a proxy for provider API access.</summary>
public sealed class WireGuardProxyConfig
{
    public string Country { get; set; } = "";
    public string Label { get; set; } = "";
    public string ConfigText { get; set; } = "";
    public string Source { get; set; } = "vpn.lat";

    public override string ToString() => $"{Label} ({Country}) [{Source}]";
}
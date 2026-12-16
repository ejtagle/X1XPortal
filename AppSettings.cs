using System.Text.Json;
using X1XPortalClient.Portal;

namespace X1XPortalClient;

/// <summary>
/// Settings persisted to %APPDATA%\X1XPortalClient\settings.json.
/// NOTE — like the original app ("user_password_new" in the "config"
/// preferences file), remembered credentials are stored locally in the clear.
/// </summary>
public sealed class AppSettings
{
    public string PrimaryServer { get; set; } = PortalClient.DefaultServers[0];
    public string BackupServer { get; set; } = PortalClient.DefaultServers[1];
    public string UserName { get; set; } = "";
    public string Password { get; set; } = "";
    public bool Remember { get; set; }

    public string? VlcPath { get; set; }

    /// <summary>Mirror the original client's trust-all TLS (see README — the panel certs may not validate).</summary>
    public bool AcceptAllCertificates { get; set; } = true;

    /// <summary>Persisted synthetic-device seed (the profile is regenerated identically from it).</summary>
    public string? DeviceSeed { get; set; }

    public string LiveUrlTemplate { get; set; } = PlaybackResolver.DefaultLiveTemplate;
    public string VodUrlTemplate { get; set; } = PlaybackResolver.DefaultVodTemplate;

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

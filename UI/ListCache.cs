using System.Text.Json;

namespace X1XPortalClient.UI;

/// <summary>
/// UI-side disk cache for fetched lists and EPG data: live channel lists per
/// provider plugin (live.{id}.json), plugin guides (epg.{id}.json) and the
/// portal-probed schedules (epg.portal.json). Providers never persist anything
/// themselves — this is the UI's own cache layer, written with the same atomic
/// pattern as AssetCache (temp file + move). Root:
/// %APPDATA%\X1XPortalClient\lists\.
/// </summary>
public static class ListCache
{
    /// <summary>Cache root — %APPDATA%\X1XPortalClient\lists by default;
    /// settable for portable installs / tests. The static constructor creates
    /// the initial location.</summary>
    public static string Root { get; set; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
        "X1XPortalClient", "lists");

    static ListCache()
    {
        try { Directory.CreateDirectory(Root); } catch { }
    }

    private static string PathFor(string name)
    {
        try { Directory.CreateDirectory(Root); } catch { }
        return Path.Combine(Root, name + ".json");
    }

    /// <summary>Best-effort atomic write; failures are swallowed (the cache is
    /// an optimization, never a requirement).</summary>
    public static void Save<T>(string name, T data)
    {
        try
        {
            var target = PathFor(name);
            var tmp = target + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(data));
            File.Move(tmp, target, overwrite: true);
        }
        catch { /* cache write failed — the app keeps running */ }
    }

    /// <summary>Returns the cached data, or null when absent/corrupt.</summary>
    public static T? Load<T>(string name) where T : class
    {
        try
        {
            var p = PathFor(name);
            return File.Exists(p) ? JsonSerializer.Deserialize<T>(File.ReadAllText(p)) : null;
        }
        catch { return null; }
    }
}
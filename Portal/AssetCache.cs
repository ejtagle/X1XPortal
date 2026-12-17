using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace X1XPortalClient.Portal;

/// <summary>Disk-backed JSON cache with per-entry TTL. Writes are atomic
/// (temp file + move) so a crash mid-write never leaves a half file.
/// Cache root is %APPDATA%\X1XPortalClient\cache\.</summary>
public static class AssetCache
{
    private static readonly object Gate = new();
    public static string Root { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
        "X1XPortalClient", "cache");

    static AssetCache()
    {
        try { Directory.CreateDirectory(Root); } catch { }
    }

    public static string KeyPath(string key)
    {
        var hash = Convert.ToHexString(SHA1.HashData(Encoding.UTF8.GetBytes(key))).ToLowerInvariant();
        return Path.Combine(Root, hash + ".json");
    }

    /// <summary>Reads the cache entry for <paramref name="key"/> if present and
    /// within <paramref name="ttl"/>. Returns null otherwise.</summary>
    public static T? TryGet<T>(string key, TimeSpan ttl) where T : class
    {
        try
        {
            var path = KeyPath(key);
            if (!File.Exists(path)) return null;
            if (DateTime.UtcNow - File.GetLastWriteTimeUtc(path) > ttl) return null;
            var json = File.ReadAllText(path);
            return JsonSerializer.Deserialize<T>(json);
        }
        catch { return null; }
    }

    /// <summary>Writes <paramref name="value"/> for <paramref name="key"/>.</summary>
    public static void Put<T>(string key, T value)
    {
        try
        {
            var path = KeyPath(key);
            var tmp = path + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(value));
            File.Move(tmp, path, overwrite: true);
        }
        catch { /* cache is best-effort */ }
    }

    /// <summary>Removes all cached entries (e.g. from a "Clear cache" menu item).</summary>
    public static void Clear()
    {
        lock (Gate)
        {
            try
            {
                if (!Directory.Exists(Root)) return;
                foreach (var f in Directory.EnumerateFiles(Root, "*.json"))
                {
                    try { File.Delete(f); } catch { }
                }
                var imgDir = Path.Combine(Root, "img");
                if (Directory.Exists(imgDir))
                    foreach (var f in Directory.EnumerateFiles(imgDir))
                    {
                        try { File.Delete(f); } catch { }
                    }
            }
            catch { }
        }
    }

    /// <summary>Total size of the cache folder in bytes (for status bar / UI).</summary>
    public static long TotalBytes()
    {
        try
        {
            if (!Directory.Exists(Root)) return 0;
            long total = 0;
            foreach (var f in Directory.EnumerateFiles(Root, "*", SearchOption.AllDirectories))
                try { total += new FileInfo(f).Length; } catch { }
            return total;
        }
        catch { return 0; }
    }
}
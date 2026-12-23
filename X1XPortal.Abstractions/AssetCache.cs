namespace X1XPortalClient.Portal;

/// <summary>Disk cache root (%APPDATA%\X1XPortalClient\cache\). The UI keeps
/// its caches here (images, list snapshots) and clears/reports them; no
/// component reads/writes individual entries through this class.</summary>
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

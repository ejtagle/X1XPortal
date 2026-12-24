using System.Security.Cryptography;
using System.Text;
using X1XPortalClient.Portal;

namespace X1XPortalClient.UI;

public static class ImageLoader
{
    private static readonly LinkedList<(string Url, Bitmap Image)> Cache = new();
    private static readonly Dictionary<string, LinkedListNode<(string, Bitmap)>> Index = new();
    private const int MaxEntries = 160;
    private static readonly object Gate = new();
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(15) };

    private static string DiskPath(string url)
    {
        var hash = Convert.ToHexString(SHA1.HashData(Encoding.UTF8.GetBytes(url))).ToLowerInvariant();
        var dir = Path.Combine(AssetCache.Root, "img");
        try { Directory.CreateDirectory(dir); } catch { }
        return Path.Combine(dir, hash + ".img");
    }

    private static Image? LoadFromDisk(string url)
    {
        try
        {
            var p = DiskPath(url);
            if (!File.Exists(p)) return null;
            if (DateTime.UtcNow - File.GetLastWriteTimeUtc(p) > TimeSpan.FromDays(30)) return null;
            using var fs = File.OpenRead(p);
            using var tmp = Image.FromStream(fs);
            return new Bitmap(tmp);   // detach
        }
        catch { return null; }
    }

    private static void SaveToDisk(string url, byte[] bytes)
    {
        try { File.WriteAllBytes(DiskPath(url), bytes); } catch { }
    }

    public static async Task<Image?> LoadAsync(string? url, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(url)) return null;
        var u = url.Trim();
        if (u.StartsWith("//")) u = "http:" + u;

        // data: URI (e.g. a plugin's embedded logo) — decode inline, no network
        if (u.StartsWith("data:", StringComparison.OrdinalIgnoreCase))
        {
            var comma = u.IndexOf(',');
            if (comma < 0) return null;
            var payload = u[(comma + 1)..];
            try
            {
                using var ms = new MemoryStream(Convert.FromBase64String(payload));
                using var tmp = Image.FromStream(ms);
                return new Bitmap(tmp);
            }
            catch { return null; }
        }

        if (!u.StartsWith("http", StringComparison.OrdinalIgnoreCase)) return null;

        lock (Gate)
        {
            if (Index.TryGetValue(u, out var node))
            {
                Cache.Remove(node);
                Cache.AddFirst(node);
                return node.Value.Item2;
            }
        }

        // Disk cache first (fast)
        var disk = LoadFromDisk(u);
        if (disk is not null)
        {
            var bmp = disk as Bitmap ?? new Bitmap(disk);
            lock (Gate)
            {
                if (Index.TryGetValue(u, out var old)) Cache.Remove(old);
                Cache.AddFirst((u, bmp));
                Index[u] = Cache.First!;
                while (Cache.Count > MaxEntries)
                {
                    var last = Cache.Last!;
                    Cache.RemoveLast();
                    Index.Remove(last.Value.Item1);
                }
            }
            return bmp;
        }
		
        // Network
        try
        {
            using var resp = await Http.GetAsync(u, ct).ConfigureAwait(false);
            if (!resp.IsSuccessStatusCode) return null;
            var bytes = await resp.Content.ReadAsByteArrayAsync(ct).ConfigureAwait(false);
            SaveToDisk(u, bytes);
            using var ms = new MemoryStream(bytes);
            using var tmp = Image.FromStream(ms);
            var copy = new Bitmap(tmp);

            lock (Gate)
            {
                if (Index.TryGetValue(u, out var old)) Cache.Remove(old);
                Cache.AddFirst((u, copy));
                Index[u] = Cache.First!;
                while (Cache.Count > MaxEntries)
                {
                    var last = Cache.Last!;
                    Cache.RemoveLast();
                    Index.Remove(last.Value.Item1);
                }
            }
            return copy;
        }
        catch { return null; }
    }
}
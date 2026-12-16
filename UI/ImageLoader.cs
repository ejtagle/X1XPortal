namespace X1XPortalClient.UI;

/// <summary>
/// Async poster/icon loader with a small in-memory LRU cache.
/// Cache entries are intentionally NOT disposed on eviction — a PictureBox may
/// still be painting one; the GC finalizes GDI+ handles safely.
/// </summary>
public static class ImageLoader
{
    private static readonly LinkedList<(string Url, Bitmap Image)> Cache = new();
    private static readonly Dictionary<string, LinkedListNode<(string, Bitmap)>> Index = new();
    private const int MaxEntries = 160;
    private static readonly object Gate = new();
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(15) };

    public static async Task<Image?> LoadAsync(string? url, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(url)) return null;
        var u = url.Trim();
        if (u.StartsWith("//")) u = "http:" + u;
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

        try
        {
            using var resp = await Http.GetAsync(u, ct).ConfigureAwait(false);
            if (!resp.IsSuccessStatusCode) return null;
            var bytes = await resp.Content.ReadAsByteArrayAsync(ct).ConfigureAwait(false);
            using var ms = new MemoryStream(bytes);
            using var tmp = Image.FromStream(ms);
            var copy = new Bitmap(tmp);   // detach from the stream

            lock (Gate)
            {
                if (Index.TryGetValue(u, out var old))
                {
                    Cache.Remove(old);
                }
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
        catch
        {
            return null;
        }
    }
}

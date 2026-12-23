using System.IO.Compression;
using System.Net;
using System.Text;
using X1XPortalClient.Abstractions;

namespace X1XPortalClient.Plex;

/// <summary>
/// Plex electronic program guide. Plex's EPG host serves the channel lineup but
/// no public schedule API, so the guide comes from the community XMLTV feed
/// (i.mjh.nz/Plex/all.xml.gz, refreshed daily). The feed's channel ids are
/// "{lineupId}-{channelGuid}"; the lineup prefix differs between the feed and
/// Plex's featured-lineup endpoint, but the channel GUID (the part after '-')
/// is stable. The guide is cached in memory for 6 h.
/// </summary>
public sealed class PlexEpgProvider : IEpgProvider
{
    private const string GuideUrl = "https://i.mjh.nz/Plex/all.xml.gz";
    private static readonly TimeSpan CacheTtl = TimeSpan.FromHours(6);

    private static readonly HttpClient Http = new(new SocketsHttpHandler
    {
        AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate | DecompressionMethods.Brotli,
        PooledConnectionLifetime = TimeSpan.FromMinutes(5),
    });

    private List<ProviderEpgChannel>? _cache;
    private DateTime _cachedAt;

    public string Id => "plex";
    public string DisplayName => "Plex EPG";

    public async Task<IReadOnlyList<ProviderEpgChannel>> GetGuideAsync(CancellationToken ct)
    {
        if (_cache is { } cached && DateTime.UtcNow - _cachedAt < CacheTtl) return cached;
        try
        {
            var xml = await DownloadAsync(ct).ConfigureAwait(false);
            var guide = XmltvGuide.Parse(xml);
            _cache = guide;
            _cachedAt = DateTime.UtcNow;
            return guide;
        }
        catch
        {
            return Array.Empty<ProviderEpgChannel>();   // never disturb the app
        }
    }

    /// <summary>Stable join key for a Plex channel code: the channel GUID (the
    /// part after the last '-') when present, else the full code. The lineup
    /// prefix differs between the EPG feed and the featured endpoint, but the
    /// GUID does not.</summary>
    public static string JoinKey(string channelCode)
    {
        var idx = channelCode.LastIndexOf('-');
        return idx >= 0 && idx < channelCode.Length - 1 ? channelCode.Substring(idx + 1) : channelCode;
    }

    private static async Task<string> DownloadAsync(CancellationToken ct)
    {
        using var resp = await Http.GetAsync(GuideUrl, ct).ConfigureAwait(false);
        resp.EnsureSuccessStatusCode();
        var bytes = await resp.Content.ReadAsByteArrayAsync(ct).ConfigureAwait(false);
        if (bytes.Length > 2 && bytes[0] == 0x1f && bytes[1] == 0x8b)
        {
            using var ms = new MemoryStream();
            using var gz = new GZipStream(new MemoryStream(bytes), CompressionMode.Decompress);
            await gz.CopyToAsync(ms, ct).ConfigureAwait(false);
            return Encoding.UTF8.GetString(ms.ToArray());
        }
        return Encoding.UTF8.GetString(bytes);
    }

    public void Dispose() { }
}

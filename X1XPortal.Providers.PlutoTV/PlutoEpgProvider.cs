using System.IO.Compression;
using System.Net;
using System.Text;
using X1XPortalClient.Abstractions;

namespace X1XPortalClient.PlutoTV;

/// <summary>
/// Pluto TV electronic program guide. Pluto's own guide API exposes channels
/// but no schedules, so the guide comes from the community XMLTV feed
/// (i.mjh.nz/PlutoTV/all.xml.gz, refreshed daily), whose channel ids are the
/// exact Pluto channel ids — the schedules join onto the PlutoTvLiveProvider
/// channels ("pluto:{id}"). The parsed guide is cached in memory for 6 h.
/// </summary>
public sealed class PlutoEpgProvider : IEpgProvider, IRegionalProvider, IProxyConfigurableProvider
{
    private const string GuideUrl = "https://i.mjh.nz/PlutoTV/all.xml.gz";
    private static readonly TimeSpan CacheTtl = TimeSpan.FromHours(6);

    private HttpClient _http;

    private List<ProviderEpgChannel>? _cache;
    private DateTime _cachedAt;

    public PlutoEpgProvider() : this(null) { }

    public PlutoEpgProvider(ProxyConfig? proxy)
    {
        _http = ProxySupport.CreateClient(proxy, h =>
        {
            h.AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate | DecompressionMethods.Brotli;
        });
    }

    public string Id { get; set; } = "plutotv";
    public string DisplayName => "Pluto TV";

    public IReadOnlyList<ProviderRegion> Regions => PlutoRegions.List;

    public void SetProxy(ProxyConfig? proxy)
    {
        _http = ProxySupport.CreateClient(proxy, h =>
        {
            h.AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate | DecompressionMethods.Brotli;
        });
        _cache = null;
        _cachedAt = default;
    }

    public async Task<IReadOnlyList<ProviderEpgChannel>> GetGuideAsync(CancellationToken ct)
    {
        if (_cache is { } cached && DateTime.UtcNow - _cachedAt < CacheTtl) return cached;
        try
        {
            var xml = await DownloadAsync(ct).ConfigureAwait(false);
            var guide = XmltvGuide.Parse(xml);
            // prefix the channel codes so they join onto the PlutoTvLiveProvider
            // channels ("pluto:{id}")
            guide = guide.Select(ch => ch with { ChannelCode = "pluto:" + ch.ChannelCode }).ToList();
            _cache = guide;
            _cachedAt = DateTime.UtcNow;
            return guide;
        }
        catch
        {
            return Array.Empty<ProviderEpgChannel>();   // never disturb the app
        }
    }

    private async Task<string> DownloadAsync(CancellationToken ct)
    {
        using var resp = await _http.GetAsync(GuideUrl, ct).ConfigureAwait(false);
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

using X1XPortalClient.Abstractions;

namespace X1XPortalClient.PlutoTV;

/// <summary>
/// Pluto TV live channels: the country-routed guide channels turned into
/// direct-URL live channels (authenticated stitcher HLS). Merged into the
/// live list in the background like the community lists. The JWT lives ~24 h,
/// so the URLs are rebuilt on every app start (background load).
/// </summary>
public sealed class PlutoTvLiveProvider : ILiveChannelListProvider, IRegionalProvider, IProxyConfigurableProvider
{
    private PlutoTvClient _client;

    public PlutoTvLiveProvider() : this(null) { }

    public PlutoTvLiveProvider(ProxyConfig? proxy)
    {
        _client = new PlutoTvClient(proxy);
    }

    public string Id { get; set; } = "plutotv";
    public string DisplayName => "Pluto TV";

    public IReadOnlyList<ProviderRegion> Regions => PlutoRegions.List;

    public void SetProxy(ProxyConfig? proxy)
    {
        _client.Dispose();
        _client = new PlutoTvClient(proxy);
    }

    public async Task<IReadOnlyList<ProviderLiveChannel>> GetChannelsAsync(CancellationToken ct)
    {
        try
        {
            var channels = await _client.GetChannelsAsync(1000, ct).ConfigureAwait(false);
            var list = new List<ProviderLiveChannel>(channels.Count);
            foreach (var ch in channels)
            {
                list.Add(new ProviderLiveChannel(
                    ChannelCode: "pluto:" + ch.Id,
                    Name: ch.Name,
                    Category: "Pluto TV",
                    Quality: null,
                    Tags: ch.Number > 0 ? ch.Number.ToString() : null,
                    IconUrl: ch.Logo,
                    DirectUrl: _client.BuildChannelStreamUrl(ch.Id),
                    Headers: null,
                    Source: Id,
                    Format: "hls"));
            }
            return list;
        }
        catch
        {
            return Array.Empty<ProviderLiveChannel>();   // never disturb the app
        }
    }

    public void Dispose() => _client.Dispose();
}

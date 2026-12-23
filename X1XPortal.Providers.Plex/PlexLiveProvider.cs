using X1XPortalClient.Abstractions;

namespace X1XPortalClient.Plex;

/// <summary>
/// Plex featured live channels (Plex's free FAST tier): the EPG lineup's
/// channels with their authenticated part m3u8 as direct URL. The part m3u8
/// itself requires the X-Plex-Token header, but its variant URLs embed the
/// token in the query string, so the players can follow them — the part URL
/// is handed over as-is and the player resolves the variants.
/// </summary>
public sealed class PlexLiveProvider : ILiveChannelListProvider, IRegionalProvider, IProxyConfigurableProvider
{
    private PlexClient _client;

    public PlexLiveProvider() : this(null) { }

    public PlexLiveProvider(ProxyConfig? proxy)
    {
        _client = new PlexClient(proxy);
    }

    public string Id { get; set; } = "plex";
    public string DisplayName => "Plex Live";

    public IReadOnlyList<ProviderRegion> Regions => PlexRegions.List;

    public void SetProxy(ProxyConfig? proxy)
    {
        _client.Dispose();
        _client = new PlexClient(proxy);
    }

    public async Task<IReadOnlyList<ProviderLiveChannel>> GetChannelsAsync(CancellationToken ct)
    {
        try
        {
            var channels = await _client.GetLiveChannelsAsync(ct).ConfigureAwait(false);
            var list = new List<ProviderLiveChannel>(channels.Count);
            foreach (var (id, title, partKey, thumb) in channels)
            {
                // resolve the token-bearing part m3u8 to its open variant URL
                string url;
                try
                {
                    var partUrl = PlexClient.PartUrl("https://epg.provider.plex.tv", partKey);
                    var variants = await _client.ResolveVariantsAsync(partUrl, ct).ConfigureAwait(false);
                    url = variants.Count > 0 ? variants[0].Url : partUrl;
                }
                catch
                {
                    url = PlexClient.PartUrl("https://epg.provider.plex.tv", partKey);
                }
                list.Add(new ProviderLiveChannel(
                    ChannelCode: "plex:" + id,
                    Name: title,
                    Category: "Plex Live",
                    Quality: null,
                    Tags: null,
                    IconUrl: thumb,
                    DirectUrl: url,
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

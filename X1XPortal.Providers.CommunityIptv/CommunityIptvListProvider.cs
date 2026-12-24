using X1XPortalClient.Abstractions;

namespace X1XPortalClient.CommunityIptv;

/// <summary>
/// Community IPTV lists plugin entry point: wraps the world_ip_tv + iptv-org
/// catalogue loader and exposes it as a live-channel-list provider. The app
/// merges the channels into the live list in the background; playback uses the
/// existing direct-URL path (local proxy when the entry carries custom
/// headers). Each channel is tagged with the country of the playlist it came
/// from ("community:cc"), so the UI can replay geo-restricted streams through
/// that country's SOCKS5 egress; a proxy handed to SetProxy routes the playlist
/// downloads themselves through the same bridge.
/// </summary>
public sealed class CommunityIptvListProvider : ILiveChannelListProvider, IProxyConfigurableProvider
{
    public string Id { get; set; } = "community-iptv";
    public string DisplayName => "Community IPTV";

    /// <summary>Hand the plugin the proxy its playlist downloads egress
    /// through (null = direct). Called by the host before the first fetch.</summary>
    public void SetProxy(ProxyConfig? proxy) => CommunityIptv._proxy = proxy;

    public async Task<IReadOnlyList<ProviderLiveChannel>> GetChannelsAsync(CancellationToken ct)
    {
        try
        {
            var result = await CommunityIptv.LoadAsync(ct).ConfigureAwait(false);
            return result.Channels;
        }
        catch
        {
            return Array.Empty<ProviderLiveChannel>();   // never disturb the app
        }
    }

    public void Dispose() { }
}

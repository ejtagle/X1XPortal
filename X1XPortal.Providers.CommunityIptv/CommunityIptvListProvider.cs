using X1XPortalClient.Abstractions;

namespace X1XPortalClient.CommunityIptv;

/// <summary>
/// Community IPTV lists plugin entry point: wraps the world_ip_tv + iptv-org
/// catalogue loader and exposes it as a live-channel-list provider. The app
/// merges the channels into the live list in the background; playback uses the
/// existing direct-URL path (local proxy when the entry carries custom
/// headers).
/// </summary>
public sealed class CommunityIptvListProvider : ILiveChannelListProvider
{
    public string Id { get; set; } = "community-iptv";
    public string DisplayName => "Community IPTV";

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
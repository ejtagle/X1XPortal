using X1XPortalClient.Abstractions;

namespace X1XPortalClient.CanelaTV;

/// <summary>
/// Canela TV live channels. The EPG service (data-store-cdn
/// /content/epg) lists the free channels with their current program; each
/// channel is authorized through the anonymous playback chain with
/// playbackMode=live and its signed HLS master is handed to the app's direct-URL
/// live path (MediaProxy rewrites the ~…~ tracking placeholders exactly like
/// the web player does, so no headers are needed here).
/// </summary>
public sealed class CanelaLiveProvider : ILiveChannelListProvider, IRegionalProvider, IProxyConfigurableProvider
{
    private CanelaClient _client;

    public CanelaLiveProvider() : this(null) { }

    public CanelaLiveProvider(ProxyConfig? proxy)
    {
        _client = new CanelaClient(proxy);
    }

    public string Id { get; set; } = "canelatv";
    public string DisplayName => "Canela TV Live";

    public IReadOnlyList<ProviderRegion> Regions => CanelaRegions.List;

    public void SetProxy(ProxyConfig? proxy)
    {
        _client.Dispose();
        _client = new CanelaClient(proxy);
    }

    public async Task<IReadOnlyList<ProviderLiveChannel>> GetChannelsAsync(CancellationToken ct)
    {
        try
        {
            var channels = await _client.GetLiveChannelsAsync(100, ct).ConfigureAwait(false);
            var list = new List<ProviderLiveChannel>(channels.Count);
            foreach (var ch in channels)
            {
                var now = DateTimeOffset.UtcNow;
                var active = ch.Programs.FirstOrDefault(p => p.Start <= now && p.End > now)
                             ?? ch.Programs.FirstOrDefault(p => p.Start > now);
                list.Add(new ProviderLiveChannel(
                    ChannelCode: "canela:" + ch.Id,
                    Name: ch.Name,
                    Category: "Canela TV",
                    Quality: null,
                    Tags: active?.Title,
                    IconUrl: ch.Thumb,
                    DirectUrl: "",
                    Headers: null,
                    Source: Id,
                    Format: "hls"));
            }
            // Authorize each channel now: the URL is a signed live master.
            for (var i = 0; i < list.Count; i++)
            {
                var url = await _client.AuthorizeLiveAsync(channels[i].Id, ct).ConfigureAwait(false);
                if (!string.IsNullOrEmpty(url))
                    list[i] = list[i] with { DirectUrl = url };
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

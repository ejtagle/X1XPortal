using X1XPortalClient.Abstractions;

namespace X1XPortalClient.CanelaTV;

/// <summary>
/// Canela TV electronic program guide. The same free EPG feed that feeds the
/// live channels (data-store-cdn /content/epg, 24 h window) also carries each
/// channel's scheduled programmes, so the guide is derived from
/// <see cref="CanelaClient.GetLiveChannelsAsync"/> — channel codes match the
/// CanelaLiveProvider codes ("canela:{id}").
/// </summary>
public sealed class CanelaEpgProvider : IEpgProvider, IRegionalProvider, IProxyConfigurableProvider
{
    private CanelaClient _client;

    public CanelaEpgProvider() : this(null) { }

    public CanelaEpgProvider(ProxyConfig? proxy)
    {
        _client = new CanelaClient(proxy);
    }

    public string Id { get; set; } = "canelatv";
    public string DisplayName => "Canela TV EPG";

    public IReadOnlyList<ProviderRegion> Regions => CanelaRegions.List;

    public void SetProxy(ProxyConfig? proxy)
    {
        _client.Dispose();
        _client = new CanelaClient(proxy);
    }

    public async Task<IReadOnlyList<ProviderEpgChannel>> GetGuideAsync(CancellationToken ct)
    {
        try
        {
            var channels = await _client.GetLiveChannelsAsync(200, ct).ConfigureAwait(false);
            var list = new List<ProviderEpgChannel>(channels.Count);
            foreach (var ch in channels)
            {
                list.Add(new ProviderEpgChannel(
                    ChannelCode: "canela:" + ch.Id,
                    Name: ch.Name,
                    Programs: ch.Programs
                        .Select(p => new ProviderProgram(p.Title, p.Start, p.End, null))
                        .ToList()));
            }
            return list;
        }
        catch
        {
            return Array.Empty<ProviderEpgChannel>();   // never disturb the app
        }
    }

    public void Dispose() => _client.Dispose();
}

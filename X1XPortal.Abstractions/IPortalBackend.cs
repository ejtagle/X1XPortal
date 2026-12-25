using X1XPortalClient.Portal;

namespace X1XPortalClient.Abstractions;

/// <summary>
/// The portal backend contract the main UI depends on. The concrete
/// implementation (PortalClient) lives in the X1XPortal.Providers.Portal
/// plugin — activated through <see cref="PortalHost.Create"/> — so the app
/// assembly never links it, exactly like the content providers. The UI only
/// sees this interface, so the portal can be swapped (or a second backend
/// added) without touching the forms. Anonymous VOD/LiveTV sources are NOT
/// part of this contract: they come in as provider plugins (IContentProvider /
/// IPlayableContentProvider / ILiveChannelListProvider) discovered from plugins\vod\.
///
/// Account authentication follows the same pattern as the content providers:
/// the backend implements <see cref="IAuthConfigurable"/>, so credentials are
/// entered in the shared provider-credentials dialog (Tools ▸ Providers 🔑),
/// stored per provider id and applied through ConfigureAsync — no special
/// portal login screen.
///
/// Playback is resolve-based for every profile: live/VOD streams are produced
/// by ResolveLiveAsync / ResolveVodAnonymousAsync (signed CDN URLs), so no
/// URL-template machinery is involved.
/// </summary>
public interface IPortalBackend : IDisposable, IAuthConfigurable
{
    /// <summary>Server the session is bound to (title bar / diagnostics).</summary>
    string PrimaryServer { get; }

    /// <summary>App identity profile in use (authenticated vs anonymous).</summary>
    PortalProfile Profile { get; }

    /// <summary>Kino seed-pool bearer (anonymous activation source #3); set by
    /// the UI from settings before activating.</summary>
    string? KinoBearer { get; set; }

    /// <summary>Account login (v8/login). ReturnCode "0" + Data = success.</summary>
    Task<PortalLoginResult> LoginAsync(string userName, string password, CancellationToken ct = default);

    /// <summary>Anonymous activation (device activation → shared login → seed
    /// rescue). True when a session was obtained.</summary>
    Task<bool> AnonymousActivateAsync(CancellationToken ct = default);

    /// <summary>Live channel list (v6/getLiveData).</summary>
    Task<GetLiveDataData?> GetLiveDataAsync(string dataVersion = "", string expireTimeStr = "",
        int columnId = 0, CancellationToken ct = default);

    /// <summary>Home catalogue (getHome): recommended sections.</summary>
    Task<GetHomeData?> GetHomeAsync(string homePageCode = "", string version = "", CancellationToken ct = default);

    /// <summary>CDN/SLB info for playback (getSlbInfo).</summary>
    Task<SlbInfoData> GetSlbInfoAsync(bool forLive = true, CancellationToken ct = default);

    /// <summary>Contents of one home column (getColumnContents).</summary>
    Task<GetColumnContentsData?> GetColumnContentsAsync(int columnId, int pageNum = 1, int pageSize = 30, CancellationToken ct = default);

    /// <summary>Next page of child columns for a lazy-loaded section.</summary>
    Task<GetNextColumnData?> GetNextColumnsAsync(string columnCode, string version = "", int pageNum = 1, int pageSize = 30, CancellationToken ct = default);

    /// <summary>Portal text search (searchByName).</summary>
    Task<SearchByNameData?> SearchByNameAsync(string value, int pageNum = 1, int pageSize = 30, CancellationToken ct = default);

    /// <summary>Full item metadata (getItemData).</summary>
    Task<GetItemDataData?> GetItemDataAsync(string contentId, CancellationToken ct = default);

    /// <summary>Playback entry point for VOD (startPlayVod): episodes, names.</summary>
    Task<StartPlayVodData?> StartPlayVodAsync(string contentId, string seriesContentId = "",
        int[]? episodeNumberList = null, int startTime = 0, string authType = "", int? columnId = null,
        CancellationToken ct = default);

    /// <summary>EPG for a live channel (getProgram).</summary>
    Task<EpgData?> GetProgramAsync(string channelCode, int columnId = 0, CancellationToken ct = default);

    /// <summary>Session keep-alive.</summary>
    Task<bool> HeartbeatAsync(CancellationToken ct = default);

    /// <summary>Resolve a live channel to a playable stream (anonymous mode).</summary>
    Task<LiveStreamResult?> ResolveLiveAsync(string channelCode, CancellationToken ct = default);

    /// <summary>Resolve a VOD item to a playable stream, honouring the
    /// preferred track/quality (anonymous mode).</summary>
    Task<VodStreamResult> ResolveVodAnonymousAsync(
        string contentId, string seriesContentId = "",
        MediaSource? preferredTrack = null,
        string qualityPref = "auto", bool hevcOk = true, bool uhdOk = false,
        CancellationToken ct = default);
}

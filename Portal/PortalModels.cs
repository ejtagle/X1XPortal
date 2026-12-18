using System.Text.Json;
using System.Text.Json.Serialization;

namespace X1XPortalClient.Portal;

/* ════════════════════════════ requests ════════════════════════════ */

public sealed class LoginRequest
{
    [JsonPropertyName("accountType")] public string AccountType { get; set; } = "";
    [JsonPropertyName("userName")] public string UserName { get; set; } = "";
    [JsonPropertyName("password")] public string Password { get; set; } = "";
    [JsonPropertyName("type")] public string Type { get; set; } = "0";          // "0" = password login
    [JsonPropertyName("macAddr")] public string MacAddr { get; set; } = "";
    [JsonPropertyName("areaCode")] public string? AreaCode { get; set; }
    [JsonPropertyName("verificationCode")] public string? VerificationCode { get; set; }
    [JsonPropertyName("verificationToken")] public string? VerificationToken { get; set; }
    [JsonPropertyName("matadata")] public string Matadata { get; set; } = "";
    [JsonPropertyName("signdata")] public string? Signdata { get; set; }
    [JsonPropertyName("userToken")] public string? UserToken { get; set; }
    [JsonPropertyName("channel")] public string Channel { get; set; } = "default";
}

public class SessionRequest
{
    [JsonPropertyName("userId")] public string UserId { get; set; } = "";
    [JsonPropertyName("userToken")] public string UserToken { get; set; } = "";
}

public sealed class GetAuthInfoRequest : SessionRequest
{
    [JsonPropertyName("lang")] public string Lang { get; set; } = "en";
    [JsonPropertyName("type")] public string Type { get; set; } = "0";
    [JsonPropertyName("portalCode")] public string PortalCode { get; set; } = "";
}

public sealed class GetLiveDataRequest : SessionRequest
{
    [JsonPropertyName("portalCode")] public string PortalCode { get; set; } = "";
    [JsonPropertyName("columnId")] public int ColumnId { get; set; }
    [JsonPropertyName("dataVersion")] public string DataVersion { get; set; } = "";
    [JsonPropertyName("expireTimeStr")] public string ExpireTimeStr { get; set; } = "";
    [JsonPropertyName("pageNum")] public int? PageNum { get; set; }
    [JsonPropertyName("pageSize")] public int? PageSize { get; set; }
}

public sealed class StartPlayLiveRequest : SessionRequest
{
    [JsonPropertyName("portalCode")] public string PortalCode { get; set; } = "";
    [JsonPropertyName("type")] public string Type { get; set; } = "0";
    [JsonPropertyName("columnId")] public int? ColumnId { get; set; }
    [JsonPropertyName("channelCode")] public string ChannelCode { get; set; } = "";
}

public sealed class StartPlayVodRequest : SessionRequest
{
    [JsonPropertyName("portalCode")] public string PortalCode { get; set; } = "";
    [JsonPropertyName("columnId")] public int? ColumnId { get; set; }
    [JsonPropertyName("contentId")] public string ContentId { get; set; } = "";
    [JsonPropertyName("seriesContentId")] public string SeriesContentId { get; set; } = "";
    [JsonPropertyName("type")] public string Type { get; set; } = "0";
    [JsonPropertyName("startTime")] public int StartTime { get; set; }
    [JsonPropertyName("authType")] public string AuthType { get; set; } = "";
    [JsonPropertyName("episodeNumberList")] public int[]? EpisodeNumberList { get; set; }
}

public sealed class GetSlbInfoRequest : SessionRequest
{
    [JsonPropertyName("portalCode")] public string PortalCode { get; set; } = "";
    [JsonPropertyName("userIdentity")] public string UserIdentity { get; set; } = "";
    [JsonPropertyName("type")] public string Type { get; set; } = "0";
    [JsonPropertyName("lang")] public string Lang { get; set; } = "en";
    [JsonPropertyName("appVer")] public string AppVer { get; set; } = "4.4.146";
    [JsonPropertyName("appParams")] public string AppParams { get; set; } = "";
    [JsonPropertyName("hasPay")] public string HasPay { get; set; } = "";
    [JsonPropertyName("pipFlag")] public string PipFlag { get; set; } = "0";
    [JsonPropertyName("reserve1")] public string Reserve1 { get; set; } = "";
    [JsonPropertyName("encMediaSupported")] public int EncMediaSupported { get; set; }
    [JsonPropertyName("liveCodeList")] public string[]? LiveCodeList { get; set; }
}

public sealed class GetHomeRequest : SessionRequest
{
    [JsonPropertyName("portalCode")] public string PortalCode { get; set; } = "";
    [JsonPropertyName("homePageCode")] public string HomePageCode { get; set; } = "";
    [JsonPropertyName("version")] public string Version { get; set; } = "";
}

public sealed class GetNextColumnsRequest : SessionRequest
{
    [JsonPropertyName("portalCode")] public string PortalCode { get; set; } = "";
    [JsonPropertyName("columnCode")] public string ColumnCode { get; set; } = "";
    [JsonPropertyName("version")] public string Version { get; set; } = "";
    [JsonPropertyName("pageNum")] public int PageNum { get; set; } = 1;
    [JsonPropertyName("pageSize")] public int PageSize { get; set; } = 30;
}

public sealed class GetColumnContentsRequest : SessionRequest
{
    [JsonPropertyName("portalCode")] public string PortalCode { get; set; } = "";
    [JsonPropertyName("columnId")] public int ColumnId { get; set; }
    [JsonPropertyName("pageNum")] public int PageNum { get; set; } = 1;
    [JsonPropertyName("pageSize")] public int PageSize { get; set; } = 30;
    [JsonPropertyName("numDisplay")] public int? NumDisplay { get; set; }
    [JsonPropertyName("specialFlag")] public string SpecialFlag { get; set; } = "";
    [JsonPropertyName("isAv1")] public string IsAv1 { get; set; } = "0";
}

public sealed class SearchByNameRequest : SessionRequest
{
    [JsonPropertyName("portalCode")] public string PortalCode { get; set; } = "";
    [JsonPropertyName("type")] public string Type { get; set; } = "0";
    [JsonPropertyName("columnId")] public string ColumnId { get; set; } = "";
    [JsonPropertyName("value")] public string Value { get; set; } = "";
    [JsonPropertyName("filter")] public string Filter { get; set; } = "";
    [JsonPropertyName("pageNum")] public int PageNum { get; set; } = 1;
    [JsonPropertyName("pageSize")] public int PageSize { get; set; } = 30;
}

public sealed class GetItemDataRequest : SessionRequest
{
    [JsonPropertyName("portalCode")] public string PortalCode { get; set; } = "";
    [JsonPropertyName("contentId")] public string ContentId { get; set; } = "";
    [JsonPropertyName("type")] public string Type { get; set; } = "0";
    [JsonPropertyName("language")] public string Language { get; set; } = "en";
    [JsonPropertyName("macAddr")] public string MacAddr { get; set; } = "";
    [JsonPropertyName("sortType")] public string SortType { get; set; } = "";
}

public sealed class EpgRequest : SessionRequest
{
    [JsonPropertyName("portalCode")] public string PortalCode { get; set; } = "";
    [JsonPropertyName("type")] public string Type { get; set; } = "0";
    [JsonPropertyName("columnId")] public int ColumnId { get; set; }
    [JsonPropertyName("channelCode")] public string ChannelCode { get; set; } = "";
}

/* ════════════════════════════ shared / envelope ════════════════════════════ */

public sealed class PortalException(string code, string message) : Exception($"[{code}] {message}")
{
    public string Code { get; } = code;
}

/// <summary>BaseResult — outer envelope. "data" is either a hex-ciphertext string or plain JSON.</summary>
public sealed class PortalEnvelope
{
    [JsonPropertyName("returnCode")] public string? ReturnCode { get; set; }
    [JsonPropertyName("errorMessage")] public string? ErrorMessage { get; set; }
    [JsonPropertyName("data")] public object? Data { get; set; }
}

public sealed class LoginData
{
    [JsonPropertyName("userId")] public string? UserId { get; set; }
    [JsonPropertyName("userToken")] public string? UserToken { get; set; }
    [JsonPropertyName("portalCode")] public string? PortalCode { get; set; }
    [JsonPropertyName("userIdentity")] public string? UserIdentity { get; set; }
    [JsonPropertyName("accountType")] public string? AccountType { get; set; }
    [JsonPropertyName("userType")] public string? UserType { get; set; }
    [JsonPropertyName("email")] public string? Email { get; set; }
    [JsonPropertyName("mobile")] public string? Mobile { get; set; }
    [JsonPropertyName("hasPay")] public string? HasPay { get; set; }
    [JsonPropertyName("restrictedStatus")] public string? RestrictedStatus { get; set; }
    [JsonPropertyName("activeTime")] public string? ActiveTime { get; set; }
    [JsonPropertyName("areaCode")] public string? AreaCode { get; set; }
    [JsonPropertyName("heartBeatTime")] public string? HeartBeatTime { get; set; }
    [JsonPropertyName("availableTime")] public string? AvailableTime { get; set; }
    [JsonPropertyName("remainingDays")] public string? RemainingDays { get; set; }
    [JsonPropertyName("expRemainingDays")] public string? ExpRemainingDays { get; set; }
    [JsonPropertyName("renewFlag")] public string? RenewFlag { get; set; }
    [JsonPropertyName("playlistUrl")] public string? PlaylistUrl { get; set; }
    [JsonPropertyName("payCoreAddress")] public string? PayCoreAddress { get; set; }
    [JsonPropertyName("appModel")] public string? AppModel { get; set; }
    [JsonPropertyName("token")] public string? Token { get; set; } // short-lived exchange token (QR login flow)
	[JsonPropertyName("sn")] public string? Sn { get; set; }       // device serial (returned by anonymous v3/snToken + v8/active)
}

public sealed class HeartBeatData
{
    [JsonPropertyName("userToken")] public string? UserToken { get; set; }
    [JsonPropertyName("availableTime")] public string? AvailableTime { get; set; }
}

public sealed class AuthInfoData
{
    [JsonPropertyName("userToken")] public string? UserToken { get; set; }
    [JsonPropertyName("availableTime")] public string? AvailableTime { get; set; }
    [JsonPropertyName("userId")] public string? UserId { get; set; }
}

/* ════════════════════════════ live TV ════════════════════════════ */

public sealed class GetLiveDataData
{
    [JsonPropertyName("channelList")] public List<Channel>? ChannelList { get; set; }
    [JsonPropertyName("channelListTotalSize")] public int? ChannelListTotalSize { get; set; }
    [JsonPropertyName("dataVersion")] public string? DataVersion { get; set; }
    [JsonPropertyName("expireTimeStr")] public string? ExpireTimeStr { get; set; }
}

public sealed class Channel
{
    [JsonPropertyName("channelCode")] public string? ChannelCode { get; set; }
    [JsonPropertyName("name")] public string? Name { get; set; }
    [JsonPropertyName("channelNumber")] public int ChannelNumber { get; set; }
    [JsonPropertyName("fixedChannelNumber")] public string? FixedChannelNumber { get; set; }
    [JsonPropertyName("alias")] public string? Alias { get; set; }
    [JsonPropertyName("keyWords")] public string? KeyWords { get; set; }
    [JsonPropertyName("posterUrl")] public string? PosterUrl { get; set; }
    [JsonPropertyName("posterList")] public List<PosterItem>? PosterList { get; set; }
    [JsonPropertyName("showChannelName")] public string? ShowChannelName { get; set; }
    [JsonPropertyName("showIconUrl")] public string? ShowIconUrl { get; set; }
    [JsonPropertyName("showPosterUrl")] public string? ShowPosterUrl { get; set; }
    [JsonPropertyName("quality")] public string? Quality { get; set; }
    [JsonPropertyName("restricted")] public string? Restricted { get; set; }
    [JsonPropertyName("supportBusiness")] public string? SupportBusiness { get; set; }
    [JsonPropertyName("supportVideoType")] public string? SupportVideoType { get; set; }
    [JsonPropertyName("tags")] public string? Tags { get; set; }
    [JsonPropertyName("liveAddressList")] public List<LiveAddress>? LiveAddressList { get; set; }
	
	/// <summary>Category name from the getNextColumns("masnew_live") list.
    /// Populated by PortalClient aggregation; NOT sent by the portal.</summary>
    public string? Category { get; set; }

    /// <summary>Direct, fully-playable stream URL. Set for channels that come
    /// from the community IPTV lists (world_ip_tv / iptv-org) instead of the
    /// portal; null for regular portal channels, which resolve through
    /// startPlayLive + the CDN template.</summary>
    [JsonPropertyName("directUrl")] public string? DirectUrl { get; set; }

    /// <summary>Extra HTTP headers (User-Agent / Referer from #EXTVLCOPT lines)
    /// required by the community channel's stream host.</summary>
    [JsonPropertyName("directHeaders")] public Dictionary<string, string>? DirectHeaders { get; set; }

    /// <summary>Provenance marker: "community" for world_ip_tv / iptv-org
    /// channels, null for portal channels.</summary>
    [JsonPropertyName("source")] public string? Source { get; set; }

    /// <summary>Convenience: this channel plays from a direct URL and never
    /// needs the portal's CDN/playCode resolution.</summary>
    [JsonIgnore] public bool IsDirect => !string.IsNullOrWhiteSpace(DirectUrl);
}

/// <summary>One playable variant of a live channel: playCode x license, bound to a CDN by tag.</summary>
public sealed class LiveAddress
{
    [JsonPropertyName("playCode")] public string? PlayCode { get; set; }
    [JsonPropertyName("license")] public string? License { get; set; }
    [JsonPropertyName("quality")] public string? Quality { get; set; }
    [JsonPropertyName("AVFormat")] public string? AvFormat { get; set; }
    [JsonPropertyName("cdnType")] public string? CdnType { get; set; }
    [JsonPropertyName("tag")] public string? Tag { get; set; }
}

public sealed class PosterItem
{
    [JsonPropertyName("name")] public string? Name { get; set; }
    [JsonPropertyName("fileUrl")] public string? FileUrl { get; set; }
    [JsonPropertyName("fileType")] public string? FileType { get; set; }
    [JsonPropertyName("size")] public string? Size { get; set; }
    [JsonPropertyName("channelCode")] public string? ChannelCode { get; set; }
}

public sealed class StartPlayLiveData
{
    [JsonPropertyName("name")] public string? Name { get; set; }
    [JsonPropertyName("liveAddressList")] public List<LiveAddress>? LiveAddressList { get; set; }
}

public sealed class EpgData
{
    [JsonPropertyName("channelCode")] public string? ChannelCode { get; set; }
    [JsonPropertyName("name")] public string? Name { get; set; }
    [JsonPropertyName("channelNumber")] public string? ChannelNumber { get; set; }
    [JsonPropertyName("alias")] public string? Alias { get; set; }
    [JsonPropertyName("keyWords")] public string? KeyWords { get; set; }
    [JsonPropertyName("restricted")] public string? Restricted { get; set; }
    [JsonPropertyName("tags")] public string? Tags { get; set; }
    [JsonPropertyName("supportBusiness")] public string? SupportBusiness { get; set; }
    [JsonPropertyName("programList")] public List<EpgProgram>? ProgramList { get; set; }
}

public sealed class EpgProgram
{
    [JsonPropertyName("programName")] public string? ProgramName { get; set; }
    [JsonPropertyName("contentId")] public string? ContentId { get; set; }
    [JsonPropertyName("startTime")] public string? StartTime { get; set; }
    [JsonPropertyName("endTime")] public string? EndTime { get; set; }
    [JsonPropertyName("desc")] public string? Desc { get; set; }
    [JsonPropertyName("remark")] public string? Remark { get; set; }
    [JsonPropertyName("type")] public string? Type { get; set; }
}

/* ════════════════════════════ CDN / SLB ════════════════════════════ */

public sealed class SlbInfoData
{
    [JsonPropertyName("cdn_list")] public List<CdnEntry>? CdnList { get; set; }

    // masnew returns these as JSON strings, numbers, or sometimes empty objects —
    // we never read them, so accept whatever type arrives.
    [JsonPropertyName("play_params")] public JsonElement? PlayParams { get; set; }
    [JsonPropertyName("nowTime")] public JsonElement? NowTime { get; set; }
    [JsonPropertyName("invalidTime")] public JsonElement? InvalidTime { get; set; }
    [JsonPropertyName("switchLiveSourceTimeV2")] public JsonElement? SwitchLiveSourceTimeV2 { get; set; }
    [JsonPropertyName("switchVodSourceTimeV2")] public JsonElement? SwitchVodSourceTimeV2 { get; set; }
    [JsonPropertyName("error_code")] public JsonElement? ErrorCode { get; set; }
}

public sealed class CdnEntry
{
    [JsonPropertyName("cdn_id")] public string? CdnId { get; set; }
    [JsonPropertyName("cdn_id_mark")] public string? CdnIdMark { get; set; }
    [JsonPropertyName("cdn_type")] public string? CdnType { get; set; }   // 1=icdn 2=wangsu 3=qiniu 4=aws 5=pcdn 6=peerstar
    [JsonPropertyName("group_id_mark")] public string? GroupIdMark { get; set; }
    [JsonPropertyName("gslb_params")] public string? GslbParams { get; set; }
    [JsonPropertyName("main_addr")] public string? MainAddr { get; set; }
    [JsonPropertyName("main_addr_mark")] public string? MainAddrMark { get; set; }
    [JsonPropertyName("spared_addr")] public string? SparedAddr { get; set; }
    [JsonPropertyName("spared_addr_mark")] public string? SparedAddrMark { get; set; }
    [JsonPropertyName("rule_id_mark")] public string? RuleIdMark { get; set; }
    [JsonPropertyName("serial_number")]
	[JsonNumberHandling(JsonNumberHandling.AllowReadingFromString)]
	public int SerialNumber { get; set; }
    [JsonPropertyName("tag")] public string? Tag { get; set; }
    [JsonPropertyName("token")] public string? Token { get; set; }
    [JsonPropertyName("weight")]
	[JsonNumberHandling(JsonNumberHandling.AllowReadingFromString)]
	public int? Weight { get; set; }
    [JsonPropertyName("url_list")] public List<CdnUrl>? UrlList { get; set; }

    /// <summary>Tag names this CDN entry advertises (its own tag plus every url_list entry's tag).</summary>
    public HashSet<string> AllTags()
    {
        var set = new HashSet<string>(StringComparer.Ordinal);
        if (!string.IsNullOrEmpty(Tag)) set.Add(Tag!);
        if (UrlList is { Count: > 0 })
            foreach (var u in UrlList)
                if (!string.IsNullOrEmpty(u.Tag)) set.Add(u.Tag!);
        return set;
    }
}

public sealed class CdnUrl
{
    [JsonPropertyName("url")] public string? Url { get; set; }
    [JsonPropertyName("tag")] public string? Tag { get; set; }
	[JsonPropertyName("sign_type")] public string? SignType { get; set; } 
}

/* ════════════════════════════ VOD / series ════════════════════════════ */

public sealed class GetHomeData
{
    [JsonPropertyName("recommendList")] public List<HomeSection>? RecommendList { get; set; }
    [JsonPropertyName("version")] public string? Version { get; set; }
    [JsonPropertyName("freeVersion")] public string? FreeVersion { get; set; }
}

public sealed class HomeSection
{
    [JsonPropertyName("code")] public string? Code { get; set; }
    [JsonPropertyName("name")] public string? Name { get; set; }
    [JsonPropertyName("alias")] public string? Alias { get; set; }
    [JsonPropertyName("columnId")] public int? ColumnId { get; set; }
    [JsonPropertyName("type")] public string? Type { get; set; }
    [JsonPropertyName("style")] public string? Style { get; set; }
    [JsonPropertyName("free")] public string? Free { get; set; }
    [JsonPropertyName("assetList")] public List<AssetItem>? AssetList { get; set; }
    [JsonPropertyName("channelList")] public List<Channel>? ChannelList { get; set; }
    [JsonPropertyName("aggregationList")] public List<HomeSection>? AggregationList { get; set; }
    [JsonPropertyName("posterList")] public List<PosterItem>? PosterList { get; set; }
}

public sealed class GetNextColumnData
{
    [JsonPropertyName("recommendList")] public List<HomeSection>? RecommendList { get; set; }
    [JsonPropertyName("version")] public string? Version { get; set; }
    [JsonPropertyName("totalSize")] public int? TotalSize { get; set; }
}

public sealed class ChildColumn
{
    [JsonPropertyName("code")] public string? Code { get; set; }
    [JsonPropertyName("name")] public string? Name { get; set; }
    [JsonPropertyName("alias")] public string? Alias { get; set; }
    [JsonPropertyName("brief")] public string? Brief { get; set; }
    [JsonPropertyName("sequence")] public int? Sequence { get; set; }
    [JsonPropertyName("parentId")] public int? ParentId { get; set; }
    [JsonPropertyName("free")] public string? Free { get; set; }
    [JsonPropertyName("isAv1")] public string? IsAv1 { get; set; }
    [JsonPropertyName("orderFlag")] public string? OrderFlag { get; set; }
    [JsonPropertyName("recmdTitle")] public string? RecmdTitle { get; set; }
    [JsonPropertyName("remark")] public string? Remark { get; set; }
    [JsonPropertyName("restricted")] public string? Restricted { get; set; }
    [JsonPropertyName("style")] public string? Style { get; set; }
    [JsonPropertyName("timeNotice")] public string? TimeNotice { get; set; }
    [JsonPropertyName("trySee")] public string? TrySee { get; set; }
    [JsonPropertyName("posterList")] public List<PosterItem>? PosterList { get; set; }
}

public sealed class GetColumnContentsData
{
    [JsonPropertyName("childColumnList")] public List<ChildColumn>? ChildColumnList { get; set; }
}

public sealed class SearchByNameData
{
    [JsonPropertyName("searchItemList")] public List<SearchItemGroup>? SearchItemList { get; set; }
    [JsonPropertyName("totalSize")] public int? TotalSize { get; set; }
}

public sealed class SearchItemGroup
{
    [JsonPropertyName("programType")] public string? ProgramType { get; set; }
    [JsonPropertyName("itemList")] public List<AssetItem>? ItemList { get; set; }
}

public sealed class GetItemDataData
{
    [JsonPropertyName("assetData")] public AssetItem? AssetData { get; set; }
}

public sealed class AssetItem
{
    [JsonPropertyName("contentId")] public string? ContentId { get; set; }
    [JsonPropertyName("name")] public string? Name { get; set; }
    [JsonPropertyName("alias")] public string? Alias { get; set; }
    [JsonPropertyName("contentType")] public string? ContentType { get; set; }
    [JsonPropertyName("programType")] public string? ProgramType { get; set; }
    [JsonPropertyName("type")] public string? Type { get; set; }
    [JsonPropertyName("description")] public string? Description { get; set; }
    [JsonPropertyName("director")] public string? Director { get; set; }
    [JsonPropertyName("actorDisplay")] public string? ActorDisplay { get; set; }
    [JsonPropertyName("duration")] public string? Duration { get; set; }
    [JsonPropertyName("viewpoint")] public string? Viewpoint { get; set; }
    [JsonPropertyName("tags")] public string? Tags { get; set; }
    [JsonPropertyName("score")] public float Score { get; set; }
    [JsonPropertyName("updateCount")] public int UpdateCount { get; set; }
    [JsonPropertyName("volumnCount")] public int VolumnCount { get; set; }
    [JsonPropertyName("moreAudio")] public int MoreAudio { get; set; }
    [JsonPropertyName("moreSubtitle")] public int MoreSubtitle { get; set; }
    [JsonPropertyName("shelveTime")] public string? ShelveTime { get; set; }
    [JsonPropertyName("updateTime")] public string? UpdateTime { get; set; }
    [JsonPropertyName("posterList")] public List<PosterItem>? PosterList { get; set; }

    /// <summary>Best available poster URL (posterList, else any nested source).</summary>
    public string? BestPoster()
    {
        if (PosterList is not { Count: > 0 }) return null;
        foreach (var p in PosterList)
            if (!string.IsNullOrWhiteSpace(p.FileUrl))
                return p.FileUrl;
        return null;
    }
}

public sealed class StartPlayVodData
{
    [JsonPropertyName("name")] public string? Name { get; set; }
    [JsonPropertyName("seriesFlag")] public string? SeriesFlag { get; set; }
    [JsonPropertyName("vodFreeFlag")] public string? VodFreeFlag { get; set; }
    [JsonPropertyName("vodFreeCount")] public int VodFreeCount { get; set; }
    [JsonPropertyName("episodeList")] public List<VodEpisode>? EpisodeList { get; set; }
}

public sealed class VodEpisode
{
    [JsonPropertyName("programContentId")] public string? ProgramContentId { get; set; }
    [JsonPropertyName("episodeNumber")] public int EpisodeNumber { get; set; }
    [JsonPropertyName("totalMovieList")] public List<QualityGroup>? TotalMovieList { get; set; }
    [JsonPropertyName("subtitleList")] public List<SubtitleTrack>? SubtitleList { get; set; }
}

/// <summary>One quality tier of an episode (e.g. UHD / HD / SD); each carries one entry per audio track.</summary>
public sealed class QualityGroup
{
    [JsonPropertyName("quality")] public string? Quality { get; set; }
    [JsonPropertyName("movieList")] public List<MediaSource>? MovieList { get; set; }
}

/// <summary>One audio rendition within a quality tier — its own contentId + license.</summary>
public sealed class MediaSource
{
    [JsonPropertyName("contentId")] public string? ContentId { get; set; }
    [JsonPropertyName("audioInfo")] public string? AudioInfo { get; set; }   // e.g. "eng,chi" ("unkown" when absent)
    [JsonPropertyName("audioType")] public string? AudioType { get; set; }
    [JsonPropertyName("bitRateType")] public string? BitRateType { get; set; }
    [JsonPropertyName("encodeFormat")] public string? EncodeFormat { get; set; }
    [JsonPropertyName("quality")] public string? Quality { get; set; }
    [JsonPropertyName("screenFormat")] public string? ScreenFormat { get; set; }
    [JsonPropertyName("terminalType")] public string? TerminalType { get; set; }
    [JsonPropertyName("type")] public string? Type { get; set; }
    [JsonPropertyName("videoFormat")] public string? VideoFormat { get; set; }
    [JsonPropertyName("videoType")] public string? VideoType { get; set; }
    [JsonPropertyName("licenseList")] public List<LicenseItem>? LicenseList { get; set; }
}

public sealed class LicenseItem
{
    [JsonPropertyName("license")] public string? License { get; set; }
    [JsonPropertyName("tag")] public string? Tag { get; set; }
}

public sealed class SubtitleTrack
{
    [JsonPropertyName("language")] public string? Language { get; set; }
    [JsonPropertyName("transLanguage")] public string? TransLanguage { get; set; }
    [JsonPropertyName("file")] public List<SubtitleFile>? File { get; set; }
}

public sealed class SubtitleFile
{
    [JsonPropertyName("url")] public string? Url { get; set; }
    [JsonPropertyName("md5")] public string? Md5 { get; set; }
    [JsonPropertyName("fileType")] public string? FileType { get; set; }
}

/* ════════════════════════════ anonymous activation ════════════════════════════ */

public sealed class SnTokenData
{
    [JsonPropertyName("snToken")] public string? SnToken { get; set; }
    [JsonPropertyName("sn")]      public string? Sn      { get; set; }
}

public sealed class ActiveData
{
    [JsonPropertyName("userId")]    public string? UserId    { get; set; }
    [JsonPropertyName("userToken")] public string? UserToken { get; set; }
    [JsonPropertyName("sn")]        public string? Sn        { get; set; }
}

using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using X1XPortalClient.Crypto;

namespace X1XPortalClient.Portal;

/// <summary>
/// portalCore HTTP client — reproduces the original app's network stack:
///   * every POST body is the 3DES-hex ciphertext of the bean JSON merged
///     with 15 device/session fields (zb.b EncryptionInterceptor);
///   * every request carries apk / apkVer / spkgVer headers, and the
///     X-Request-Trace + X-Client-Meta pair (zb.a HeadersInterceptor);
///   * every call fails over from the primary server to the backup server;
///   * responses {returnCode, errorMessage, data} are decrypted, spliced and
///     deserialized (wb.c DecryptingConverter).
/// </summary>
public sealed class PortalClient : IDisposable
{
    // app identity — constants recovered from the original (zb.a / k2.b / pb.c)
    public const string AppId = "com.xutv.x1x";
    public const string ApkVer = "49920";
    public const string SpkgVer = "2026-10-21 15:40:39_28_9_4.4.146";
    public const string AppVersion = "4.4.146";

    public static readonly string[] DefaultServers =
    {
        "fuxok.nguvmqhpk.com",       // portal_main (decrypted from the app's string resources)
        "mptec.dhkrxuzcy.com",       // portal_backup
    };

    private static readonly JsonSerializerOptions SerializeOpts = new()
    {
        DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull,
    };

    private readonly HttpClient _http;
    public string PrimaryServer { get; }
    public string BackupServer { get; }

    public Session Session { get; }
    public DeviceIdentity Device { get; }

    public PortalClient(string primaryServer, string backupServer, Session session, DeviceIdentity device, bool acceptAllCertificates)
    {
        PrimaryServer = primaryServer;
        BackupServer = backupServer;
        Session = session;
        Device = device;
        var handler = new HttpClientHandler
        {
            AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate,
        };
        if (acceptAllCertificates)
        {
            // The original client (cc.g / cc.y) accepts ANY server certificate; the 3DES body
            // encryption is the only credential protection on the wire. Default mirrors that
            // behaviour so the app works against this provider's certificates.
            handler.ServerCertificateCustomValidationCallback = (_, _, _, _) => true;
        }
        _http = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(20) };
        _http.DefaultRequestHeaders.UserAgent.ParseAdd("okhttp/3.12.0");
    }

    public void Dispose() => _http.Dispose();

    /* ─────────────────────────── core transport ─────────────────────────── */

    /// <summary>The full result of a portalCore call, including the business returnCode.</summary>
    public sealed record PortalResult<T>(T? Data, string ReturnCode, string ErrorMessage);

    private JsonObject MergeDeviceFields(object request)
    {
        var node = JsonSerializer.SerializeToNode(request, SerializeOpts)!.AsObject();

        // zb.b.a() — the 15 fields merged into EVERY encrypted request body.
        node["loginType"] = "1";
        node["appLanguage"] = "en";
        node["apkVersion"] = AppVersion;
        node["appId"] = AppId;
        node["hardwareInfo"] = DeviceIdentity.Hardware;   // const members of the synthetic profile
        node["model"] = DeviceIdentity.Model;
        node["product"] = DeviceIdentity.Product;
        node["cpu"] = "arm64-v8a";
        node["B29"] = "1";
        node["reserve1"] = "";
        node["portalCode"] = Session.PortalCode;   // cc.m0.k()
        node["deviceToken"] = "";                  // k2.b.d() — only set after push registration
        node["sn"] = Device.Serial;                // cc.c0.t()
        node["drmId"] = Device.DrmId;              // cc.c0.m()
        node["sdkVer"] = 30;                       // synthetic build is Android 11

        // Session fields ride inside every body after login (unless the bean set them).
        if (!string.IsNullOrEmpty(Session.UserId) && node["userId"] is null) node["userId"] = Session.UserId;
        if (!string.IsNullOrEmpty(Session.UserToken) && node["userToken"] is null) node["userToken"] = Session.UserToken;
        return node;
    }

    /// <summary>Sends one call to every configured server in order, returning the first answer.</summary>
    public async Task<PortalResult<T>> PostEnvelopeAsync<T>(string path, object request, bool processResult = true, CancellationToken ct = default)
    {
        var bodyJson = MergeDeviceFields(request).ToJsonString(SerializeOpts);
        var wire = PortalCrypto.Encrypt(bodyJson);

        Exception? lastError = null;
        foreach (var server in ServerSequence())
        {
            try
            {
                return await PostToServerAsync<T>(server, path, wire, ct).ConfigureAwait(false);
            }
            catch (PortalException)
            {
                throw; // the server answered with a business error — do not fail over
            }
            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
            {
                lastError = ex;
            }
        }
        throw lastError ?? new HttpRequestException("no server configured");
    }

    /// <summary>PostAsync — throws PortalException when the server reports a non-zero returnCode.</summary>
    public async Task<T?> PostAsync<T>(string path, object request, bool processResult = true, CancellationToken ct = default)
    {
        var r = await PostEnvelopeAsync<T>(path, request, processResult, ct).ConfigureAwait(false);
        if (processResult && r.ReturnCode != "0")
        {
            var code = r.ReturnCode == "portal400002" ? "ed2" : r.ReturnCode; // wb.c: kicked/expired remap
            throw new PortalException(code, r.ErrorMessage);
        }
        return r.Data;
    }

    private IEnumerable<string> ServerSequence()
    {
        yield return PrimaryServer;
        if (!string.IsNullOrWhiteSpace(BackupServer) && BackupServer != PrimaryServer)
            yield return BackupServer;
    }

    private async Task<PortalResult<T>> PostToServerAsync<T>(string server, string path, string wire, CancellationToken ct)
    {
        var url = $"https://{server}{path}";

        using var req = new HttpRequestMessage(HttpMethod.Post, url)
        {
            Content = new StringContent(wire, Encoding.UTF8, "application/json"),
        };
        // zb.a — identity headers on every portalCore request
        req.Headers.TryAddWithoutValidation("apk", AppId);
        req.Headers.TryAddWithoutValidation("apkVer", ApkVer);
        req.Headers.TryAddWithoutValidation("spkgVer", SpkgVer);
        // zb.a.maybeInjectClientMeta — X-Request-Trace / X-Client-Meta on /api/portalcore/ paths
        var trace = PortalCrypto.NewTrace();
        req.Headers.TryAddWithoutValidation("X-Request-Trace", trace);
        req.Headers.TryAddWithoutValidation("X-Client-Meta", PortalCrypto.ClientMeta(trace));

        using var resp = await _http.SendAsync(req, ct).ConfigureAwait(false);
        var raw = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
        if (!resp.IsSuccessStatusCode && raw.Length == 0)
            throw new HttpRequestException($"HTTP {(int)resp.StatusCode} from {server}");

        return ParseEnvelope<T>(raw);
    }

    /// <summary>wb.c — parse {returnCode, errorMessage, data}, decrypt "data", splice, deserialize.</summary>
    internal static PortalResult<T> ParseEnvelope<T>(string raw)
    {
        JsonNode? root;
        try { root = JsonNode.Parse(raw); }
        catch { throw new PortalException("parse", "server returned a non-JSON body"); }
        if (root is not JsonObject obj)
            throw new PortalException("parse", "unexpected response shape");

        var returnCode = obj["returnCode"]?.GetValue<string>() ?? "";
        var errorMessage = obj["errorMessage"]?.GetValue<string>() ?? "";

        var dataNode = obj["data"];
        if (dataNode is null) return new PortalResult<T>(default, returnCode, errorMessage);

        string dataJson;
        if (dataNode is JsonValue v && v.TryGetValue<string>(out var s))
        {
            // "data" is a string: either the 3DES-hex ciphertext or (needEncrypt:false) plain JSON.
            var t = s.TrimStart();
            dataJson = t.StartsWith("{") || t.StartsWith("[") ? s : PortalCrypto.Decrypt(s);
        }
        else
        {
            dataJson = dataNode.ToJsonString();
        }

        if (string.IsNullOrWhiteSpace(dataJson)) return new PortalResult<T>(default, returnCode, errorMessage);
        return new PortalResult<T>(JsonSerializer.Deserialize<T>(dataJson), returnCode, errorMessage);
    }

    /* ─────────────────────────── endpoints ─────────────────────────── */

    /// <summary>v8/login — ProcessResult:false; the caller inspects ReturnCode itself.</summary>
    public async Task<PortalResult<LoginData>> LoginAsync(string userName, string password, CancellationToken ct = default)
    {
        var bean = new LoginRequest
        {
            AccountType = Session.AccountType, // server-assigned; empty on first login ("account_type" prefs)
            UserName = userName,
            Password = password,
            Type = "0",                        // password login
            MacAddr = Device.Mac,
            Channel = "default",               // SP "KEY_APP_CHANNEL"
            UserToken = string.IsNullOrEmpty(Session.UserToken) ? null : Session.UserToken,
        };
        var result = await PostEnvelopeAsync<LoginData>("/api/portalCore/v8/login", bean, processResult: false, ct: ct).ConfigureAwait(false);
        if (result.ReturnCode == "0" && result.Data is { } l)
        {
            Session.Install(l.UserId ?? "", l.UserToken ?? "", l.PortalCode ?? "");
            if (!string.IsNullOrEmpty(l.AccountType)) Session.AccountType = l.AccountType;
            if (int.TryParse(l.HeartBeatTime, out var hb)) Session.HeartbeatSeconds = Math.Clamp(hb, 30, 3600);
            Session.TouchSession();
        }
        return result;
    }

    /// <summary>v5/heartbeat — token keep-alive; rotates userToken on success.</summary>
    public async Task<bool> HeartbeatAsync(CancellationToken ct = default)
    {
        try
        {
            var r = await PostEnvelopeAsync<HeartBeatData>("/api/portalCore/v5/heartbeat", new SessionRequest(), ct: ct).ConfigureAwait(false);
            if (r.ReturnCode == "0" && r.Data is { } d)
            {
                if (!string.IsNullOrEmpty(d.UserToken)) Session.RotateToken(d.UserToken);
                if (long.TryParse(d.AvailableTime, out var av)) Session.Extend(av);
            }
            return r.ReturnCode == "0";
        }
        catch (PortalException) { return false; }
    }

    /// <summary>v9/getAuthInfo — session refresh on cold start / token loss.</summary>
    public Task<AuthInfoData?> GetAuthInfoAsync(CancellationToken ct = default) =>
        PostAsync<AuthInfoData>("/api/portalCore/v9/getAuthInfo",
            new GetAuthInfoRequest { Lang = "en", Type = "0" }, ct: ct);

    /// <summary>v5/loginOut.</summary>
    public Task PostLoginOutAsync(CancellationToken ct = default) =>
        PostAsync<object>("/api/portalCore/v5/loginOut", new SessionRequest(), processResult: false, ct: ct);

    /// <summary>v6/getLiveData — the full channel list.</summary>
    public Task<GetLiveDataData?> GetLiveDataAsync(string dataVersion = "", string expireTimeStr = "", int columnId = 0, CancellationToken ct = default) =>
        PostAsync<GetLiveDataData>("/api/portalCore/v6/getLiveData",
            new GetLiveDataRequest { DataVersion = dataVersion, ExpireTimeStr = expireTimeStr, ColumnId = columnId }, ct: ct);

    /// <summary>v4/startPlayLive — fresh playCode/license pair for a channel.</summary>
    public Task<StartPlayLiveData?> StartPlayLiveAsync(string channelCode, int? columnId = null, CancellationToken ct = default) =>
        PostAsync<StartPlayLiveData>("/api/portalCore/v4/startPlayLive",
            new StartPlayLiveRequest { ChannelCode = channelCode, ColumnId = columnId }, ct: ct);

    /// <summary>v14/getSlbInfo — the CDN list used to resolve playback (v15 also exists).</summary>
    public Task<SlbInfoData?> GetSlbInfoAsync(bool forLive = true, CancellationToken ct = default) =>
        PostAsync<SlbInfoData>("/api/portalCore/v14/getSlbInfo",
            new GetSlbInfoRequest { LiveCodeList = forLive ? Array.Empty<string>() : null }, ct: ct);

    /// <summary>getHome — home page sections (columns with inline assets).</summary>
    public Task<GetHomeData?> GetHomeAsync(string homePageCode = "", string version = "", CancellationToken ct = default) =>
        PostAsync<GetHomeData>("/api/portalCore/getHome",
            new GetHomeRequest { HomePageCode = homePageCode, Version = version }, ct: ct);

    /// <summary>getNextColumns — paged content sections for a column code.</summary>
    public Task<GetNextColumnData?> GetNextColumnsAsync(string columnCode, string version = "", int pageNum = 1, int pageSize = 30, CancellationToken ct = default) =>
        PostAsync<GetNextColumnData>("/api/portalCore/getNextColumns",
            new GetNextColumnsRequest { ColumnCode = columnCode, Version = version, PageNum = pageNum, PageSize = pageSize }, ct: ct);

    /// <summary>getColumnContents — the child column tree below a column.</summary>
    public Task<GetColumnContentsData?> GetColumnContentsAsync(int columnId, int pageNum = 1, int pageSize = 30, CancellationToken ct = default) =>
        PostAsync<GetColumnContentsData>("/api/portalCore/v3/getColumnContents",
            new GetColumnContentsRequest { ColumnId = columnId, PageNum = pageNum, PageSize = pageSize }, ct: ct);

    /// <summary>v3/searchByName — search the VOD catalogue.</summary>
    public Task<SearchByNameData?> SearchByNameAsync(string value, int pageNum = 1, int pageSize = 30, CancellationToken ct = default) =>
        PostAsync<SearchByNameData>("/api/portalCore/v3/searchByName",
            new SearchByNameRequest { Value = value, PageNum = pageNum, PageSize = pageSize }, ct: ct);

    /// <summary>v4/getItemData — full detail record for one asset.</summary>
    public Task<GetItemDataData?> GetItemDataAsync(string contentId, CancellationToken ct = default) =>
        PostAsync<GetItemDataData>("/api/portalCore/v4/getItemData",
            new GetItemDataRequest { ContentId = contentId, MacAddr = Device.Mac }, ct: ct);

    /// <summary>
    /// v10/startPlayVOD — playback data for a movie or a series episode.
    /// Pass the episode's contentId for a single episode, or the series asset's
    /// contentId as seriesContentId to receive the full episodeList.
    /// </summary>
    public Task<StartPlayVodData?> StartPlayVodAsync(string contentId, string seriesContentId = "", int[]? episodeNumberList = null, int startTime = 0, string authType = "", int? columnId = null, CancellationToken ct = default) =>
        PostAsync<StartPlayVodData>("/api/portalCore/v10/startPlayVOD",
            new StartPlayVodRequest
            {
                ContentId = contentId,
                SeriesContentId = seriesContentId,
                EpisodeNumberList = episodeNumberList,
                StartTime = startTime,
                AuthType = authType,
                ColumnId = columnId,
            }, processResult: false, ct: ct);

    /// <summary>v3/getProgram — EPG for one channel.</summary>
    public Task<EpgData?> GetProgramAsync(string channelCode, int columnId = 0, CancellationToken ct = default) =>
        PostAsync<EpgData>("/api/portalCore/v3/getProgram",
            new EpgRequest { ChannelCode = channelCode, ColumnId = columnId }, ct: ct);
}

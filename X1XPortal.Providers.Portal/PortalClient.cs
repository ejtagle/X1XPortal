using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using X1XPortalClient.Abstractions;
using X1XPortalClient.Crypto;
using X1XPortalClient.Net;

namespace X1XPortalClient.Portal;

public sealed class PortalClient : IDisposable, IPortalBackend, IQrLoginProvider
{
    public const string AppId = "com.xutv.x1x";
    public const string ApkVer = "49920";
    public const string SpkgVer = "2026-10-21 15:40:39_28_9_4.4.146";
    public const string AppVersion = "4.4.146";

    private static readonly JsonSerializerOptions SerializeOpts = new()
    {
        DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull,
    };

    private readonly HttpClient _http;
    private readonly bool _acceptAllCertificates;
    private readonly List<string> _hostOrder;
    private string _preferredHost = "";

    public SeedPool? SeedPool { get; }
    public string? KinoBearer { get; set; } = AnonymousConstants.KinoBearerDefault;

    private readonly Dictionary<string, LiveRotationState> _liveRotations = new();
    private CarriedSeed? _carriedLiveSeed;
    private sealed record CarriedSeed(SeedEntry Seed, DateTimeOffset At);
    private sealed class LiveRotationState
    {
        public int Attempt { get; set; }
        public HashSet<string> TriedSeeds { get; } = new();
    }

    public string PrimaryServer { get; }
    public string BackupServer { get; }
    public Session Session { get; }
    public DeviceIdentity Device { get; }
    public PortalProfile Profile { get; }

    /* ─────────── IAuthConfigurable (same pattern as the providers) ─────────── */

    /// <summary>Credentials key (AppSettings.ProviderCredentials["portal"]).</summary>
    public const string ProviderId = "portal";
    public string Id => ProviderId;
    public string DisplayName => "Portal (X1X account)";
    public ProviderAuthKind AuthKinds => ProviderAuthKind.UserPassword;
    public string? AuthHint => "Xuper (X1X) portal account — user + password, or scan a QR code with the Xuper app on your phone. " +
                               "When empty the app keeps using anonymous access (device activation / seed pool).";

    /// <summary>Apply account credentials: exchanges them via v8/login and
    /// switches the backend to the authenticated profile. Returns false when
    /// the portal rejects the credentials — the session stays as-is.</summary>
    public async Task<bool> ConfigureAsync(ProviderCredentials credentials, CancellationToken ct)
    {
        // QR-login credentials carry the userInfo JSON blob captured by
        // PollQrLoginAsync (userId / userToken / portalCode …) — install it
        // directly, there is no password to exchange.
        if (!string.IsNullOrWhiteSpace(credentials.Token) && TryInstallToken(credentials.Token!))
            return true;

        if (string.IsNullOrWhiteSpace(credentials.UserName) || string.IsNullOrEmpty(credentials.Password))
            return false;
        var result = await LoginAsync(credentials.UserName.Trim(), credentials.Password, ct).ConfigureAwait(false);
        return result.ReturnCode == "0" && result.Data is { } ld && !string.IsNullOrEmpty(ld.UserId);
    }

    /// <summary>Installs a session from a QR-login token blob (the JSON userInfo
    /// returned by v5/qr/getResult). False when the blob is not a portal session.</summary>
    private bool TryInstallToken(string token)
    {
        try
        {
            var l = JsonSerializer.Deserialize<LoginData>(token);
            if (l is null || string.IsNullOrEmpty(l.UserId) || string.IsNullOrEmpty(l.UserToken)) return false;
            Session.Install(l.UserId, l.UserToken, string.IsNullOrEmpty(l.PortalCode) ? Session.PortalCode : l.PortalCode);
            if (!string.IsNullOrEmpty(l.AccountType)) Session.AccountType = l.AccountType;
            if (int.TryParse(l.HeartBeatTime, out var hb)) Session.HeartbeatSeconds = Math.Clamp(hb, 30, 3600);
            Session.TouchSession();
            return true;
        }
        catch { return false; }
    }

    /* ─────────────────────── QR-code login (IQrLoginProvider) ─────────────────────── */

    /// <summary>Starts the TV form-factor QR login: asks the portal for a
    /// qrtoken (qr/token, type 2).  The phone app authorises it; the host polls
    /// v5/qr/getResult.  The QR payload is the qrtoken itself.</summary>
    public async Task<QrLoginStart?> StartQrLoginAsync(CancellationToken ct)
    {
        try
        {
            // type "2" = "give me a QR login token" (type "1" answers "not logged in").
            var r = await PostEnvelopeAsync<JsonElement>("/api/portalCore/qr/token",
                new { type = "2" }, processResult: false, ct: ct).ConfigureAwait(false);
            if (r.ReturnCode != "0") return null;
            if (r.Data.ValueKind != JsonValueKind.Object || !r.Data.TryGetProperty("qrtoken", out var t)) return null;
            var token = t.GetString();
            if (string.IsNullOrEmpty(token)) return null;
            return new QrLoginStart(
                LoginId: token,
                Payload: token,
                ExpiresAt: DateTimeOffset.UtcNow.AddMinutes(3),
                Instructions: "Scan this QR code with the Xuper app on your phone to sign in. Keep this window open until the phone confirms.");
        }
        catch { return null; }
    }

    /// <summary>Polls v5/qr/getResult for the qrtoken.  The login is confirmed
    /// when the server returns a userInfo carrying userId + userToken; that JSON
    /// blob becomes ProviderCredentials.Token (later installed by ConfigureAsync).</summary>
    public async Task<QrLoginResult> PollQrLoginAsync(string loginId, CancellationToken ct)
    {
        try
        {
            var r = await PostEnvelopeAsync<JsonElement>("/api/portalCore/v5/qr/getResult",
                new { qrtoken = loginId }, processResult: false, ct: ct).ConfigureAwait(false);
            if (r.ReturnCode != "0")
                return QrLoginResult.Failed(string.IsNullOrEmpty(r.ErrorMessage) ? $"QR login returned {r.ReturnCode}" : r.ErrorMessage);
            if (r.Data.ValueKind != JsonValueKind.Object) return QrLoginResult.Pending();

            // Confirmed as soon as the server hands us an authenticated user.
            if (r.Data.TryGetProperty("userInfo", out var ui) && ui.ValueKind == JsonValueKind.Object
                && ui.TryGetProperty("userId", out var uid) && uid.ValueKind == JsonValueKind.String
                && !string.IsNullOrEmpty(uid.GetString())
                && ui.TryGetProperty("userToken", out var ut) && ut.ValueKind == JsonValueKind.String
                && !string.IsNullOrEmpty(ut.GetString()))
            {
                return QrLoginResult.Confirmed(new ProviderCredentials { Token = ui.GetRawText() });
            }

            var status = r.Data.TryGetProperty("status", out var st)
                ? (st.ValueKind == JsonValueKind.String ? st.GetString() : st.ToString()) : null;
            // status "1" = waiting for the phone. Other values are treated as still
            // waiting until the caller's expiry time (the full enum is unknown).
            return QrLoginResult.Pending(status == "1" ? null : $"status {status}");
        }
        catch (Exception ex)
        {
            return QrLoginResult.Failed(ex.Message);
        }
    }

    public PortalClient(string primaryServer, string backupServer, Session session,
                        DeviceIdentity device, bool acceptAllCertificates,
                        PortalProfile? profile = null, ProxyConfig? proxy = null)
    {
        Profile = profile ?? PortalProfile.Authenticated;
        PrimaryServer = primaryServer;
        BackupServer = backupServer;
        Session = session;
        Device = device;
        _acceptAllCertificates = acceptAllCertificates;

        _hostOrder = Profile.RotatingHosts?.ToList() ?? new List<string> { primaryServer };
        if (Profile.RotatingHosts is null &&
            !string.IsNullOrWhiteSpace(backupServer) && backupServer != primaryServer)
            _hostOrder.Add(backupServer);

        if (Profile.Anonymous)
        {
            SeedPool = new SeedPool();
            KinoBearer = AnonymousConstants.KinoBearerDefault;
        }

        // Regional egress: route every portal request through the SOCKS5 bridge
        // when a proxy is configured (the bridge resolves DNS, so the DoH
        // ConnectCallback is replaced); direct otherwise. Both paths run on a
        // SocketsHttpHandler with a 5-minute pooled-connection lifetime, exactly
        // like the other providers.
        _http = proxy is null
            ? new HttpClient(BuildHandler(acceptAllCertificates))
            : ProxySupport.CreateSocketClient(proxy, h =>
            {
                h.AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate;
                if (acceptAllCertificates)
                    h.SslOptions.RemoteCertificateValidationCallback = (_, _, _, _) => true;
            });
        _http.Timeout = TimeSpan.FromSeconds(20);
        _http.DefaultRequestHeaders.UserAgent.ParseAdd(Profile.UserAgent);
    }

    private static SocketsHttpHandler BuildHandler(bool acceptAllCertificates)
    {
        var handler = new SocketsHttpHandler
        {
            AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate,
            PooledConnectionLifetime = TimeSpan.FromMinutes(5),
            ConnectCallback = async (ctx, ct) =>
            {
                var host = ctx.DnsEndPoint.Host;
                var port = ctx.DnsEndPoint.Port;
                var res = await DohResolver.ResolveAsync(host, preferDoh: true, ct: ct).ConfigureAwait(false);
                IPAddress[] ips = res is not null && res.Value.Ips.Length > 0
                    ? res.Value.Ips : await Dns.GetHostAddressesAsync(host, ct).ConfigureAwait(false);
                var ip = DohResolver.Dial(host, ips);
                var s = new System.Net.Sockets.Socket(ip.AddressFamily,
                    System.Net.Sockets.SocketType.Stream, System.Net.Sockets.ProtocolType.Tcp) { NoDelay = true };
                try { await s.ConnectAsync(ip, port, ct).ConfigureAwait(false); return new System.Net.Sockets.NetworkStream(s, ownsSocket: true); }
                catch { s.Dispose(); throw; }
            },
        };
        if (acceptAllCertificates)
            handler.SslOptions.RemoteCertificateValidationCallback = (_, _, _, _) => true;
        return handler;
    }

    public void Dispose() => _http.Dispose();

    /* ─────────────────────────── core transport ─────────────────────────── */

    public sealed record PortalResult<T>(T? Data, string ReturnCode, string ErrorMessage);

    private JsonObject MergeFields(object request, bool skipSessionFields)
    {
        var node = JsonSerializer.SerializeToNode(request, SerializeOpts)!.AsObject();

        node["loginType"]    = Profile.LoginType    ?? "1";
        node["appLanguage"]  = "en";
        node["apkVersion"]   = Profile.AppVersion;
        node["appId"]        = Profile.AppId;
        node["hardwareInfo"] = Profile.HardwareInfo ?? DeviceIdentity.Hardware;
        node["model"]        = Profile.Model        ?? DeviceIdentity.Model;
        node["product"]      = Profile.Product      ?? DeviceIdentity.Product;
        node["cpu"]          = "arm64-v8a";
        node["B29"]          = Profile.B29          ?? "1";
        node["reserve1"]     = Profile.Reserve1     ?? "";
        node["deviceToken"]  = "";
        node["sn"]           = Profile.Anonymous ? Session.Sn : Device.Serial;
        node["drmId"]        = Profile.DrmId        ?? Device.DrmId;
        node["sdkVer"]       = Profile.SdkVer       ?? 30;
        if (Profile.SysVersion is not null) node["sysVersion"] = Profile.SysVersion;

        if (!skipSessionFields)
        {
            node["portalCode"] = Profile.FixedPortalCode ?? Session.PortalCode;
            node["userId"]     = Session.UserId;
            node["userToken"]  = Session.UserToken;
        }
        return node;
    }

    public async Task<PortalResult<T>> PostEnvelopeAsync<T>(string path, object request,
                                                            bool processResult = true,
                                                            bool skipSessionFields = false,
                                                            CancellationToken ct = default)
    {
        var bodyJson = MergeFields(request, skipSessionFields).ToJsonString(SerializeOpts);
        var wire = PortalCrypto.Encrypt(bodyJson);

        Exception? lastError = null;
        foreach (var server in ServerSequence())
        {
            try
            {
                var result = await PostToServerAsync<T>(server, "https", path, wire, ct).ConfigureAwait(false);
                _preferredHost = server;
                return result;
            }
            catch (PortalException) { throw; }
            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
            {
                lastError = ex;
            }

            if (Profile.Anonymous)
            {
                try
                {
                    var result = await PostToServerAsync<T>(server, "http", path, wire, ct).ConfigureAwait(false);
                    _preferredHost = server;
                    return result;
                }
                catch (PortalException) { throw; }
                catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
                {
                    lastError = ex;
                }
            }

            RotateHost(server);
        }
        throw lastError ?? new HttpRequestException("no server configured");
    }

    public async Task<T?> PostAsync<T>(string path, object request, bool processResult = true,
                                       bool skipSessionFields = false, CancellationToken ct = default)
    {
        var r = await PostEnvelopeAsync<T>(path, request, processResult, skipSessionFields, ct).ConfigureAwait(false);

        // Anonymous session-dead retry — up to 2 attempts (magis.js SEED_RESCUE_ROUNDS = 3)
        if (Profile.Anonymous && !skipSessionFields && IsSessionDeadError(r.ReturnCode))
        {
            // If the current session came from a seed, mark it dead so it's not reused
            if (Session.IsSeed && Session.CurrentSeed is not null)
                SeedPool?.MarkDead(Session.CurrentSeed);

            for (var attempt = 0; attempt < 2; attempt++)
            {
                ResetSessionAfterLiveFailure();
                var ok = await AnonymousActivateAsync(ct).ConfigureAwait(false);
                if (!ok) break;

                r = await PostEnvelopeAsync<T>(path, request, processResult, skipSessionFields, ct).ConfigureAwait(false);
                if (!IsSessionDeadError(r.ReturnCode)) break;

                if (Session.IsSeed && Session.CurrentSeed is not null)
                    SeedPool?.MarkDead(Session.CurrentSeed);
            }
        }

        if (processResult && r.ReturnCode != "0")
        {
            var code = r.ReturnCode == "portal400002" ? "ed2" : r.ReturnCode;
            throw new PortalException(code, r.ErrorMessage);
        }
        return r.Data;
    }

    private static bool IsSessionDeadError(string returnCode) =>
        returnCode == "aaa100027" || returnCode == "aaa100028" || returnCode == "aaa100080"
        || returnCode == "aaa100082" || returnCode == "aaa100083";

    private IEnumerable<string> ServerSequence()
    {
        if (!string.IsNullOrEmpty(_preferredHost) && _hostOrder.Contains(_preferredHost))
            yield return _preferredHost;
        foreach (var h in _hostOrder)
            if (h != _preferredHost) yield return h;
    }

    private void RotateHost(string host)
    {
        if (_hostOrder.Count > 1 && _hostOrder.Contains(host))
        {
            _hostOrder.Remove(host);
            _hostOrder.Add(host);
        }
        if (_preferredHost == host) _preferredHost = "";
    }

    private async Task<PortalResult<T>> PostToServerAsync<T>(string server, string scheme, string path, string wire, CancellationToken ct)
    {
        var url = $"{scheme}://{server}{path}";
        using var req = new HttpRequestMessage(HttpMethod.Post, url)
        {
            Content = new StringContent(wire, Encoding.UTF8, "application/json"),
        };
        req.Headers.TryAddWithoutValidation("apk", Profile.AppId);
        req.Headers.TryAddWithoutValidation("apkVer", Profile.ApkVer);
        req.Headers.TryAddWithoutValidation("spkgVer", Profile.SpkgVer);
        var trace = PortalCrypto.NewTrace();
        req.Headers.TryAddWithoutValidation("X-Request-Trace", trace);
        req.Headers.TryAddWithoutValidation("X-Client-Meta", PortalCrypto.ClientMeta(trace));

        using var resp = await _http.SendAsync(req, ct).ConfigureAwait(false);
        var raw = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
        if (!resp.IsSuccessStatusCode && raw.Length == 0)
            throw new HttpRequestException($"HTTP {(int)resp.StatusCode} from {server}");
        return ParseEnvelope<T>(raw);
    }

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
            var t = s.TrimStart();
            dataJson = t.StartsWith("{") || t.StartsWith("[") ? s : PortalCrypto.Decrypt(s);
        }
        else dataJson = dataNode.ToJsonString();

        if (string.IsNullOrWhiteSpace(dataJson)) return new PortalResult<T>(default, returnCode, errorMessage);
        return new PortalResult<T>(JsonSerializer.Deserialize<T>(dataJson), returnCode, errorMessage);
    }

    /* ─────────────────────────── endpoints ─────────────────────────── */

    public async Task<PortalLoginResult> LoginAsync(string userName, string password, CancellationToken ct = default)
    {
        var bean = new LoginRequest
        {
            AccountType = Session.AccountType, UserName = userName, Password = password, Type = "0",
            MacAddr = Device.Mac, Channel = "default",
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
        return new PortalLoginResult(result.ReturnCode, result.Data, result.ErrorMessage);
    }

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

    public async Task<GetLiveDataData?> GetLiveDataAsync(string dataVersion = "", string expireTimeStr = "",
 														int columnId = 0, CancellationToken ct = default)
 	{
 		// No client-side caching: the UI owns the catalogue cache (ListCache /
 		// in-memory lists), exactly as with the other providers.
 		GetLiveDataData? fresh;
 		if (Profile.Anonymous)
 		{
 			if (columnId != 0)
 				fresh = await GetLiveDataForColumnAsync(columnId, null, ct).ConfigureAwait(false);
 			else
 			{
 				fresh = null;
 				for (var attempt = 1; attempt <= 2; attempt++)
 				{
 					fresh = await TryGetAllLiveAsync(ct).ConfigureAwait(false);
 					if (fresh?.ChannelList is { Count: > 0 }) break;
 					ResetSessionAfterLiveFailure();
 					var activated = await AnonymousActivateAsync(ct).ConfigureAwait(false);
 					if (!activated) break;
 				}
 			}
 		}
 		else
 		{
 			fresh = await PostAsync<GetLiveDataData>("/api/portalCore/v6/getLiveData",
 				new GetLiveDataRequest { DataVersion = dataVersion, ExpireTimeStr = expireTimeStr, ColumnId = columnId },
 				ct: ct).ConfigureAwait(false);
 		}
 		return fresh;
 	}

    private async Task<GetLiveDataData?> TryGetAllLiveAsync(CancellationToken ct)
    {
        var categories = new List<(int Id, string Name)>();
        for (var attempt = 1; attempt <= 3; attempt++)
        {
            try
            {
                var cats = await GetNextColumnsAsync("masnew_live", "", 1, 200, ct).ConfigureAwait(false);
                if (cats?.RecommendList is { Count: > 0 })
                    foreach (var sec in cats.RecommendList)
                        if (sec.ColumnId is int cid && cid > 0)
                        {
                            var label = sec.Name;
                            if (string.IsNullOrWhiteSpace(label)) label = sec.Alias;
                            if (string.IsNullOrWhiteSpace(label)) label = $"Category {cid}";
                            categories.Add((cid, label!));
                        }
            }
            catch { }
            if (categories.Count > 0) break;
            try { await Task.Delay(400 * attempt, ct).ConfigureAwait(false); } catch { }
        }

        if (categories.Count == 0) categories.Add((76182, "General"));
        else if (!categories.Any(c => c.Id == 76182)) categories.Insert(0, (76182, "General"));

        var all = new List<Channel>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        GetLiveDataData? last = null;

        foreach (var (cid, catName) in categories)
        {
            GetLiveDataData? chunk = null;
            for (var attempt = 1; attempt <= 2; attempt++)
            {
                try
                {
                    chunk = await GetLiveDataForColumnAsync(cid, catName, ct).ConfigureAwait(false);
                    if (chunk?.ChannelList is { Count: > 0 }) break;
                }
                catch { }
                try { await Task.Delay(300 * attempt, ct).ConfigureAwait(false); } catch { }
            }
            if (chunk?.ChannelList is not { Count: > 0 }) continue;
            last = chunk;
            foreach (var c in chunk.ChannelList)
                if (!string.IsNullOrEmpty(c.ChannelCode) && seen.Add(c.ChannelCode)) all.Add(c);
        }

        if (last is not null)
        {
            last.ChannelList = all;
            last.ChannelListTotalSize = all.Count;
        }
        return last;
    }

    private async Task<GetLiveDataData?> GetLiveDataForColumnAsync(int columnId, string? categoryName, CancellationToken ct)
    {
        const int pageSize = 250;
        const int maxPages = 40;
        var all = new List<Channel>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        GetLiveDataData? last = null;

        for (var page = 1; page <= maxPages; page++)
        {
            var req = new GetLiveDataRequest
            {
                DataVersion = "", ExpireTimeStr = "",
                ColumnId = columnId, PageNum = page, PageSize = pageSize,
            };
            var chunk = await PostAsync<GetLiveDataData>(
                "/api/portalCore/v6/getLiveData", req, ct: ct).ConfigureAwait(false);
            if (chunk?.ChannelList is not { Count: > 0 }) break;

            last = chunk;
            var added = 0;
            foreach (var c in chunk.ChannelList)
                if (!string.IsNullOrEmpty(c.ChannelCode) && seen.Add(c.ChannelCode))
                {
                    if (categoryName is not null && c.Category is null) c.Category = categoryName;
                    all.Add(c); added++;
                }

            if (added == 0) break;
            if (chunk.ChannelListTotalSize is int total && total > 0 && all.Count >= total) break;
        }

        if (last is not null)
        {
            last.ChannelList = all;
            last.ChannelListTotalSize = all.Count;
        }
        return last;
    }

    public Task<StartPlayLiveData?> StartPlayLiveAsync(string channelCode, int? columnId = null, CancellationToken ct = default) =>
        PostAsync<StartPlayLiveData>("/api/portalCore/v4/startPlayLive",
            new StartPlayLiveRequest
            {
                ChannelCode = channelCode,
                ColumnId = columnId,
                Type = Profile.Anonymous ? "1" : "0",
            }, ct: ct);

 	public async Task<SlbInfoData> GetSlbInfoAsync(bool forLive = true, CancellationToken ct = default)
 	{
 		// No caching: CDN tokens are short-lived and the UI already keeps the
 		// resolved SLB in memory for the session.
 		SlbInfoData fresh;
		if (Profile.Anonymous)
		{
			var req = new GetSlbInfoRequest
			{
				HasPay = "0", UserIdentity = "1", Type = "merge", AppVer = Profile.AppVersion,
				Lang = "es", EncMediaSupported = 1,
				LiveCodeList = new[] { "masnew_live" },
				AppParams = "", Reserve1 = AnonymousConstants.FixedReserve1, PipFlag = "0",
			};
	
			var errors = new List<string>();
			SlbInfoData? result = null;
			foreach (var path in new[] { "/api/portalCore/v15/getSlbInfo", "/api/portalCore/v14/getSlbInfo" })
			{
				try
				{
					result = await PostAsync<SlbInfoData>(path, req, ct: ct).ConfigureAwait(false);
					if (result is not null) break;
					errors.Add($"{path}: null data");
				}
				catch (PortalException pe)
				{
					errors.Add($"{path}: [{pe.Code}] {pe.Message}");
					if (IsSessionDeadError(pe.Code))
					{
						ResetSessionAfterLiveFailure();
						var ok = await AnonymousActivateAsync(ct).ConfigureAwait(false);
						if (ok)
						{
							try { result = await PostAsync<SlbInfoData>(path, req, ct: ct).ConfigureAwait(false); if (result is not null) break; }
							catch (Exception ex) { errors.Add($"{path} (retry): {ex.Message}"); }
						}
					}
				}
				catch (Exception ex) { errors.Add($"{path}: {ex.Message}"); }
			}
			if (result is null) throw new PortalException("slb-failed", string.Join("; ", errors));
			fresh = result;
		}
		else
		{
			var d = await PostAsync<SlbInfoData>("/api/portalCore/v14/getSlbInfo",
				new GetSlbInfoRequest { LiveCodeList = forLive ? Array.Empty<string>() : null }, ct: ct).ConfigureAwait(false);
			fresh = d ?? throw new PortalException("slb-empty", "v14/getSlbInfo returned no data");
		}
	
		// Cache only VOD (its tokens are per-contentId, not short-lived).
		// Live tokens are short-lived (minutes) — caching them guarantees 403 on retry.
 		return fresh;
	}

 	public async Task<GetHomeData?> GetHomeAsync(string homePageCode = "", string version = "", CancellationToken ct = default)
 	{
 		// No caching: the UI owns the home-section cache.
 		GetHomeData? fresh;
 		if (Profile.Anonymous)
 		{
 			var next = await GetNextColumnsAsync("masnew_featured", version, 1, 60, ct).ConfigureAwait(false);
 			fresh = next is null ? null : new GetHomeData { RecommendList = next.RecommendList, Version = next.Version };
 		}
 		else
 		{
 			fresh = await PostAsync<GetHomeData>("/api/portalCore/getHome",
 				new GetHomeRequest { HomePageCode = homePageCode, Version = version }, ct: ct).ConfigureAwait(false);
 		}
 		return fresh;
 	}

 	public async Task<GetNextColumnData?> GetNextColumnsAsync(string columnCode, string version = "", int pageNum = 1, int pageSize = 30, CancellationToken ct = default)
 	{
 		// No caching: the UI pages columns itself (ColumnState).
 		return await PostAsync<GetNextColumnData>("/api/portalCore/getNextColumns",
 			new GetNextColumnsRequest { ColumnCode = columnCode, Version = version, PageNum = pageNum, PageSize = pageSize }, ct: ct).ConfigureAwait(false);
 	}

    public Task<GetColumnContentsData?> GetColumnContentsAsync(int columnId, int pageNum = 1, int pageSize = 30, CancellationToken ct = default) =>
        PostAsync<GetColumnContentsData>("/api/portalCore/v3/getColumnContents",
            new GetColumnContentsRequest { ColumnId = columnId, PageNum = pageNum, PageSize = pageSize }, ct: ct);

 	public async Task<SearchByNameData?> SearchByNameAsync(string value, int pageNum = 1, int pageSize = 30, CancellationToken ct = default)
 	{
 		// No caching: every search hits the portal.
 		return await PostAsync<SearchByNameData>("/api/portalCore/v3/searchByName",
 			new SearchByNameRequest { Value = value, PageNum = pageNum, PageSize = pageSize }, ct: ct).ConfigureAwait(false);
 	}

	public async Task<GetItemDataData?> GetItemDataAsync(string contentId, CancellationToken ct = default)
	{
		if (string.IsNullOrEmpty(contentId)) return null;
		// No caching: the UI fetches item data on demand.
		return await PostAsync<GetItemDataData>("/api/portalCore/v4/getItemData",
			new GetItemDataRequest
			{
				ContentId = contentId,
				MacAddr = Profile.Anonymous ? AnonymousConstants.FixedMac : Device.Mac,
			}, ct: ct).ConfigureAwait(false);
	}

    public Task<StartPlayVodData?> StartPlayVodAsync(string contentId, string seriesContentId = "", int[]? episodeNumberList = null, int startTime = 0, string authType = "", int? columnId = null, CancellationToken ct = default) =>
        PostAsync<StartPlayVodData>("/api/portalCore/v10/startPlayVOD",
            new StartPlayVodRequest
            {
                ContentId = contentId, SeriesContentId = seriesContentId,
                EpisodeNumberList = episodeNumberList, StartTime = startTime,
                AuthType = authType,
                ColumnId = columnId ?? (Profile.Anonymous ? 0 : null),
                Type = Profile.Anonymous ? "1" : "0",
            }, processResult: false, ct: ct);

    public Task<EpgData?> GetProgramAsync(string channelCode, int columnId = 0, CancellationToken ct = default) =>
        PostAsync<EpgData>("/api/portalCore/v3/getProgram",
            new EpgRequest { ChannelCode = channelCode, ColumnId = columnId }, ct: ct);

    /* ────────────────── anonymous session ────────────────── */

    public async Task<bool> AnonymousActivateAsync(CancellationToken ct = default)
    {
        if (!Profile.Anonymous)
            throw new InvalidOperationException("AnonymousActivateAsync requires PortalProfile.AnonymousProfile");
        if (SeedPool is null)
            throw new InvalidOperationException("SeedPool not initialized");

        if (await TryDeviceActivateAsync(ct).ConfigureAwait(false)) return true;
        if (await TrySharedLoginAsync(ct).ConfigureAwait(false)) return true;
        if (await TrySeedRescueAsync(ct).ConfigureAwait(false)) return true;
        return false;
    }

    private async Task<bool> TryDeviceActivateAsync(CancellationToken ct)
    {
        var fingerprint = BuildFingerprint();
        var snResult = await PostEnvelopeAsync<SnTokenData>(
            "/api/portalCore/v3/snToken", fingerprint,
            processResult: false, skipSessionFields: true, ct: ct).ConfigureAwait(false);
        if (snResult.ReturnCode != "0" || snResult.Data is not { } snData) return false;

        var snToken = snData.SnToken ?? "";
        if (string.IsNullOrEmpty(snToken)) return false;

        var sn = snData.Sn;
        if (string.IsNullOrEmpty(sn))
        {
            var hash = MD5.HashData(Encoding.UTF8.GetBytes(snToken + AnonymousConstants.SnTokenSalt));
            sn = Convert.ToHexString(hash).ToLowerInvariant();
        }
        Session.Sn = sn!.ToLowerInvariant();

        var actResult = await PostEnvelopeAsync<ActiveData>(
            "/api/portalCore/v8/active",
            new
            {
                snToken, authVersion = "", authCode = "", preCode = "",
                macAddr = AnonymousConstants.FixedMac, reserve1 = "", openNum = 4,
                channel = "default", matadata = "", signdata = "",
            },
            processResult: false, skipSessionFields: true, ct: ct).ConfigureAwait(false);
        if (actResult.ReturnCode != "0" || actResult.Data is not { } actData) return false;

        var userId = actData.UserId ?? "";
        var userToken = actData.UserToken ?? "";
        if (string.IsNullOrEmpty(userToken)) return false;

        Session.Install(userId, userToken, "masnew");
        Session.IsSeed = false; Session.CurrentSeed = null; Session.IsShared = false;
        return true;
    }

    private async Task<bool> TrySharedLoginAsync(CancellationToken ct)
    {
        var passHash = Convert.ToHexString(MD5.HashData(
            Encoding.UTF8.GetBytes(AnonymousConstants.SharedPasswordRaw + AnonymousConstants.SharedPasswordSalt)))
            .ToLowerInvariant();

        var result = await PostEnvelopeAsync<LoginData>(
            "/api/portalCore/v8/login",
            new LoginRequest
            {
                AccountType = "2", UserName = AnonymousConstants.SharedEmail,
                Password = passHash, Type = "1",
                MacAddr = AnonymousConstants.FixedMac, Channel = "default",
            },
            processResult: false, skipSessionFields: true, ct: ct).ConfigureAwait(false);
        if (result.ReturnCode != "0" || result.Data is not { } data) return false;
        var userId = data.UserId ?? "";
        var userToken = data.UserToken ?? "";
        if (string.IsNullOrEmpty(userToken)) return false;

        Session.Sn = (data.Sn ?? "").ToLowerInvariant();
        Session.Install(userId, userToken, "masnew");
        Session.IsSeed = false; Session.CurrentSeed = null; Session.IsShared = true;
        return true;
    }

    private async Task<bool> TrySeedRescueAsync(CancellationToken ct)
    {
        var (usable, total, freshAt, _) = SeedPool!.Status();
        var nowMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        var needsRefresh = total == 0
            || usable < AnonymousConstants.SeedLowPool
            || (nowMs - freshAt >= AnonymousConstants.SeedPoolFreshMs && usable < AnonymousConstants.SeedLowPool);
        if (needsRefresh) await RefreshSeedsAsync(ct).ConfigureAwait(false);

        var seed = SeedPool.Pick();
        if (seed is null) return false;
        AdoptSeed(seed);
        return true;
    }

    private void AdoptSeed(SeedEntry seed)
    {
        Session.Sn = seed.Sn.ToLowerInvariant();
        Session.Install(seed.UserId, seed.UserToken, "masnew");
        Session.IsSeed = true; Session.CurrentSeed = seed; Session.IsShared = false;
    }

    private void ResetSessionAfterLiveFailure()
    {
        Session.Reset();
    }

    private async Task RefreshSeedsAsync(CancellationToken ct)
    {
        if (SeedPool is null) return;
        try
        {
            var bearer = string.IsNullOrWhiteSpace(KinoBearer)
                ? AnonymousConstants.KinoBearerDefault : KinoBearer;
            using var req = new HttpRequestMessage(HttpMethod.Get, AnonymousConstants.KinoSeedUrl);
            req.Headers.TryAddWithoutValidation("User-Agent", "okhttp/4.12.0");
            req.Headers.TryAddWithoutValidation("Authorization", "Bearer " + bearer);
            req.Headers.TryAddWithoutValidation("X-Plugin-Version", "3.1.1");
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(6000);
            using var resp = await _http.SendAsync(req, cts.Token).ConfigureAwait(false);
            if (resp.IsSuccessStatusCode)
            {
                using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync(cts.Token).ConfigureAwait(false));
                if (doc.RootElement.TryGetProperty("seed", out var seedEl))
                {
                    var entry = new SeedEntry
                    {
                        UserId    = seedEl.TryGetProperty("userId",    out var u) ? (u.GetString() ?? "") : "",
                        UserToken = seedEl.TryGetProperty("userToken", out var t) ? (t.GetString() ?? "") : "",
                        Sn        = (seedEl.TryGetProperty("sn",      out var sn) ? (sn.GetString() ?? "") : "").ToLowerInvariant(),
                        Customer  = seedEl.TryGetProperty("customer",  out var c) ? (c.GetString() ?? "") : "",
                        JwtToken  = seedEl.TryGetProperty("jwtToken",  out var j) ? (j.GetString() ?? "") : "",
                        Exp       = doc.RootElement.TryGetProperty("expires_at", out var exp)
                            ? exp.GetInt64() / 1000
                            : DateTimeOffset.UtcNow.ToUnixTimeSeconds() + 28800,
                    };
                    if (!string.IsNullOrEmpty(entry.UserId) && !string.IsNullOrEmpty(entry.UserToken))
                    {
                        SeedPool.Store(new[] { entry });
                        return;
                    }
                }
            }
        }
        catch { }

        try
        {
            var url = AnonymousConstants.SeedUrl + "?_t=" + DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            using var req = new HttpRequestMessage(HttpMethod.Get, url);
            req.Headers.TryAddWithoutValidation("User-Agent", "XuperTV/webOS");
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(6000);
            using var resp = await _http.SendAsync(req, cts.Token).ConfigureAwait(false);
            if (!resp.IsSuccessStatusCode) return;
            using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync(cts.Token).ConfigureAwait(false));
            var seedsEl = doc.RootElement.TryGetProperty("seeds", out var s) ? s : doc.RootElement;
            if (seedsEl.ValueKind != JsonValueKind.Array) return;

            var entries = new List<SeedEntry>();
            foreach (var el in seedsEl.EnumerateArray())
                entries.Add(new SeedEntry
                {
                    UserId    = el.TryGetProperty("userId",    out var u) ? (u.GetString() ?? "") : "",
                    UserToken = el.TryGetProperty("userToken", out var t) ? (t.GetString() ?? "") : "",
                    Sn        = (el.TryGetProperty("sn",      out var sn) ? (sn.GetString() ?? "") : "").ToLowerInvariant(),
                    Customer  = el.TryGetProperty("customer",  out var c) ? (c.GetString() ?? "") : "",
                    JwtToken  = el.TryGetProperty("jwtToken",  out var j) ? (j.GetString() ?? "") : "",
                    Exp       = el.TryGetProperty("exp", out var e) && e.ValueKind == JsonValueKind.Number ? e.GetInt64() : 0,
                });
            if (entries.Count > 0) SeedPool.Store(entries);
        }
        catch { }
    }

    private static Dictionary<string, object?> BuildFingerprint()
    {
        string Hex(int bytes) { var b = new byte[bytes]; RandomNumberGenerator.Fill(b); return Convert.ToHexString(b).ToLowerInvariant(); }
        string Mac() { var b = new byte[6]; RandomNumberGenerator.Fill(b); return string.Join(":", b.Select(x => x.ToString("x2"))); }
        return new Dictionary<string, object?>
        {
            ["board"] = "goldfish_arm64", ["brand"] = "google", ["cpuAbi"] = "arm64-v8a",
            ["device"] = "emu64a", ["diskInfo"] = "8GB", ["display"] = "sdk_gphone64_arm64",
            ["fingerprint"] = "google/sdk_gphone64_arm64/emu64a:14/UE1A.230829.036/11228894:user/release-keys",
            ["hardware"] = "ranchu", ["host"] = "abfarm", ["manufacturer"] = "Google",
            ["ramSize"] = "4GB", ["romSize"] = "8GB", ["tags"] = "release-keys", ["verId"] = "",
            ["androidId"] = Hex(8), ["cpuId"] = Hex(8), ["serialNumber"] = Hex(8),
            ["etheMac"] = Mac(), ["gatewayMac"] = Mac(), ["wifiMac"] = Mac(),
        };
    }

    /* ────────────────── anonymous live resolve ────────────────── */

    public async Task<LiveStreamResult?> ResolveLiveAsync(string channelCode, CancellationToken ct = default)
    {
        // Profile-agnostic: the same signed-CDN resolve path serves both the
        // anonymous session (seed rotation / re-activation on failure) and an
        // authenticated account session (direct startPlayLive).
        if (string.IsNullOrEmpty(channelCode)) return null;

        LiveAddress? address;
        if (Profile.Anonymous)
        {
            if (SeedPool is null) throw new InvalidOperationException("SeedPool not initialized");
            if (_carriedLiveSeed is { } cs && DateTimeOffset.UtcNow - cs.At < TimeSpan.FromHours(1))
                if (!Session.IsSeed || (Session.CurrentSeed is not null &&
                    SeedPool.SeedIdentity(Session.CurrentSeed) != SeedPool.SeedIdentity(cs.Seed)))
                    AdoptSeed(cs.Seed);

            if (!_liveRotations.TryGetValue(channelCode, out var rot))
            {
                rot = new LiveRotationState();
                _liveRotations[channelCode] = rot;
            }
            if (Session.IsSeed && Session.CurrentSeed is not null)
                rot.TriedSeeds.Add(SeedPool.SeedIdentity(Session.CurrentSeed));

            if (!Session.HasSession)
            {
                var ok = await AnonymousActivateAsync(ct).ConfigureAwait(false);
                if (!ok) return null;
            }

            address = await TryStartPlayLiveWithRotationAsync(channelCode, rot, ct).ConfigureAwait(false);
            if (Session.IsSeed && Session.CurrentSeed is not null)
                _carriedLiveSeed = new CarriedSeed(Session.CurrentSeed, DateTimeOffset.UtcNow);
            _liveRotations.Remove(channelCode);
        }
        else
        {
            if (!Session.HasSession) return null;
            var (_, addr) = await FirstCallStartPlayLiveAsync(channelCode, ct).ConfigureAwait(false);
            address = addr;
        }
        if (address is null) return null;

        var slb = await GetSlbInfoAsync(forLive: true, ct: ct).ConfigureAwait(false);
        var cdns = LiveCdnsOf(slb);
        if (cdns.Count == 0) return null;

        var playCode = address.PlayCode ?? channelCode;
        var license = address.License ?? "";
        var primary = cdns[0];
        var streamUrl = $"http://{primary.CflHost}/live/{playCode}.m3u8";
        var token = ExtractToken(primary.AuthBase);
        var moment = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        var sign2 = SignO3(token, moment);
        var contentAuth = $"{primary.AuthBase}&sign2_method=sign_o3&instance=0&start_moment={moment}&sign2={sign2}";

        var headers = new Dictionary<string, string>
        {
            ["Content-Auth"]    = contentAuth,
            ["Content-License"] = license,
            ["User-Agent"]      = "Ranger/4.9.4-17294ac0",
            ["App"]             = Profile.AppId,
            ["App-Version"]     = Profile.ApkVer,
            ["X-Buffer"]        = "0",
        };
        var backups = cdns.Skip(1).Select(c => $"http://{c.CflHost}/live/{playCode}.m3u8").ToList();

        var result = new LiveStreamResult
        {
            Url = streamUrl, Name = channelCode, Mime = "application/x-mpegurl",
            Headers = headers, BackupUrls = backups,
        };

        return result;
    }

    private async Task<LiveAddress?> TryStartPlayLiveWithRotationAsync(string channelCode, LiveRotationState rot, CancellationToken ct)
    {
        var attempt = 0;
        while (attempt <= 3)
        {
            var (firstErr, address) = await FirstCallStartPlayLiveAsync(channelCode, ct).ConfigureAwait(false);
            if (firstErr is null && address is not null) return address;

            if (rot.Attempt < 3)
            {
                rot.Attempt++;
                var nextSeed = SeedPool!.Pick(rot.TriedSeeds);
                if (nextSeed is not null)
                {
                    rot.TriedSeeds.Add(SeedPool.SeedIdentity(nextSeed));
                    AdoptSeed(nextSeed);
                    attempt++;
                    continue;
                }
            }

            if (!Session.IsShared)
            {
                var sharedOk = await TrySharedLoginAsync(ct).ConfigureAwait(false);
                if (sharedOk) { attempt++; continue; }
            }

            if (attempt >= 2) return null;

            ResetSessionAfterLiveFailure();
            var ok = await AnonymousActivateAsync(ct).ConfigureAwait(false);
            if (!ok) return null;
            attempt++;
        }
        return null;
    }

    private async Task<(PortalException? Error, LiveAddress? Address)> FirstCallStartPlayLiveAsync(string channelCode, CancellationToken ct)
    {
        var variants = new int?[] { null, 76182, 0 };
        PortalException? last = null;
        foreach (var col in variants)
        {
            try
            {
                var result = await PostAsync<StartPlayLiveData>(
                    "/api/portalCore/v4/startPlayLive",
                    new StartPlayLiveRequest { ChannelCode = channelCode, Type = Profile.Anonymous ? "1" : "0", ColumnId = col },
                    ct: ct).ConfigureAwait(false);
                if (result?.LiveAddressList is { Count: > 0 } list)
                {
                    foreach (var la in list)
                        if (!string.IsNullOrEmpty(la.PlayCode) && !string.IsNullOrEmpty(la.License))
                            return (null, la);
                    return (null, list[0]);
                }
            }
            catch (PortalException pe)
            {
                last = pe;
                if (pe.Code == "portal200001") return (pe, null);
            }
            catch (Exception ex) { last = new PortalException("network", ex.Message); }
        }
        return (last ?? new PortalException("no-live", "no live address returned"), null);
    }

    private static List<(string CflHost, string AuthBase)> LiveCdnsOf(SlbInfoData slb)
    {
        var result = new List<(string, string)>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (slb.CdnList is null) return result;

        void Add(string? addr, string? authBase)
        {
            var host = BareHost(addr);
            if (string.IsNullOrEmpty(host) || !seen.Add(host)) return;
            result.Add((host, authBase ?? ""));
        }

        foreach (var cdn in slb.CdnList)
        {
            if (cdn.Tag?.Trim() != "live") continue;
            foreach (var u in cdn.UrlList ?? new List<CdnUrl>())
            {
                var url = (u.Url ?? "").Trim();
                if (u.SignType?.Trim() == "cfl" || url.Contains("sign_type=cfl"))
                { Add(cdn.MainAddr, url); Add(cdn.SparedAddr, url); }
            }
        }
        foreach (var cdn in slb.CdnList)
        {
            if (cdn.Tag?.Trim() != "live") continue;
            foreach (var u in cdn.UrlList ?? new List<CdnUrl>())
            {
                var url = (u.Url ?? "").Trim();
                if (url.Contains("token=")) { Add(cdn.MainAddr, url); Add(cdn.SparedAddr, url); }
            }
        }
        return result;
    }

    private static string BareHost(string? url)
    {
        if (string.IsNullOrEmpty(url)) return "";
        var s = url;
        if (s.StartsWith("https://", StringComparison.OrdinalIgnoreCase)) s = s[8..];
        else if (s.StartsWith("http://", StringComparison.OrdinalIgnoreCase)) s = s[7..];
        var slash = s.IndexOf('/');
        return slash >= 0 ? s[..slash] : s;
    }

    private static string ExtractToken(string authBase)
    {
        var m = Regex.Match(authBase, @"token=([0-9a-fA-F]{32})");
        return m.Success ? m.Groups[1].Value : "";
    }

    public static string SignO3(string token, long moment)
    {
        var input = Encoding.UTF8.GetBytes(
            $"token={token}&sign2_method=sign_o3&instance=0&start_moment={moment}");
        var combined = new byte[input.Length + AnonymousConstants.LiveSalt.Length];
        Buffer.BlockCopy(input, 0, combined, 0, input.Length);
        Buffer.BlockCopy(AnonymousConstants.LiveSalt, 0, combined, input.Length, AnonymousConstants.LiveSalt.Length);
        var hash = MD5.HashData(combined);
        return Convert.ToHexString(hash).ToLowerInvariant();
    }

    /* ────────────────── anonymous VOD resolve ────────────────── */

    private sealed record VodCdn(string[] Bases, string Auth);

    public async Task<VodStreamResult> ResolveVodAnonymousAsync(
        string contentId, string seriesContentId = "",
        MediaSource? preferredTrack = null,
        string qualityPref = "auto", bool hevcOk = true, bool uhdOk = false,
        CancellationToken ct = default)
    {
        // Profile-agnostic: same signed-CDN resolve for anonymous and account
        // sessions (the name is historical).
        if (string.IsNullOrEmpty(contentId))
            throw new PortalException("no-contentId", "contentId is empty");

        if (!Session.HasSession)
        {
            if (!Profile.Anonymous)
                throw new PortalException("no-session", "no account session — sign in first");
            var activated = await AnonymousActivateAsync(ct).ConfigureAwait(false);
            if (!activated)
                throw new PortalException("no-session", "anonymous activation failed");
        }

        var playResult = await PostEnvelopeAsync<StartPlayVodData>(
            "/api/portalCore/v10/startPlayVOD",
            new StartPlayVodRequest
            {
                ContentId = contentId,
                SeriesContentId = seriesContentId,
                StartTime = 0,
                AuthType = "",
                ColumnId = 0,
                Type = Profile.Anonymous ? "1" : "0",
            },
            processResult: false, ct: ct).ConfigureAwait(false);

        if (playResult.ReturnCode != "0")
            throw new PortalException(playResult.ReturnCode, playResult.ErrorMessage);

        if (playResult.Data?.EpisodeList is not { Count: > 0 })
            throw new PortalException("empty-episodes", "startPlayVOD returned 0 episodes");

        var episode = playResult.Data.EpisodeList[0];
        var tracks = CollectTracks(episode);
        if (tracks.Count == 0)
            throw new PortalException("no-tracks", "episode has no playable MediaSource entries");

        MediaSource track;
        if (preferredTrack is not null && !string.IsNullOrEmpty(preferredTrack.ContentId) &&
            tracks.Any(t => t.ContentId == preferredTrack.ContentId))
            track = tracks.First(t => t.ContentId == preferredTrack.ContentId);
        else
            track = RankTracks(tracks, qualityPref, hevcOk, uhdOk)[0];

        var license = track.LicenseList?.FirstOrDefault()?.License ?? "";
        if (string.IsNullOrEmpty(license))
            throw new PortalException("no-license", "selected track has no licenseList[0].license");

        var slb = await GetSlbInfoAsync(forLive: false, ct: ct).ConfigureAwait(false);
        var cdns = VodCdnsOf(slb);
        if (cdns.Count == 0)
            throw new PortalException("no-vod-cdn", "SLB has no free VOD CDN entries (tag=vod / url_list tag=free / sign_type=cfl)");

        var ext = (track.VideoFormat ?? "").Trim().ToLowerInvariant() == "ts" ? "ts" : "mp4";
        var cid = (track.ContentId ?? "").Trim();
        if (string.IsNullOrEmpty(cid))
            throw new PortalException("no-track-id", "selected track has no contentId");

        var validCdns = cdns.Where(c => c.Bases.Length > 0 && !string.IsNullOrEmpty(c.Bases[0])).ToList();
        if (validCdns.Count == 0)
            throw new PortalException("no-vod-cdn", "no VOD CDN with non-empty main/spare address");

        var path = $"/vod/{cid}_media.{ext}";
        var primaryUrl = validCdns[0].Bases[0] + path;

        Dictionary<string, string> MakeHeaders(string auth) => new()
        {
            ["Content-Auth"]    = auth,
            ["Content-License"] = license,
            ["User-Agent"]      = "Ranger/4.9.4-17294ac0",
            ["App"]             = Profile.AppId,
            ["App-Version"]     = Profile.ApkVer,
        };

        var headers = MakeHeaders(validCdns[0].Auth);
        var backups = new List<(string, Dictionary<string, string>?)>();
        for (var i = 0; i < validCdns.Count; i++)
            for (var j = 0; j < validCdns[i].Bases.Length; j++)
            {
                if (i == 0 && j == 0) continue;
                backups.Add((validCdns[i].Bases[j] + path, MakeHeaders(validCdns[i].Auth)));
            }

        return new VodStreamResult
        {
            Url = primaryUrl,
            Mime = ext == "ts" ? "video/mp2t" : "video/mp4",
            Codec = (track.EncodeFormat ?? "").ToUpperInvariant(),
            Quality = track.Quality ?? "",
            Audio = track.AudioInfo ?? "",
            Name = playResult.Data.Name ?? "",
            Headers = headers,
            BackupUrls = backups,
            Subtitles = SubtitleListOf(episode),
        };
    }

    private static List<MediaSource> CollectTracks(VodEpisode episode)
    {
        var tracks = new List<MediaSource>();
        foreach (var group in episode.TotalMovieList ?? new List<QualityGroup>())
            foreach (var src in group.MovieList ?? new List<MediaSource>())
                if (src is not null && !string.IsNullOrEmpty(src.ContentId))
                    tracks.Add(src);
        tracks.Sort((a, b) => (MediaScore(a) + AudioTrackPenalty(a)).CompareTo(MediaScore(b) + AudioTrackPenalty(b)));
        return tracks;
    }

    private static List<MediaSource> RankTracks(List<MediaSource> tracks, string qualityPref, bool hevcOk, bool uhdOk) =>
        tracks.OrderBy(t => XQScore(t, qualityPref, hevcOk, uhdOk)).ToList();

    private static double XQScore(MediaSource t, string qualityPref, bool hevcOk, bool uhdOk)
    {
        var h = TrackHeight(t);
        var score = MediaScore(t) + 1000.0 * XTier(h, qualityPref, uhdOk) + AudioTrackPenalty(t);
        var codec = Regex.Replace((t.EncodeFormat ?? "").ToLowerInvariant(), "[^a-z0-9]", "");
        if (!uhdOk && h >= 2000) score += 8000;
        if (!hevcOk && Regex.IsMatch(codec, "h265|hevc|av1|vp9|10bit|hdr")) score += 4000;
        return score;
    }

    private static int XTier(int height, string qualityPref, bool uhdOk)
    {
        var top = qualityPref == "2160" || (qualityPref == "auto" && uhdOk);
        if (top) return height >= 2000 ? 1 : height >= 1000 ? 2 : height >= 700 ? 3 : 4;
        if (qualityPref == "720")
            return (height >= 700 && height < 2000) ? (height < 1000 ? 1 : 3) : (height < 700 ? 2 : 4);
        return (height >= 1000 && height < 2000) ? 1 : (height >= 700 && height < 1000) ? 2 : (height < 700) ? 3 : 4;
    }

    private static double MediaScore(MediaSource t)
    {
        var enc = Regex.Replace((t.EncodeFormat ?? "").ToLowerInvariant(), "[^a-z0-9]", "");
        var vf = (t.VideoFormat ?? "").ToLowerInvariant();
        var isH264 = enc.Contains("h264") || enc.Contains("avc");
        var isH265 = enc.Contains("h265") || enc.Contains("hevc");
        var isMp4 = vf == "mp4";

        var score = 0.0;
        score += isH264 ? 0 : isH265 ? 80 : 160;
        if (Regex.IsMatch(enc, "av1|vp9|10bit|hdr")) score += 500;
        if (!isMp4) score += 2000;
        var fr = TrackFrameRate(t);
        if (fr > 30) score += 300 + fr;
        var br = TrackBitrateKbps(t);
        if (br > 9000) score += 250; else if (br > 6500) score += 80;
        return score;
    }

    private static double AudioTrackPenalty(MediaSource t)
    {
        var a = (t.AudioInfo ?? t.AudioType ?? "").ToLowerInvariant();
        if (string.IsNullOrEmpty(a)) return 0;
        if (Regex.IsMatch(a, @"latino|latam|419|\b(?:mx|co|ar|cl|pe|ve|ec|uy|py|bo|do|pr)\b|am[eé]rica latina")) return 0;
        if (Regex.IsMatch(a, @"^(?:es|spa|esp)\b|español|spanish"))
            return Regex.IsMatch(a, @"españa|espana|castellano|\bes\b") ? 400 : 50;
        if (Regex.IsMatch(a, @"^(?:en|eng|ing)\b|english|ingl[eé]s")) return 250;
        if (Regex.IsMatch(a, @"^(?:pt|por|bra)\b|portugu[eé]s|brasil|brazil")) return 1500;
        return 300;
    }

    private static int TrackHeight(MediaSource t)
    {
        var q = (t.Quality ?? "").ToLowerInvariant();
        var m = Regex.Match(q, @"\d{3,4}\s*[x×]\s*(\d{3,4})");
        if (m.Success && int.TryParse(m.Groups[1].Value, out var h1)) return h1;
        if (Regex.IsMatch(q, @"\b(4k|uhd|2160)\b")) return 2160;
        if (Regex.IsMatch(q, @"\b1440\b")) return 1440;
        if (Regex.IsMatch(q, @"\b1080\b|\bfhd\b")) return 1080;
        if (Regex.IsMatch(q, @"\b720\b|\bhd\b")) return 720;
        if (Regex.IsMatch(q, @"\b480\b|\bsd\b")) return 480;
        return 0;
    }

    private static double TrackBitrateKbps(MediaSource t)
    {
        var raw = t.BitRateType ?? "";
        var m = Regex.Match(raw, @"(\d+(?:\.\d+)?)");
        if (!m.Success) return 0;
        if (!double.TryParse(m.Groups[1].Value, System.Globalization.NumberStyles.Float,
            System.Globalization.CultureInfo.InvariantCulture, out var v)) return 0;
        if (Regex.IsMatch(raw.ToLowerInvariant(), @"mbps|m\b")) return 1000 * v;
        return v > 10000 ? v / 1000 : v;
    }

    private static double TrackFrameRate(MediaSource t) => 0;

    private static List<SubtitleInfo> SubtitleListOf(VodEpisode episode)
    {
        var result = new List<SubtitleInfo>();
        if (episode.SubtitleList is null) return result;
        foreach (var st in episode.SubtitleList)
        {
            if (result.Count >= 30) break;
            var file = st.File?.FirstOrDefault();
            if (file is null || string.IsNullOrEmpty(file.Url)) continue;
            result.Add(new SubtitleInfo(st.Language ?? "", file.Url!,
                string.IsNullOrEmpty(file.FileType) ? "srt" : file.FileType!));
        }
        return result;
    }

    private static List<VodCdn> VodCdnsOf(SlbInfoData slb)
    {
        var result = new List<VodCdn>();
        if (slb.CdnList is null) return result;

        foreach (var cdn in slb.CdnList)
        {
            if (cdn.Tag?.Trim() != "vod") continue;
            foreach (var u in cdn.UrlList ?? new List<CdnUrl>())
            {
                var url = (u.Url ?? "").Trim();
                var isCfl = IsCfl(url) || (u.SignType?.Trim() == "cfl");
                var isFree = (u.Tag?.Trim() == "free");
                if (isCfl && isFree)
                {
                    var bases = new List<string>();
                    var main = WithScheme(cdn.MainAddr);
                    if (!string.IsNullOrEmpty(main)) bases.Add(main);
                    var spare = WithScheme(cdn.SparedAddr);
                    if (!string.IsNullOrEmpty(spare) && !bases.Contains(spare)) bases.Add(spare);
                    if (bases.Count > 0) result.Add(new VodCdn(bases.ToArray(), url));
                    break;
                }
            }
        }
        if (result.Count == 0)
        {
            foreach (var cdn in slb.CdnList)
            {
                if (cdn.Tag?.Trim() != "vod") continue;
                foreach (var u in cdn.UrlList ?? new List<CdnUrl>())
                {
                    var url = (u.Url ?? "").Trim();
                    if (!string.IsNullOrEmpty(url) && (u.Tag?.Trim() == "free" || url.Contains("tag=free")))
                    {
                        var bases = new List<string>();
                        var main = WithScheme(cdn.MainAddr);
                        if (!string.IsNullOrEmpty(main)) bases.Add(main);
                        var spare = WithScheme(cdn.SparedAddr);
                        if (!string.IsNullOrEmpty(spare) && !bases.Contains(spare)) bases.Add(spare);
                        if (bases.Count > 0) result.Add(new VodCdn(bases.ToArray(), url));
                        break;
                    }
                }
            }
        }
        return result;
    }

    private static bool IsCfl(string url)
    {
        if (string.IsNullOrEmpty(url)) return false;
        var q = url.IndexOf('?');
        if (q < 0) return false;
        return url[(q + 1)..].Split('&').Any(p => p.Trim() == "sign_type=cfl");
    }

    private static string WithScheme(string? addr)
    {
        if (string.IsNullOrEmpty(addr)) return "";
        var r = addr.Trim().TrimEnd('/');
        r = Regex.Replace(r, "^http://", "https://", RegexOptions.IgnoreCase);
        return r.StartsWith("https://", StringComparison.OrdinalIgnoreCase) ? r : "https://" + r;
    }
	
}

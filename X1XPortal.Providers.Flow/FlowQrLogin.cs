using System.Net;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using X1XPortalClient.Abstractions;

namespace X1XPortalClient.Flow;

/// <summary>
/// Flow Android TV "EasyLogin" QR flow (reverse-engineered from the APK):
///   1. GET https://easylogin.app.flow.com.ar/easylogin/v1/code?origin=web.flow.com.ar&amp;module=easylogin
///        → {code, sessionID, expirationTimeInMinutes, expirationTimeInMilliseconds}
///   2. open WebSocket wss://easylogin.app.flow.com.ar/ ;
///        server sends {"method":"code"}, we answer
///        {"method":"start","data":{sessionId,code,SDK:true,retailSDK:false,sfat:false}}
///   3. the phone scans https://web.app.flow.com.ar/easyLogin?code=CODE and approves;
///        server pushes {"method":"flowaccesstoken"|"sfat","data":{flowaccesstoken,accountId,crm,flowName}}
///      (or "reset" with a new code, "error").
/// </summary>
public sealed class FlowQrLogin : IAsyncDisposable
{
    public sealed record StartInfo(string Code, string SessionId, long ExpiresInMs);

    private const string CodeUrl =
        "https://easylogin.app.flow.com.ar/easylogin/v1/code?origin=web.flow.com.ar&module=easylogin";
    private const string WsUrl = "wss://easylogin.app.flow.com.ar/";

    private readonly HttpClient _http;
    private ClientWebSocket? _ws;
    private CancellationTokenSource? _cts;
    private Task? _loop;
    private readonly object _gate = new();
    private string _code = "";
    private string _sessionId = "";
    private string? _accessToken;
    private string? _error;
    private bool _confirmed;
    public string? LastError { get; private set; }

    public FlowQrLogin(ProxyConfig? proxy)
    {
        _http = ProxySupport.CreateClient(proxy, h =>
            h.AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate | DecompressionMethods.Brotli);
        _http.DefaultRequestHeaders.UserAgent.ParseAdd("okhttp/4.12.0");
        _http.DefaultRequestHeaders.Accept.ParseAdd("application/json");
    }

    public async Task<StartInfo?> StartAsync(CancellationToken ct)
    {
        try
        {
            using var resp = await _http.GetAsync(CodeUrl, ct).ConfigureAwait(false);
            if (!resp.IsSuccessStatusCode) return null;
            using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false));
            var root = doc.RootElement;
            var code = Str(root, "code");
            var sid = Str(root, "sessionID");
            var exp = root.TryGetProperty("expirationTimeInMilliseconds", out var ev) && ev.TryGetInt64(out var l)
                ? l : 300000L;
            if (string.IsNullOrEmpty(code) || string.IsNullOrEmpty(sid)) return null;
            lock (_gate) { _code = code; _sessionId = sid; }

            _ws = new ClientWebSocket();
            _ws.Options.SetRequestHeader("User-Agent", "okhttp/4.12.0");
            _ws.Options.SetRequestHeader("Origin", "https://easylogin.app.flow.com.ar");
            await _ws.ConnectAsync(new Uri(WsUrl), ct).ConfigureAwait(false);
            _cts = new CancellationTokenSource();
            _loop = Task.Run(() => ReceiveLoopAsync(_ws, _cts.Token));
            return new StartInfo(code, sid, exp);
        }
        catch (Exception ex) { LastError = ex.GetType().Name + ": " + ex.Message; return null; }
    }

    private async Task ReceiveLoopAsync(ClientWebSocket ws, CancellationToken ct)
    {
        var buf = new byte[16384];
        try
        {
            while (ws.State == WebSocketState.Open && !ct.IsCancellationRequested)
            {
                using var ms = new MemoryStream();
                WebSocketReceiveResult r;
                do
                {
                    r = await ws.ReceiveAsync(new ArraySegment<byte>(buf), ct).ConfigureAwait(false);
                    if (r.MessageType == WebSocketMessageType.Close) return;
                    ms.Write(buf, 0, r.Count);
                } while (!r.EndOfMessage);
                if (r.MessageType == WebSocketMessageType.Text)
                    HandleMessage(Encoding.UTF8.GetString(ms.ToArray()));
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) { lock (_gate) { _error ??= ex.Message; } }
    }

    private void HandleMessage(string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            var method = Str(root, "method") ?? "";
            switch (method)
            {
                case "code":
                    SendStart();
                    break;
                case "reset":
                    if (root.TryGetProperty("data", out var d) && d.ValueKind == JsonValueKind.Object
                        && Str(d, "code") is { Length: > 0 } newCode)
                        lock (_gate) _code = newCode;
                    break;
                case "flowaccesstoken":
                case "sfat":
                    if (root.TryGetProperty("data", out var data) && data.ValueKind == JsonValueKind.Object)
                    {
                        var at = Str(data, "flowaccesstoken");
                        if (!string.IsNullOrEmpty(at))
                            lock (_gate) { _accessToken = at; _confirmed = true; }
                    }
                    break;
                case "error":
                    lock (_gate) _error = json;
                    break;
            }
        }
        catch { }
    }

    private void SendStart()
    {
        var ws = _ws;
        if (ws is null || ws.State != WebSocketState.Open) return;
        string code, sid;
        lock (_gate) { code = _code; sid = _sessionId; }
        var payload = JsonSerializer.Serialize(new Dictionary<string, object?>
        {
            ["method"] = "start",
            ["data"] = new Dictionary<string, object?>
            {
                ["sessionId"] = sid, ["code"] = code, ["SDK"] = true, ["retailSDK"] = false, ["sfat"] = false,
            },
        });
        var bytes = Encoding.UTF8.GetBytes(payload);
        try { _ = ws.SendAsync(new ArraySegment<byte>(bytes), WebSocketMessageType.Text, true, CancellationToken.None); }
        catch { }
    }

    public QrLoginResult Poll()
    {
        lock (_gate)
        {
            if (_confirmed && _accessToken is { Length: > 0 })
                return QrLoginResult.Confirmed(new ProviderCredentials { Token = _accessToken });
            if (_error is { Length: > 0 }) return QrLoginResult.Failed(_error);
            return QrLoginResult.Pending();
        }
    }

    private static string? Str(JsonElement e, string n) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(n, out var v) && v.ValueKind == JsonValueKind.String
            ? v.GetString() : null;

    public async ValueTask DisposeAsync()
    {
        try { _cts?.Cancel(); } catch { }
        try
        {
            if (_ws is { State: WebSocketState.Open } ws)
                await ws.CloseAsync(WebSocketCloseStatus.NormalClosure, "done", CancellationToken.None).ConfigureAwait(false);
        }
        catch { }
        try { _ws?.Dispose(); } catch { }
        try { _http.Dispose(); } catch { }
    }
}

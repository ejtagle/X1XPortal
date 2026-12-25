using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace X1XPortalClient.Netflix;

public sealed class MslTvKeys
{
    public byte[] EncryptionKey { get; init; } = Array.Empty<byte>();
    public byte[] SigningKey { get; init; } = Array.Empty<byte>();
    public string MasterTokenJson { get; init; } = "{}";
    public int MasterTokenSequence { get; init; }
}

/// <summary>
/// Netflix TV MSL handshake — the RSA (no-CDM) path of msl/tv.py handshake():
///   keyrequestdata = {scheme:"ASYMMETRIC_WRAPPED", keydata:{keypairid:"rsaKeypairId",
///                     mechanism:"JWK_RSA", publickey: b64(DER SubjectPublicKeyInfo)}}
///   handshake message = {entityauthdata:{scheme:"NONE",authdata:{identity:sender}},
///                        headerdata: b64(header JSON), signature:""}
///                     + {payload: b64({messageid,data:"",sequencenumber:1,endofmsg:true}), signature:""}
///   endpoint https://nrdp25.prod.ftl.netflix.com/nq/nrdjs/pbo_tokens/%5E1.0.0/router
///   response header.keyresponsedata.keydata.encryptionkey / hmackey are RSA-OAEP(SHA-1)
///   encrypted JWK {"k": base64url}; mastertoken = keyresponsedata.mastertoken.
/// The same handshake() also has a Widevine path (cdmkeyresponse/encryptionkeyid) —
/// not ported yet.
/// </summary>
public static class MslTvHandshake
{
    public const string HandshakeEndpoint = "https://nrdp25.prod.ftl.netflix.com/nq/nrdjs/pbo_tokens/%5E1.0.0/router";
    public const string DefaultUserAgent =
        "Netflix/2025.2.3.0 (DEVTYPE=NFANDROID2-PRV-NVIDIASHIELDANDROIDTV2019; Milo=1.0.6315; build_number=6315; build_sha=a1b915de)";
    public const string DefaultRequestContext = "{\"appstate\":\"foreground\",\"reason\":\"unknown\"}";
    public const string DefaultDeviceModel = "NVIDIA_SHIELD%20Android%20TV";

    public static Dictionary<string, string> BuildRequestHeaders(string requestName, string? esn = null,
        string? host = null, string? language = null, string? userAgent = null)
    {
        var h = new Dictionary<string, string>
        {
            ["Host"] = host ?? "nrdp25.prod.ftl.netflix.com",
            ["Language"] = language ?? "en-US,en-PH,en",
            ["User-Agent"] = userAgent ?? DefaultUserAgent,
            ["Accept"] = "*/*",
            ["Connection"] = "Keep-Alive",
            ["Accept-Encoding"] = "deflate,gzip",
            ["Content-Type"] = "application/json",
            ["X-Gibbon-Cache-Control"] = "no-cache",
            ["X-AllowCompression"] = "true",
            ["X-Client-Request-Id"] = RandomNumberGenerator.GetInt32(100000000, 999999999).ToString() +
                                       RandomNumberGenerator.GetInt32(100000000, 999999999).ToString(),
            ["X-DeviceModel"] = DefaultDeviceModel,
            ["x-netflix.client.nrdjs.version"] = "v3.12.55",
            ["X-Netflix.Client.Request.Name"] = requestName,
            ["X-Netflix.request.attempt"] = "1",
            ["X-Netflix.Request.NonJson.Headers"] = "true",
            ["X-Netflix.Request.Client.Context"] = DefaultRequestContext,
            ["x-netflix.client.netjs.version"] = "3.0.5",
            ["x-netflix.client.last-interacted-days"] = "0",
            ["x-netflix.request.expiry.timeout"] = "12750",
        };
        if (esn is not null) h["x-netflix.client.ftl.esn"] = esn;
        return h;
    }

    private static byte[] Base64UrlDecode(string s)
    {
        s = s.Replace('-', '+').Replace('_', '/');
        switch (s.Length % 4)
        {
            case 2: s += "=="; break;
            case 3: s += "="; break;
            case 1: throw new FormatException("invalid base64url");
        }
        return Convert.FromBase64String(s);
    }

    public static async Task<MslTvKeys> RsaHandshakeAsync(HttpClient http, string sender, CancellationToken ct)
    {
        using var rsa = RSA.Create(2048);
        var pub = Convert.ToBase64String(rsa.ExportSubjectPublicKeyInfo());
        var keyRequest = new Dictionary<string, object?>
        {
            ["scheme"] = "ASYMMETRIC_WRAPPED",
            ["keydata"] = new Dictionary<string, object?>
            {
                ["keypairid"] = "rsaKeypairId", ["mechanism"] = "JWK_RSA", ["publickey"] = pub,
            },
        };
        long messageId = ((long)RandomNumberGenerator.GetInt32(0, int.MaxValue) << 32) |
                         (uint)RandomNumberGenerator.GetInt32(0, int.MaxValue);
        messageId &= (1L << 52) - 1;

        var headerPlain = MslMessage.GenerateHeaderData(messageId, sender, true, keyrequestdata: keyRequest);
        var entity = JsonSerializer.Serialize(new Dictionary<string, object?>
        {
            ["entityauthdata"] = new Dictionary<string, object?>
            {
                ["scheme"] = "NONE",
                ["authdata"] = new Dictionary<string, object?> { ["identity"] = sender },
            },
            ["headerdata"] = Convert.ToBase64String(Encoding.UTF8.GetBytes(headerPlain)),
            ["signature"] = "",
        });
        var payloadObj = new Dictionary<string, object?>
        {
            ["messageid"] = messageId, ["data"] = "", ["sequencenumber"] = 1, ["endofmsg"] = true,
        };
        var payloadChunk = JsonSerializer.Serialize(new Dictionary<string, object?>
        {
            ["payload"] = Convert.ToBase64String(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(payloadObj))),
            ["signature"] = "",
        });
        var body = entity + payloadChunk;

        using var req = new HttpRequestMessage(HttpMethod.Post, HandshakeEndpoint);
        req.Content = new ByteArrayContent(Encoding.UTF8.GetBytes(body));
        req.Content.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("application/json");
        foreach (var (k, v) in BuildRequestHeaders("mintCookies", sender, "nrdp25.prod.ftl.netflix.com",
                     "en-US,en-PH,en"))
        {
            if (k == "Host") continue;
            req.Headers.TryAddWithoutValidation(k, v);
        }
        // tv_otp.py extra headers for the handshake request.
        req.Headers.TryAddWithoutValidation("x-netflix.esn", sender);
        req.Headers.TryAddWithoutValidation("Content-Encoding", "msl_v1");
        using var resp = await http.SendAsync(req, ct).ConfigureAwait(false);
        var text = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
        if (!resp.IsSuccessStatusCode)
            throw new InvalidOperationException("MSL key exchange failed: HTTP " + (int)resp.StatusCode + " " +
                text[..Math.Min(500, text.Length)] + " headers=" +
                string.Join("; ", resp.Headers.Select(h => h.Key + "=" + string.Join(",", h.Value))));

        var parsed = MslMessage.ParseConcatenated(text);
        if (parsed.Count == 0) throw new InvalidOperationException("Key exchange failed: empty MSL response");
        var kex = parsed[0];
        if (kex.TryGetProperty("errordata", out var ed) && ed.ValueKind == JsonValueKind.String)
        {
            var err = Encoding.UTF8.GetString(Convert.FromBase64String(ed.GetString() ?? ""));
            throw new InvalidOperationException("Key exchange failed: " + err);
        }
        if (!kex.TryGetProperty("headerdata", out var hd)) throw new InvalidOperationException("missing headerdata in response");
        var headerJson = Encoding.UTF8.GetString(Convert.FromBase64String(hd.GetString() ?? ""));
        using var hdrDoc = JsonDocument.Parse(headerJson);
        var krd = hdrDoc.RootElement.GetProperty("keyresponsedata");
        var kd = krd.GetProperty("keydata");

        byte[] Unwrap(string field)
        {
            var enc = Convert.FromBase64String(kd.GetProperty(field).GetString() ?? "");
            var plain = rsa.Decrypt(enc, RSAEncryptionPadding.OaepSHA1);
            using var doc = JsonDocument.Parse(plain);
            return Base64UrlDecode(doc.RootElement.GetProperty("k").GetString() ?? "");
        }

        var encryptionKey = Unwrap("encryptionkey");
        var signingKey = Unwrap("hmackey");
        var masterToken = krd.GetProperty("mastertoken").GetRawText();

        int seq = 0;
        if (krd.GetProperty("mastertoken").TryGetProperty("tokendata", out var td) && td.ValueKind == JsonValueKind.String)
        {
            try
            {
                using var md = JsonDocument.Parse(Encoding.UTF8.GetString(Convert.FromBase64String(td.GetString() ?? "")));
                if (md.RootElement.TryGetProperty("sequencenumber", out var sq) && sq.TryGetInt32(out var s)) seq = s;
            }
            catch { }
        }

        return new MslTvKeys
        {
            EncryptionKey = encryptionKey, SigningKey = signingKey,
            MasterTokenJson = masterToken, MasterTokenSequence = seq,
        };
    }
}

using System.IO.Compression;
using System.Text;
using System.Text.Json;

namespace X1XPortalClient.Netflix;

/// <summary>
/// MSL message layer ported from Lealdream/MSL modules/msl/base.py:
/// generate_msg_header / create_message / decrypt_payload_chunks / parse_message.
/// An MSL message is a sequence of concatenated JSON objects:
///   { headerdata: base64(encrypted header chunk), signature, mastertoken }
///   { payload: base64(encrypted payload chunk), signature } …
/// Payload chunks carry {"sequencenumber":1,"messageid":…,"compressionalgo":"GZIP",
/// "data":"<base64 gzip>"} then a final {"sequencenumber":2,"endofmsg":true,"data":""}.
/// </summary>
public static class MslMessage
{
    public static string GenerateHeaderData(long messageId, string sender, bool isHandshake,
        object? userauthdata = null, object? keyrequestdata = null)
    {
        var header = new Dictionary<string, object?>
        {
            ["messageid"] = messageId,
            ["renewable"] = true,
            ["handshake"] = isHandshake,
            ["capabilities"] = new Dictionary<string, object?>
            {
                ["compressionalgos"] = new[] { "GZIP" },
                // TV-specific language list (tv.py generate_msg_header).
                ["languages"] = new[] { "en-US", "en-PH", "en" },
                ["encoderformats"] = new[] { "JSON" },
            },
            ["timestamp"] = DateTimeOffset.UtcNow.ToUnixTimeSeconds(),
            ["sender"] = sender,
            ["nonreplayable"] = false,
            ["recipient"] = "Netflix",
        };
        if (userauthdata is not null) header["userauthdata"] = userauthdata;
        if (keyrequestdata is not null) header["keyrequestdata"] = new[] { keyrequestdata };
        return JsonSerializer.Serialize(header);
    }

    /// <summary>Build a full MSL message (header + GZIP payload + end-of-message chunks).
    /// Mirrors base.create_message(): headerdata = base64(encrypt(headerJson)),
    /// signature = HMAC-SHA256(headerjson string), mastertoken embedded as JSON.</summary>
    public static string CreateMessage(long messageId, string sender, byte[] encryptionKey, byte[] signingKey,
        string masterTokenJson, int masterTokenSequence, object applicationData)
    {
        var headerPlain = GenerateHeaderData(messageId, sender, false);
        var headerData = MslCrypto.EncryptPayloadChunk(headerPlain, encryptionKey, masterTokenSequence, sender);

        var sb = new StringBuilder();
        sb.Append("{\"headerdata\":\"")
          .Append(Convert.ToBase64String(Encoding.UTF8.GetBytes(headerData)))
          .Append("\",\"signature\":\"")
          .Append(MslCrypto.SignHmacSha256Base64(signingKey, headerData))
          .Append("\",\"mastertoken\":")
          .Append(masterTokenJson)
          .Append('}');

        var appJson = applicationData is string s ? s : JsonSerializer.Serialize(applicationData);
        var compressed = MslCrypto.GzipCompressBase64(Encoding.UTF8.GetBytes(appJson));
        var payloadDicts = new[]
        {
            new Dictionary<string, object?>
            {
                ["sequencenumber"] = 1, ["messageid"] = messageId,
                ["compressionalgo"] = "GZIP", ["data"] = compressed,
            },
            new Dictionary<string, object?>
            {
                ["sequencenumber"] = 2, ["messageid"] = messageId,
                ["endofmsg"] = true, ["data"] = "",
            },
        };
        foreach (var dict in payloadDicts)
        {
            var chunkJson = MslCrypto.EncryptPayloadChunk(JsonSerializer.Serialize(dict), encryptionKey,
                masterTokenSequence, sender);
            sb.Append("{\"payload\":\"")
              .Append(Convert.ToBase64String(Encoding.UTF8.GetBytes(chunkJson)))
              .Append("\",\"signature\":\"")
              .Append(MslCrypto.SignHmacSha256Base64(signingKey, chunkJson))
              .Append("\"}");
        }
        return sb.ToString();
    }

    /// <summary>Split a message made of concatenated JSON objects (base.parse_concatenated_json).</summary>
    public static List<JsonElement> ParseConcatenated(string text)
    {
        var list = new List<JsonElement>();
        var i = 0;
        var n = text.Length;
        while (i < n)
        {
            while (i < n && char.IsWhiteSpace(text[i])) i++;
            if (i >= n) break;
            if (text[i] != '{') throw new JsonException("MSL message must be JSON objects");
            var start = i;
            var depth = 0;
            var inString = false;
            var esc = false;
            for (; i < n; i++)
            {
                var c = text[i];
                if (inString)
                {
                    if (esc) esc = false;
                    else if (c == '\\') esc = true;
                    else if (c == '"') inString = false;
                }
                else
                {
                    if (c == '"') inString = true;
                    else if (c == '{') depth++;
                    else if (c == '}')
                    {
                        depth--;
                        if (depth == 0) { i++; break; }
                    }
                }
            }
            using var doc = JsonDocument.Parse(text.Substring(start, i - start));
            list.Add(doc.RootElement.Clone());
        }
        return list;
    }

    /// <summary>Decrypt the payload chunks (base.decrypt_payload_chunks): AES-CBC
    /// chunk → payload JSON → base64 data → GZIP → concatenated text.</summary>
    public static string DecryptPayloadChunks(IEnumerable<JsonElement> payloadChunks, byte[] encryptionKey)
    {
        var sb = new StringBuilder();
        foreach (var chunk in payloadChunks)
        {
            var payloadB64 = chunk.GetProperty("payload").GetString() ?? "";
            var chunkJson = Encoding.UTF8.GetString(Convert.FromBase64String(payloadB64));
            var plain = MslCrypto.DecryptPayloadChunk(chunkJson, encryptionKey);
            using var pd = JsonDocument.Parse(plain);
            var dataB64 = pd.RootElement.TryGetProperty("data", out var dv) ? (dv.GetString() ?? "") : "";
            var bytes = Convert.FromBase64String(dataB64);
            if (pd.RootElement.TryGetProperty("compressionalgo", out var ca) && ca.GetString() == "GZIP")
            {
                using var input = new MemoryStream(bytes);
                using var gz = new GZipStream(input, CompressionMode.Decompress);
                using var outMs = new MemoryStream();
                gz.CopyTo(outMs);
                bytes = outMs.ToArray();
            }
            sb.Append(Encoding.UTF8.GetString(bytes));
        }
        return sb.ToString();
    }
}

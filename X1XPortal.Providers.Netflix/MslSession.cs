using System.Text;
using System.Text.Json;

namespace X1XPortalClient.Netflix;

/// <summary>
/// MSL session helper — the send path of base.py (send_message / parse_message):
/// build a message with the current master-token keys, POST it, parse the
/// concatenated JSON reply (header + encrypted payload chunks) and surface
/// errordata. Key exchange / master-token negotiation and the CLCS layer are the
/// next port steps; this class is their transport.
/// </summary>
public sealed class MslSession
{
    public string Sender { get; set; } = "nf-tv";
    public byte[] EncryptionKey { get; set; } = Array.Empty<byte>();
    public byte[] SigningKey { get; set; } = Array.Empty<byte>();
    public string MasterTokenJson { get; set; } = "{}";
    public int MasterTokenSequence { get; set; }
    public int MessageId { get; set; }

    /// <summary>base.send_message: create a message, POST it, require HTTP 200,
    /// parse the MSL reply, throw on errordata. Returns the reply header and the
    /// decoded payload text (base64-decoded, GZIP-decoded, concatenated; '' -> null).</summary>
    public async Task<(JsonElement Header, string? Payload)> SendAsync(HttpClient http, string endpoint,
        object applicationData, CancellationToken ct, IEnumerable<KeyValuePair<string, string>>? query = null,
        IDictionary<string, string>? headers = null)
    {
        MessageId++;
        var message = MslMessage.CreateMessage(MessageId, Sender, EncryptionKey, SigningKey,
            MasterTokenJson, MasterTokenSequence, applicationData);

        var url = endpoint;
        if (query is not null)
        {
            var qs = string.Join("&", query.Select(kv =>
                Uri.EscapeDataString(kv.Key) + "=" + Uri.EscapeDataString(kv.Value)));
            if (qs.Length > 0) url += (url.Contains('?') ? "&" : "?") + qs;
        }

        using var req = new HttpRequestMessage(HttpMethod.Post, url);
        req.Content = new StringContent(message, Encoding.UTF8, "text/plain");
        if (headers is not null)
            foreach (var (k, v) in headers) req.Headers.TryAddWithoutValidation(k, v);

        using var resp = await http.SendAsync(req, ct).ConfigureAwait(false);
        var responseText = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
        if (!resp.IsSuccessStatusCode)
            throw new InvalidOperationException(
                "MSL request failed with HTTP " + (int)resp.StatusCode + ": " +
                responseText[..Math.Min(500, responseText.Length)]);
        var stripped = responseText.TrimStart();
        if (stripped.Length == 0) throw new InvalidOperationException("MSL request failed: empty response body");
        if (!stripped.StartsWith("{")) throw new InvalidOperationException(
            "MSL request failed: the server did not return concatenated MSL JSON: " +
            responseText[..Math.Min(500, responseText.Length)]);

        var parsed = MslMessage.ParseConcatenated(stripped);
        if (parsed.Count == 0) throw new InvalidOperationException("MSL response has no header");
        var header = parsed[0];
        if (header.TryGetProperty("errordata", out var ed) && ed.ValueKind == JsonValueKind.String)
        {
            var decoded = Encoding.UTF8.GetString(Convert.FromBase64String(ed.GetString() ?? ""));
            throw new InvalidOperationException("MSL response contains an error: " + decoded);
        }
        var payload = parsed.Count > 1
            ? MslMessage.DecryptPayloadChunks(parsed.Skip(1), EncryptionKey)
            : null;
        if (payload != null && payload.Length == 0) payload = null;
        return (header, payload);
    }
}

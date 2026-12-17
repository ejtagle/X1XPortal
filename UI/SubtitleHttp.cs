using System.IO.Compression;
using System.Net;
using System.Net.Sockets;
using System.Text;
using X1XPortalClient.Net;

namespace X1XPortalClient.UI;

/// <summary>
/// Subtitle download. Anonymous mode uses DoH-resolved HTTP; both variants
/// decompress gzip/zlib bodies (some CDNs ignore Accept-Encoding and send gzip).
/// </summary>
internal static class SubtitleHttp
{
	[System.Runtime.InteropServices.DllImport("kernel32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode, SetLastError = true)]
	private static extern uint GetShortPathName(string lpszLongPath, StringBuilder lpszShortPath, uint cchBuffer);
	
	public static string GetShortPath(string longPath)
	{
		try
		{
			var sb = new StringBuilder(260);
			var n = GetShortPathName(longPath, sb, (uint)sb.Capacity);
			if (n > 0 && n < sb.Capacity) return sb.ToString();
		}
		catch { }
		return longPath;
	}

    private static readonly HttpClient Http = Create();
    private static readonly HttpClient DohHttp = CreateDoh();

    private static HttpClient Create()
    {
        var handler = new HttpClientHandler
        {
            AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate | DecompressionMethods.Brotli,
            ServerCertificateCustomValidationCallback = (_, _, _, _) => true,
        };
        return new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(20) };
    }

    private static HttpClient CreateDoh()
    {
        var handler = new SocketsHttpHandler
        {
            AutomaticDecompression = DecompressionMethods.All,
            PooledConnectionLifetime = TimeSpan.FromMinutes(5),
            ConnectCallback = async (ctx, ct) =>
            {
                var host = ctx.DnsEndPoint.Host;
                var port = ctx.DnsEndPoint.Port;
                var res = await DohResolver.ResolveAsync(host, preferDoh: true, ct: ct).ConfigureAwait(false);
                var ips = res is not null && res.Value.Ips.Length > 0
                    ? res.Value.Ips
                    : await Dns.GetHostAddressesAsync(host, ct).ConfigureAwait(false);
                var ip = DohResolver.Dial(host, ips);
                var s = new Socket(ip.AddressFamily, SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
                try { await s.ConnectAsync(ip, port, ct).ConfigureAwait(false); return new NetworkStream(s, ownsSocket: true); }
                catch { s.Dispose(); throw; }
            },
        };
        handler.SslOptions.RemoteCertificateValidationCallback = (_, _, _, _) => true;
        return new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(20) };
    }

    public static string DownloadString(string url) => Http.GetStringAsync(url).GetAwaiter().GetResult();
    public static string DownloadStringDoh(string url) => DohHttp.GetStringAsync(url).GetAwaiter().GetResult();

    public static Task<string> DownloadStringAsync(string url, bool useDoh, CancellationToken ct = default) =>
        (useDoh ? DohHttp : Http).GetStringAsync(url, ct);

    /// <summary>Synchronous download + body normalization. Returns (ok, content, error).</summary>
    public static (bool Ok, string Content, string Error) DownloadSubtitleSync(string url, bool useDoh)
    {
        try
        {
            var http = useDoh ? DohHttp : Http;
            using var req = new HttpRequestMessage(HttpMethod.Get, url);
            req.Headers.TryAddWithoutValidation("User-Agent", "Ranger/4.9.4-17294ac0");
            using var resp = http.Send(req, HttpCompletionOption.ResponseContentRead);
            if (!resp.IsSuccessStatusCode)
                return (false, "", $"HTTP {(int)resp.StatusCode}");

            using var ms = new MemoryStream();
            resp.Content.ReadAsStream().CopyTo(ms);
            var bytes = ms.ToArray();
            if (bytes.Length == 0) return (false, "", "empty body");

            // Detect gzip/zlib header in the *raw* body (some CDNs send gzip despite Accept-Encoding)
            if (bytes.Length >= 2 && bytes[0] == 0x1F && bytes[1] == 0x8B)
            {
                try
                {
                    using var gz = new GZipStream(new MemoryStream(bytes), CompressionMode.Decompress);
                    using var plain = new MemoryStream();
                    gz.CopyTo(plain);
                    bytes = plain.ToArray();
                }
                catch { /* fall through and try as UTF-8 */ }
            }
            else if (bytes.Length >= 2 && bytes[0] == 0x78 && (bytes[1] == 0x01 || bytes[1] == 0x9C || bytes[1] == 0xDA))
            {
                try
                {
                    using var z = new DeflateStream(new MemoryStream(bytes), CompressionMode.Decompress);
                    using var plain = new MemoryStream();
                    z.CopyTo(plain);
                    bytes = plain.ToArray();
                }
                catch { }
            }

            // Decode UTF-8 (fallback to Latin-1 if not UTF-8)
            string content;
            try { content = new UTF8Encoding(false, true).GetString(bytes); }
            catch { content = Encoding.Latin1.GetString(bytes); }

            if (string.IsNullOrWhiteSpace(content)) return (false, "", "whitespace body");

            var trimmed = content.TrimStart();
            if (trimmed.StartsWith("<"))
                return (false, "", "HTML/XML body (auth wall or error page)");

            // Basic sanity: subtitle file should contain a timestamp marker OR "WEBVTT" OR "[Script Info]"
            var looksLikeSub =
                content.Contains("-->", StringComparison.Ordinal) ||
                content.Contains("WEBVTT", StringComparison.OrdinalIgnoreCase) ||
                content.Contains("[Script Info]", StringComparison.OrdinalIgnoreCase) ||
                content.Contains("[V4+ Styles]", StringComparison.OrdinalIgnoreCase);
            if (!looksLikeSub)
                return (false, "", "body does not look like a subtitle file");

            return (true, content, "");
        }
        catch (Exception ex)
        {
            return (false, "", ex.Message);
        }
    }
}
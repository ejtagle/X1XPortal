using System.Net;
using System.Net.Sockets;
using X1XPortalClient.Net;

namespace X1XPortalClient.UI;

/// <summary>
/// Plain HTTP GET for subtitle files and other direct CDN downloads.
/// Two variants: <see cref="DownloadString"/> uses the system resolver
/// (auth mode), <see cref="DownloadStringDoh"/> resolves via DoH (anonymous mode).
/// </summary>
internal static class SubtitleHttp
{
    private static readonly HttpClient Http = Create();
    private static readonly HttpClient DohHttp = CreateDoh();

    private static HttpClient Create()
    {
        var handler = new HttpClientHandler
        {
            AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate,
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
}
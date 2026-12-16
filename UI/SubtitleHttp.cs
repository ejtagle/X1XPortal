namespace X1XPortalClient.UI;

/// <summary>
/// Plain HTTP GET for subtitle files and other direct CDN downloads.
/// Mirrors the original client's trust-all TLS so self-signed CDN
/// certificates do not break subtitle downloads.
/// </summary>
internal static class SubtitleHttp
{
    private static readonly HttpClient Http = Create();

    private static HttpClient Create()
    {
        var handler = new HttpClientHandler
        {
            AutomaticDecompression = System.Net.DecompressionMethods.GZip | System.Net.DecompressionMethods.Deflate,
            ServerCertificateCustomValidationCallback = (_, _, _, _) => true,
        };
        return new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(20) };
    }

    public static string DownloadString(string url)
    {
        return Http.GetStringAsync(url).GetAwaiter().GetResult();
    }
}

using System.Net;

namespace X1XPortalClient.Abstractions;

/// <summary>
/// Shared HttpClient factory for content/SOCKS5 providers: SOCKS5 egress via
/// <see cref="ProxySupport.CreateClient"/>, automatic decompression, and the
/// common User-Agent / Accept-Language / timeout boilerplate every provider
/// used to duplicate. Provider-specific headers (app versions, API keys)
/// are added at the call site via <paramref name="configure"/>.
/// </summary>
public static class PortalHttp
{
    /// <summary>Desktop Chrome UA used by the public web/catalog scrapers.</summary>
    public const string ChromeUserAgent =
        "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/122.0 Safari/537.36";

    public static HttpClient CreateClient(
        ProxyConfig? proxy,
        string userAgent,
        string? acceptLanguage = null,
        double timeoutSeconds = 40,
        Action<HttpClient>? configure = null)
    {
        var h = ProxySupport.CreateClient(proxy, handler =>
            handler.AutomaticDecompression =
                DecompressionMethods.GZip | DecompressionMethods.Deflate | DecompressionMethods.Brotli);
        h.DefaultRequestHeaders.UserAgent.ParseAdd(userAgent);
        if (!string.IsNullOrEmpty(acceptLanguage))
            h.DefaultRequestHeaders.TryAddWithoutValidation("Accept-Language", acceptLanguage);
        h.Timeout = TimeSpan.FromSeconds(timeoutSeconds);
        configure?.Invoke(h);
        return h;
    }
}

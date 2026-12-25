namespace X1XPortalClient.Netflix;

/// <summary>
/// tv_otp.py pre-handshake bootstrap, step 1: the Android TV "ninja config"
/// request that seeds the session cookies (nfvdid) used by the MSL handshake.
/// GET https://androidtv.prod.cloud.netflix.com/android/ninja/config
///   ?responseFormat=json&amp;progressive=false&amp;method=get&amp;routing=redirect
///   &amp;appType=ninja&amp;mnf=NVIDIA&amp;mId=SHIELD=ANDROID=TV&amp;appVer=23083
///   &amp;appVerName=12.1.9 build 23083&amp;api=30&amp;modelgroup=NVIDIASHIELDANDROIDTV2019
///   &amp;esn=…&amp;osBoard=darcy&amp;osDevice=mdarcy&amp;osDisplay=…&amp;osFingerprint=…
///   &amp;osCpu=armeabi-v7a&amp;osProduct=mdarcy&amp;validation=ninja_6&amp;ramSizeMB=2946
///   &amp;path=['deviceConfig']&amp;path=['fpConfig']
/// (The following steps of the reference flow — AUI startup.js / healthcheck and
///  the pathEvaluator call — are not ported yet.)
/// </summary>
public static class MslTvBootstrap
{
    public const string AndroidConfigUrl = "https://androidtv.prod.cloud.netflix.com/android/ninja/config";

    public static async Task<(int Status, int Length)> FetchNfvdidAsync(HttpClient http, string esn, CancellationToken ct)
    {
        var q = new List<(string K, string V)>
        {
            ("responseFormat", "json"), ("progressive", "false"), ("method", "get"), ("routing", "redirect"),
            ("appType", "ninja"), ("mnf", "NVIDIA"), ("mId", "SHIELD=ANDROID=TV"), ("appVer", "23083"),
            ("appVerName", "12.1.9 build 23083"), ("api", "30"), ("modelgroup", "NVIDIASHIELDANDROIDTV2019"),
            ("oemmodel", ""), ("esn", esn), ("osBoard", "darcy"), ("osDevice", "mdarcy"),
            ("osDisplay", "RQ1A.210105.003.7825230_4040.2147"),
            ("osFingerprint", "NVIDIA/mdarcy/mdarcy:11/RQ1A.210105.003/7825230_4040.2147:user/release-keys"),
            ("osCpu", "armeabi-v7a"), ("osProduct", "mdarcy"), ("validation", "ninja_6"), ("ramSizeMB", "2946"),
            ("path", "['deviceConfig']"), ("path", "['fpConfig']"),
        };
        var url = AndroidConfigUrl + "?" +
                  string.Join("&", q.Select(kv => Uri.EscapeDataString(kv.K) + "=" + Uri.EscapeDataString(kv.V)));
        using var req = new HttpRequestMessage(HttpMethod.Get, url);
        req.Headers.TryAddWithoutValidation("User-Agent",
            "Dalvik/2.1.0 (Linux; U; Android 11; SHIELD Android TV Build/RQ1A.210105.003)");
        req.Headers.TryAddWithoutValidation("Accept", "*/*");
        req.Headers.TryAddWithoutValidation("X-Netflix.Client.Request.Name", "androidninjaconfig");
        req.Headers.TryAddWithoutValidation("X-Netflix.Request.Client.Context", "{\"appState\":\"foreground\"}");
        using var resp = await http.SendAsync(req, ct).ConfigureAwait(false);
        var text = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
        return ((int)resp.StatusCode, text.Length);
    }
}

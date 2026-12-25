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

    public static string AuiStartupUrl(string launchUid) =>
        "https://secure.netflix.com/us/tvui/aui/20260408_44798/release_v8/auiStartup.js" +
        "?q=source_type%3D2%26launchUID%3D" + launchUid + "&dw=1280&dh=720&dar=16_9&reg=false&noMemberTarget=true";

    /// <summary>tv_otp.py pre-mint pathEvaluator call (after config/AUI/healthcheck):
    /// GET https://api-global.netflix.com/aui/pathEvaluator/tv/latest?… with the TV
    /// params below and X-Netflix.Request.Routing (auinqtv pathEvaluator).</summary>
    public static async Task<(int Status, int Length)> PathEvaluatorAsync(HttpClient http, string esn,
        string launchUid, CancellationToken ct)
    {
        const string appVersion = "UI-release-20260408_44798-gibbon-r100-aui-nrdjs=v3.12.55";
        var p = new List<(string K, string V)>
        {
            ("ab_ui_ver", "darwin"), ("application_name", "htmltvui"), ("application_v", appVersion),
            ("dh", "720"), ("dw", "1280"), ("falcor_server", "0.1.0"), ("materialize", "true"),
            ("mdxlib_version", "2025.2.3.0"), ("nrdapp_version", "2025.2.3.0"), ("nrdlib_version", "2025.2.3.0"),
            ("nrdp", "true"), ("revision", "latest"), ("sdk_version", "2025.2.3.0"),
            ("sw_version", "12.1.9-23083 R 2025.2 android-30-JPLAYER2 ninja_6==NVIDIA/mdarcy/mdarcy:11/RQ1A.210105.003/7825230_4040.2147:user/release-keys"),
            ("tag", "latest"), ("ui_sem_ver", "44798.0.0"), ("webapiConfigAppName", "htmltvui"), ("withSize", "true"),
            ("availableLocales", "zh,ta,ml,ko,te,gu,zh,kn,ur,ja"), ("deviceLocale", "en-CA"),
            ("deviceModel", "NVIDIA_SHIELD Android TV"), ("deviceName", "SHIELD"),
            ("deviceTypeOverride", "NFANDROID2-PRV-NVIDIASHIELDANDROIDTV2019"), ("esn", esn),
            ("hasGooglePlayServiceOnTenfoot", "true"), ("isSuspendedMode", "false"),
            ("netflixClientPlatform", "tenfootMDS"), ("nglVersion", "NGL_3"), ("resolution", "720p"),
            ("secureVLV", "true"),
            ("suppScripts", "Hant,Tibt,Thai,Taml,Sinh,Orya,Mlym,Laoo,Armn,Geor,Kore,Telu,Beng,*,Hebr,Cyrl,Gujr,Hans,Deva,Guru,Cans,Ethi,Cher,Mymr,Knda,Grek,Latn,Arab,Jpan"),
            ("swVersion", "UI-release-20260408_44798-gibbon-sapphire-darwinql"), ("ui_trace_tag", "aui-ql"),
            ("inAppSwVersion", appVersion),
            ("path", "[\"aui\",[\"appconfig\",\"partnerData\",\"requestContext\",\"userContext\"]]"),
            ("path", "[\"aui\",\"truths\",[\"project.bao.ui.enabled\",\"tvui.aui.bugsnag.enabled\",\"tvui.aui.clcs.enabled\",\"tvui.aui.improvedPollingModeMismatchCheck.enabled\",\"tvui.aui.partner.bundle.server.driven.tou.enabled\",\"tvui.aui.partner.fullHd.enabled\",\"tvui.aui.preApp.enabled\",\"tvui.aui.showDeviceSupportMenu.enabled\",\"tvui.aui.speech.enabled\",\"tvui.aui.welcomeContentLandingPointer.enabled\",\"tvui.gibbon.aui.enableRouteTransition.enabled\",\"tvui.gibbon.aui.fetchAllTranslationsWithGql\",\"tvui.gibbon.aui.fetchAllTranslationsWithGqlVerboseLogging\",\"tvui.gibbon.aui.flushFontsOnStartup\",\"tvui.gibbon.aui.useNetflixSans\"]]"),
            ("json", "true"), ("method", "get"), ("seed", "0.7002274648406179"),
        };
        var url = "https://api-global.netflix.com/aui/pathEvaluator/tv/latest?" +
                  string.Join("&", p.Select(kv => Uri.EscapeDataString(kv.K) + "=" + Uri.EscapeDataString(kv.V)));
        using var req = new HttpRequestMessage(HttpMethod.Get, url);
        req.Headers.TryAddWithoutValidation("User-Agent", MslTvHandshake.DefaultUserAgent);
        req.Headers.TryAddWithoutValidation("Accept", "*/*");
        req.Headers.TryAddWithoutValidation("Accept-Encoding", "deflate,gzip");
        req.Headers.TryAddWithoutValidation("x-netflix.context.sdk-version", "2025.2.3.0");
        req.Headers.TryAddWithoutValidation("X-Netflix.request.id", Guid.NewGuid().ToString("N").ToUpperInvariant());
        req.Headers.TryAddWithoutValidation("X-Netflix.Request.Client.Context",
            "{\"canvas\":\"OTHER\",\"feature\":\"OTHER\",\"appView\":\"appLoading\",\"appstate\":\"foreground\",\"reason\":\"unknown\"}");
        req.Headers.TryAddWithoutValidation("X-Gibbon-Cache-Control", "no-cache");
        req.Headers.TryAddWithoutValidation("X-Netflix.request.expiry.timeout", "20000");
        req.Headers.TryAddWithoutValidation("X-Netflix.Client.Request.Name", "ui/falcorUnclassified");
        req.Headers.TryAddWithoutValidation("X-Netflix.Request.Routing",
            "{\"control_tag\":\"auinqtv\",\"path\":\"/nq/aui/endpoint/%5E1.0.0-tv/pathEvaluator\"}");
        req.Headers.TryAddWithoutValidation("x-netflix.client.last-interacted-days", "0");
        req.Headers.TryAddWithoutValidation("X-Netflix.Request.NonJson.Headers", "true");
        req.Headers.TryAddWithoutValidation("x-netflix.client.netjs.version", "3.0.5");
        req.Headers.TryAddWithoutValidation("X-Netflix.request.attempt", "1");
        req.Headers.TryAddWithoutValidation("Referer", AuiStartupUrl(launchUid));
        using var resp = await http.SendAsync(req, ct).ConfigureAwait(false);
        var text = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
        return ((int)resp.StatusCode, text.Length);
    }
}

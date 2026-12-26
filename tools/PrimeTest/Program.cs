// PrimeTest — live smoke test for PrimeVideoProvider (Search + GetContent).
//   dotnet run --project tools\PrimeTest -c Release [query]
//   dotnet run --project tools\PrimeTest -c Release --fixtures   (offline parser tests)
using System.Text.Json;
using System.Text.Json.Nodes;
using X1XPortalClient.PrimeVideo;

if (args.Length > 0 && args[0] == "--fixtures")
{
    int failures = 0;
    void Check(string name, bool ok, string detail = "")
    {
        Console.WriteLine($"{(ok ? "PASS" : "FAIL")} {name} {detail}");
        if (!ok) failures++;
    }
    JsonElement Parse(string json) => JsonDocument.Parse(json).RootElement;

    // Profile selection: default wins over first.
    Check("ParseProfileId default", PrimePlaybackClient.ParseProfileId(Parse(
        """{"resource":{"profiles":[{"profileId":"p1","isDefaultProfile":false},{"profileId":"p2","isDefaultProfile":true}]}}""")) == "p2");
    Check("ParseProfileId fallback first", PrimePlaybackClient.ParseProfileId(Parse(
        """{"resource":{"profiles":[{"profileId":"p1"}]}}""")) == "p1");
    Check("ParseProfileId missing", PrimePlaybackClient.ParseProfileId(Parse("""{"resource":{}}""")) is null);

    // Actor token.
    Check("ParseActorToken", PrimePlaybackClient.ParseActorToken(Parse(
        """{"device_tokens":[{"actor_access_token":{"token":"AT-123"}}]}""")) == "AT-123");
    Check("ParseActorToken empty", PrimePlaybackClient.ParseActorToken(Parse("""{"device_tokens":[]}""")) is null);

    // Envelope extraction.
    Check("ExtractPlaybackEnvelope", PrimePlaybackClient.ExtractPlaybackEnvelope(Parse(
        """{"resource":{"actions":[{"metadata":{"playbackExperienceMetadata":{"playbackEnvelope":"ENV1"}}},{"metadata":{}}]}}""")) == "ENV1");
    Check("ExtractPlaybackEnvelope none", PrimePlaybackClient.ExtractPlaybackEnvelope(Parse("""{"resource":{"actions":[]}}""")) is null);

    // UrlSets parsing.
    var (sets, protocol) = PrimePlaybackClient.ParseUrlSets(Parse(
        """{"vodPlaybackUrls":{"result":{"playbackUrls":{"urlMetadata":{"streamingProtocol":"DASH"},"urlSets":[{"cdn":"aws","url":"https://cdn.example/m.mpd","consumptionId":"c1"},{"url":"https://cdn2.example/m.mpd"}]}}}}"""));
    Check("ParseUrlSets count", sets.Count == 2, $"count={sets.Count}");
    Check("ParseUrlSets first", sets.Count > 0 && sets[0].Url == "https://cdn.example/m.mpd" && sets[0].Cdn == "aws" && sets[0].ConsumptionId == "c1");
    Check("ParseUrlSets protocol", protocol == "DASH");
    Check("ParseUrlSets error shape", PrimePlaybackClient.ParseUrlSets(Parse("""{"globalError":{"code":"Invalid"}}""")).UrlSets.Count == 0);

    // License parse.
    Check("ParseLicense", PrimePlaybackClient.ParseLicense(Parse("""{"widevineLicense":"QUJD"}""")) == "QUJD");

    // Manifest payload shape.
    var payload = PrimePlaybackClient.BuildManifestPayload("TITLE1", "ENV-XYZ", quality: "UHD", hdr: "Hdr10");
    Check("payload globalParameters.envelope", payload["globalParameters"]?["playbackEnvelope"]?.GetValue<string>() == "ENV-XYZ");
    Check("payload family AndroidPlayer", payload["globalParameters"]?["deviceCapabilityFamily"]?.GetValue<string>() == "AndroidPlayer");
    var vod = payload["vodPlaybackUrlsRequest"]?["device"];
    Check("payload maxVideoResolution UHD", vod?["maxVideoResolution"]?.GetValue<string>() == "2160p");
    Check("payload DASH Widevine DualKey", vod?["streamingTechnologies"]?["DASH"]?["drmType"]?.GetValue<string>() == "Widevine" &&
        vod?["streamingTechnologies"]?["DASH"]?["drmKeyScheme"]?.GetValue<string>() == "DualKey");
    Check("payload HDR format", vod?["streamingTechnologies"]?["DASH"]?["dynamicRangeFormats"]?[0]?.GetValue<string>() == "Hdr10");
    Check("payload titleId", payload["vodPlaybackUrlsRequest"]?["playbackSettingsRequest"]?["titleId"]?.GetValue<string>() == "TITLE1");
    Check("payload HD caps 1080p", PrimePlaybackClient.BuildManifestPayload("T", "E", quality: "HD")["vodPlaybackUrlsRequest"]?["device"]?["maxVideoResolution"]?.GetValue<string>() == "1080p");

    // Actor token request + license payload.
    var tokenReq = PrimePlaybackClient.BuildActorTokenRequest("prof-1", "A2SNKIF736WF4T", "REFRESH");
    Check("actor request", tokenReq["actor_id"]?.GetValue<string>() == "prof-1" &&
        tokenReq["requested_token_type"]?.GetValue<string>() == "actor_access_token" &&
        tokenReq["source_device_tokens"]?[0]?["account_refresh_token"]?["token"]?.GetValue<string>() == "REFRESH");
    var lic = PrimePlaybackClient.BuildLicensePayload("ENV", "Q0hBTExFTkc=", keyId: "aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee");
    Check("license payload", lic["deviceCapabilityFamily"]?.GetValue<string>() == "LivingRoomPlayer" &&
        lic["packagingFormat"]?.GetValue<string>() == "MPEG_DASH" &&
        lic["keyId"]?.GetValue<string>() == "AAAAAAAA-BBBB-CCCC-DDDD-EEEEEEEEEEEE");

    Console.WriteLine(failures == 0 ? "\nALL FIXTURE CHECKS PASSED" : $"\n{failures} CHECK(S) FAILED");
    return failures == 0 ? 0 : 1;
}

var query = args.Length > 0 ? args[0] : "reacher";
using var provider = new PrimeVideoProvider();
if (args.Length > 0 && args[0] == "--recommended")
{
    var recSw = System.Diagnostics.Stopwatch.StartNew();
    var rec = await provider.GetRecommendedAsync(CancellationToken.None);
    recSw.Stop();
    Console.WriteLine($"GetRecommendedAsync -> {rec.Count} hits in {recSw.Elapsed.TotalSeconds:F1}s");
    foreach (var h in rec.Take(12))
        Console.WriteLine($"  {h.ItemId} | {h.Title} | {h.ExtraText ?? "-"} | thumb={(!string.IsNullOrEmpty(h.ThumbnailUrl))}");
    return 0;
}

var sw = System.Diagnostics.Stopwatch.StartNew();
var hits = await provider.SearchAsync(query, CancellationToken.None);
sw.Stop();
Console.WriteLine($"SearchAsync(\"{query}\") -> {hits.Count} hits in {sw.Elapsed.TotalSeconds:F1}s");
foreach (var h in hits.Take(8))
    Console.WriteLine($"  {h.ItemId} | {h.Title} | {h.DurationText ?? "-"} | {h.ExtraText ?? "-"} | thumb={(!string.IsNullOrEmpty(h.ThumbnailUrl))}");

foreach (var h in hits.Take(2))
{
    var d = await provider.GetContentAsync(h.ItemId, CancellationToken.None);
    Console.WriteLine($"\nGetContentAsync({h.ItemId}) -> " +
        (d is null ? "null"
            : $"{d.Title} len={d.LengthSeconds}s author={d.Author ?? "-"} desc={(d.Description ?? "-")[..Math.Min(80, (d.Description ?? "-").Length)]}"));
}

return 0;

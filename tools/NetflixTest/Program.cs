// NetflixTest — live smoke test for NetflixProvider (Tudum feed + details).
//   dotnet run --project tools\NetflixTest -c Release [query]
//   dotnet run --project tools\NetflixTest -c Release --msl   (RSA handshake probe)
using System.Security.Cryptography;
using System.Text;
using X1XPortalClient.Netflix;

if (args.Length > 0 && args[0] == "--msl")
{
    // ESN in tv_otp format: NFANDROID2-...-{sid}-{64 random alphanumerics}
    var sid = Convert.ToHexString(RandomNumberGenerator.GetBytes(8)).ToLowerInvariant();
    var suffixChars = "ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789";
    var suffix = string.Concat(Enumerable.Range(0, 64).Select(_ => suffixChars[RandomNumberGenerator.GetInt32(suffixChars.Length)]));
    var esn = $"NFANDROID2-PRV-NVIDIASHIELDANDROIDTV2019-NVIDISHIELD=ANDROID=TV-{sid}-{suffix}";
    Console.WriteLine($"ESN: {esn}");
    var handler = new HttpClientHandler
    {
        CookieContainer = new System.Net.CookieContainer(),
        ServerCertificateCustomValidationCallback = HttpClientHandler.DangerousAcceptAnyServerCertificateValidator,
    };
    using var http = new HttpClient(handler);
    http.Timeout = TimeSpan.FromSeconds(40);
    var (cfgStatus, cfgLen) = await MslTvBootstrap.FetchNfvdidAsync(http, esn, CancellationToken.None);
    Console.WriteLine($"config fetch: HTTP {cfgStatus} len={cfgLen} cookies={handler.CookieContainer.GetCookieHeader(new Uri("https://nrdp25.prod.ftl.netflix.com"))}");
    try
    {
        var keys = await MslTvHandshake.RsaHandshakeAsync(http, esn, CancellationToken.None);
        Console.WriteLine($"HANDSHAKE OK: encryptionKey={keys.EncryptionKey.Length}B signingKey={keys.SigningKey.Length}B seq={keys.MasterTokenSequence}");
        Console.WriteLine($"masterToken: {keys.MasterTokenJson[..Math.Min(200, keys.MasterTokenJson.Length)]}");
    }
    catch (Exception ex)
    {
        Console.WriteLine($"HANDSHAKE FAILED: {ex.Message}");
    }
    return 0;
}

using var provider = new NetflixProvider();

if (args.Length > 0 && args[0] == "--cold")
{
    // GetContentAsync before any feed fetch: must self-heal via the feed.
    var d = await provider.GetContentAsync("81749470", CancellationToken.None);
    Console.WriteLine($"cold GetContentAsync(81749470) -> " +
        (d is null ? "null" : $"{d.Title} len={d.LengthSeconds}s desc={(d.Description ?? "-")[..Math.Min(80, (d.Description ?? "-").Length)]}"));
    return 0;
}

var sw = System.Diagnostics.Stopwatch.StartNew();
var hits = await provider.GetRecommendedAsync(CancellationToken.None);
sw.Stop();
Console.WriteLine($"GetRecommendedAsync -> {hits.Count} hits in {sw.Elapsed.TotalSeconds:F1}s");
foreach (var h in hits.Take(10))
    Console.WriteLine($"  {h.ItemId} | {h.Title} | {h.DurationText ?? "-"} | {h.ExtraText ?? "-"} | thumb={(!string.IsNullOrEmpty(h.ThumbnailUrl))}");

foreach (var h in hits.Take(2))
{
    var d = await provider.GetContentAsync(h.ItemId, CancellationToken.None);
    Console.WriteLine($"\nGetContentAsync({h.ItemId}) -> " +
        (d is null ? "null"
            : $"{d.Title} len={d.LengthSeconds}s desc={(d.Description ?? "-")[..Math.Min(80, (d.Description ?? "-").Length)]}"));
}

if (args.Length > 0)
{
    var found = await provider.SearchAsync(args[0], CancellationToken.None);
    Console.WriteLine($"\nSearchAsync(\"{args[0]}\") -> {found.Count} hits");
    foreach (var h in found.Take(5))
        Console.WriteLine($"  {h.ItemId} | {h.Title} | {h.DurationText ?? "-"} | {h.ExtraText ?? "-"}");
}

return 0;

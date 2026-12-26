// NetflixTest — live smoke test for NetflixProvider (Tudum feed + details).
//   dotnet run --project tools\NetflixTest -c Release [query]
using X1XPortalClient.Netflix;

using var provider = new NetflixProvider();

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

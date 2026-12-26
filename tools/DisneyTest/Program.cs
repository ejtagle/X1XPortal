// DisneyTest — live smoke test for DisneyPlusProvider (Search + GetContent).
//   dotnet run --project tools\DisneyTest -c Release [query]
using X1XPortalClient.DisneyPlus;

var query = args.Length > 0 ? args[0] : "moana";
using var provider = new DisneyPlusProvider();

var sw = System.Diagnostics.Stopwatch.StartNew();
var hits = await provider.SearchAsync(query, CancellationToken.None);
sw.Stop();
Console.WriteLine($"SearchAsync(\"{query}\") -> {hits.Count} hits in {sw.Elapsed.TotalSeconds:F1}s");
foreach (var h in hits.Take(10))
    Console.WriteLine($"  {h.ItemId} | {h.Title} | {h.DurationText ?? "-"} | {h.ExtraText ?? "-"} | thumb={(!string.IsNullOrEmpty(h.ThumbnailUrl))}");

if (hits.Count > 0)
{
    var first = hits[0];
    var details = await provider.GetContentAsync(first.ItemId, CancellationToken.None);
    Console.WriteLine($"\nGetContentAsync({first.ItemId}) -> " +
        (details is null ? "null"
            : $"{details.Title} len={details.LengthSeconds}s live={details.IsLive} desc={(details.Description ?? "-").Length > 0}"));
    var seriesHit = hits.FirstOrDefault(h => (h.ExtraText ?? "").Contains("Series", StringComparison.OrdinalIgnoreCase));
    if (seriesHit is not null)
    {
        var sd = await provider.GetContentAsync(seriesHit.ItemId, CancellationToken.None);
        Console.WriteLine($"GetContentAsync(series {seriesHit.ItemId}) -> " +
            (sd is null ? "null" : $"{sd.Title} len={sd.LengthSeconds}s"));
    }
}

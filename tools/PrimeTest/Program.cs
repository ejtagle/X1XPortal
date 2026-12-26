// PrimeTest — live smoke test for PrimeVideoProvider (Search + GetContent).
//   dotnet run --project tools\PrimeTest -c Release [query]
using X1XPortalClient.PrimeVideo;

var query = args.Length > 0 ? args[0] : "reacher";
using var provider = new PrimeVideoProvider();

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

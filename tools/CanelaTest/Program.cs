// CanelaTest — live smoke test for the Canela TV IPTV providers (EPG + Live channels).
//   dotnet run --project tools\CanelaTest -c Release
// Canela uses an anonymous login chain (no account): platform token -> guest QPAT ->
// device JWT -> playback auth. The EPG feed (data-store-cdn /content/epg) and the live
// channel list are public, so this verifies the EPG/LiveTV part of the portal goal
// without credentials.
using X1XPortalClient.Abstractions;
using X1XPortalClient.CanelaTV;

int failures = 0;
void Check(string name, bool ok, string detail = "")
{
    Console.WriteLine($"{(ok ? "PASS" : "FAIL")} {name} {detail}");
    if (!ok) failures++;
}

// --- Live channels ---
using (var live = new CanelaLiveProvider())
{
    var sw = System.Diagnostics.Stopwatch.StartNew();
    IReadOnlyList<ProviderLiveChannel> channels;
    try { channels = await live.GetChannelsAsync(CancellationToken.None); }
    catch (Exception ex) { channels = Array.Empty<ProviderLiveChannel>(); Console.WriteLine("live threw: " + ex.Message); }
    sw.Stop();
    Check("live channel count > 0", channels.Count > 0, $"count={channels.Count} in {sw.ElapsedMilliseconds}ms");
    int withUrl = 0;
    foreach (var c in channels) if (!string.IsNullOrWhiteSpace(c.DirectUrl)) withUrl++;
    Check("live channels have DirectUrl", withUrl > 0, $"withUrl={withUrl}/{channels.Count}");
    for (int i = 0; i < Math.Min(5, channels.Count); i++)
    {
        var c = channels[i];
        Console.WriteLine($"  [{c.ChannelCode}] {c.Name} | cat={c.Category} | q={c.Quality} | src={c.Source} | url={(c.DirectUrl ?? "").Substring(0, Math.Min(60, (c.DirectUrl ?? "").Length))}");
    }
}

// --- EPG guide ---
using (var epg = new CanelaEpgProvider())
{
    var sw = System.Diagnostics.Stopwatch.StartNew();
    IReadOnlyList<ProviderEpgChannel> guide;
    try { guide = await epg.GetGuideAsync(CancellationToken.None); }
    catch (Exception ex) { guide = Array.Empty<ProviderEpgChannel>(); Console.WriteLine("epg threw: " + ex.Message); }
    sw.Stop();
    Check("epg channel count > 0", guide.Count > 0, $"count={guide.Count} in {sw.ElapsedMilliseconds}ms");
    int withPrograms = 0;
    foreach (var ch in guide) if (ch.Programs.Count > 0) withPrograms++;
    Check("epg channels have programs", withPrograms > 0, $"withPrograms={withPrograms}/{guide.Count}");
    for (int i = 0; i < Math.Min(3, guide.Count); i++)
    {
        var ch = guide[i];
        Console.WriteLine($"  EPG [{ch.ChannelCode}] {ch.Name}: {ch.Programs.Count} programs");
        for (int p = 0; p < Math.Min(2, ch.Programs.Count); p++)
        {
            var pr = ch.Programs[p];
            Console.WriteLine($"      {pr.Start:HH:mm}-{pr.End:HH:mm} {pr.Title}");
        }
    }
}

Console.WriteLine(failures == 0 ? "ALL CHECKS PASSED" : $"{failures} CHECK(S) FAILED");
return failures == 0 ? 0 : 1;

using System.Diagnostics;
using System.IO.Pipes;
using System.Net.Sockets;
using System.Text.Json;

namespace X1XPortalClient.Abstractions;

/// <summary>
/// Ad / sponsor skipping for the external players (mpv or VLC) — the same
/// approach SmartTube uses with its SponsorBlock controller, ported to a
/// Windows side-process:
///   - mpv  : --input-ipc-server named pipe → poll time-pos, seek past segments,
///   - VLC  : --rc-host TCP → poll get_time, send relative seeks,
/// and the skip segments decide the seek targets. Best effort — never disturbs
/// playback. Provider-agnostic: any provider can hand over its skip markers.
/// </summary>
public static class SkipController
{
    public static void Start(Process? player, bool isMpv, string? pipeName, int vlcRcPort,
                            IReadOnlyList<ProviderSkipSegment> segments, bool skipAll)
    {
        if (player is null || player.HasExited) return;
        _ = Task.Run(async () =>
        {
            try
            {
                var segs = Filter(segments, skipAll);
                if (segs.Count == 0) return;
                if (isMpv && pipeName is not null)
                    await RunMpvAsync(player, pipeName, segs).ConfigureAwait(false);
                else if (!isMpv && vlcRcPort > 0)
                    await RunVlcAsync(vlcRcPort, segs).ConfigureAwait(false);
            }
            catch { /* best effort — never disturb playback */ }
        });
    }

    /// <summary>Categories to skip by default (SmartTube's defaults, plus selfpromo/interaction).</summary>
    private static readonly HashSet<string> DefaultSkipCategories = new(StringComparer.OrdinalIgnoreCase)
    {
        "sponsor", "selfpromo", "interaction",
    };

    private static List<ProviderSkipSegment> Filter(IReadOnlyList<ProviderSkipSegment> segments, bool skipAll) =>
        segments.Where(s => skipAll || DefaultSkipCategories.Contains(s.Category)).ToList();

    // ── mpv ──

    private static async Task RunMpvAsync(Process player, string pipeName, List<ProviderSkipSegment> segs)
    {
        while (!player.HasExited)
        {
            try
            {
                using var pipe = new NamedPipeClientStream(".", pipeName, PipeDirection.InOut);
                await pipe.ConnectAsync(1000).ConfigureAwait(false);
                using var io = new StreamWriter(pipe) { AutoFlush = true };
                using var reader = new StreamReader(pipe);

                var pos = await MpvTimeAsync(io, reader).ConfigureAwait(false);
                if (pos is { } t)
                {
                    var seg = segs.FirstOrDefault(s => t >= s.Start - 1.0 && t < s.End - 0.5);
                    if (seg is not null)
                    {
                        await io.WriteLineAsync("{\"command\":[\"seek\"," +
                                                seg.End.ToString(System.Globalization.CultureInfo.InvariantCulture) +
                                                ",absolute]}").ConfigureAwait(false);
                        await Task.Delay(1500).ConfigureAwait(false);   // let the seek settle
                        continue;
                    }
                }
            }
            catch { /* pipe busy or closing */ }
            await Task.Delay(1000).ConfigureAwait(false);
        }
    }

    private static async Task<double?> MpvTimeAsync(StreamWriter io, StreamReader reader)
    {
        await io.WriteLineAsync("{\"command\":[\"get_property\",\"time-pos\"]}").ConfigureAwait(false);
        using var cts = new CancellationTokenSource(1500);
        try
        {
            var line = await reader.ReadLineAsync(cts.Token).ConfigureAwait(false);
            if (line is null) return null;
            using var doc = JsonDocument.Parse(line);
            if (doc.RootElement.TryGetProperty("error", out var e) && e.GetString() == "success" &&
                doc.RootElement.TryGetProperty("data", out var d) && d.ValueKind == JsonValueKind.Number)
                return d.GetDouble();
        }
        catch { }
        return null;
    }

    // ── VLC ──

    private static async Task RunVlcAsync(int port, List<ProviderSkipSegment> segs)
    {
        while (true)
        {
            try
            {
                using var tcp = new TcpClient();
                await tcp.ConnectAsync("127.0.0.1", port).ConfigureAwait(false);
                using var stream = tcp.GetStream();
                using var writer = new StreamWriter(stream) { AutoFlush = true };
                using var reader = new StreamReader(stream);

                var pos = await VlcTimeAsync(writer, reader).ConfigureAwait(false);
                if (pos is { } t)
                {
                    var seg = segs.FirstOrDefault(s => t >= s.Start - 1.0 && t < s.End - 0.5);
                    if (seg is not null)
                    {
                        var delta = seg.End - t;
                        await writer.WriteLineAsync("seek " +
                            delta.ToString("0.##", System.Globalization.CultureInfo.InvariantCulture)).ConfigureAwait(false);
                        await Task.Delay(1500).ConfigureAwait(false);
                        continue;
                    }
                }
            }
            catch { break; }   // VLC closed the rc host → playback ended
            await Task.Delay(1000).ConfigureAwait(false);
        }
    }

    private static async Task<double?> VlcTimeAsync(StreamWriter writer, StreamReader reader)
    {
        try
        {
            await writer.WriteLineAsync("get_time").ConfigureAwait(false);
            using var cts = new CancellationTokenSource(1500);
            var line = await reader.ReadLineAsync(cts.Token).ConfigureAwait(false);
            if (line is not null && double.TryParse(line.Trim(), System.Globalization.NumberStyles.Float,
                    System.Globalization.CultureInfo.InvariantCulture, out var t))
                return t;
        }
        catch { }
        return null;
    }
}
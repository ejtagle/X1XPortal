using X1XPortalClient.Abstractions;

namespace X1XPortalClient.YouTube;

/// <summary>One selectable quality option for a YouTube video.</summary>
public sealed record YtQualityOption(
    string Label,
    int Height,                  // video height (0 = unknown)
    long Bitrate,
    string? MuxedUrl,            // legacy format with both video+audio (plays alone)
    string? VideoUrl,            // adaptive video-only stream (paired with an audio stream)
    string? AudioUrl,            // matching adaptive audio stream
    string? HlsUrl,              // HLS manifest (player handles muxing)
    int SabrVideoItag = 0,       // SABR: video itag to request (0 = not SABR)
    int SabrAudioItag = 0,       // SABR: audio itag to request (0 = not SABR)
    long SabrAudioBitrate = 0)   // SABR: audio bitrate hint
{
    public override string ToString() => Label;
}

/// <summary>One selectable audio track (original mix or a dub).</summary>
public sealed record YtAudioOption(string Label, string? TrackId, bool IsDefault, string? AudioUrl);

/// <summary>One selectable subtitle track (baseUrl already transformed to VTT).</summary>
public sealed record YtSubtitleOption(string Label, YtCaption Caption);

/// <summary>
/// What to hand the player for one YouTube video: one primary URL (muxed format or
/// HLS manifest) plus an optional second audio URL (adaptive video+dub pairing).
/// VLC/mpv receive both as arguments; no dedicated YouTube player is involved.
/// </summary>
public sealed record YouTubePlaybackPlan(
    string PrimaryUrl,
    string? SecondaryUrl,
    string Label,
    IReadOnlyList<SbSegment> SponsorSegments,
    string? DownloadedSubtitlePath);

/// <summary>
/// Chooses the best playable rendition for a YouTube video, in the same spirit as
/// the portal's quality/audio/subtitle combos. Stream URLs come straight from the
/// innertube player response — the same plain-url approach SmartTube's
/// MediaServiceCore uses when no signature/PO token is available.
/// </summary>
public static class YouTubePlaybackResolver
{
    /// <summary>Quality combo items: muxed formats first (highest quality), then the
    /// HLS manifest. Adaptive-only renditions are added only when nothing better exists.</summary>
    public static List<YtQualityOption> BuildQualityOptions(YouTubeVideoInfo info)
    {
        var options = new List<YtQualityOption>();

        // 1. muxed legacy formats (video+audio in one stream) — play with a single URL.
        //    Only used when there are no adaptive plain-url renditions: some clients
        //    (e.g. ANDROID_VR) serve muxed formats whose signature is enforced (403),
        //    while their adaptive streams play fine — muxed must not mask those.
        var hasAdaptivePlain = info.AdaptiveFormats.Any(f => f.IsVideo && !string.IsNullOrEmpty(f.Url));
        var muxed = info.Formats.Where(f => f.IsVideo && !string.IsNullOrEmpty(f.Url))
            .OrderByDescending(f => f.Height).ThenByDescending(f => f.Bitrate)
            .GroupBy(f => f.Height)
            .Select(g => g.OrderByDescending(f => f.Bitrate).First())
            .ToList();
        if (!hasAdaptivePlain)
            foreach (var f in muxed)
                options.Add(new YtQualityOption(
                    $"Q{(f.Height > 0 ? $"{f.Height}p" : "?")} · muxed · {FormatBitrate(f.Bitrate)}",
                    f.Height, f.Bitrate, f.Url, null, null, null));

        // 2. adaptive video renditions with their own stream URLs (paired with the
        //    lowest-bitrate adaptive audio — VISIONOS-style anonymous responses are
        //    adaptive-only). Grouped by height, best bitrate first.
        if (options.Count == 0)
        {
            var bestAudio = info.AdaptiveFormats
                .Where(f => f.IsAudio && !string.IsNullOrEmpty(f.Url))
                .OrderBy(f => f.Bitrate)
                .FirstOrDefault();
            foreach (var vf in info.AdaptiveFormats
                         .Where(f => f.IsVideo && !string.IsNullOrEmpty(f.Url))
                         .OrderByDescending(f => f.Height).ThenByDescending(f => f.Bitrate)
                         .GroupBy(f => f.Height)
                         .Select(g => g.OrderByDescending(f => f.Bitrate).First()))
            {
                options.Add(new YtQualityOption(
                    $"Q{(vf.Height > 0 ? $"{vf.Height}p" : "?")} · adaptive · {FormatBitrate(vf.Bitrate)}",
                    vf.Height, vf.Bitrate, null, vf.Url, bestAudio?.Url, null));
            }
        }

        // 3. HLS manifest (muxed by YouTube, up to 1080p/4k depending on the video).
        if (!string.IsNullOrWhiteSpace(info.HlsManifestUrl))
            options.Add(new YtQualityOption("HLS manifest · adaptive quality", 0, 0, null, null, null, info.HlsManifestUrl));

        // 4. adaptive video (+ separate audio) — only when there is nothing else.
        if (options.Count == 0)
        {
            var bestVideo = info.AdaptiveFormats
                .Where(f => f.IsVideo && !string.IsNullOrEmpty(f.Url))
                .OrderByDescending(f => f.Height).ThenByDescending(f => f.Bitrate)
                .FirstOrDefault();
            var bestAudio = info.AdaptiveFormats
                .Where(f => f.IsAudio && !string.IsNullOrEmpty(f.Url))
                .OrderBy(f => f.Bitrate)
                .FirstOrDefault();
            if (bestVideo is not null)
                options.Add(new YtQualityOption(
                    $"Q{(bestVideo.Height > 0 ? $"{bestVideo.Height}p" : "?")} · adaptive · {FormatBitrate(bestVideo.Bitrate)}",
                    bestVideo.Height, bestVideo.Bitrate, null, bestVideo.Url, bestAudio?.Url, null));
        }

        // 5. SABR renditions (server-side ABR via the SABR streamer): video+audio
        //    itag pairs. Used when no plain URL or manifest exists (ANDROID/IOS
        //    anonymous responses are mostly SABR-only).
        if (info.HasSabr && options.Count == 0)
        {
            foreach (var vf in info.AdaptiveFormats
                         .Where(f => f.IsVideo)
                         .OrderByDescending(f => f.Height).ThenByDescending(f => f.Bitrate)
                         .GroupBy(f => f.Height)
                         .Select(g => g.OrderByDescending(f => f.Bitrate).First())
                         .Take(6))
            {
                var audio = info.AdaptiveFormats
                    .Where(f => f.IsAudio)
                    .OrderBy(f => f.Bitrate)
                    .FirstOrDefault();
                if (int.TryParse(vf.Itag, out var vItag) && audio is not null && int.TryParse(audio.Itag, out var aItag))
                {
                    options.Add(new YtQualityOption(
                        $"Q{(vf.Height > 0 ? $"{vf.Height}p" : "?")} · SABR · {FormatBitrate(vf.Bitrate)}",
                        vf.Height, vf.Bitrate, null, null, null, null,
                        vItag, aItag, audio.Bitrate));
                }
            }
        }

        return options;
    }

    /// <summary>Audio tracks: the original mix plus dubbing tracks that actually have a stream.</summary>
    public static List<YtAudioOption> BuildAudioOptions(YouTubeVideoInfo info)
    {
        var result = new List<YtAudioOption>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        var defaultTrack = info.AdaptiveFormats.FirstOrDefault(f => f.IsAudio && f.IsDefaultAudio && !string.IsNullOrEmpty(f.Url));
        result.Add(new YtAudioOption("Original audio", null, true, defaultTrack?.Url));

        foreach (var trackId in info.AdaptiveFormats
                     .Where(f => f.IsAudio && !string.IsNullOrEmpty(f.AudioTrackId) && !string.IsNullOrEmpty(f.Url))
                     .Select(f => f.AudioTrackId!)
                     .Distinct(StringComparer.OrdinalIgnoreCase))
        {
            if (!seen.Add(trackId)) continue;
            var sample = info.AdaptiveFormats.First(f => f.AudioTrackId == trackId && !string.IsNullOrEmpty(f.Url));
            var name = sample.AudioTrackName ?? trackId;
            result.Add(new YtAudioOption($"Dub: {name}", trackId, false, sample.Url));
        }
        return result;
    }

    /// <summary>Subtitle combo items (originals + translations YouTube lists).</summary>
    public static List<YtSubtitleOption> BuildSubtitleOptions(YouTubeVideoInfo info)
    {
        var result = new List<YtSubtitleOption>();
        foreach (var c in info.Captions)
        {
            var name = c.IsAutoGenerated ? $"{c.Name} (auto)" : c.Name;
            result.Add(new YtSubtitleOption(name, c));
        }
        return result;
    }

    /// <summary>Resolve the final playable URL pair for the chosen quality/audio combination.
    /// A selected dub forces the adaptive video+dub-audio pairing (muxed streams carry the
    /// original mix only).</summary>
    public static YouTubePlaybackPlan ResolvePlan(YouTubeVideoInfo info, YtQualityOption quality, YtAudioOption audio)
    {
        // Dub selected → adaptive video + dub audio (when a dub stream exists).
        if (!audio.IsDefault && !string.IsNullOrEmpty(audio.AudioUrl))
        {
            var video = info.AdaptiveFormats
                .Where(f => f.IsVideo && !string.IsNullOrEmpty(f.Url))
                .OrderByDescending(f => f.Height).ThenByDescending(f => f.Bitrate)
                .FirstOrDefault();
            if (video is not null)
                return new YouTubePlaybackPlan(video.Url!, audio.AudioUrl,
                    $"Q{(video.Height > 0 ? $"{video.Height}p" : "?")} adaptive · {audio.Label}", [], null);
        }

        if (!string.IsNullOrEmpty(quality.MuxedUrl))
            return new YouTubePlaybackPlan(quality.MuxedUrl!, null, quality.Label, [], null);

        if (!string.IsNullOrEmpty(quality.VideoUrl))
            return new YouTubePlaybackPlan(quality.VideoUrl!, quality.AudioUrl, quality.Label, [], null);

        if (!string.IsNullOrEmpty(quality.HlsUrl))
            return new YouTubePlaybackPlan(quality.HlsUrl!, null, quality.Label, [], null);

        // SABR: the caller starts the SABR stream source and plays its two endpoints.
        if (quality.SabrVideoItag > 0 && info.HasSabr)
            return new YouTubePlaybackPlan("sabr", null, quality.Label, [], null);

        throw new InvalidOperationException("no playable rendition for this selection");
    }

    private static string FormatBitrate(long bps)
    {
        if (bps <= 0) return "?";
        if (bps >= 1_000_000) return $"{bps / 1_000_000.0:0.#} Mbps";
        return $"{bps / 1000.0:0} kbps";
    }

    /// <summary>Download a caption track to a local .vtt file (for --sub-file).
    /// Routed through <paramref name="proxy"/> when given (the provider's
    /// configured SOCKS5 proxy for its region).</summary>
    public static async Task<string?> DownloadCaptionAsync(YtSubtitleOption opt, string videoId, CancellationToken ct, ProxyConfig? proxy = null)
    {
        try
        {
            var dir = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                "X1XPortalClient", "cache", "yt-subs");
            Directory.CreateDirectory(dir);
            var safeVideo = string.Join("_", videoId.Where(c => char.IsLetterOrDigit(c) || c is '-' or '_'));
            var safeLang = string.Join("_", opt.Caption.LanguageCode.Where(char.IsLetterOrDigit));
            var file = Path.Combine(dir, $"{safeVideo}_{safeLang}.vtt");
            if (File.Exists(file) && new FileInfo(file).Length > 0) return file;

            using var http = ProxySupport.CreateClient(proxy, h =>
            {
                h.AutomaticDecompression = System.Net.DecompressionMethods.All;
                h.ServerCertificateCustomValidationCallback = (_, _, _, _) => true;
            });
            using var req = new HttpRequestMessage(HttpMethod.Get, opt.Caption.BaseUrl);
            req.Headers.TryAddWithoutValidation("User-Agent",
                "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/124.0.0.0 Safari/537.36");
            using var resp = await http.SendAsync(req, ct);
            if (!resp.IsSuccessStatusCode) return null;
            var body = await resp.Content.ReadAsStringAsync(ct);
            if (string.IsNullOrWhiteSpace(body)) return null;
            await File.WriteAllTextAsync(file, body, ct);
            return file;
        }
        catch { return null; }
    }
}

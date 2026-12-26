using System.Buffers.Binary;
using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using X1XPortalClient.Abstractions;
using X1XPortalClient.DashCdm;

namespace X1XPortalClient.PrimeVideo;

/// <summary>
/// Widevine DASH playback for Prime Video, adapted from the Flow/MercadoPlay
/// DASH stack and the Kodi inputstream.adaptive flow: parse the DASH manifest
/// from GetVodPlaybackResources, obtain content keys through the Widevine CDM
/// plugin (plugins\cdm — e.g. the forged host over the browser's native
/// widevinecdm.dll), decrypt CENC segments on the fly and serve a clear
/// synthesized manifest on a loopback port for mpv/VLC.
/// </summary>
public static class PrimeDashCdm
{
    private const string WidevinePss = "edef8ba9-79d6-4ace-a3c8-27dcd51d21ed";

    /// <summary>Everything needed to resolve one Prime title's DASH playback:
    /// the manifest URL + playback envelope from PrimePlaybackClient, plus
    /// provider-supplied HTTP/license delegates.</summary>
    public sealed record PrimePlaybackSource(
        string TitleId,
        string ManifestUrl,
        string Envelope,
        Func<string, CancellationToken, Task<byte[]>> Download,
        Func<byte[], string?, CancellationToken, Task<byte[]?>> FetchLicense);

    /// <summary>Resolve playback: fetch the manifest, pick tracks, fetch +
    /// apply licenses through the CDM, synthesize the clear manifest, download
    /// clear inits. Disposes its CDM on failure. Null when not startable.</summary>
    public static async Task<DashResolved?> ResolveAsync(
        PrimePlaybackSource source,
        int maxHeight,
        CancellationToken ct)
    {
        // 1. A CDM plugin must be available (plugins\cdm).
        if (WidevineCdmHost.TryCreate(out _) is not { } cdm) return null;

        try
        {
            // 2. Manifest → tracks.
            string mpdText;
            try { mpdText = Encoding.UTF8.GetString(await source.Download(source.ManifestUrl, ct).ConfigureAwait(false)); }
            catch { cdm.Dispose(); return null; }

            var mpdBase = new Uri(source.ManifestUrl).GetLeftPart(UriPartial.Authority);
            var tracks = DashMpd.ParseTracks(mpdText, mpdBase, maxHeight, out var audioTracks);
            if (tracks is null) { cdm.Dispose(); return null; }

            // 3. Video track: tenc from init + license.
            var video = tracks[0];
            byte[] videoInit;
            try { videoInit = await source.Download(video.InitUrl, ct).ConfigureAwait(false); }
            catch { cdm.Dispose(); return null; }
            var videoTenc = DashTencInfo.Parse(videoInit);
            var videoKid = videoTenc?.Kid is { Length: 16 } k ? k : video.Kid;
            var videoEncrypted = videoTenc?.IsEncrypted ?? true;
            if (videoEncrypted)
            {
                string? psshB64 = video.PsshBase64;
                if (psshB64 is null)
                {
                    var pssh = DashInit.FindPssh(videoInit, WidevinePss);
                    if (pssh is not null) psshB64 = Convert.ToBase64String(pssh);
                }
                if (psshB64 is null) { cdm.Dispose(); return null; }
                byte[] psshBox;
                try { psshBox = Convert.FromBase64String(psshB64); }
                catch { cdm.Dispose(); return null; }
                byte[] challenge;
                try { challenge = cdm.Challenge(psshBox); }
                catch { cdm.Dispose(); return null; }
                var kidHex = videoKid is { Length: 16 } kv ? Convert.ToHexString(kv) : null;
                byte[]? license = await source.FetchLicense(challenge, kidHex, ct).ConfigureAwait(false);
                if (license is null) { cdm.Dispose(); return null; }
                // The CDM may run several rounds (certificate/individualization
                // first, then the license request). Loop until no follow-up.
                byte[]? next;
                while (true)
                {
                    try { next = cdm.Update(license); }
                    catch { cdm.Dispose(); return null; }
                    if (next is null) break;
                    license = await source.FetchLicense(next, kidHex, ct).ConfigureAwait(false);
                    if (license is null) { cdm.Dispose(); return null; }
                }
            }
            var videoPlan = video with
            {
                Kid = videoKid,
                PerSampleIvSize = videoTenc?.PerSampleIvSize ?? video.PerSampleIvSize,
                ConstantIv = videoTenc?.ConstantIv ?? video.ConstantIv,
            };

            // 4. Audio tracks: all of them, clear inits.
            var audioPlans = new List<DashTrackPlan>();
            var audioInits = new Dictionary<int, byte[]>();
            for (var i = 0; i < audioTracks.Count; i++)
            {
                var at = audioTracks[i];
                byte[] init;
                try { init = await source.Download(at.InitUrl, ct).ConfigureAwait(false); }
                catch { cdm.Dispose(); return null; }
                var tenc = DashTencInfo.Parse(init);
                if (tenc?.Kid is { Length: 16 } ak) at = at with { Kid = ak };
                audioPlans.Add(at with
                {
                    PerSampleIvSize = tenc?.PerSampleIvSize ?? at.PerSampleIvSize,
                    ConstantIv = tenc?.ConstantIv ?? at.ConstantIv,
                });
                audioInits[i] = DashInit.ConvertInitToClear(init);
            }
            var selectedAudio = audioPlans.FindIndex(p =>
                string.Equals(p.Lang, "es", StringComparison.OrdinalIgnoreCase));
            if (selectedAudio < 0) selectedAudio = audioPlans.Count > 0 ? 0 : -1;

            var videoInitClear = DashInit.ConvertInitToClear(videoInit);
            var plan = new DashPlan(
                new[] { videoPlan },
                audioPlans,
                selectedAudio,
                DashMpd.Synthesize(mpdText, new[] { videoPlan }, audioPlans, mpdBase));

            return new DashResolved(plan, videoInitClear, audioInits, cdm, null, source.Download);
        }
        catch
        {
            cdm.Dispose();
            return null;
        }
    }

    /// <summary>Start the loopback server for a resolved plan and return the
    /// playback session.</summary>
    public static ProviderPlaybackSession Start(DashResolved resolved, string label = "Prime Video · DASH (CDM)")
    {
        var server = new DashLoopbackServer(resolved);
        server.Start();
        return new CdmSession(server.BaseUrl + "/manifest.mpd", server, resolved.SubtitlePath, label);
    }

    private sealed class CdmSession : ProviderPlaybackSession
    {
        private readonly DashLoopbackServer _server;
        public CdmSession(string url, DashLoopbackServer server, string? subtitlePath, string label)
        {
            PrimaryUrl = url; Label = label; SubtitlePath = subtitlePath; _server = server;
        }
        public string PrimaryUrl { get; }
        public string? SecondaryUrl => null;
        public string Label { get; }
        public bool IsLive => false;
        public string? SubtitlePath { get; }
        public async ValueTask DisposeAsync()
        {
            await _server.DisposeAsync().ConfigureAwait(false);
        }
    }
}

/// <summary>Loopback HTTP server: serves the synthesized clear manifest and
/// decrypts CENC segments on the fly. Raw TcpListener (no URL-ACL needed).</summary>

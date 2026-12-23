using X1XPortalClient.Abstractions;
using X1XPortalClient.YouTube;

namespace X1XPortalClient.YouTube.Sabr;

/// <summary>
/// YouTube SABR ("Server-Abr Breakout") streaming — the successor of plain
/// `formats[]` URLs that ANDROID/IOS innertube clients return as of 2026.
/// Ported from ExoPlayer's experimental SABR module vendored in SmartTube
/// (library/sabr): POST a `VideoPlaybackAbrRequest` protobuf to the signed
/// googlevideo URL (serverAbrStreamingUrl + &rn=N), read the UMP-framed
/// response, and pump segment media into a stream that an external player
/// (mpv/VLC) consumes as a plain HTTP URL.
///
/// One SabrClient per track (video / audio), mirroring ExoPlayer's two chunk
/// sources: each pump requests its own itag (enabledTrackTypesBitfield 2 =
/// video-only, 1 = audio-only), tracks its consumed range, and writes only
/// its own track's segments to the sink. The player receives two URLs
/// (video + audio) and muxes them.
///
/// Request semantics (SabrManifest.createVideoPlaybackAbrRequest):
///   - clientAbrState: playerTimeMs + enabledTrackTypesBitfield + playbackRate
///     1 + bandwidth estimate + drcEnabled false + sticky resolution (video);
///   - selectedFormatIds: the itag being requested (empty on init);
///   - bufferedRanges: consumed range for this track, discard-everything range
///     for the other track;
///   - videoPlaybackUstreamerConfig: raw bytes of the base64url-decoded
///     player-response field (field 5 of the request);
///   - streamerContext: clientInfo{clientName enum, clientVersion, osName,
///     osVersion} + playbackCookie bytes from the last NextRequestPolicy.
/// Response parts (UMP ids): 20 MEDIA_HEADER, 21 MEDIA, 22 MEDIA_END,
/// 35 NEXT_REQUEST_POLICY, 42 FORMAT_INITIALIZATION_METADATA, 43 SABR_REDIRECT,
/// 44 SABR_ERROR, 45 SABR_SEEK, 31 LIVE_METADATA, 46 RELOAD_PLAYER_RESPONSE.
/// </summary>
public sealed class SabrClient
{
    // ── player-response inputs ──
    private string _serverAbrUrl;   // updated on SABR_REDIRECT / RELOAD_PLAYER_RESPONSE (signed URLs expire)
    private byte[] _ustreamerConfig;   // base64url-decoded videoPlaybackUstreamerConfig
    private readonly string _clientName;         // e.g. "ANDROID"
    private readonly string _clientVersion;      // e.g. "21.26.364"
    private readonly string _osName;             // e.g. "Android"
    private readonly string _osVersion;          // e.g. "11"
    private readonly int _videoHeight;           // sticky resolution for video requests
    private readonly long _bandwidthEstimate;

    // ── track selection ──
    private readonly bool _isVideo;
    private int _itag;                       // the itag this pump requests (locked to the server's
                                             // first candidate format once headers arrive)
    private readonly int _otherItag;             // the other track's itag (0 = none)
    private readonly long _otherDurationMs;      // last segment duration of the other track (for discard range)
    private readonly int _preferredVideoItag;    // preferred format ids sent on every request
    private readonly int _preferredAudioItag;

    /// <summary>Known YouTube audio itags (used to classify a MEDIA_HEADER's track
    /// when the server returns both audio+video inits in one response).</summary>
    private static readonly HashSet<int> AudioItags = new()
    {
        139, 140, 249, 250, 251, 256, 258, 259,
        325, 326, 328, 329, 330, 331, 336, 337,
        380, 598, 599, 600, 601, 602, 603, 604, 605, 606, 607, 608, 609, 610, 611, 612, 613, 614,
    };

    private bool IsAudioItag(int itag) => AudioItags.Contains(itag);

    // Per-pump HTTP client: SABR responses may carry Set-Cookie; a shared
    // container across concurrent pumps races.
    private readonly HttpClient _http;

    // ── protocol state ──
    private int _requestNumber;                  // `rn` query param (SabrManifest: ++sabrRequestNumber)
    private byte[]? _playbackCookie;             // serialized PlaybackCookie from the last NextRequestPolicy
    private byte[]? _poTokenBytes;               // decoded poToken from the player response
    private long _playerTimeMs;                  // next request's start point
    private long _segmentDurationMs;             // duration of the last received segment
    private long _sequenceNumber;                // last received sequence
    private long _seekTimeMs = -1;               // server-forced seek (SABR_SEEK)
    private int _backoffMs;                      // NextRequestPolicy.backoffTimeMs
    private int _fimItag;                        // FormatId from FORMAT_INITIALIZATION_METADATA (part 42)
    private long _fimLastModified;               //   … last_modified
    private string _fimXtags = "";               //   … xtags

    public SabrClient(string serverAbrUrl, string ustreamerConfigBase64Url, string clientName,
                      string clientVersion, string osName, string osVersion,
                      bool isVideo, int itag, int otherItag, long otherDurationMs,
                      int videoHeight, long bandwidthEstimate, string? poToken = null,
                      Func<string?, Task<(string AbrUrl, string UstreamerConfig)?>?>? reloadPlayer = null,
                      ProxyConfig? proxy = null)
    {
        _http = ProxySupport.CreateClient(proxy, h =>
        {
            h.AutomaticDecompression = System.Net.DecompressionMethods.GZip | System.Net.DecompressionMethods.Deflate | System.Net.DecompressionMethods.Brotli;
            h.UseCookies = true;
            h.CookieContainer = new();
            h.ServerCertificateCustomValidationCallback = (_, _, _, _) => true;
        });
        _http.Timeout = TimeSpan.FromMinutes(10);
        _serverAbrUrl = serverAbrUrl;
        _ustreamerConfig = Convert.FromBase64String(NormalizeBase64(ustreamerConfigBase64Url));
        _clientName = clientName;
        _clientVersion = clientVersion;
        _osName = osName;
        _osVersion = osVersion;
        _isVideo = isVideo;
        _itag = itag;
        _otherItag = otherItag;
        _otherDurationMs = otherDurationMs;
        _videoHeight = videoHeight;
        _bandwidthEstimate = bandwidthEstimate;
        _preferredVideoItag = isVideo ? itag : otherItag;
        _preferredAudioItag = isVideo ? otherItag : itag;
        _poTokenBytes = string.IsNullOrEmpty(poToken) ? null : Convert.FromBase64String(NormalizeBase64(poToken));
        _reloadPlayer = reloadPlayer;
    }

    /// <summary>RELOAD_PLAYER_RESPONSE handler: re-fetches the innertube player
    /// response and returns a fresh (serverAbrStreamingUrl, ustreamerConfig) pair,
    /// or null when unavailable.</summary>
    private readonly Func<string?, Task<(string AbrUrl, string UstreamerConfig)?>?>? _reloadPlayer;

    /// <summary>Invokes the RELOAD handler with the server's token, or null when none.</summary>
    private async Task<(string AbrUrl, string UstreamerConfig)?> InvokeReloadAsync(string? token)
    {
        var fn = _reloadPlayer;
        if (fn is null) return null;
        var task = fn(token);
        if (task is null) return null;   // handler may return a null Task
        return await task.ConfigureAwait(false);
    }

    private static string NormalizeBase64(string s)
    {
        s = s.Trim().Replace('-', '+').Replace('_', '/');
        switch (s.Length % 4) { case 2: s += "=="; break; case 3: s += "="; break; }
        return s;
    }

    /// <summary>
    /// Pumps this track's SABR media into `sink` until cancellation or a
    /// non-recoverable error. Init segment first, then media segments in order.
    /// A RELOAD_PLAYER_RESPONSE re-fetches the session (with the server's token)
    /// and restarts the pump with a fresh init request — the old session sends no
    /// media anymore.
    /// </summary>
    public async Task PumpAsync(Stream sink, CancellationToken ct)
    {
        Log($"PUMP START track={(_isVideo ? "video" : "audio")} itag={_itag}");
        try
        {
            for (var attempt = 0; attempt < 3 && !ct.IsCancellationRequested; attempt++)
            {
                if (attempt > 0)
                {
                    // session dead: start over (fresh init)
                    _playerTimeMs = 0;
                    _sequenceNumber = 0;
                    _playbackCookie = null;
                    _backoffMs = 0;
                    _requestNumber = 0;
                    _pendingHeaders.Clear();
                    _lockedItag = 0;
                }
                var cont = await RequestAsync(sink, isInit: true, ct).ConfigureAwait(false);
                if (!cont) break;
                while (!ct.IsCancellationRequested)
                {
                    if (_backoffMs > 0)
                    {
                        await Task.Delay(Math.Min(_backoffMs, 15_000), ct).ConfigureAwait(false);
                        _backoffMs = 0;
                    }
                    cont = await RequestAsync(sink, isInit: false, ct).ConfigureAwait(false);
                    if (!cont) break;
                    // a RELOAD returned true: the session was refreshed; the next
                    // request must be a fresh init (the server re-sent only inits)
                    if (_requestNumber == 0)
                    {
                        cont = await RequestAsync(sink, isInit: true, ct).ConfigureAwait(false);
                        if (!cont) break;
                    }
                }
            }
        }
        catch (OperationCanceledException) { /* player stopped */ }
        catch (Exception ex) { Log($"PUMP EX: {ex.Message}"); }
    }

    /// <summary>One SABR request. On RELOAD_PLAYER_RESPONSE / SABR_ERROR the session
    /// is refreshed and the SAME request re-issued (bounded); returns false when the
    /// pump must stop.</summary>
    private async Task<bool> RequestAsync(Stream sink, bool isInit, CancellationToken ct)
    {
        for (var attempt = 0; ; attempt++)
        {
            var res = await DoRequestAsync(sink, isInit, ct).ConfigureAwait(false);
            if (res == PartResult.Retry && attempt < 3) continue;   // refreshed session — retry
            if (res == PartResult.Restart)
            {
                // session refreshed: restart the request loop with a fresh init
                _playerTimeMs = 0;
                _sequenceNumber = 0;
                _requestNumber = 0;
                _pendingHeaders.Clear();
                _lockedItag = 0;
                return true;
            }
            return res == PartResult.Continue;
        }
    }

    private enum PartResult { Continue, Retry, Stop, Restart }

    private async Task<PartResult> DoRequestAsync(Stream sink, bool isInit, CancellationToken ct)
    {
        var body = BuildRequest(isInit);
        var url = _serverAbrUrl + (_serverAbrUrl.Contains('?') ? "&" : "?") + "rn=" + (++_requestNumber);
        Log($"REQ rn={_requestNumber} track={(_isVideo ? "video" : "audio")} itag={_itag} init={isInit}");

        using var req = new HttpRequestMessage(HttpMethod.Post, url)
        {
            Content = new ByteArrayContent(body)
            {
                Headers = { ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("application/x-protobuf") },
            },
        };
        req.Headers.TryAddWithoutValidation("Accept", "application/vnd.yt-ump");
        req.Headers.TryAddWithoutValidation("User-Agent", UserAgentFor());
        req.Headers.TryAddWithoutValidation("Origin", "https://www.youtube.com");
        req.Headers.TryAddWithoutValidation("Referer", "https://www.youtube.com/");

        using var resp = await _http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
        if (!resp.IsSuccessStatusCode)
        {
            Log($"SABR HTTP {(int)resp.StatusCode}");
            throw new HttpRequestException($"SABR HTTP {(int)resp.StatusCode}");
        }
        var bytes = await resp.Content.ReadAsByteArrayAsync(ct).ConfigureAwait(false);
        return await ProcessResponseAsync(bytes, sink, ct).ConfigureAwait(false);
    }

    /// <summary>Returns Retry when the session was refreshed and the same request
    /// should be re-issued; Stop when the pump must end; Continue otherwise.</summary>
    private async Task<PartResult> ProcessResponseAsync(byte[] data, Stream sink, CancellationToken ct)
    {
        var ump = new UmpReader(data);
        while (ump.TryReadPart(out var partId, out var payload))
        {
            try
            {
                switch (partId)
                {
                    case 20: ProcessMediaHeader(payload); break;        // MEDIA_HEADER
                    case 21: ProcessMedia(payload, sink); break;         // MEDIA
                    case 22: ProcessMediaEnd(payload); break;            // MEDIA_END
                    case 31: break;                                       // LIVE_METADATA — ignored (VOD)
                    case 35: ProcessNextRequestPolicy(payload); break;   // NEXT_REQUEST_POLICY
                    case 43: ProcessRedirect(payload); break;            // SABR_REDIRECT — new signed URL
                    case 44:
                        // pytubefix-style recovery: on a SABR error, re-fetch the
                        // player response (fresh session) and retry — otherwise the
                        // server keeps refusing this session (no_audio_selected).
                        if (await RefreshSessionAsync(null, ct).ConfigureAwait(false)) return PartResult.Retry;
                        throw new InvalidDataException("SABR error: " + SabrErrorType(payload));
                    case 45: ProcessSeek(payload); break;                // SABR_SEEK
                    case 42: ProcessFormatInitMetadata(payload); break;  // FORMAT_INITIALIZATION_METADATA
                    case 46:
                        // the server stops serving this session until the player
                        // response is re-fetched; start over with a fresh init
                        if (await RefreshSessionAsync(ExtractReloadContextJson(payload), ct).ConfigureAwait(false)) return PartResult.Restart;
                        return PartResult.Stop;
                    default: break;                                       // other parts: skip
                }
            }
            catch (Exception ex) when (ex is InvalidDataException or FormatException or EndOfStreamException)
            {
                Log($"part error (id={partId} size={payload.Length}): {ex.Message}");
            }
        }
        return PartResult.Continue;
    }

    /// <summary>RELOAD_PLAYER_RESPONSE: the server stops sending media until the
    /// player response is re-fetched with the server's reload context. Extract the
    /// part-46 ReloadPlaybackContext ({ reloadPlaybackParams: { token } }) as JSON
    /// and hand it to the reload callback; then RETRY the same request (the session
    /// is refreshed, no re-init). Returns false when the refresh failed.</summary>
    private async Task<bool> ProcessReloadAsync(ReadOnlyMemory<byte> payload, CancellationToken ct)
    {
        var contextJson = ExtractReloadContextJson(payload);
        return await RefreshSessionAsync(contextJson, ct).ConfigureAwait(false);
    }

    /// <summary>Re-fetches the player response (with the server's reload context when
    /// given), swaps in the fresh streamer URL + ustreamer config, and reports whether
    /// the caller should retry its request on the new session.</summary>
    private async Task<bool> RefreshSessionAsync(string? contextJson, CancellationToken ct)
    {
        try
        {
            var fresh = await InvokeReloadAsync(contextJson).ConfigureAwait(false);
            if (fresh is { } f && !string.IsNullOrWhiteSpace(f.AbrUrl))
            {
                _serverAbrUrl = f.AbrUrl;
                if (!string.IsNullOrWhiteSpace(f.UstreamerConfig))
                    _ustreamerConfig = Convert.FromBase64String(NormalizeBase64(f.UstreamerConfig));
                Log("SABR session refreshed → retrying request");
                return true;
            }
            Log("SABR session refresh returned null");
            return false;
        }
        catch (Exception ex) { Log("SABR refresh EX: " + ex.Message); return false; }
    }

    /// <summary>Part-46 payload → {"reloadPlaybackParams":{"token":"…"}} JSON
    /// (ReloadPlayerResponse { ReloadPlaybackParams reload_playback_params = 1; }
    /// ReloadPlaybackParams { string token = 1; }).</summary>
    private static string? ExtractReloadContextJson(ReadOnlyMemory<byte> payload)
    {
        try
        {
            var r = new PbReader(payload);
            while (r.Position < payload.Length)
            {
                var field = r.ReadTagField(out var wt);
                if (field == 1 && wt == 2)
                {
                    var inner = r.ReadMessage();
                    var ir = new PbReader(inner);
                    while (ir.Position < inner.Length)
                    {
                        var f2 = ir.ReadTagField(out var w2);
                        if (f2 == 1 && w2 == 2)
                        {
                            var token = ir.ReadString();
                            return $"{{\"reloadPlaybackParams\":{{\"token\":\"{token}\"}}}}";
                        }
                        ir.Skip(w2);
                    }
                }
                else r.Skip(wt);
            }
        }
        catch { }
        return null;
    }

    private string UserAgentFor() => _clientName switch
    {
        "ANDROID" => $"com.google.android.youtube/{_clientVersion} (Linux; U; Android 11) gzip",
        "IOS" => $"com.google.ios.youtube/{_clientVersion} (iPhone16,2; U; CPU iOS 18_3_2 like Mac OS X;)",
        _ => "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/124.0.0.0 Safari/537.36",
    };

    // ── request building ──

    private byte[] BuildRequest(bool isInit)
    {
        // SmartTube semantics: playerTimeMs = the last received segment's START time
        // (seek overrides). Requesting the segment's end makes the server consider
        // that position unbuffered and re-send the init segment forever.
        var startTimeMs = isInit ? 0 : _seekTimeMs >= 0 ? _seekTimeMs : (_playerTimeMs > 0 ? _playerTimeMs - Math.Max(0, _segmentDurationMs) : 0);
        if (!isInit && _seekTimeMs >= 0) _seekTimeMs = -1;

        var w = new PbWriter();

        // 1: client_abr_state
        var ca = new PbWriter();
        ca.Int64(28, startTimeMs);                                  // player_time_ms
        ca.Int32(40, _isVideo ? 2 : 1);                            // enabled_track_types_bitfield
        ca.Float(35, 1f);                                          // playback_rate
        ca.Bool(22, false);                                        // client_viewport_is_flexible
        ca.Int64(23, _bandwidthEstimate);                         // bandwidth_estimate
        ca.Bool(46, false);                                        // drc_enabled
        ca.Int64(68, 0);                                           // sabr_force_max_network_interruption_duration_ms
        if (_isVideo && _videoHeight > 0)
        {
            ca.Int32(21, _videoHeight);                            // sticky_resolution
            ca.Int32(16, _videoHeight);                            // last_manual_selected_resolution
        }
        w.Msg(1, ca.ToArray());

        // 3: buffered_ranges — consumed range for this track, discard range for the other
        var buf = BuildBufferedRange();
        foreach (var b in buf) w.Msg(3, b);

        // 4: mediaStartTimeMs (the requested start point)
        w.Int64(4, startTimeMs);

        // 5: video_playback_ustreamer_config (raw bytes)
        w.Bytes(5, _ustreamerConfig);

        // 2: selected_format_ids — the format this request is for (SmartTube: the
        // discard candidate first when the other track is discarded)
        if (!isInit && _itag > 0)
        {
            var fi = new PbWriter();
            fi.Int32(1, _itag);
            if (_fimLastModified > 0) fi.Int64(2, _fimLastModified);
            if (_fimXtags.Length > 0) fi.Str(3, _fimXtags);
            w.Msg(2, fi.ToArray());
        }

        // 16/17: preferred format ids — both tracks' playable itags
        if (_preferredVideoItag > 0)
        {
            var pf = new PbWriter();
            pf.Int32(1, _preferredVideoItag);
            if (_isVideo && _fimLastModified > 0) pf.Int64(2, _fimLastModified);
            if (_isVideo && _fimXtags.Length > 0) pf.Str(3, _fimXtags);
            w.Msg(17, pf.ToArray());
        }
        if (_preferredAudioItag > 0)
        {
            var pf = new PbWriter();
            pf.Int32(1, _preferredAudioItag);
            if (!_isVideo && _fimLastModified > 0) pf.Int64(2, _fimLastModified);
            if (!_isVideo && _fimXtags.Length > 0) pf.Str(3, _fimXtags);
            w.Msg(16, pf.ToArray());
        }

        // 19: streamer_context
        var sc = new PbWriter();
        var ci = new PbWriter();
        ci.Str(17, _clientVersion);                                // client_version
        ci.Int32(16, ClientNameEnum(_clientName));                 // client_name
        ci.Str(18, _osName);                                       // os_name
        ci.Str(19, _osVersion);                                    // os_version
        sc.Msg(1, ci.ToArray());
        if (_poTokenBytes is not null) sc.Bytes(2, _poTokenBytes);
        if (_playbackCookie is not null) sc.Bytes(3, _playbackCookie);
        w.Msg(19, sc.ToArray());

        return w.ToArray();
    }

    private static int ClientNameEnum(string name) => name switch
    {
        "WEB" => 1, "MWEB" => 2, "ANDROID" => 3, "IOS" => 5, "TVHTML5" => 7,
        "WEB_EMBEDDED_PLAYER" => 56, "TVHTML5_SIMPLY_EMBEDDED_PLAYER" => 85,
        _ => 0,
    };

    private List<byte[]> BuildBufferedRange()
    {
        var result = new List<byte[]>();
        // this track: consumed range [SequenceNumber .. SequenceNumber] (once a segment was received)
        if (_sequenceNumber > 0)
        {
            var br = new PbWriter();
            var fi = new PbWriter();
            fi.Int32(1, _itag);
            br.Msg(1, fi.ToArray());
            br.Int64(2, 0);                                        // start_time_ms (not used)
            br.Int64(3, _segmentDurationMs);                       // duration_ms
            br.Int32(4, (int)_sequenceNumber);                     // start_segment_index
            br.Int32(5, (int)_sequenceNumber);                     // end_segment_index
            var tr = new PbWriter();
            tr.Int64(1, 0);                                       // start_ticks (not used)
            tr.Int64(2, _segmentDurationMs * 1000);                // duration_ticks
            tr.Int32(3, 1000);                                     // timescale
            br.Msg(6, tr.ToArray());
            result.Add(br.ToArray());
        }
        // the other track: discard-everything range (start=end=MAX, duration=MAX)
        if (_otherItag > 0)
        {
            var br = new PbWriter();
            var fi = new PbWriter();
            fi.Int32(1, _otherItag);
            br.Msg(1, fi.ToArray());
            br.Int64(2, 0);
            br.Int64(3, int.MaxValue);
            br.Int32(4, int.MaxValue);
            br.Int32(5, int.MaxValue);
            var tr = new PbWriter();
            tr.Int64(1, 0);
            tr.Int64(2, int.MaxValue);
            tr.Int32(3, 1000);
            br.Msg(6, tr.ToArray());
            result.Add(br.ToArray());
        }
        return result;
    }

    // ── response processing ──

    private readonly Dictionary<uint, (int Itag, bool IsInitSeg, long StartMs, long DurationMs, int Seq)> _pendingHeaders = new();
    private long _bufferStartMs;              // start of the consumed window (last received segment's start_ms)
    private int _lockedItag;                  // track itag locked on the first header — the server offers
                                              // multiple candidate formats (e.g. audio 250 AND 139); mixing
                                              // their segments in one stream corrupts it, so only the
                                              // locked itag's media is written (SmartTube AudioSelector).

    private void ProcessRedirect(ReadOnlyMemory<byte> payload)
    {
        // field 1 = the new signed streamer URL. The innertube URL expires after a
        // few seconds/requests; without following the redirect the pump would keep
        // hitting the dead URL and the stream would stall (player freezes).
        var r = new PbReader(payload);
        while (r.Position < payload.Length)
        {
            var field = r.ReadTagField(out var wt);
            if (field == 1 && wt == 2)
            {
                var url = r.ReadString();
                if (!string.IsNullOrWhiteSpace(url) && url.StartsWith("http", StringComparison.Ordinal))
                {
                    Log($"SABR_REDIRECT → {url[..Math.Min(60, url.Length)]}...");
                    _serverAbrUrl = url;
                }
            }
            else r.Skip(wt);
        }
    }

    private static int SabrErrorAction(ReadOnlyMemory<byte> payload)
    {
        var r = new PbReader(payload);
        while (r.Position < payload.Length)
        {
            var field = r.ReadTagField(out var wt);
            if (field == 2 && wt == 0) return r.ReadInt32();
            r.Skip(wt);
        }
        return -1;
    }

    private static string SabrErrorType(ReadOnlyMemory<byte> payload)
    {
        var r = new PbReader(payload);
        while (r.Position < payload.Length)
        {
            var field = r.ReadTagField(out var wt);
            if (field == 1 && wt == 2) return r.ReadString();
            r.Skip(wt);
        }
        return "?";
    }

    private void ProcessMediaHeader(ReadOnlyMemory<byte> payload)
    {
        var r = new PbReader(payload);
        uint headerId = 0;
        int itag = 0;
        bool isInitSeg = false;
        long startMs = -1, durationMs = -1;
        int seq = -1;
        while (r.Position < payload.Length)
        {
            var field = r.ReadTagField(out var wt);
            switch (field)
            {
                case 1 when wt == 0: headerId = r.ReadUint32(); break;
                case 3 when wt == 0: itag = r.ReadInt32(); break;
                case 8 when wt == 0: isInitSeg = r.ReadBool(); break;
                case 9 when wt == 0: seq = r.ReadInt32(); break;
                case 11 when wt == 0: startMs = r.ReadInt64(); break;
                case 12 when wt == 0: durationMs = r.ReadInt64(); break;
                case 15 when wt == 2:   // time_range: start_ticks/duration_ticks/timescale
                    {
                        var tr = new PbReader(r.ReadMessage());
                        long startTicks = 0, durTicks = 0;
                        int timescale = 1000;
                        bool hasTime = false;
                        while (tr.Position < tr.Length)
                        {
                            var tf = tr.ReadTagField(out var twt);
                            if (tf == 1 && twt == 0) { startTicks = tr.ReadInt64(); hasTime = true; }
                            else if (tf == 2 && twt == 0) { durTicks = tr.ReadInt64(); hasTime = true; }
                            else if (tf == 3 && twt == 0) timescale = tr.ReadInt32();
                            else tr.Skip(twt);
                        }
                        if (hasTime)
                        {
                            startMs = startTicks * 1000 / timescale;
                            if (durTicks > 0) durationMs = durTicks * 1000 / timescale;
                        }
                        break;
                    }
                default: r.Skip(wt); break;
            }
        }
        // lock this pump to one format: the server sends every candidate format's
        // header in the init response; only the first (locked) one's media is kept.
        bool mine = IsAudioItag(itag) != _isVideo;
        if (mine)
        {
            if (_lockedItag == 0) { _lockedItag = itag; _itag = itag; }
            else if (_lockedItag != itag) return;
        }
        _pendingHeaders[headerId] = (itag, isInitSeg, startMs, durationMs, seq);
    }

    private void ProcessMedia(ReadOnlyMemory<byte> payload, Stream sink)
    {
        // [UMP varint headerId][raw media bytes]. The server returns BOTH audio
        // and video inits in every response, so classify each header's track by
        // its itag and only write this pump's track.
        var r = new PbReader(payload);
        if (!r.TryReadVarInt(out var headerId)) return;
        if (!_pendingHeaders.TryGetValue((uint)headerId, out var h)) return;
        if (IsAudioItag(h.Itag) == _isVideo) return;   // other track's media: skip
        var mediaLen = payload.Length - r.Position;
        if (mediaLen <= 0) return;
        sink.Write(payload.Slice(r.Position, mediaLen).Span);
        sink.Flush();
    }

    private void ProcessMediaEnd(ReadOnlyMemory<byte> payload)
    {
        var r = new PbReader(payload);
        if (!r.TryReadVarInt(out var headerId)) return;
        if (!_pendingHeaders.Remove((uint)headerId, out var h)) return;
        if (IsAudioItag(h.Itag) == _isVideo) return;
        if (!h.IsInitSeg)
        {
            _playerTimeMs = h.StartMs >= 0 ? h.StartMs + Math.Max(0, h.DurationMs) : _playerTimeMs;
            if (h.StartMs >= 0) _bufferStartMs = h.StartMs;
            _segmentDurationMs = h.DurationMs > 0 ? h.DurationMs : _segmentDurationMs;
            if (h.Seq > 0) _sequenceNumber = h.Seq;
        }
    }

    /// <summary>Parses FORMAT_INITIALIZATION_METADATA (part 42): the server's
    /// authoritative FormatId for this track (itag + last_modified + xtags). Later
    /// requests echo it back so the server can match the format it prepared.</summary>
    private void ProcessFormatInitMetadata(ReadOnlyMemory<byte> payload)
    {
        var r = new PbReader(payload);
        while (r.Position < payload.Length)
        {
            var field = r.ReadTagField(out var wt);
            if (field == 2 && wt == 2)
            {
                var fm = r.ReadMessage();
                var fr = new PbReader(fm);
                _fimItag = 0; _fimLastModified = 0; _fimXtags = "";
                while (fr.Position < fm.Length)
                {
                    var ff = fr.ReadTagField(out var fw);
                    if (ff == 1 && fw == 0) _fimItag = (int)fr.ReadInt64();
                    else if (ff == 2 && fw == 0) _fimLastModified = fr.ReadInt64();
                    else if (ff == 3 && fw == 2) _fimXtags = fr.ReadString();
                    else fr.Skip(fw);
                }
            }
            else r.Skip(wt);
        }
    }

    private void ProcessNextRequestPolicy(ReadOnlyMemory<byte> payload)
    {
        // keep the serialized PlaybackCookie (field 7) + backoff (field 4)
        var r = new PbReader(payload);
        while (r.Position < payload.Length)
        {
            var field = r.ReadTagField(out var wt);
            if (field == 7 && wt == 2) _playbackCookie = r.ReadMessage().ToArray();
            else if (field == 4 && wt == 0) _backoffMs = r.ReadInt32();
            else r.Skip(wt);
        }
    }

    private void ProcessSeek(ReadOnlyMemory<byte> payload)
    {
        var r = new PbReader(payload);
        while (r.Position < payload.Length)
        {
            var field = r.ReadTagField(out var wt);
            if (field == 1 && wt == 0) _seekTimeMs = r.ReadInt64();
            else if (field == 2 && wt == 0) { var scale = r.ReadInt32(); if (scale > 0 && _seekTimeMs >= 0) _seekTimeMs = _seekTimeMs * 1000 / scale; }
            else r.Skip(wt);
        }
        Log($"SABR_SEEK → {_seekTimeMs}ms");
    }

    private static void Log(string msg)
    {
        try { File.AppendAllText(Path.Combine(Path.GetTempPath(), "x1x-sabr.log"), $"{DateTime.Now:HH:mm:ss.fff} {msg}\n"); }
        catch { }
    }
}













































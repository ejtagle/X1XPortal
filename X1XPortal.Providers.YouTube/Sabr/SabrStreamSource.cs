using System.Buffers;
using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Text;

namespace X1XPortalClient.YouTube.Sabr;

/// <summary>
/// Bridges a SABR pump to an external player: each track gets a plain HTTP GET
/// endpoint on a loopback port; the SABR client pumps segment bytes into a
/// bounded queue the endpoint drains. mpv/VLC receive these URLs (video +
/// audio as two inputs).
///
/// Implemented on a raw TcpListener (not HttpListener) because HttpListener
/// requires a URL-ACL reservation on Windows — the app has no manifest.
/// </summary>
public sealed class SabrStreamSource : IAsyncDisposable
{
    private readonly TcpListener _listener;
    private readonly CancellationTokenSource _cts = new();
    private readonly ConcurrentQueue<byte[]> _videoQueue = new();
    private readonly ConcurrentQueue<byte[]> _audioQueue = new();
    private Task? _acceptLoop;
    private Task? _pumpTask;

    public int Port { get; }
    public string BaseUrl => $"http://127.0.0.1:{Port}";
    public string VideoUrl => $"{BaseUrl}/video";
    public string AudioUrl => $"{BaseUrl}/audio";

    // diagnostics: bytes served to the player per track
    private long _servedVideo, _servedAudio;
    public long ServedVideo => Interlocked.Read(ref _servedVideo);
    public long ServedAudio => Interlocked.Read(ref _servedAudio);

    public SabrStreamSource()
    {
        _listener = new TcpListener(IPAddress.Loopback, 0);
        _listener.Start();
        Port = ((IPEndPoint)_listener.LocalEndpoint).Port;
    }

    public void Start()
    {
        _acceptLoop = Task.Run(() => AcceptLoopAsync(_cts.Token));
    }

    /// <summary>Starts both track pumps. Each pump writes its track's segments into
    /// the shared queue; the endpoint matching the track serves them.</summary>
    public void StartPumps(SabrClient? video, SabrClient? audio)
    {
        _pumpTask = Task.Run(async () =>
        {
            var tasks = new List<Task>();
            if (video is not null) tasks.Add(video.PumpAsync(new SinkStream(this, true), _cts.Token));
            if (audio is not null) tasks.Add(audio.PumpAsync(new SinkStream(this, false), _cts.Token));
            try { await Task.WhenAll(tasks).ConfigureAwait(false); } catch { }
        });
    }

    /// <summary>Sink handed to the SABR pumps: bytes go to the matching queue.</summary>
    private sealed class SinkStream : Stream
    {
        private readonly SabrStreamSource _owner;
        private readonly bool _isVideo;
        public SinkStream(SabrStreamSource owner, bool isVideo) { _owner = owner; _isVideo = isVideo; }
        public override bool CanRead => false;
        public override bool CanSeek => false;
        public override bool CanWrite => true;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count)
        {
            var copy = new byte[count];
            Buffer.BlockCopy(buffer, offset, copy, 0, count);
            _owner.Enqueue(_isVideo, copy);
        }
        public override void Write(ReadOnlySpan<byte> buffer)
        {
            _owner.Enqueue(_isVideo, buffer.ToArray());
        }
    }

    private void Enqueue(bool isVideo, byte[] data)
    {
        if (isVideo) _videoQueue.Enqueue(data); else _audioQueue.Enqueue(data);
    }

    private ConcurrentQueue<byte[]> _Queues(bool isVideo) => isVideo ? _videoQueue : _audioQueue;

    private async Task AcceptLoopAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            TcpClient client;
            try { client = await _listener.AcceptTcpClientAsync(ct).ConfigureAwait(false); }
            catch { break; }
            _ = Task.Run(() => HandleClientAsync(client, ct), ct);
        }
    }

    private async Task HandleClientAsync(TcpClient client, CancellationToken ct)
    {
        try
        {
            using (client)
            {
                var stream = client.GetStream();
                // read the request head (headers end at \r\n\r\n)
                var head = new List<byte>(256);
                var buf = new byte[256];
                while (true)
                {
                    var n = await stream.ReadAsync(buf, ct).ConfigureAwait(false);
                    if (n <= 0) return;
                    head.AddRange(buf.AsSpan(0, n));
                    if (head.Count >= 4 && head[^4] == 13 && head[^3] == 10 && head[^2] == 13 && head[^1] == 10) break;
                    if (head.Count > 16 * 1024) return; // runaway headers
                }
                var request = Encoding.ASCII.GetString(head.ToArray());
                var isVideo = request.Contains("GET /video", StringComparison.Ordinal) || request.Contains("/video", StringComparison.Ordinal);
                var isAudio = request.Contains("/audio", StringComparison.Ordinal);
                if (!isVideo && !isAudio)
                {
                    await WriteAsync(stream, "HTTP/1.1 404 Not Found\r\nContent-Length: 0\r\nConnection: close\r\n\r\n", ct).ConfigureAwait(false);
                    return;
                }

                // chunked response: the player reads until the connection closes
                await WriteAsync(stream,
                    "HTTP/1.1 200 OK\r\n" +
                    $"Content-Type: {(isVideo ? "video/mp4" : "audio/mp4")}\r\n" +
                    "Transfer-Encoding: chunked\r\n" +
                    "Cache-Control: no-cache, no-store\r\n" +
                    "Connection: close\r\n\r\n", ct).ConfigureAwait(false);

                try
                {
                    while (!ct.IsCancellationRequested)
                    {
                        if (!_Queues(isVideo).TryDequeue(out var entry))
                        {
                            await Task.Delay(20, ct).ConfigureAwait(false);
                            continue;
                        }
                        var len = entry.Length;
                        // chunk header
                        var chunkHead = Encoding.ASCII.GetBytes($"{len:x}\r\n");
                        await stream.WriteAsync(chunkHead, ct).ConfigureAwait(false);
                        var off = 0;
                        while (off < len)
                        {
                            await stream.WriteAsync(entry.AsMemory(off, len - off), ct).ConfigureAwait(false);
                            off = len;
                        }
                        await stream.WriteAsync(new byte[] { 13, 10 }, ct).ConfigureAwait(false);
                        await stream.FlushAsync(ct).ConfigureAwait(false);
                        if (isVideo) Interlocked.Add(ref _servedVideo, len); else Interlocked.Add(ref _servedAudio, len);
                    }
                }
                finally { }
                // terminating chunk
                await stream.WriteAsync(Encoding.ASCII.GetBytes("0\r\n\r\n"), ct).ConfigureAwait(false);
                await stream.FlushAsync(ct).ConfigureAwait(false);
            }
        }
        catch { /* player disconnected */ }
    }

    private static async Task WriteAsync(NetworkStream stream, string text, CancellationToken ct)
    {
        var bytes = Encoding.ASCII.GetBytes(text);
        await stream.WriteAsync(bytes, ct).ConfigureAwait(false);
        await stream.FlushAsync(ct).ConfigureAwait(false);
    }

    public async ValueTask DisposeAsync()
    {
        _cts.Cancel();
        try { _listener.Stop(); } catch { }
        if (_acceptLoop is not null) try { await _acceptLoop.ConfigureAwait(false); } catch { }
        if (_pumpTask is not null) try { await _pumpTask.ConfigureAwait(false); } catch { }
        _cts.Dispose();
    }
}
using System.Net;
using System.Net.Sockets;

namespace X1XPortalClient.Playback;

/// <summary>
/// Minimal SOCKS5 proxy (no-auth, CONNECT only) that is bound to 127.0.0.1 and
/// routes every TCP connection through an in-process <see cref="WireGuardTunnel"/>.
/// It is created only for a playback session (see PlaybackProxy) — never handed
/// to the provider APIs.
/// </summary>
public sealed class Socks5ProxyServer : IAsyncDisposable
{
    private readonly WireGuardTunnel _tunnel;
    private readonly TcpListener _listener;
    private readonly CancellationTokenSource _cts = new();

    public int Port { get; }
    public string Url => $"socks5://127.0.0.1:{Port}";

    public Socks5ProxyServer(WireGuardTunnel tunnel)
    {
        _tunnel = tunnel;
        _listener = new TcpListener(IPAddress.Loopback, 0);
        _listener.Start();
        Port = ((IPEndPoint)_listener.LocalEndpoint).Port;
        _ = Task.Run(AcceptLoopAsync);
    }

    private async Task AcceptLoopAsync()
    {
        while (!_cts.IsCancellationRequested)
        {
            TcpClient c;
            try { c = await _listener.AcceptTcpClientAsync(_cts.Token).ConfigureAwait(false); }
            catch { return; }
            _ = Task.Run(() => HandleAsync(c));
        }
    }

    private async Task HandleAsync(TcpClient client)
    {
        using (client)
        {
            client.NoDelay = true;
            var s = client.GetStream();
            try
            {
                // greeting: VER NMETHODS METHODS...
                var h = await ReadExactAsync(s, 2, _cts.Token).ConfigureAwait(false);
                if (h is null || h[0] != 5) return;
                var methods = await ReadExactAsync(s, h[1], _cts.Token).ConfigureAwait(false);
                if (methods is null) return;
                await s.WriteAsync(new byte[] { 5, 0 }, _cts.Token).ConfigureAwait(false); // no auth

                // request: VER CMD RSV ATYP DST.ADDR DST.PORT
                var r = await ReadExactAsync(s, 4, _cts.Token).ConfigureAwait(false);
                if (r is null || r[0] != 5) return;
                var cmd = r[1];
                var atyp = r[3];
                string host;
                switch (atyp)
                {
                    case 1:
                    {
                        var a = await ReadExactAsync(s, 4, _cts.Token).ConfigureAwait(false);
                        if (a is null) return;
                        host = new IPAddress(a).ToString();
                        break;
                    }
                    case 3:
                    {
                        var ln = await ReadExactAsync(s, 1, _cts.Token).ConfigureAwait(false);
                        if (ln is null) return;
                        var nm = await ReadExactAsync(s, ln[0], _cts.Token).ConfigureAwait(false);
                        if (nm is null) return;
                        host = System.Text.Encoding.ASCII.GetString(nm);
                        break;
                    }
                    case 4:
                    {
                        var a = await ReadExactAsync(s, 16, _cts.Token).ConfigureAwait(false);
                        if (a is null) return;
                        host = new IPAddress(a).ToString();
                        break;
                    }
                    default: await ReplyAsync(s, 0x08); return;
                }
                var pr = await ReadExactAsync(s, 2, _cts.Token).ConfigureAwait(false);
                if (pr is null) return;
                var port = (pr[0] << 8) | pr[1];

                if (cmd != 1) { await ReplyAsync(s, 0x07); return; } // only CONNECT

                IPAddress? ip = null;
                if (IPAddress.TryParse(host, out var parsed)) ip = parsed;
                else
                {
                    try
                    {
                        var addrs = await Dns.GetHostAddressesAsync(host, _cts.Token).ConfigureAwait(false);
                        ip = addrs.FirstOrDefault(a => a.AddressFamily == AddressFamily.InterNetwork)
                             ?? addrs.FirstOrDefault();
                    }
                    catch { }
                }
                if (ip is null) { await ReplyAsync(s, 0x04); return; }
                if (ip.AddressFamily != AddressFamily.InterNetwork)
                {
                    // the tunnel stack is IPv4-only in this build
                    await ReplyAsync(s, 0x01); return;
                }

                Stream remote;
                try
                {
                    remote = await _tunnel.ConnectTcpAsync(ip, port, _cts.Token).ConfigureAwait(false);
                }
                catch
                {
                    await ReplyAsync(s, 0x05); return;
                }

                await using (remote)
                {
                    await s.WriteAsync(new byte[] { 5, 0, 0, 1, 0, 0, 0, 0, 0, 0 }, _cts.Token).ConfigureAwait(false);
                    await PumpAsync(s, remote).ConfigureAwait(false);
                }
            }
            catch { /* connection dropped */ }
        }
    }

    private static async Task ReplyAsync(Stream s, byte code)
        => await s.WriteAsync(new byte[] { 5, code, 0, 1, 0, 0, 0, 0, 0, 0 }).ConfigureAwait(false);

    private static async Task<byte[]?> ReadExactAsync(Stream s, int n, CancellationToken ct)
    {
        var buf = new byte[n];
        var got = 0;
        while (got < n)
        {
            var k = await s.ReadAsync(buf.AsMemory(got, n - got), ct).ConfigureAwait(false);
            if (k <= 0) return null;
            got += k;
        }
        return buf;
    }

    private async Task PumpAsync(Stream a, Stream b)
    {
        using var reg = _cts.Token.Register(() => { try { a.Dispose(); } catch { } try { b.Dispose(); } catch { } });
        var t1 = CopyAsync(a, b).ContinueWith(_ => { try { b.Dispose(); } catch { } });
        var t2 = CopyAsync(b, a).ContinueWith(_ => { try { a.Dispose(); } catch { } });
        await Task.WhenAny(t1, t2).ConfigureAwait(false);
    }

    private static async Task CopyAsync(Stream from, Stream to)
    {
        var buf = new byte[16384];
        try
        {
            int n;
            while ((n = await from.ReadAsync(buf).ConfigureAwait(false)) > 0)
            {
                await to.WriteAsync(buf.AsMemory(0, n)).ConfigureAwait(false);
                await to.FlushAsync().ConfigureAwait(false);
            }
        }
        catch { }
    }

    public async ValueTask DisposeAsync()
    {
        try { _cts.Cancel(); } catch { }
        try { _listener.Stop(); } catch { }
        await Task.CompletedTask;
    }
}

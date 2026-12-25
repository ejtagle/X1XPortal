using X1XPortalClient.Abstractions;

namespace X1XPortalClient.Playback;

/// <summary>
/// One playback-only egress: starts an in-process WireGuard tunnel from a
/// wg-quick config and exposes it as a loopback SOCKS5 server.  Players with
/// native SOCKS5 support (libcurl-backend mpv) connect to that endpoint
/// directly; older players / VLC get the HTTP proxy bridge URL
/// <see cref="HttpProxyUrl"/> (--http-proxy), created lazily only when asked
/// for.  Intended to be created just before PlayerLauncher.Play and disposed
/// when the player exits — the provider APIs never see this proxy.
/// </summary>
public sealed class PlaybackProxySession : IAsyncDisposable
{
    private readonly WireGuardTunnel _tunnel;
    private readonly Socks5ProxyServer _socks5;

    /// <summary>HTTP-proxy URL for the player (http://127.0.0.1:&lt;bridge&gt;).
    /// Created lazily: when the player supports SOCKS5 natively the bridge is
    /// never started at all.</summary>
    public string HttpProxyUrl => ProxySupport.ProxyUrlFor(LoopbackConfig)!;

    /// <summary>The loopback SOCKS5 endpoint behind the bridge (127.0.0.1:port).</summary>
    public ProxyConfig LoopbackConfig { get; }

    private PlaybackProxySession(WireGuardTunnel tunnel, Socks5ProxyServer socks5, ProxyConfig cfg)
    {
        _tunnel = tunnel;
        _socks5 = socks5;
        LoopbackConfig = cfg;
    }

    public static async Task<PlaybackProxySession> StartAsync(string wgQuickConfig, string country, CancellationToken ct = default)
    {
        var tunnel = await WireGuardTunnel.ConnectAsync(wgQuickConfig, ct).ConfigureAwait(false);
        Socks5ProxyServer socks5;
        try { socks5 = new Socks5ProxyServer(tunnel); }
        catch { await tunnel.DisposeAsync().ConfigureAwait(false); throw; }
        var cfg = new ProxyConfig("127.0.0.1", socks5.Port, null, null, (country ?? "").ToUpperInvariant());
        return new PlaybackProxySession(tunnel, socks5, cfg);
    }

    public async ValueTask DisposeAsync()
    {
        try { await _socks5.DisposeAsync().ConfigureAwait(false); } catch { }
        try { await _tunnel.DisposeAsync().ConfigureAwait(false); } catch { }
    }
}

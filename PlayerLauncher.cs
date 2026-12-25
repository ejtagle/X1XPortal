using System.Diagnostics;
using X1XPortalClient.Abstractions;

namespace X1XPortalClient;

/// <summary>Dispatches to VLC or mpv depending on AppSettings.PlayerKind.</summary>
public static class PlayerLauncher
{
    public static bool IsMpv(AppSettings s) =>
        string.Equals(s.PlayerKind, "mpv", StringComparison.OrdinalIgnoreCase);

    public static string? EnsurePlayer(IWin32Window owner, AppSettings s, bool isLive = false)
    {
        if (IsMpv(s)) return MpvLauncher.EnsureMpv(owner, s);
        return VlcLauncher.EnsureVlc(owner, s);
    }

    public static Process? Play(string playerPath, string url, string? subtitleFile, string? audioLanguage,
                                AppSettings s, bool isLive = false, string? secondUrl = null,
                                string? ipcPipeName = null, int? vlcRcPort = null, ProxyConfig? proxy = null)
    {
        if (IsMpv(s))
            return MpvLauncher.Play(playerPath, url, subtitleFile, audioLanguage, isLive, secondUrl, ipcPipeName,
                                    MpvProxyUrl(s, playerPath, proxy));
        // VLC's --http-proxy is HTTP-only: always hand it the loopback bridge.
        return VlcLauncher.Play(playerPath, url, subtitleFile, audioLanguage, secondUrl, vlcRcPort,
                                ProxySupport.ProxyUrlFor(proxy));
    }

    /// <summary>Proxy URL for mpv.  Its libcurl network backend accepts
    /// socks5h:// URLs natively (autodetected once per mpv binary, cached in
    /// AppSettings) — in that case the loopback HTTP→SOCKS5 bridge is skipped
    /// entirely.  Otherwise (old mpv / no libcurl) fall back to the bridge URL,
    /// unless the user forced the bridge in the network settings.</summary>
    private static string? MpvProxyUrl(AppSettings s, string mpvPath, ProxyConfig? proxy)
    {
        if (proxy is null) return null;
        if (!s.ForcePlayerProxyBridge && MpvCapabilities.SupportsNativeSocks5(s, mpvPath))
            return ProxySupport.Socks5UrlFor(proxy);
        return ProxySupport.ProxyUrlFor(proxy);
    }

    /// <summary>Play a stream by resolving the player from settings (no path needed).</summary>
    public static Process? PlayAuto(string playerKind, string url, string? subtitleFile, string? audioLanguage,
                                    AppSettings s, bool isLive = false, string? secondUrl = null)
    {
        if (string.Equals(playerKind, "mpv", StringComparison.OrdinalIgnoreCase))
        {
            var mpv = MpvLauncher.FindMpv();
            if (mpv is null) return null;
            return MpvLauncher.Play(mpv, url, subtitleFile, audioLanguage, isLive, secondUrl, null);
        }
        var vlc = VlcLauncher.FindVlc();
        if (vlc is null) return null;
        return VlcLauncher.Play(vlc, url, subtitleFile, audioLanguage, secondUrl, null);
    }
}

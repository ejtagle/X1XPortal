using System.Diagnostics;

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
                                string? ipcPipeName = null, int? vlcRcPort = null, string? proxyUrl = null)
    {
        if (IsMpv(s))
            return MpvLauncher.Play(playerPath, url, subtitleFile, audioLanguage, isLive, secondUrl, ipcPipeName, proxyUrl);
        return VlcLauncher.Play(playerPath, url, subtitleFile, audioLanguage, secondUrl, vlcRcPort, proxyUrl);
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

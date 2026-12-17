namespace X1XPortalClient;

/// <summary>Dispatches to VLC or mpv depending on AppSettings.PlayerKind.</summary>
public static class PlayerLauncher
{
    public static bool IsMpv(AppSettings s) =>
        string.Equals(s.PlayerKind, "mpv", StringComparison.OrdinalIgnoreCase);

    public static string? EnsurePlayer(IWin32Window owner, AppSettings s)
    {
        if (IsMpv(s)) return MpvLauncher.EnsureMpv(owner, s);
        return VlcLauncher.EnsureVlc(owner, s);
    }

    public static void Play(string playerPath, string url, string? subtitleFile, string? audioLanguage,
                            AppSettings s)
    {
        if (IsMpv(s))
            MpvLauncher.Play(playerPath, url, subtitleFile, audioLanguage);
        else
            VlcLauncher.Play(playerPath, url, subtitleFile, audioLanguage);
    }
}
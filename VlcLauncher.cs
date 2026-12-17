using System.Diagnostics;
using System.Text;
using Microsoft.Win32;

namespace X1XPortalClient;

/// <summary>Finds VLC on the machine and launches it with stream, subtitle and audio options.</summary>
public static class VlcLauncher
{
    private static readonly string[] DefaultPaths =
    {
        @"C:\Program Files\VideoLAN\VLC\vlc.exe",
        @"C:\Program Files (x86)\VideoLAN\VLC\vlc.exe",
    };

    public static string? FindVlc()
    {
        foreach (var p in DefaultPaths)
            if (File.Exists(p)) return p;

        var pathVar = Environment.GetEnvironmentVariable("PATH");
        if (!string.IsNullOrEmpty(pathVar))
            foreach (var dir in pathVar.Split(';', StringSplitOptions.RemoveEmptyEntries))
            {
                try
                {
                    var candidate = Path.Combine(dir.Trim(), "vlc.exe");
                    if (File.Exists(candidate)) return candidate;
                }
                catch { }
            }

        try
        {
            using var key = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\VideoLAN\VLC");
            if (key?.GetValue(null) is string installed && File.Exists(installed)) return installed;
        }
        catch { }
        try
        {
            using var key = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\WOW6432Node\VideoLAN\VLC");
            if (key?.GetValue(null) is string installed && File.Exists(installed)) return installed;
        }
        catch { }
        try
        {
            using var key = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\App Paths\vlc.exe");
            if (key?.GetValue(null) is string p && File.Exists(p)) return p;
        }
        catch { }
        return null;
    }

    public static string? EnsureVlc(IWin32Window owner, AppSettings settings)
    {
        var known = settings.VlcPath;
        if (string.IsNullOrWhiteSpace(known) || !File.Exists(known))
        {
            known = FindVlc();
            if (string.IsNullOrWhiteSpace(known))
            {
                using var ofd = new OpenFileDialog
                {
                    Title = "Locate VLC (vlc.exe)",
                    Filter = "VLC media player|vlc.exe|All executables|*.exe",
                    CheckFileExists = true,
                };
                if (ofd.ShowDialog(owner) != DialogResult.OK) return null;
                known = ofd.FileName;
            }
            settings.VlcPath = known;
            settings.Save();
        }
        return known;
    }

    public static void Play(string vlcPath, string url, string? subtitleFile, string? audioLanguage = null)
    {
        var args = new StringBuilder();
        args.Append('"').Append(url).Append('"');
        if (!string.IsNullOrWhiteSpace(subtitleFile))
            args.Append(" --sub-file=\"").Append(subtitleFile).Append('"');
        if (!string.IsNullOrWhiteSpace(audioLanguage))
            args.Append(" --audio-language=").Append(NormalizeLanguage(audioLanguage));
        args.Append(" --no-video-title-show");

        var psi = new ProcessStartInfo
        {
            FileName = vlcPath,
            Arguments = args.ToString(),
            UseShellExecute = true,
        };
        Process.Start(psi);
    }

    /// <summary>VLC accepts 2/3-letter ISO codes for --audio-language.
    /// The portal's audioInfo uses 3-letter codes (spa, eng, por); map common
    /// long names to ISO codes just in case.</summary>
    private static string NormalizeLanguage(string lang)
    {
        var l = lang.Trim().ToLowerInvariant();
        if (l.Length is 2 or 3 && l.All(char.IsLetter)) return l;
        if (l.Contains("lat") || l.Contains("español") || l.Contains("spanish")) return "spa";
        if (l.Contains("ingl") || l.Contains("english")) return "eng";
        if (l.Contains("portug") || l.Contains("brazil")) return "por";
        return l;
    }
}
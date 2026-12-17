using System.Diagnostics;
using System.Text;
using Microsoft.Win32;

namespace X1XPortalClient;

public static class VlcLauncher
{
    private static readonly string[] DefaultPaths =
    {
        @"C:\Program Files\VideoLAN\VLC\vlc.exe",
        @"C:\Program Files (x86)\VideoLAN\VLC\vlc.exe",
    };

    public static string? FindVlc()
    {
		// Same directory as the executable first
		try
		{
			var beside = Path.Combine(AppContext.BaseDirectory, "vlc.exe");
			if (File.Exists(beside)) return beside;
		}
		catch { }		
		
        foreach (var p in DefaultPaths)
            if (File.Exists(p)) return p;

        var pathVar = Environment.GetEnvironmentVariable("PATH");
        if (!string.IsNullOrEmpty(pathVar))
            foreach (var dir in pathVar.Split(';', StringSplitOptions.RemoveEmptyEntries))
            {
                try { var c = Path.Combine(dir.Trim(), "vlc.exe"); if (File.Exists(c)) return c; }
                catch { }
            }
        try { using var k = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\VideoLAN\VLC"); if (k?.GetValue(null) is string i && File.Exists(i)) return i; } catch { }
        try { using var k = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\WOW6432Node\VideoLAN\VLC"); if (k?.GetValue(null) is string i && File.Exists(i)) return i; } catch { }
        try { using var k = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\App Paths\vlc.exe"); if (k?.GetValue(null) is string p && File.Exists(p)) return p; } catch { }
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
		var psi = new ProcessStartInfo
		{
			FileName = vlcPath,
			UseShellExecute = false,
		};
	
		// VLC's default MPEG-TS demuxer cannot associate external subtitles with .ts streams
		// — playback fails entirely. Force the FFmpeg/avformat demuxer, which handles it.
		psi.ArgumentList.Add("--demux=avcodec");
	
		if (!string.IsNullOrWhiteSpace(subtitleFile) && File.Exists(subtitleFile))
		{
			psi.ArgumentList.Add("--sub-file");
			psi.ArgumentList.Add(subtitleFile);
		}
	
		if (!string.IsNullOrWhiteSpace(audioLanguage))
		{
			psi.ArgumentList.Add("--audio-language");
			psi.ArgumentList.Add(NormalizeLanguage(audioLanguage));
		}
	
		psi.ArgumentList.Add("--no-video-title-show");
		psi.ArgumentList.Add(url);
	
		Process.Start(psi);
	}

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
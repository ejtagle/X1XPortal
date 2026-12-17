using System.Diagnostics;
using Microsoft.Win32;

namespace X1XPortalClient;

/// <summary>Finds mpv and launches it with stream + subtitle + audio options.
/// mpv handles MPEG-TS + external subtitles without VLC's program-collision crash.</summary>
public static class MpvLauncher
{
    private static readonly string[] DefaultPaths =
    {
        @"C:\Program Files\mpv\mpv.exe",
        @"C:\Program Files (x86)\mpv\mpv.exe",
        @"C:\mpv\mpv.exe",
    };

	public static string? FindMpv()
	{
		// 1. Same directory as X1XPortalClient.exe — most common install location
		try
		{
			var baseDir = AppContext.BaseDirectory;
			var beside = Path.Combine(baseDir, "mpv.exe");
			if (File.Exists(beside)) return beside;
		}
		catch { }
	
		// 2. Well-known install locations
		foreach (var p in DefaultPaths)
			if (File.Exists(p)) return p;
	
		// 3. PATH lookup
		var pathVar = Environment.GetEnvironmentVariable("PATH");
		if (!string.IsNullOrEmpty(pathVar))
			foreach (var dir in pathVar.Split(';', StringSplitOptions.RemoveEmptyEntries))
			{
				try
				{
					var candidate = Path.Combine(dir.Trim(), "mpv.exe");
					if (File.Exists(candidate)) return candidate;
				}
				catch { }
			}
	
		// 4. Registry (rare for mpv, but harmless)
		try
		{
			using var key = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\mpv");
			if (key?.GetValue(null) is string installed && File.Exists(installed)) return installed;
		}
		catch { }
		try
		{
			using var key = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\App Paths\mpv.exe");
			if (key?.GetValue(null) is string p && File.Exists(p)) return p;
		}
		catch { }
		return null;
	}

	public static string? EnsureMpv(IWin32Window owner, AppSettings settings)
	{
		// 1. User-configured path — use it if valid
		var known = settings.MpvPath;
		if (!string.IsNullOrWhiteSpace(known) && File.Exists(known)) return known;
	
		// 2. Auto-detect (same dir as EXE, Program Files, PATH, registry)
		known = FindMpv();
		if (!string.IsNullOrWhiteSpace(known))
		{
			settings.MpvPath = known;
			settings.Save();
			return known;
		}
	
		// 3. Ask the user (only if nothing found and no configured path)
		using var ofd = new OpenFileDialog
		{
			Title = "Locate mpv (mpv.exe)",
			Filter = "mpv media player|mpv.exe|All executables|*.exe",
			CheckFileExists = true,
			InitialDirectory = AppContext.BaseDirectory,
		};
		if (ofd.ShowDialog(owner) != DialogResult.OK) return null;
		settings.MpvPath = ofd.FileName;
		settings.Save();
		return ofd.FileName;
	}

	public static void Play(string mpvPath, string url, string? subtitleFile, string? audioLanguage = null)
	{
		var logPath = Path.Combine(AppContext.BaseDirectory, "mpv-launch.log");
		var stderrPath = Path.Combine(AppContext.BaseDirectory, "mpv-stderr.log");
	
		var psi = new ProcessStartInfo
		{
			FileName = mpvPath,
			UseShellExecute = false,
			RedirectStandardError = true,
			RedirectStandardOutput = true,
			CreateNoWindow = true,
		};
	
		if (!string.IsNullOrWhiteSpace(subtitleFile) && File.Exists(subtitleFile))
			psi.ArgumentList.Add($"--sub-file={subtitleFile}");
		if (!string.IsNullOrWhiteSpace(audioLanguage))
			psi.ArgumentList.Add($"--alang={NormalizeLanguage(audioLanguage)}");
		psi.ArgumentList.Add("--force-window=yes");
		psi.ArgumentList.Add("--keep-open=no");
		psi.ArgumentList.Add(url);
	
		try
		{
			var p = Process.Start(psi);
			if (p is null) return;
	
			var argv = string.Join(" ",
				psi.ArgumentList.Select(a => a.Contains(' ') ? $"\"{a}\"" : a));
			File.AppendAllText(logPath,
				$"{DateTime.Now:o} started pid={p.Id} exe={mpvPath}\nargv={argv}\n");
	
			// Pipe mpv's stderr to a file so we can see why it can't play
			_ = Task.Run(async () =>
			{
				try
				{
					using var sw = new StreamWriter(stderrPath, append: true) { AutoFlush = true };
					sw.WriteLine($"--- {DateTime.Now:o} pid={p.Id} ---");
					string? line;
					while ((line = await p.StandardError.ReadLineAsync().ConfigureAwait(false)) is not null)
						sw.WriteLine(line);
				}
				catch { }
			});
		}
		catch (Exception ex)
		{
			File.AppendAllText(logPath, $"{DateTime.Now:o} EXCEPTION: {ex.Message}\n");
			throw;
		}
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
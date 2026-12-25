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
		if (!string.IsNullOrWhiteSpace(known) && File.Exists(known))
		{
			MpvCapabilities.SupportsNativeSocks5(settings, known);   // cached probe, once per binary
			return known;
		}
	
		// 2. Auto-detect (same dir as EXE, Program Files, PATH, registry)
		known = FindMpv();
		if (!string.IsNullOrWhiteSpace(known))
		{
			settings.MpvPath = known;
			settings.Save();
			MpvCapabilities.SupportsNativeSocks5(settings, known);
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
		MpvCapabilities.SupportsNativeSocks5(settings, ofd.FileName);
		return ofd.FileName;
	}

	public static Process? Play(string mpvPath, string url, string? subtitleFile, string? audioLanguage = null, bool isLive = false,
	                            string? secondUrl = null, string? ipcPipeName = null, string? proxyUrl = null)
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
		if (!string.IsNullOrWhiteSpace(ipcPipeName))
			psi.ArgumentList.Add($"--input-ipc-server=\\\\.\\pipe\\{ipcPipeName}");
		if (!string.IsNullOrWhiteSpace(proxyUrl))
		{
			psi.ArgumentList.Add($"--http-proxy={proxyUrl}");
			// A socks5/socks5h URL only works on the libcurl network backend (the
			// capability probe saw --curl-enabled). Make sure it is on even for
			// builds whose default is off (older FFmpeg).
			if (proxyUrl.StartsWith("socks", StringComparison.OrdinalIgnoreCase))
				psi.ArgumentList.Add("--curl-enabled=yes");
		}
		psi.ArgumentList.Add("--force-window=yes");
		psi.ArgumentList.Add("--keep-open=no");
		// Keep terminal output minimal (no per-frame status line flooding the redirected pipes).
		psi.ArgumentList.Add("--msg-level=all=warn");
		// Never sit forever on a dead network read.
		psi.ArgumentList.Add("--network-timeout=20");
		psi.ArgumentList.Add("--cache=yes");
		if (isLive)
		{
			// Live TV: reconnect automatically when the relay/CDN drops the connection or
			// stalls, and keep a few seconds of readahead to ride out hiccups.
			psi.ArgumentList.Add("--stream-lavf-o=reconnect=1,reconnect_streamed=1,reconnect_on_network_error=1,reconnect_delay_max=5");
			psi.ArgumentList.Add("--cache-secs=20");
			psi.ArgumentList.Add("--demuxer-readahead-secs=20");
			psi.ArgumentList.Add("--demuxer-max-bytes=64MiB");
		}
		psi.ArgumentList.Add(url);
		if (!string.IsNullOrWhiteSpace(secondUrl))
			psi.ArgumentList.Add($"--audio-files={secondUrl}");
	
		Process? p = null;
		try
		{
			p = Process.Start(psi);
			if (p is null) return null;
	
			var argv = string.Join(" ",
				psi.ArgumentList.Select(a => a.Contains(' ') ? $"\"{a}\"" : a));
			File.AppendAllText(logPath,
				$"{DateTime.Now:o} started pid={p.Id} exe={mpvPath}\nargv={argv}\n");
	
			// Both redirected pipes MUST be drained for the life of the process: if mpv fills the
			// ~64 KB pipe buffer (stdout was never read) its write blocks and playback freezes.
			var pid = p.Id;
			_ = Task.Run(async () =>
			{
				try
				{
					using var sw = new StreamWriter(new FileStream(stderrPath, FileMode.Append, FileAccess.Write, FileShare.ReadWrite)) { AutoFlush = true };
					sw.WriteLine($"--- {DateTime.Now:o} pid={pid} ---");
					string? line;
					while ((line = await p.StandardError.ReadLineAsync().ConfigureAwait(false)) is not null)
						lock (sw) sw.WriteLine(line);
				}
				catch { }
			});
			_ = Task.Run(async () =>
			{
				try
				{
					var buf = new char[4096];
					while (await p.StandardOutput.ReadAsync(buf, 0, buf.Length).ConfigureAwait(false) > 0) { }
				}
				catch { }
			});
			return p;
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

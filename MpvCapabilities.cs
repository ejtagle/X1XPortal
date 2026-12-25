using System.Diagnostics;

namespace X1XPortalClient;

/// <summary>
/// Autodetects what the installed mpv can do — once per binary, cached in
/// <see cref="AppSettings"/>.
///
/// mpv built with the libcurl network backend (master / v0.42+) passes
/// --http-proxy straight to CURLOPT_PROXY, and libcurl understands
/// socks5:// URLs (with optional user:password, and proxy-side DNS).  Builds
/// without libcurl use FFmpeg's networking instead, which silently ignores any
/// non-http:// proxy URL.  So when libcurl is present the loopback HTTP→SOCKS5
/// bridge is unnecessary for mpv.
/// </summary>
public static class MpvCapabilities
{
    private static readonly object Gate = new();

    /// <summary>True when <paramref name="mpvPath"/> can use a SOCKS5 proxy
    /// natively (--http-proxy=socks5://…).  The probe runs once per mpv binary;
    /// the answer is kept in <see cref="AppSettings"/> and re-run only when the
    /// executable changes.  Unsupported / failed probe → false (use the bridge).</summary>
    public static bool SupportsNativeSocks5(AppSettings settings, string mpvPath)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(mpvPath) || !File.Exists(mpvPath)) return false;
            var id = Identify(mpvPath);
            lock (Gate)
            {
                if (settings.MpvProbeId == id && settings.MpvSupportsSocks5 is bool known) return known;
                var probed = Probe(mpvPath);
                settings.MpvProbeId = id;
                // Store a conclusive false too: the probe runs once per binary;
                // only a changed mpv (different identity) triggers a new probe.
                settings.MpvSupportsSocks5 = probed ?? false;
                settings.Save();
                return probed ?? false;
            }
        }
        catch
        {
            return false;
        }
    }

    /// <summary>Identity of the mpv binary the cached probe result belongs to.</summary>
    public static string Identify(string mpvPath)
    {
        try
        {
            var fi = new FileInfo(mpvPath);
            return fi.FullName.ToLowerInvariant() + "|" + fi.Length + "|" + fi.LastWriteTimeUtc.Ticks;
        }
        catch
        {
            return mpvPath.ToLowerInvariant();
        }
    }

    /// <summary>
    /// Runs "<c>mpv --list-options</c>".  The --curl-enabled option is compiled
    /// in only when mpv has the libcurl network backend (<c>HAVE_LIBCURL</c> in
    /// mpv's options.c) — exactly the backend that understands socks5://
    /// proxies.  Returns null when the probe could not be run.
    /// </summary>
    public static bool? Probe(string mpvPath)
    {
        try
        {
            var psi = new ProcessStartInfo
            {
                FileName = mpvPath,
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
            };
            psi.ArgumentList.Add("--list-options");
            using var p = Process.Start(psi);
            if (p is null) return null;
            var output = p.StandardOutput.ReadToEnd();
            _ = p.StandardError.ReadToEnd();
            if (!p.WaitForExit(15_000))
            {
                try { p.Kill(); } catch { }
                return null;
            }
            return output.Contains("--curl-enabled", StringComparison.Ordinal);
        }
        catch
        {
            return null;
        }
    }
}

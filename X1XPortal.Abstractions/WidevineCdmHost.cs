using System.Reflection;
using System.Runtime.InteropServices;
using System.Runtime.Loader;
using System.Text.RegularExpressions;

namespace X1XPortalClient.Abstractions;

/// <summary>
/// Discovers and loads the CDM plugins from <c>plugins\cdm\*.dll</c> (one
/// plugin per CDM implementation).  A CDM plugin is an assembly exporting a
/// public class that implements <see cref="IWidevineCdm"/> and has a public
/// parameterless constructor; it is loaded into its own
/// <see cref="AssemblyLoadContext"/> (the contract assembly is unified with
/// the host's).  Plugins are tried in file-name order; a missing or broken
/// plugin is skipped, never fatal.
///
/// The browser-native CDM discovery helpers below (<see cref="FindChromeCdm"/>,
/// <see cref="BrowserHostFiles"/>, <see cref="VerifyHost"/>) remain here
/// because CDM plugins use them to locate Google Chrome's widevinecdm.dll and
/// its VMP host files.
/// </summary>
public static class WidevineCdmHost
{
    public const string ChromeCdmFileName = "widevinecdm.dll";

    /// <summary>Optional trace hook for VerifyHost / host-file discovery.</summary>
    public static Action<string>? Log;

    /// <summary>The CDM plugin DLLs (plugins\cdm\*.dll), in load order.</summary>
    public static IReadOnlyList<string> CdmPluginPaths(string? pluginsDirectory = null)
    {
        var dir = pluginsDirectory ?? PluginPaths.Cdm;
        if (!Directory.Exists(dir)) return Array.Empty<string>();
        return Directory.GetFiles(dir, "*.dll", SearchOption.TopDirectoryOnly)
                        .OrderBy(p => p, StringComparer.OrdinalIgnoreCase)
                        .ToList();
    }

    /// <summary>True when at least one CDM plugin DLL is present.</summary>
    public static bool IsAvailable(string? pluginsDirectory = null) => CdmPluginPaths(pluginsDirectory).Count > 0;

    /// <summary>Creates a new CDM instance for one playback session. Returns
    /// null when no CDM plugin could be created; <paramref name="error"/> says why.</summary>
    public static IWidevineCdm? TryCreate(out string? error) => TryCreate(null, out error);

    /// <summary>Tries every CDM plugin in <paramref name="pluginsDirectory"/>
    /// (default: plugins\cdm beside the exe) until one produces an instance.</summary>
    public static IWidevineCdm? TryCreate(string? pluginsDirectory, out string? error)
    {
        var paths = CdmPluginPaths(pluginsDirectory);
        if (paths.Count == 0)
        {
            error = $"no CDM plugin found — put a CDM plugin DLL (e.g. X1XPortal.Cdms.WidevineForged.dll) into {Path.Combine(AppContext.BaseDirectory, "plugins", "cdm")}";
            return null;
        }

        var errors = new List<string>();
        foreach (var path in paths)
        {
            try
            {
                var ctx = new PluginLoadContext(path);
                var assembly = ctx.LoadFromAssemblyPath(Path.GetFullPath(path));
                foreach (var type in assembly.GetExportedTypes())
                {
                    if (type.IsAbstract || type.IsInterface || type.IsGenericTypeDefinition) continue;
                    if (!typeof(IWidevineCdm).IsAssignableFrom(type)) continue;
                    if (type.GetConstructor(Type.EmptyTypes) is null) continue;
                    try
                    {
                        if (Activator.CreateInstance(type) is IWidevineCdm cdm)
                        {
                            error = null;
                            return cdm;
                        }
                    }
                    catch (Exception ex)
                    {
                        errors.Add($"{Path.GetFileName(path)} ({type.Name}): {ex.GetBaseException().Message}");
                    }
                }
            }
            catch (Exception ex)
            {
                errors.Add($"{Path.GetFileName(path)}: {ex.GetBaseException().Message}");
            }
        }

        error = errors.Count > 0 ? string.Join("; ", errors) : "no IWidevineCdm implementation found in plugins\\cdm";
        return null;
    }

    private sealed class PluginLoadContext : AssemblyLoadContext
    {
        private readonly AssemblyDependencyResolver _resolver;

        public PluginLoadContext(string modulePath) : base(isCollectible: false)
            => _resolver = new AssemblyDependencyResolver(Path.GetFullPath(modulePath));

        protected override Assembly? Load(AssemblyName name)
        {
            if (name.Name == "X1XPortal.Abstractions")
                return Assembly.Load(name);

            var resolved = _resolver.ResolveAssemblyToPath(name);
            return resolved is null ? null : LoadFromAssemblyPath(resolved);
        }
    }

    // ─────────────────────────────────────────────────────────────────────
    // Browser native CDM discovery (Chrome / Edge)
    // ─────────────────────────────────────────────────────────────────────

    private static string? _cachedChromeCdm;
    private static string? _cachedBrowserExe;
    private static string? _cachedBrowserDll;
    private static string? _cachedBrowserExeSig;
    private static string? _cachedBrowserDllSig;

    /// <summary>Finds the native widevinecdm.dll shipped with an installed
    /// Google Chrome or Microsoft Edge. Returns the full path, or null.</summary>
    public static string? FindChromeCdm()
    {
        if (_cachedChromeCdm is not null) return _cachedChromeCdm;

        foreach (var candidate in ChromeCdmCandidates())
        {
            if (File.Exists(candidate))
            {
                _cachedChromeCdm = candidate;
                // The VMP host files live in the browser's versioned directory,
                // four levels up from the CDM:
                //   <versionDir>\WidevineCdm\_platform_specific\win_x64\widevinecdm.dll
                var versionDir = candidate;
                for (var i = 0; i < 4; i++) versionDir = Path.GetDirectoryName(versionDir)!;
                // chrome.exe sits in the application root (the parent of the
                // versioned directory) on current Chrome installs; chrome.dll
                // lives inside the versioned directory.
                var appRoot = Path.GetDirectoryName(versionDir)!;
                _cachedBrowserExe = FirstExisting(
                    Path.Combine(versionDir, "chrome.exe"),
                    Path.Combine(appRoot, "chrome.exe"),
                    Path.Combine(versionDir, "msedge.exe"),
                    Path.Combine(appRoot, "msedge.exe"));
                _cachedBrowserDll = FirstExisting(
                    Path.Combine(versionDir, "chrome.dll"),
                    Path.Combine(versionDir, "msedge.dll"));
                // Signature files live in the versioned directory (Chrome keeps
                // chrome.exe in the application root but its .sig beside chrome.dll).
                _cachedBrowserExeSig = FirstExisting(
                    _cachedBrowserExe is null ? null : _cachedBrowserExe + ".sig",
                    Path.Combine(versionDir, Path.GetFileName(_cachedBrowserExe ?? "chrome.exe") + ".sig"));
                _cachedBrowserDllSig = FirstExisting(
                    _cachedBrowserDll is null ? null : _cachedBrowserDll + ".sig",
                    Path.Combine(versionDir, Path.GetFileName(_cachedBrowserDll ?? "chrome.dll") + ".sig"));
                return candidate;
            }
        }
        return null;
    }

    /// <summary>The browser executable + resource DLL paths discovered with the
    /// CDM (VMP host files), or null when nothing was found.</summary>
    public static (string? Exe, string? Dll, string? ExeSig, string? DllSig) BrowserHostFiles() =>
        (_cachedBrowserExe, _cachedBrowserDll, _cachedBrowserExeSig, _cachedBrowserDllSig);

    /// <summary>Candidate native CDM paths, in priority order.</summary>
    private static IEnumerable<string> ChromeCdmCandidates()
    {
        var localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        var programFiles = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        var programFilesX86 = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86);

        // Google Chrome: the CDM lives in the versioned application folder,
        // alongside chrome.exe / chrome.dll (the VMP host files).
        foreach (var root in new[]
        {
            Path.Combine(programFiles, "Google", "Chrome", "Application"),
            Path.Combine(programFilesX86, "Google", "Chrome", "Application"),
            Path.Combine(localAppData, "Google", "Chrome", "Application"),
        })
        {
            foreach (var versionDir in VersionedDirs(root))
            {
                yield return Path.Combine(versionDir, "WidevineCdm", "_platform_specific", "win_x64", ChromeCdmFileName);
                yield return Path.Combine(versionDir, "WidevineCdm", "_platform_specific", "win_x86", ChromeCdmFileName);
            }
        }

        // Microsoft Edge: same layout under its own application folder.
        foreach (var root in new[]
        {
            Path.Combine(programFilesX86, "Microsoft", "Edge", "Application"),
            Path.Combine(programFiles, "Microsoft", "Edge", "Application"),
        })
        {
            foreach (var versionDir in VersionedDirs(root))
            {
                yield return Path.Combine(versionDir, "WidevineCdm", "_platform_specific", "win_x64", ChromeCdmFileName);
                yield return Path.Combine(versionDir, "WidevineCdm", "_platform_specific", "win_x86", ChromeCdmFileName);
            }
        }

        // Component-updated CDM in the browser user-data folder (newer than the
        // bundled one when Chrome has auto-updated the component).
        yield return Path.Combine(localAppData, "Google", "Chrome", "User Data", "WidevineCdm",
            "_platform_specific", "win_x64", ChromeCdmFileName);
    }

    /// <summary>Subdirectories of <paramref name="root"/> that look like a
    /// version folder (e.g. "159.0.8154.113"), newest first.</summary>
    private static IEnumerable<string> VersionedDirs(string root)
    {
        if (!Directory.Exists(root)) yield break;
        var dirs = Directory.GetDirectories(root)
            .Where(d => Regex.IsMatch(Path.GetFileName(d), @"^\d+(\.\d+)*$"))
            .OrderByDescending(d => d, StringComparer.OrdinalIgnoreCase)
            .ToList();
        foreach (var d in dirs) yield return d;
    }

    private static string? FirstExisting(params string?[] paths)
    {
        foreach (var p in paths)
            if (!string.IsNullOrEmpty(p) && File.Exists(p)) return p;
        return null;
    }

    // ─────────────────────────────────────────────────────────────────────
    // VMP host-file verification (Chromium: CdmHostFiles::InitVerification)
    // ─────────────────────────────────────────────────────────────────────

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr LoadLibraryExW(string path, IntPtr file, uint flags);

    [DllImport("kernel32.dll", CharSet = CharSet.Ansi, SetLastError = true)]
    private static extern IntPtr GetProcAddress(IntPtr module, string name);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool CloseHandle(IntPtr handle);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr CreateFileW(string path, uint access, uint share, IntPtr security,
        uint creation, uint flags, IntPtr template);

    private const uint GENERIC_READ = 0x80000000;
    private const uint FILE_SHARE_READ = 0x1;
    private const uint OPEN_EXISTING = 3;
    private const uint FILE_FLAG_SEQUENTIAL_SCAN = 0x08000000;

    private delegate bool VerifyCdmHostFunc(IntPtr hostFiles, uint numFiles);

    /// <summary>
    /// Runs the CDM's host verification (VerifyCdmHost_0), passing the browser
    /// executable, its resource DLL and the CDM itself (each with its .sig
    /// signature file) — exactly what Chrome hands the CDM so the license
    /// server can trust the environment (VMP). Best-effort: returns false when
    /// the CDM does not export the function or verification fails.
    /// </summary>
    public static bool VerifyHost(IntPtr cdmModule, string cdmPath, string? browserExe, string? browserDll,
        string? browserExeSig = null, string? browserDllSig = null)
    {
        var verifyPtr = GetProcAddress(cdmModule, "VerifyCdmHost_0");
        if (verifyPtr == IntPtr.Zero)
        {
            Log?.Invoke("  [verify] VerifyCdmHost_0 not exported");
            return false;
        }
        var verify = Marshal.GetDelegateForFunctionPointer(verifyPtr, typeof(VerifyCdmHostFunc)) as VerifyCdmHostFunc;
        if (verify is null)
        {
            Log?.Invoke("  [verify] VerifyCdmHost_0 delegate cast failed");
            return false;
        }

        var files = new List<CdmHostFile>();
        void AddFile(string? path, string? sigPath)
        {
            if (string.IsNullOrEmpty(path) || !File.Exists(path))
            {
                Log?.Invoke($"  [verify] file missing: {path ?? "(null)"}");
                return;
            }
            var h = CreateFileW(path, GENERIC_READ, FILE_SHARE_READ, IntPtr.Zero, OPEN_EXISTING, FILE_FLAG_SEQUENTIAL_SCAN, IntPtr.Zero);
            if (h == IntPtr.Zero || h == new IntPtr(-1))
            {
                Log?.Invoke($"  [verify] CreateFileW failed for {path}: error {Marshal.GetLastWin32Error()}");
                return;
            }
            if (string.IsNullOrEmpty(sigPath) && File.Exists(path + ".sig")) sigPath = path + ".sig";
            var sigH = IntPtr.Zero;
            if (!string.IsNullOrEmpty(sigPath) && File.Exists(sigPath))
            {
                sigH = CreateFileW(sigPath, GENERIC_READ, FILE_SHARE_READ, IntPtr.Zero, OPEN_EXISTING, FILE_FLAG_SEQUENTIAL_SCAN, IntPtr.Zero);
                if (sigH == IntPtr.Zero || sigH == new IntPtr(-1))
                    Log?.Invoke($"  [verify] sig CreateFileW failed for {sigPath}: error {Marshal.GetLastWin32Error()}");
            }
            files.Add(new CdmHostFile { FilePath = NativeStrings.ToUtf16(path), File = h, SigFile = sigH });
            Log?.Invoke($"  [verify] added: {path} (handle={h}, sig={sigPath ?? "(null)"}, sighandle={sigH})");
        }

        AddFile(browserExe, browserExeSig);
        AddFile(browserDll, browserDllSig);
        AddFile(cdmPath, null);
        if (files.Count == 0)
        {
            Log?.Invoke("  [verify] no files added");
            return false;
        }

        var arr = Marshal.AllocHGlobal(files.Count * Marshal.SizeOf<CdmHostFile>());
        var size = Marshal.SizeOf<CdmHostFile>();
        for (var i = 0; i < files.Count; i++)
            Marshal.StructureToPtr(files[i], arr + i * size, false);

        Log?.Invoke($"  [verify] calling VerifyCdmHost_0 with {files.Count} files");
        var result = verify(arr, (uint)files.Count);
        Log?.Invoke($"  [verify] VerifyCdmHost_0 returned {result}");

        // Do NOT close the file handles ourselves: VerifyCdmHost_0 takes ownership
        // of the HostFile array and closes the handles itself (asynchronously when
        // it returns true). Closing them here would make the CDM's later
        // CloseHandle fail its CHECK and crash the process. The array and the
        // UTF-16 path strings stay alive (intentionally leaked) for the same
        // asynchronous use.
        return result;
    }
}
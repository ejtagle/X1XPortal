using System.Reflection;
using System.Runtime.InteropServices;
using System.Runtime.Loader;
using System.Text.RegularExpressions;

namespace X1XPortalClient.Abstractions;

/// <summary>
/// Discovers and dynamically loads the optional Widevine CDM. Two sources are
/// supported, tried in order:
///
///   1. A managed module assembly named <c>widevine.dll</c> that exports a
///      public class implementing <see cref="IWidevineCdm"/> with a public
///      parameterless constructor. Lookup order (beside the executable):
///        a. <c>plugins\widevine\widevine.dll</c>
///        b. <c>plugins\widevine.dll</c>
///        c. <c>widevine.dll</c>
///
///   2. Google's native <c>widevinecdm.dll</c>, auto-discovered from an
///      installed Google Chrome (or Microsoft Edge) — the same DLL Chrome
///      loads for its own EME playback. Each playback session gets a fresh
///      <see cref="ChromeWidevineCdm"/> instance.
///
/// The managed module is loaded into its own <see cref="AssemblyLoadContext"/>;
/// the contract assembly is unified with the host's, so the loaded type
/// implements the very <see cref="IWidevineCdm"/> the app was compiled against.
/// A missing or broken module is never fatal: <see cref="TryCreate"/> returns
/// null and the app falls back to clear playback.
/// </summary>
public static class WidevineCdmHost
{
    public const string ModuleFileName = "widevine.dll";
    public const string ChromeCdmFileName = "widevinecdm.dll";

    private static readonly object Gate = new();
    private static readonly Dictionary<string, ModuleLoad> Loads = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Candidate managed-module paths, in lookup order.</summary>
    public static IReadOnlyList<string> CandidatePaths(string? pluginsDirectory = null)
    {
        var plugins = pluginsDirectory ?? Path.Combine(AppContext.BaseDirectory, "plugins");
        return new[]
        {
            Path.Combine(plugins, "widevine", ModuleFileName),
            Path.Combine(plugins, ModuleFileName),
            Path.Combine(AppContext.BaseDirectory, ModuleFileName),
        };
    }

    /// <summary>True when a Widevine CDM is available (managed module or a
    /// discoverable browser native CDM).</summary>
    public static bool IsAvailable(string? pluginsDirectory = null)
        => FindManaged(pluginsDirectory) is not null || FindChromeCdm() is not null;

    /// <summary>Creates a new CDM instance for one playback session. Returns
    /// null when no CDM is available; <paramref name="error"/> says why.</summary>
    public static IWidevineCdm? TryCreate(out string? error) => TryCreate(null, out error);

    /// <summary>Creates a new CDM instance from the managed module found in
    /// <paramref name="pluginsDirectory"/> (default: plugins\ beside the exe),
    /// or from an auto-discovered browser native CDM.</summary>
    public static IWidevineCdm? TryCreate(string? pluginsDirectory, out string? error)
    {
        string? err = null;
        // 1. Managed module first (user-supplied widevine.dll wins if present).
        var module = FindManaged(pluginsDirectory);
        if (module is not null && module.Implementation is { } implementation)
        {
            try
            {
                if (Activator.CreateInstance(implementation) is IWidevineCdm cdm)
                {
                    error = null;
                    return cdm;
                }
                err = $"{Path.GetFileName(module.Path)}: implementation could not be created";
            }
            catch (Exception ex)
            {
                err = $"{Path.GetFileName(module.Path)}: {ex.GetBaseException().Message}";
            }
        }

        // 2. Browser native CDM (Chrome / Edge widevinecdm.dll).
        var chromeCdm = FindChromeCdm();
        if (chromeCdm is not null)
        {
            // 2a. Forged VMP host (native x1xwvforge.dll): the CDM runs in a
            //     forged environment (chrome.exe image mapped in-process, code-cave
            //     trampolines, PEB image fields -> chrome.exe, fake GetHandleVerifier)
            //     so the licence carries field 10 = 5 (verified host).
            //     Falls back to the plain managed host when the DLL is missing.
            try
            {
                var forged = new ForgedWidevineCdm(chromeCdm);
                error = null;
                return forged;
            }
            catch (Exception ex)
            {
                err = $"forged widevine host: {ex.GetBaseException().Message}";
            }

            try
            {
                var cdm = new ChromeWidevineCdm(chromeCdm);
                error = null;
                return cdm;
            }
            catch (Exception ex)
            {
                err = $"widevinecdm.dll: {ex.GetBaseException().Message}";
            }
        }

        error = err ?? $"{ModuleFileName} not found — no Widevine CDM is installed";
        return null;
    }

    private static ModuleLoad? FindManaged(string? pluginsDirectory)
    {
        foreach (var path in CandidatePaths(pluginsDirectory))
        {
            if (!File.Exists(path)) continue;
            var load = LoadOnce(path);
            if (load.Implementation is not null) return load;
        }
        return null;
    }

    private static ModuleLoad LoadOnce(string path)
    {
        lock (Gate)
        {
            if (Loads.TryGetValue(path, out var cached)) return cached;
            var load = LoadModule(path);
            Loads[path] = load;
            return load;
        }
    }

    private static ModuleLoad LoadModule(string path)
    {
        try
        {
            var ctx = new ModuleLoadContext(path);
            var assembly = ctx.LoadFromAssemblyPath(Path.GetFullPath(path));
            foreach (var type in assembly.GetExportedTypes())
            {
                if (type.IsAbstract || type.IsInterface || type.IsGenericTypeDefinition) continue;
                if (!typeof(IWidevineCdm).IsAssignableFrom(type)) continue;
                if (type.GetConstructor(Type.EmptyTypes) is null) continue;
                return new ModuleLoad(path, type);
            }
            return new ModuleLoad(path, null);
        }
        catch
        {
            // broken or incompatible module — treat as not installed
            return new ModuleLoad(path, null);
        }
    }

    private sealed record ModuleLoad(string Path, Type? Implementation);

    /// <summary>Isolated load context: contract assemblies resolve from the
    /// host's default context (type unification), everything else from the
    /// module's own directory.</summary>
    private sealed class ModuleLoadContext : AssemblyLoadContext
    {
        private readonly AssemblyDependencyResolver _resolver;

        public ModuleLoadContext(string modulePath) : base(isCollectible: false)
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
            ChromeWidevineCdm.Log?.Invoke("  [verify] VerifyCdmHost_0 not exported");
            return false;
        }
        var verify = Marshal.GetDelegateForFunctionPointer(verifyPtr, typeof(VerifyCdmHostFunc)) as VerifyCdmHostFunc;
        if (verify is null)
        {
            ChromeWidevineCdm.Log?.Invoke("  [verify] VerifyCdmHost_0 delegate cast failed");
            return false;
        }

        var files = new List<CdmHostFile>();
        void AddFile(string? path, string? sigPath)
        {
            if (string.IsNullOrEmpty(path) || !File.Exists(path))
            {
                ChromeWidevineCdm.Log?.Invoke($"  [verify] file missing: {path ?? "(null)"}");
                return;
            }
            var h = CreateFileW(path, GENERIC_READ, FILE_SHARE_READ, IntPtr.Zero, OPEN_EXISTING, FILE_FLAG_SEQUENTIAL_SCAN, IntPtr.Zero);
            if (h == IntPtr.Zero || h == new IntPtr(-1))
            {
                ChromeWidevineCdm.Log?.Invoke($"  [verify] CreateFileW failed for {path}: error {Marshal.GetLastWin32Error()}");
                return;
            }
            if (string.IsNullOrEmpty(sigPath) && File.Exists(path + ".sig")) sigPath = path + ".sig";
            var sigH = IntPtr.Zero;
            if (!string.IsNullOrEmpty(sigPath) && File.Exists(sigPath))
            {
                sigH = CreateFileW(sigPath, GENERIC_READ, FILE_SHARE_READ, IntPtr.Zero, OPEN_EXISTING, FILE_FLAG_SEQUENTIAL_SCAN, IntPtr.Zero);
                if (sigH == IntPtr.Zero || sigH == new IntPtr(-1))
                    ChromeWidevineCdm.Log?.Invoke($"  [verify] sig CreateFileW failed for {sigPath}: error {Marshal.GetLastWin32Error()}");
            }
            files.Add(new CdmHostFile { FilePath = NativeStrings.ToUtf16(path), File = h, SigFile = sigH });
            ChromeWidevineCdm.Log?.Invoke($"  [verify] added: {path} (handle={h}, sig={sigPath ?? "(null)"}, sighandle={sigH})");
        }

        AddFile(browserExe, browserExeSig);
        AddFile(browserDll, browserDllSig);
        AddFile(cdmPath, null);
        if (files.Count == 0)
        {
            ChromeWidevineCdm.Log?.Invoke("  [verify] no files added");
            return false;
        }

        var arr = Marshal.AllocHGlobal(files.Count * Marshal.SizeOf<CdmHostFile>());
        var size = Marshal.SizeOf<CdmHostFile>();
        for (var i = 0; i < files.Count; i++)
            Marshal.StructureToPtr(files[i], arr + i * size, false);

        ChromeWidevineCdm.Log?.Invoke($"  [verify] calling VerifyCdmHost_0 with {files.Count} files");
        var result = verify(arr, (uint)files.Count);
        ChromeWidevineCdm.Log?.Invoke($"  [verify] VerifyCdmHost_0 returned {result}");

        // Do NOT close the file handles ourselves: VerifyCdmHost_0 takes ownership
        // of the HostFile array and closes the handles itself (asynchronously when
        // it returns true). Closing them here would make the CDM's later
        // CloseHandle fail its CHECK and crash the process. The array and the
        // UTF-16 path strings stay alive (intentionally leaked) for the same
        // asynchronous use.
        return result;
    }
}
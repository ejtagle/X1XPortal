using System.Runtime.InteropServices;

namespace X1XPortalClient.YouTube;

/// <summary>
/// n-sig solver backed by a native QuickJS engine (nsig.dll). Evaluates YouTube's
/// player JS (base.js) and locates the `n`-parameter transform so WEB-family client
/// stream URLs (which carry an `n=` that must be decoded) can be decached.
///
/// This is a best-effort, optional layer: the real n-transform lives inside
/// YouTube's obfuscated player runtime and current base.js revisions do not expose
/// it by name, so <see cref="Transform"/> may return null. Callers must treat a
/// null result as "no n-sig available" and fall back to the working clients
/// (VISIONOS / ANDROID_VR / SABR). The native library is loaded from beside the
/// executable (nsig.dll) when present; if it is missing the solver is inert.
/// </summary>
public static class NsigSolver
{
    private const string LibName = "nsig";

    [DllImport(LibName, CallingConvention = CallingConvention.Cdecl)]
    private static extern int nsig_load(string playerJs);

    [DllImport(LibName, CallingConvention = CallingConvention.Cdecl)]
    private static extern IntPtr nsig_transform(string input);

    [DllImport(LibName, CallingConvention = CallingConvention.Cdecl)]
    private static extern void nsig_free(IntPtr s);

    [DllImport(LibName, CallingConvention = CallingConvention.Cdecl)]
    private static extern int nsig_is_loaded();

    [DllImport(LibName, CallingConvention = CallingConvention.Cdecl)]
    private static extern int nsig_has_transform();

    private static bool _available;
    private static bool _loaded;
    private static readonly object Gate = new();

    /// <summary>True when the native nsig library could be loaded at all. Probing
    /// the library on first access so callers can check without loading base.js.</summary>
    public static bool Available
    {
        get { lock (Gate) return TryLoadLibrary(); }
    }

    /// <summary>Load the player JS (base.js) into the QuickJS engine. Returns true
    /// on success. Safe to call once; repeated calls are no-ops.</summary>
    public static bool Load(string playerJs)
    {
        lock (Gate)
        {
            if (_loaded) return true;
            if (!TryLoadLibrary()) return false;   // sets _available
            try
            {
                _loaded = nsig_load(playerJs) == 1;
            }
            catch (DllNotFoundException) { _available = false; return false; }
            return _loaded;
        }
    }

    /// <summary>Transform an `n` value with the located n-transform, or null when
    /// no transform is available / the input cannot be transformed.</summary>
    public static string? Transform(string n)
    {
        lock (Gate)
        {
            if (!_loaded || string.IsNullOrEmpty(n)) return null;
            try
            {
                var p = nsig_transform(n);
                if (p == IntPtr.Zero) return null;
                var s = Marshal.PtrToStringAnsi(p);
                nsig_free(p);
                return s;
            }
            catch (DllNotFoundException) { _available = false; return null; }
        }
    }

    /// <summary>True when a usable n-transform was located after loading.</summary>
    public static bool HasTransform
    {
        get { lock (Gate) return _loaded && nsig_has_transform() == 1; }
    }

    private static bool TryLoadLibrary()
    {
        if (_available) return true;
        // The DllImport resolves "nsig" via the default probing path (app base dir).
        // Probe availability by calling a trivial export; a missing library throws.
        try { _ = nsig_is_loaded(); _available = true; }
        catch (DllNotFoundException) { _available = false; }
        catch (EntryPointNotFoundException) { _available = false; }
        return _available;
    }
}
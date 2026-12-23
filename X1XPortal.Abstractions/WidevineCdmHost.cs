using System.Reflection;
using System.Runtime.Loader;

namespace X1XPortalClient.Abstractions;

/// <summary>
/// Discovers and dynamically loads the optional Widevine CDM module
/// (<c>widevine.dll</c>). The module is a managed assembly that exports a
/// public class implementing <see cref="IWidevineCdm"/> with a public
/// parameterless constructor.
///
/// Lookup order (beside the executable):
///   1. <c>plugins\widevine\widevine.dll</c>
///   2. <c>plugins\widevine.dll</c>
///   3. <c>widevine.dll</c>
///
/// The module is loaded into its own <see cref="AssemblyLoadContext"/>; the
/// contract assembly is unified with the host's, so the loaded type implements
/// the very <see cref="IWidevineCdm"/> the app was compiled against. A missing
/// or broken module is never fatal: <see cref="TryCreate"/> returns null and
/// the app falls back to clear playback.
/// </summary>
public static class WidevineCdmHost
{
    public const string ModuleFileName = "widevine.dll";

    private static readonly object Gate = new();
    private static readonly Dictionary<string, ModuleLoad> Loads = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Candidate module paths, in lookup order.</summary>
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

    /// <summary>True when a loadable widevine module is installed.</summary>
    public static bool IsAvailable(string? pluginsDirectory = null)
        => Find(pluginsDirectory) is not null;

    /// <summary>Creates a new CDM instance for one playback session. Returns
    /// null when no widevine module is installed; <paramref name="error"/> says why.</summary>
    public static IWidevineCdm? TryCreate(out string? error) => TryCreate(null, out error);

    /// <summary>Creates a new CDM instance from the module found in
    /// <paramref name="pluginsDirectory"/> (default: plugins\ beside the exe).</summary>
    public static IWidevineCdm? TryCreate(string? pluginsDirectory, out string? error)
    {
        var module = Find(pluginsDirectory);
        if (module is null || module.Implementation is not { } implementation)
        {
            error = $"{ModuleFileName} not found — the Widevine CDM module is not installed";
            return null;
        }
        try
        {
            if (Activator.CreateInstance(implementation) is IWidevineCdm cdm)
            {
                error = null;
                return cdm;
            }
            error = $"{Path.GetFileName(module.Path)}: implementation could not be created";
            return null;
        }
        catch (Exception ex)
        {
            error = $"{Path.GetFileName(module.Path)}: {ex.GetBaseException().Message}";
            return null;
        }
    }

    private static ModuleLoad? Find(string? pluginsDirectory)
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
}

using System.Reflection;
using System.Runtime.Loader;

namespace X1XPortalClient.Abstractions;

/// <summary>
/// Loads the SOCKS5 list-provider plugins from <c>plugins\socks5\*.dll</c> —
/// one plugin per list source (geonode, proxyscrape, TheSpeedX, vpn.lat, …).
/// Each plugin exports a public class implementing <see cref="ISocks5ListProvider"/>
/// with a public parameterless constructor, loaded into its own
/// <see cref="AssemblyLoadContext"/> (contracts unified with the host).
/// </summary>
public sealed class Socks5Host
{
    /// <summary>App-lifetime shared host (providers are singletons).</summary>
    public static Socks5Host Shared { get; } = Discover();

    private readonly List<ISocks5ListProvider> _providers = new();
    public IReadOnlyList<ISocks5ListProvider> Providers => _providers;

    public static Socks5Host Discover(string? pluginsDir = null)
    {
        var host = new Socks5Host();
        var dir = pluginsDir ?? PluginPaths.Socks5;
        if (!Directory.Exists(dir)) return host;

        foreach (var dll in Directory.EnumerateFiles(dir, "*.dll", SearchOption.TopDirectoryOnly)
                                      .OrderBy(f => f, StringComparer.OrdinalIgnoreCase))
        {
            try
            {
                var ctx = new PluginLoadContext(dll);
                var asm = ctx.LoadFromAssemblyPath(Path.GetFullPath(dll));
                foreach (var t in asm.GetExportedTypes())
                {
                    if (t.IsAbstract || t.IsInterface || t.IsGenericTypeDefinition) continue;
                    if (!typeof(ISocks5ListProvider).IsAssignableFrom(t)) continue;
                    if (t.GetConstructor(Type.EmptyTypes) is null) continue;
                    if (Activator.CreateInstance(t) is ISocks5ListProvider p) host._providers.Add(p);
                }
            }
            catch
            {
                // broken or incompatible plugin — skip it
            }
        }
        return host;
    }

    /// <summary>Hands the same egress proxy to every SOCKS5 provider that
    /// accepts one (IProxyConfigurableProvider).</summary>
    public void SetProxy(ProxyConfig? proxy)
    {
        foreach (var p in _providers)
            if (p is IProxyConfigurableProvider pc) pc.SetProxy(proxy);
    }

    private sealed class PluginLoadContext : AssemblyLoadContext
    {
        private readonly AssemblyDependencyResolver _resolver;

        public PluginLoadContext(string pluginPath) : base(isCollectible: false)
            => _resolver = new AssemblyDependencyResolver(Path.GetFullPath(pluginPath));

        protected override Assembly? Load(AssemblyName name)
        {
            if (name.Name == "X1XPortal.Abstractions")
                return Assembly.Load(name);

            var path = _resolver.ResolveAssemblyToPath(name);
            return path is null ? null : LoadFromAssemblyPath(path);
        }
    }
}

/// <summary>Merges every SOCKS5 list-provider plugin into one
/// <see cref="ISocks5ListProvider"/> for the UI (countries union, servers
/// deduplicated by host:port, best plugin first).</summary>
public sealed class Socks5ListAggregate : ISocks5ListProvider
{
    private readonly IReadOnlyList<ISocks5ListProvider> _providers;
    public Socks5ListAggregate(IReadOnlyList<ISocks5ListProvider> providers) => _providers = providers;

    public string Id => "socks5";
    public string DisplayName => "SOCKS5 list providers";
    public string? LogoUrl => _providers.Select(p => p.LogoUrl).FirstOrDefault(l => !string.IsNullOrEmpty(l));

    public IReadOnlyList<string> SupportedCountries
    {
        get
        {
            var set = new SortedSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var p in _providers)
            {
                try { foreach (var c in p.SupportedCountries) set.Add(c); } catch { }
            }
            return set.ToList();
        }
    }

    public async Task<IReadOnlyList<Socks5Server>> GetServersAsync(string country, CancellationToken ct)
    {
        var all = new List<Socks5Server>();
        foreach (var p in _providers)
        {
            try { all.AddRange(await p.GetServersAsync(country, ct).ConfigureAwait(false)); } catch { }
        }
        return all.GroupBy(s => (s.Host, s.Port)).Select(g => g.First()).ToList();
    }

    public async Task<IReadOnlyList<Socks5Server>> GetServersAsync(CancellationToken ct)
    {
        var all = new List<Socks5Server>();
        foreach (var p in _providers)
        {
            try { all.AddRange(await p.GetServersAsync(ct).ConfigureAwait(false)); } catch { }
        }
        return all.GroupBy(s => (s.Host, s.Port)).Select(g => g.First()).ToList();
    }

    public void Dispose()
    {
        foreach (var p in _providers)
        {
            try { p.Dispose(); } catch { }
        }
    }
}

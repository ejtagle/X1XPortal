using System.Reflection;
using System.Runtime.Loader;

namespace X1XPortalClient.Abstractions;

/// <summary>
/// Discovers content-provider plugins from the <c>plugins\</c> directory beside
/// the executable and activates every exported provider interface. Each plugin
/// DLL is loaded into its own <see cref="AssemblyLoadContext"/>; the shared
/// contract assembly (X1XPortal.Abstractions) is unified with the default
/// context so provider instances are usable through the interfaces here.
///
/// Adding a provider = drop its DLL into <c>plugins\</c>; no rebuild required.
/// A broken/incompatible plugin is skipped, never fatal.
///
/// Providers implementing <see cref="IRegionalProvider"/> are instantiated
/// once per geolocalization region: the direct instance (id = base id) plus
/// one instance per proxy country the user configured that the provider
/// supports. Regional instances get their proxy via
/// <see cref="IProxyConfigurableProvider"/> and carry a "<c>:cc</c>" id suffix
/// (e.g. "plutotv:us"); they are loaded in their own assembly context so each
/// keeps independent state.
/// </summary>
public sealed class ProviderHost
{
    /// <summary>App-lifetime shared host (providers are singletons).</summary>
    public static ProviderHost Shared { get; } = Discover();

    public sealed record Loaded(AssemblyLoadContext Context, object Provider);

    private readonly List<Loaded> _loaded = new();

    public IReadOnlyList<IContentProvider> Providers =>
        _loaded.ConvertAll(l => l.Provider).OfType<IContentProvider>().ToList();

    /// <summary>Live-channel-list providers (community IPTV lists), in discovery
    /// order. Merged into the live list in the background.</summary>
    public IReadOnlyList<ILiveChannelListProvider> LiveProviders =>
        _loaded.ConvertAll(l => l.Provider).OfType<ILiveChannelListProvider>().ToList();

    /// <summary>EPG providers (electronic program guides), in discovery order.
    /// Merged into the Guide tab in the background.</summary>
    public IReadOnlyList<IEpgProvider> EpgProviders =>
        _loaded.ConvertAll(l => l.Provider).OfType<IEpgProvider>().ToList();

    /// <summary>SOCKS5 list providers (public proxy servers per country), in
    /// discovery order. Used as the fallback when the user has no proxy
    /// configured for a country.</summary>
    public IReadOnlyList<ISocks5ListProvider> SocksProviders =>
        _loaded.ConvertAll(l => l.Provider).OfType<ISocks5ListProvider>().ToList();

    /// <summary>Plugins that accept a proxy for their own HTTP traffic (the
    /// SOCKS5 list provider routes its list downloads through a proxy when the
    /// user configures one). In discovery order.</summary>
    public IReadOnlyList<IProxyConfigurableProvider> ProxyConfigurable =>
        _loaded.ConvertAll(l => l.Provider).OfType<IProxyConfigurableProvider>().ToList();

    /// <summary>Provider ids, in discovery order (used to build the search-scope
    /// dropdown: Portal + one entry per plugin).</summary>
    public static IReadOnlyList<string> ProviderIds(string? pluginsDir = null) =>
        Discover(pluginsDir).Providers.Select(p => p.Id).ToList();

    /// <summary>Discover plugins and activate them. <paramref name="proxies"/>
    /// (user-configured SOCKS5 proxies) decides which regional instances are
    /// created; <see cref="AppSettings"/> lives in the app assembly, so the
    /// host takes the list as a parameter instead.</summary>
    public static ProviderHost Discover(string? pluginsDir = null, IReadOnlyList<ProxyConfig>? proxies = null)
    {
        var host = new ProviderHost();
        proxies ??= Array.Empty<ProxyConfig>();
        pluginsDir ??= Path.Combine(AppContext.BaseDirectory, "plugins");
        if (!Directory.Exists(pluginsDir)) return host;

        foreach (var dll in Directory.EnumerateFiles(pluginsDir, "*.dll", SearchOption.AllDirectories).OrderBy(f => f, StringComparer.OrdinalIgnoreCase))
        {
            try
            {
                var ctx = new ProviderLoadContext(dll);
                var asm = ctx.LoadFromAssemblyPath(dll);
                foreach (var t in asm.GetExportedTypes()
                             .Where(t => !t.IsAbstract && !t.IsInterface
                                         && (typeof(IContentProvider).IsAssignableFrom(t)
                                             || typeof(ILiveChannelListProvider).IsAssignableFrom(t)
                                             || typeof(IEpgProvider).IsAssignableFrom(t))))
                {
                    if (Activator.CreateInstance(t) is { } provider
                        && (provider is IContentProvider or ILiveChannelListProvider or IEpgProvider))
                        host._loaded.Add(new Loaded(ctx, provider));
                }
            }
            catch
            {
                // broken or incompatible plugin — skip it, the app keeps running
            }
        }

        // Regional instances: one extra instance per configured proxy country
        // the provider supports. Each gets a fresh assembly context (independent
        // state) and its proxy via IProxyConfigurableProvider.
        foreach (var dll in Directory.EnumerateFiles(pluginsDir, "*.dll", SearchOption.AllDirectories).OrderBy(f => f, StringComparer.OrdinalIgnoreCase))
        {
            try
            {
                var ctx = new ProviderLoadContext(dll);
                var asm = ctx.LoadFromAssemblyPath(dll);
                foreach (var t in asm.GetExportedTypes()
                             .Where(t => !t.IsAbstract && !t.IsInterface
                                         && typeof(IRegionalProvider).IsAssignableFrom(t)
                                         && (typeof(IContentProvider).IsAssignableFrom(t)
                                             || typeof(ILiveChannelListProvider).IsAssignableFrom(t)
                                             || typeof(IEpgProvider).IsAssignableFrom(t))))
                {
                    if (Activator.CreateInstance(t) is not { } probe) continue;
                    var baseId = BaseId(probe);
                    if (baseId is null) continue;
                    foreach (var region in ((IRegionalProvider)probe).Regions)
                    {
                        var proxy = proxies.FirstOrDefault(p =>
                            string.Equals(p.Country, region.Country, StringComparison.OrdinalIgnoreCase));
                        if (proxy is null) continue;
                        var instance = Activator.CreateInstance(t);
                        if (instance is null) continue;
                        if (instance is not (IContentProvider or ILiveChannelListProvider or IEpgProvider)) continue;
                        if (instance is IProxyConfigurableProvider pc) pc.SetProxy(proxy);
                        var id = baseId + ":" + region.Country.ToLowerInvariant();
                        if (!SetId(instance, id)) continue;
                        host._loaded.Add(new Loaded(ctx, instance));
                    }
                }
            }
            catch
            {
                // regional instantiation failure never breaks the base host
            }
        }
        return host;
    }

    /// <summary>Base id of any provider-ish object (before the ":cc" suffix).</summary>
    private static string? BaseId(object provider) => provider switch
    {
        IContentProvider cp => cp.Id,
        ILiveChannelListProvider lp => lp.Id,
        IEpgProvider ep => ep.Id,
        _ => null,
    };

    /// <summary>Set the instance Id property to a regional id (":cc" suffix).
    /// Works because every provider implements Id as a simple auto-property.</summary>
    private static bool SetId(object instance, string id)
    {
        var field = instance.GetType()
            .GetField("<Id>k__BackingField", BindingFlags.Instance | BindingFlags.NonPublic);
        if (field is null) return false;
        field.SetValue(instance, id);
        return true;
    }

    /// <summary>Isolated load context per plugin. Contract assemblies and BCL
    /// references resolve from the default context (type unification); everything
    /// else loads from the plugin's own directory.</summary>
    private sealed class ProviderLoadContext : AssemblyLoadContext
    {
        private readonly AssemblyDependencyResolver _resolver;

        public ProviderLoadContext(string pluginPath) : base(isCollectible: false)
            => _resolver = new AssemblyDependencyResolver(pluginPath);

        protected override Assembly? Load(AssemblyName name)
        {
            if (name.Name == "X1XPortal.Abstractions")
                return Assembly.Load(name);   // unify contracts with the app

            var path = _resolver.ResolveAssemblyToPath(name);
            return path is null ? null : LoadFromAssemblyPath(path);
        }
    }
}

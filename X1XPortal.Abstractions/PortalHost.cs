using System.Reflection;
using System.Runtime.Loader;

using X1XPortalClient.Portal;

namespace X1XPortalClient.Abstractions;

/// <summary>
/// Activates the portal backend (X1XPortal.Providers.Portal plugin) from the
/// plugins\ directory — the portal is a dynamically loaded provider like the
/// content ones, so the app assembly never links it. The plugin type is found
/// by its IPortalBackend implementation and constructed through reflection
/// (its constructor takes the servers, session, device, certificate policy,
/// profile and an optional SOCKS5 proxy for regional egress).
/// </summary>
public static class PortalHost
{
    public static IPortalBackend Create(string primaryServer, string backupServer, Session session,
                                        DeviceIdentity device, bool acceptAllCertificates,
                                        PortalProfile profile, ProxyConfig? proxy = null,
                                        string? pluginsDir = null)
    {
        var dir = pluginsDir ?? Path.Combine(AppContext.BaseDirectory, "plugins");
        var dll = Path.Combine(dir, "X1XPortal.Providers.Portal.dll");
        if (!File.Exists(dll))
            throw new FileNotFoundException("Portal backend plugin not found — copy X1XPortal.Providers.Portal.dll into plugins\\.", dll);

        var ctx = new PortalLoadContext(dll);
        var asm = ctx.LoadFromAssemblyPath(dll);
        var type = asm.GetExportedTypes()
                       .FirstOrDefault(t => !t.IsAbstract && typeof(IPortalBackend).IsAssignableFrom(t))
                   ?? throw new InvalidOperationException("No IPortalBackend implementation in " + dll);

        var ctor = type.GetConstructors()
            .FirstOrDefault(c => c.GetParameters().Length == 7)
            ?? throw new InvalidOperationException("Portal backend ctor must take 7 parameters (servers, session, device, certs, profile, proxy).");

        return ctor.Invoke(new object?[]
               {
                   primaryServer, backupServer, session, device, acceptAllCertificates, profile, proxy,
               }) as IPortalBackend
               ?? throw new InvalidOperationException("Portal backend activation returned no instance.");
    }

    /// <summary>The proxy configured for <paramref name="country"/> (case-insensitive),
    /// or null — used to route the portal through a regional egress when the
    /// user configured one for their home country.</summary>
    public static ProxyConfig? ProxyForCountry(IReadOnlyList<ProxyConfig>? proxies, string? country) =>
        string.IsNullOrWhiteSpace(country) ? null
            : proxies?.FirstOrDefault(p => string.Equals(p.Country, country, StringComparison.OrdinalIgnoreCase));

    /// <summary>Isolated load context per plugin (same policy as ProviderHost):
    /// contracts and BCL resolve from the default context, everything else from
    /// the plugin's own directory.</summary>
    private sealed class PortalLoadContext : AssemblyLoadContext
    {
        private readonly AssemblyDependencyResolver _resolver;

        public PortalLoadContext(string pluginPath) : base(isCollectible: false)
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

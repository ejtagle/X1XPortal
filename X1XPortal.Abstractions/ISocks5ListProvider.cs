namespace X1XPortalClient.Abstractions;

/// <summary>One SOCKS5 server reported by a list plugin: host, port, optional
/// credentials, the country it serves (ISO alpha-2; "" when the source list
/// publishes no country) and the source list it came from (e.g. "geonode").
/// Class (not record) so System.Text.Json round-trips it and the plugin can
/// fill in the country after the fact.</summary>
public sealed class Socks5Server
{
    public string Host { get; set; } = "";
    public int Port { get; set; }
    public string? UserName { get; set; }
    public string? Password { get; set; }
    public string Country { get; set; } = "";
    public string Source { get; set; } = "";

    /// <summary>When non-null this entry is not a dialable SOCKS5 server but a
    /// WireGuard egress described by a wg-quick config text (PrivateKey/Address/
    /// Peer PublicKey/Endpoint/...). The app starts an in-process WireGuard
    /// tunnel for it only when the video player needs it; Host/Port are then
    /// informational (label) only and must not be dialed.</summary>
    public string? WireGuardConfig { get; set; }

    public Socks5Server() { }

    public Socks5Server(string host, int port, string? userName, string? password, string country, string source)
    {
        Host = host;
        Port = port;
        UserName = userName;
        Password = password;
        Country = country;
        Source = source;
    }

    public override string ToString() => $"{Host}:{Port} ({Country}) [{Source}]";
}

/// <summary>Optional capability: a plugin that reports public SOCKS5 proxy
/// servers per country, so the app can fall back to a plugin-supplied proxy
/// when the user has none configured. The UI renders the plugin's name and
/// logo from these members; implementations must have a public parameterless
/// constructor.</summary>
public interface ISocks5ListProvider : IDisposable
{
    /// <summary>Stable identifier (e.g. "socks5").</summary>
    string Id { get; }

    /// <summary>User-facing name shown in status lines and dialogs.</summary>
    string DisplayName { get; }

    /// <summary>Logo URL (http(s) or data: URI) shown next to the provider
    /// name; null = no logo.</summary>
    string? LogoUrl { get; }

    /// <summary>Countries the plugin can report servers for (ISO alpha-2).
    /// Cheap: derived from the last cached list, no network.</summary>
    IReadOnlyList<string> SupportedCountries { get; }

    /// <summary>Servers for one country (ISO alpha-2), best source first.
    /// Empty when the country has none. Must not throw on network failure.</summary>
    Task<IReadOnlyList<Socks5Server>> GetServersAsync(string country, CancellationToken ct);

    /// <summary>All servers from every source (cached). Must not throw on
    /// network failure — return whatever is available (possibly empty).</summary>
    Task<IReadOnlyList<Socks5Server>> GetServersAsync(CancellationToken ct);
}

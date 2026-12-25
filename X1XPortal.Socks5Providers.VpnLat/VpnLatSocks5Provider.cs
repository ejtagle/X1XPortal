using X1XPortalClient.Abstractions;

namespace X1XPortalClient.Socks5;

/// <summary>SOCKS5 provider plugin — source: VPN.lat WireGuard servers
/// (busystane.com API).  Entries are NOT dialable SOCKS5 servers: they carry
/// a wg-quick config in <see cref="Socks5Server.WireGuardConfig"/> and the app
/// starts an in-process WireGuard tunnel for them.  Per-country only.</summary>
public sealed class VpnLatSocks5Provider : ISocks5ListProvider
{
    private readonly VpnLatService _vpn = new();

    public string Id => "socks5-vpnlat";
    public string DisplayName => "WireGuard: VPN.lat";
    public string? LogoUrl => null;

    public IReadOnlyList<string> SupportedCountries => X1XPortalClient.Socks5Plugins.Socks5PluginCommon.DefaultCountries;

    public Task<IReadOnlyList<Socks5Server>> GetServersAsync(string country, CancellationToken ct = default)
        => _vpn.GetServersAsync(country, ct);

    // This source is per-country only; there is no cheap "all countries" list.
    public Task<IReadOnlyList<Socks5Server>> GetServersAsync(CancellationToken ct = default)
        => Task.FromResult<IReadOnlyList<Socks5Server>>(Array.Empty<Socks5Server>());

    public void Dispose() => _vpn.Dispose();
}

using System.Net;
using System.Net.Sockets;
using System.Text.RegularExpressions;
using TqkLibrary.VpnClient.Drivers.WireGuard;
using TqkLibrary.VpnClient.Drivers.WireGuard.Transport;
using TqkLibrary.VpnClient.IpStack;
using TqkLibrary.VpnClient.Sockets;
using TqkLibrary.VpnClient.WireGuard.Config;

namespace X1XPortalClient.Playback;

/// <summary>
/// In-process WireGuard tunnel built on the vendored managed client
/// (ThirdParty/TqkLibrary.VpnClient): Noise_IKpsk2 handshake + userspace
/// TCP/IP stack. This replaces the external wireproxy.exe child and its
/// on-disk config files.
/// </summary>
public sealed class WireGuardTunnel : IAsyncDisposable
{
    private readonly WireGuardConnection _vpn;
    private readonly TcpIpStack _stack;

    public IPAddress AssignedAddress { get; }

    private WireGuardTunnel(WireGuardConnection vpn, TcpIpStack stack, IPAddress assigned)
    {
        _vpn = vpn;
        _stack = stack;
        AssignedAddress = assigned;
    }

    /// <summary>Connects a WireGuard tunnel from a wg-quick style config text
    /// ([Interface] PrivateKey/Address/DNS + [Peer] PublicKey/Endpoint/AllowedIPs/PersistentKeepalive).</summary>
    public static async Task<WireGuardTunnel> ConnectAsync(string wgQuickConfig, CancellationToken ct = default)
    {
        var p = WgQuick.Parse(wgQuickConfig);

        var cfg = new WireGuardConfig
        {
            PrivateKey = p.PrivateKey,
            PeerPublicKey = p.PeerPublicKey,
            PresharedKey = p.PresharedKey,
            Address = p.Address,
            PrefixLength = p.PrefixLength,
            DnsServers = p.DnsServers,
            AllowedIps = p.AllowedIps,
            PersistentKeepaliveSeconds = p.PersistentKeepaliveSeconds,
            Mtu = p.Mtu,
        };

        var vpn = new WireGuardConnection(p.Host, p.Port, cfg, new WireGuardSocketTransportFactory());
        try
        {
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct);
            linked.CancelAfter(TimeSpan.FromSeconds(30));
            await vpn.ConnectAsync(linked.Token).ConfigureAwait(false);
            var assigned = vpn.AssignedAddress ?? IPAddress.Any;
            var stack = new TcpIpStack(vpn.PacketChannel, assigned, null);
            return new WireGuardTunnel(vpn, stack, assigned);
        }
        catch
        {
            try { await vpn.DisposeAsync().ConfigureAwait(false); } catch { }
            throw;
        }
    }

    /// <summary>Opens a TCP stream to <paramref name="remote"/> through the tunnel.</summary>
    public async Task<Stream> ConnectTcpAsync(IPAddress remote, int port, CancellationToken ct = default)
    {
        var c = await VpnTcpClient.ConnectAsync(_stack, remote, (ushort)port, ct).ConfigureAwait(false);
        return c.GetStream();
    }

    public async ValueTask DisposeAsync()
    {
        try { _stack.Dispose(); } catch { }
        try { await _vpn.DisposeAsync().ConfigureAwait(false); } catch { }
    }
}

/// <summary>wg-quick config text parser (only the fields WireGuard itself needs).</summary>
internal sealed class WgQuick
{
    public byte[] PrivateKey = Array.Empty<byte>();
    public byte[] PeerPublicKey = Array.Empty<byte>();
    public byte[]? PresharedKey;
    public IPAddress Address = IPAddress.Any;
    public int PrefixLength = 32;
    public IPAddress[] DnsServers = Array.Empty<IPAddress>();
    public string[] AllowedIps = new[] { "0.0.0.0/0", "::/0" };
    public int PersistentKeepaliveSeconds;
    public string Host = "";
    public int Port;
    public int Mtu = 1420;

    public static WgQuick Parse(string text)
    {
        var r = new WgQuick();
        string section = "";
        foreach (var raw in text.Replace("\r\n", "\n").Split('\n'))
        {
            var line = raw.Trim();
            if (line.Length == 0 || line.StartsWith("#") || line.StartsWith(";")) continue;
            if (line.StartsWith("[") && line.EndsWith("]"))
            {
                section = line.Trim('[', ']').Trim().ToLowerInvariant();
                continue;
            }
            var eq = line.IndexOf('=');
            if (eq <= 0) continue;
            var key = line[..eq].Trim();
            var val = line[(eq + 1)..].Trim();
            if (section == "interface")
            {
                switch (key.ToLowerInvariant())
                {
                    case "privatekey": r.PrivateKey = Convert.FromBase64String(val); break;
                    case "address":
                        var first = val.Split(',')[0].Trim();
                        var parts = first.Split('/');
                        r.Address = IPAddress.Parse(parts[0]);
                        if (parts.Length > 1 && int.TryParse(parts[1], out var pl)) r.PrefixLength = pl;
                        break;
                    case "dns":
                        r.DnsServers = val.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                            .Select(s => IPAddress.TryParse(s, out var a) ? a : null).Where(a => a is not null).Select(a => a!).ToArray();
                        break;
                    case "mtu": if (int.TryParse(val, out var mtu)) r.Mtu = mtu; break;
                }
            }
            else if (section == "peer")
            {
                switch (key.ToLowerInvariant())
                {
                    case "publickey": r.PeerPublicKey = Convert.FromBase64String(val); break;
                    case "presharedkey": r.PresharedKey = Convert.FromBase64String(val); break;
                    case "allowedips":
                        r.AllowedIps = val.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
                        break;
                    case "persistentkeepalive": int.TryParse(val, out r.PersistentKeepaliveSeconds); break;
                    case "endpoint":
                        var li = val.LastIndexOf(':');
                        if (li > 0)
                        {
                            r.Host = val[..li].Trim('[', ']');
                            int.TryParse(val[(li + 1)..], out r.Port);
                        }
                        break;
                }
            }
        }
        if (r.PrivateKey.Length != 32) throw new FormatException("WireGuard config: missing/invalid PrivateKey");
        if (r.PeerPublicKey.Length != 32) throw new FormatException("WireGuard config: missing/invalid PublicKey");
        if (r.Host.Length == 0 || r.Port <= 0) throw new FormatException("WireGuard config: missing/invalid Endpoint");
        return r;
    }
}

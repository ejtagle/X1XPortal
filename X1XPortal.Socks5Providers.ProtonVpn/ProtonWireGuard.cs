using System.Security.Cryptography;
using System.Text;

namespace X1XPortalClient.Socks5Plugins;

/// <summary>
/// Proton VPN WireGuard config helpers (from the public fusetim/protonvpn-wireguard-generator
/// gist + ProtonVPN app source):
///   • the API-issued key pair is Ed25519 (PKCS#8 PEM). The WireGuard PrivateKey is
///     derived the same way as gopenpgp's toX25519Base64:
///     SHA-512(last 32 bytes of the PKCS#8 private key) → first 32 bytes → clamp
///     (h[0]&amp;=0xF8; h[31]&amp;=0x7F; h[31]|=0x40) → base64.
///   • with the server logical + register response a wg-quick config is built:
///     Interface PrivateKey/Address 10.2.0.2/32/DNS 10.2.0.1,
///     Peer PublicKey=X25519PublicKey, Endpoint=EntryIP:51820, AllowedIPs 0.0.0.0/0.
/// The HTTP flow (key/certificate registration, logicals) is the next code slice:
///   GET /api/vpn/v1/certificate/key/EC → PrivateKey/PublicKey PEM
///   POST /api/vpn/v1/certificate {ClientPublicKey, Mode:"persistent", DeviceName,
///        Features:{peerName, peerIp, peerPublicKey, platform:"Windows", SafeMode,
///        SplitTCP, PortForwarding, RandomNAT, NetShieldLevel}}
///   GET /api/vpn/logicals → LogicalServers[] (ID, Name, EntryCountry, ExitCountry,
///        Tier, Features, Servers[{EntryIP, Domain, X25519PublicKey, …}]).
/// account.protonvpn.com/api/… with the account's AUTH-&lt;uid&gt; + Session-Id cookies
/// (x-pm-uid + x-pm-appversion web-vpn-settings@5.0.2.0).
/// </summary>
public static class ProtonWireGuard
{
    /// <summary>gopenpgp toX25519Base64 equivalent.</summary>
    public static string ToX25519PrivateKeyBase64(string privateKeyPem)
    {
        var b64 = new StringBuilder();
        foreach (var line in privateKeyPem.Split('\n'))
        {
            var l = line.Trim();
            if (l.Length == 0 || l.StartsWith("-----")) continue;
            b64.Append(l);
        }
        var der = Convert.FromBase64String(b64.ToString());
        var last = der[^32..];
        var hash = SHA512.HashData(last);
        var scalar = hash[..32];
        scalar[0] &= 0xF8;
        scalar[31] &= 0x7F;
        scalar[31] |= 0x40;
        return Convert.ToBase64String(scalar);
    }

    /// <summary>Equivalent of gist generateConfig(): wg-quick text for one peer.</summary>
    public static string BuildConfig(string x25519PrivateKeyBase64, string peerName, string peerPublicKey,
        string peerIp, int port = 51820) =>
        "[Interface]\n" +
        $"PrivateKey = {x25519PrivateKeyBase64}\n" +
        "Address = 10.2.0.2/32\n" +
        "DNS = 10.2.0.1\n\n" +
        "[Peer]\n" +
        $"# {peerName}\n" +
        $"PublicKey = {peerPublicKey}\n" +
        "AllowedIPs = 0.0.0.0/0\n" +
        $"Endpoint = {peerIp}:{port}\n";
}

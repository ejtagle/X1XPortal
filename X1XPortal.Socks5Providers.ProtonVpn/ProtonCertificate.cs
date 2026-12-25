using System.Security.Cryptography;
using System.Text;
using Org.BouncyCastle.Crypto;
using Org.BouncyCastle.Crypto.Generators;
using Org.BouncyCastle.Crypto.Parameters;
using Org.BouncyCastle.OpenSsl;
using Org.BouncyCastle.Security;

namespace X1XPortalClient.Socks5Plugins;

public sealed record ProtonCertificateKeys(string PrivateKeyPem, string PublicKeyPem, string PublicKeyBase64, string PublicKeyPemBody);

/// <summary>
/// Proton VPN's /vpn/v1/certificate expects an Ed25519 public key (gopenpgp
/// ed25519.KeyPair). We generate the same key locally with BouncyCastle, send
/// the PKIX PEM (or its base64 body) with ClientPublicKeyMode "EC", and the
/// WireGuard private key is derived by ProtonWireGuard.ToX25519PrivateKeyBase64.
/// </summary>
public static class ProtonCertificate
{
    public static ProtonCertificateKeys Generate()
    {
        var gen = new Ed25519KeyPairGenerator();
        gen.Init(new Ed25519KeyGenerationParameters(new SecureRandom()));
        var kp = gen.GenerateKeyPair();
        var privPem = Pem(kp.Private);
        var pubPem = Pem(kp.Public);
        var bodyBuilder = new StringBuilder();
        foreach (var line in pubPem.Split('\n'))
        {
            var l = line.Trim();
            if (l.Length == 0 || l.StartsWith("-----")) continue;
            bodyBuilder.Append(l);
        }
        return new ProtonCertificateKeys(privPem, pubPem, bodyBuilder.ToString(), bodyBuilder.ToString());
    }

    private static string Pem(AsymmetricKeyParameter key)
    {
        using var sw = new StringWriter();
        var pw = new PemWriter(sw);
        pw.WriteObject(key);
        pw.Writer.Flush();
        return sw.ToString();
    }
}

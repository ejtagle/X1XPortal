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
        // BouncyCastle writes Ed25519 PKCS#8 with the seed wrapped in a nested
        // OCTET STRING (83 bytes). Proton/gopenpgp expect the standard 48-byte
        // form (seed directly in the privateKey OCTET STRING); rebuild it from
        // the last 32 bytes of the generated DER.
        var privPem = ToStandardPkcs8Pem(Pem(kp.Private));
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

    /// <summary>Re-encode an Ed25519 PKCS#8 PEM (any valid form) as the
    /// standard 48-byte template used by gopenpgp / Python cryptography:
    /// 30 2E 02 01 00 30 05 06 03 2B 65 70 04 20 04 20 &lt;32-byte seed&gt;
    /// (16-byte header + seed; the last 32 bytes are the seed either way).</summary>
    private static string ToStandardPkcs8Pem(string anyPkcs8Pem)
    {
        var b64 = new StringBuilder();
        foreach (var line in anyPkcs8Pem.Split('\n'))
        {
            var l = line.Trim();
            if (l.Length == 0 || l.StartsWith("-----")) continue;
            b64.Append(l);
        }
        var der = Convert.FromBase64String(b64.ToString());
        var seed = der[^32..];
        var standard = new byte[16 + 32];
        // 30 2E (SEQUENCE len 46) 02 01 00 (version 0)
        // 30 05 06 03 2B 65 70 (AlgorithmIdentifier: OID Ed25519)
        // 04 20 04 20 <seed>
        standard[0] = 0x30; standard[1] = 0x2E;
        standard[2] = 0x02; standard[3] = 0x01; standard[4] = 0x00;
        standard[5] = 0x30; standard[6] = 0x05; standard[7] = 0x06; standard[8] = 0x03;
        standard[9] = 0x2B; standard[10] = 0x65; standard[11] = 0x70;
        standard[12] = 0x04; standard[13] = 0x20;
        standard[14] = 0x04; standard[15] = 0x20;
        seed.CopyTo(standard.AsSpan(16));
        var enc = Convert.ToBase64String(standard);
        var sb = new StringBuilder("-----BEGIN PRIVATE KEY-----\n");
        for (int i = 0; i < enc.Length; i += 64)
            sb.Append(enc, i, Math.Min(64, enc.Length - i)).Append('\n');
        sb.Append("-----END PRIVATE KEY-----\n");
        return sb.ToString();
    }
}

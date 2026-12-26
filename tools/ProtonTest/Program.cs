// ProtonTest — offline verification for the Proton VPN WireGuard/crypto helpers.
//   dotnet run --project tools\ProtonTest -c Release
//   dotnet run --project tools\ProtonTest -c Release --qr   (live QR fork start/poll)
// Checks: Ed25519->X25519 derivation against an independent Python vector,
// generated key PEM shape, clamping, wg-quick config text, QR payload format.
using System.Security.Cryptography;
using X1XPortalClient.Abstractions;
using X1XPortalClient.Socks5Plugins;

if (args.Length > 0 && args[0] == "--qr")
{
    using var provider = new ProtonVpnSocks5Provider();
    Console.WriteLine("StartQrLoginAsync ...");
    var start = await provider.StartQrLoginAsync(CancellationToken.None);
    if (start is null)
    {
        Console.WriteLine("FAIL: StartQrLoginAsync returned null");
        return 1;
    }
    Console.WriteLine($"PASS start: DisplayCode={start.DisplayCode} ExpiresAt={start.ExpiresAt:o}");
    Console.WriteLine($"PASS payload: {start.Payload}");
    Console.WriteLine($"PASS instructions: {start.Instructions}");
    Console.WriteLine($"PASS loginId (selector) len={start.LoginId.Length}");
    Console.WriteLine("\nPollQrLoginAsync (expect Pending while unapproved) ...");
    var result = await provider.PollQrLoginAsync(start.LoginId, CancellationToken.None);
    Console.WriteLine($"poll result: {result.State} {result.Message ?? ""}");
    Console.WriteLine(result.State == QrLoginState.Pending ? "PASS poll pending" : $"note: poll state = {result.State}");
    return 0;
}

int failures = 0;
void Check(string name, bool ok, string detail = "")
{
    Console.WriteLine($"{(ok ? "PASS" : "FAIL")} {name} {detail}");
    if (!ok) failures++;
}

// 1. Fixed vector: Ed25519 seed 00..1f (Python/cryptography PKCS#8 PEM),
//    expected X25519 = OJTupJxYCu+BaTV2K+BJVZ1tFEDe3hLmoSXxhB//jm8=
const string fixedPem =
    "-----BEGIN PRIVATE KEY-----\n" +
    "MC4CAQAwBQYDK2VwBCIEIAABAgMEBQYHCAkKCwwNDg8QERITFBUWFxgZGhscHR4f\n" +
    "-----END PRIVATE KEY-----\n";
var derived = ProtonWireGuard.ToX25519PrivateKeyBase64(fixedPem);
Check("fixed-vector Ed25519->X25519", derived == "OJTupJxYCu+BaTV2K+BJVZ1tFEDe3hLmoSXxhB//jm8=", $"got {derived}");

// 2. Generated key pairs: PEM shape, SPKI body, clamping of derived key.
for (var i = 0; i < 3; i++)
{
    var keys = ProtonCertificate.Generate();
    Check($"gen[{i}] private PEM header", keys.PrivateKeyPem.StartsWith("-----BEGIN PRIVATE KEY-----"));
    Check($"gen[{i}] public PEM header", keys.PublicKeyPem.StartsWith("-----BEGIN PUBLIC KEY-----"));
    var body = keys.PublicKeyBase64;
    Check($"gen[{i}] public body 60 chars", body.Length == 60, $"len={body.Length}");
    var spki = Convert.FromBase64String(body);
    Check($"gen[{i}] SPKI 44 bytes, Ed25519 prefix",
        spki.Length == 44 && spki.AsSpan(0, 12).SequenceEqual(new byte[] { 0x30, 0x2a, 0x30, 0x05, 0x06, 0x03, 0x2b, 0x65, 0x70, 0x03, 0x21, 0x00 }),
        $"len={spki.Length} head={Convert.ToHexString(spki.AsSpan(0, Math.Min(12, spki.Length)))}");
    Check($"gen[{i}] PublicKeyPemBody == PublicKeyBase64", keys.PublicKeyPemBody == body);
    var x = Convert.FromBase64String(ProtonWireGuard.ToX25519PrivateKeyBase64(keys.PrivateKeyPem));
    Check($"gen[{i}] X25519 32 bytes, clamped",
        x.Length == 32 && (x[0] & 0x07) == 0 && (x[31] & 0x80) == 0 && (x[31] & 0x40) != 0,
        $"first={x[0]:x2} last={x[31]:x2}");
    Check($"gen[{i}] private DER is 48 bytes (PKCS#8 Ed25519)",
        Convert.FromBase64String(string.Concat(keys.PrivateKeyPem.Split('\n')
            .Where(l => !string.IsNullOrWhiteSpace(l) && !l.StartsWith("-----")))).Length == 48);
}

// 3. wg-quick config golden text.
var cfg = ProtonWireGuard.BuildConfig("PRIV", "US#42", "PUBKEY", "203.0.113.7");
var expectedCfg =
    "[Interface]\nPrivateKey = PRIV\nAddress = 10.2.0.2/32\nDNS = 10.2.0.1\n\n" +
    "[Peer]\n# US#42\nPublicKey = PUBKEY\nAllowedIPs = 0.0.0.0/0\nEndpoint = 203.0.113.7:51820\n";
Check("BuildConfig golden text", cfg == expectedCfg);
Check("BuildConfig custom port", ProtonWireGuard.BuildConfig("P", "N", "K", "10.0.0.1", 1194).EndsWith("Endpoint = 10.0.0.1:1194\n"));

// 4. QR payload format.
Check("BuildQrPayload", ProtonVpnSocks5Provider.BuildQrPayload("ABCD1234") ==
    "https://account.proton.me/vpn/tv/code/ABCD1234?clientId=android_tv-vpn&source=apk");

Console.WriteLine(failures == 0 ? "\nALL CHECKS PASSED" : $"\n{failures} CHECK(S) FAILED");
return failures == 0 ? 0 : 1;

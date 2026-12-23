using System.Security.Cryptography;
using System.Text;

namespace X1XPortalClient.Crypto;

/// <summary>
/// Portal request/response crypto — a 1:1 port of the original app's
/// fc.a (hex codec), fc.b (3DES engine) and dc.a/dc.b (custom Base64) classes,
/// as recovered from the APK and verified by executing the original classes.
///
/// Wire format (request body):
///     JSON  --3DES/ECB/PKCS5-->  bytes  --Base64-->  string  --lowercase hex-->  wire
/// Response: the envelope { "returnCode", "errorMessage", "data" } carries the
/// ciphertext in "data" as the same hex(Base64(ciphertext)) string.
///
/// Quirks kept faithfully:
///   * The Base64 decoder skips CR/LF and '=', and treats characters outside
///     the alphabet as value 63 (this is how the four '-' dashes in the
///     UUID-shaped key string end up contributing bits).
///   * The hex encoder does NOT zero-pad nibbles (fc.a.c) — harmless for the
///     ASCII Base64 output (every char >= 0x2B) but reproduced anyway.
/// </summary>
public static class PortalCrypto
{
    /// <summary>The runtime key installed at app init (za.f.j0 -&gt; k2.b.g()). Also the X-Client-Meta salt.</summary>
    public const string RuntimeKeyString = "213f24ac-14b7-4c03-a209-383ead1b014f";

    /// <summary>Subtitle content uses its own hard-coded key (wb.f -&gt; cc.j.b).</summary>
    public const string SubtitleKeyString = "NxZZ7EYgaJiJSBHjnq7sDxYvYRm32tPQ";

    private static readonly int[] Table = BuildTable();

    /// <summary>
    /// Effective 3DES key = first 24 bytes of CustomBase64Decode(RuntimeKeyString)
    /// (DESedeKeySpec consumes only the first 24 bytes of the 27 the decoder produces).
    /// Verified by running the original classes on a JVM.
    /// </summary>
    public static byte[] RuntimeKey { get; } = Convert.FromHexString("db5ddfdb869cff5e1beffe1cd37fdadb4f7fdfcdde69dd5b");

    public static byte[] SubtitleKey { get; } = DeriveKey(SubtitleKeyString);

    private static int[] BuildTable()
    {
        const string alphabet = "ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789+/";
        var t = new int[128];
        Array.Fill(t, -1);
        for (var i = 0; i < alphabet.Length; i++) t[alphabet[i]] = i;
        return t;
    }

    /// <summary>dc.a.e — custom Base64 decode: skips CR/LF/'=', unknown chars count as 63.</summary>
    public static byte[] CustomBase64Decode(string s)
    {
        var acc = 0;
        var bits = 0;
        var output = new List<byte>(s.Length * 3 / 4 + 4);
        foreach (var c in s)
        {
            if (c is '\r' or '\n' or '=') continue;
            var v = c < 128 ? Table[c] : -1;
            if (v < 0) v = 63;
            acc = (acc << 6) | (v & 0x3F);
            bits += 6;
            if (bits >= 8)
            {
                bits -= 8;
                output.Add((byte)((acc >> bits) & 0xFF));
            }
        }
        return output.ToArray();
    }

    /// <summary>fc.a.b — hex pairs to characters (the decoded Base64 text is pure ASCII).</summary>
    public static string FromWireHex(string hex)
    {
        if (hex.Length % 2 != 0) throw new FormatException("ciphertext hex must have an even length");
        var bytes = new byte[hex.Length / 2];
        for (var i = 0; i < bytes.Length; i++) bytes[i] = Convert.ToByte(hex.Substring(i * 2, 2), 16);
        return Encoding.UTF8.GetString(bytes);
    }

    /// <summary>
    /// fc.b.b — encrypt: 3DES/ECB/PKCS5 -&gt; Base64 (line breaks stripped) -&gt; quirky lowercase hex.
    /// </summary>
    public static string Encrypt(string plain, byte[]? key = null)
    {
        key ??= RuntimeKey;
        using var tdes = TripleDES.Create();
        tdes.Mode = CipherMode.ECB;
        tdes.Padding = PaddingMode.PKCS7; // PKCS5 == PKCS7 for 8-byte block ciphers
        tdes.Key = key;
        var cipher = tdes.CreateEncryptor()
            .TransformFinalBlock(Encoding.UTF8.GetBytes(plain), 0, Encoding.UTF8.GetByteCount(plain));
        var b64 = Convert.ToBase64String(cipher); // standard alphabet, no line breaks (dc.b wraps at 72, fc.b strips them)
        var sb = new StringBuilder(b64.Length * 2);
        foreach (var ch in b64) sb.Append(Convert.ToString(ch, 16)); // Integer.toHexString: no zero-padding
        return sb.ToString();
    }

    /// <summary>fc.b.a — decrypt: hex -&gt; custom Base64 -&gt; 3DES/ECB/PKCS5.</summary>
    public static string Decrypt(string cipherHex, byte[]? key = null)
    {
        key ??= RuntimeKey;
        var b64 = FromWireHex(cipherHex);
        var cipher = CustomBase64Decode(b64);
        if (cipher.Length == 0 || cipher.Length % 8 != 0) return string.Empty;
        using var tdes = TripleDES.Create();
        tdes.Mode = CipherMode.ECB;
        tdes.Padding = PaddingMode.PKCS7;
        tdes.Key = key;
        var plain = tdes.CreateDecryptor().TransformFinalBlock(cipher, 0, cipher.Length);
        return Encoding.UTF8.GetString(plain);
    }

    /// <summary>Derive a 3DES key exactly as DESedeKeySpec does: decode, take the first 24 bytes.</summary>
    public static byte[] DeriveKey(string keyString)
    {
        var decoded = CustomBase64Decode(keyString);
        var key = new byte[24];
        Array.Copy(decoded, key, Math.Min(24, decoded.Length));
        return key;
    }

    /// <summary>zb.a.maybeInjectClientMeta — MD5(traceUuid + RUNTIME_KEY), lowercase hex.</summary>
    public static string ClientMeta(string traceUuid)
    {
        var hash = MD5.HashData(Encoding.UTF8.GetBytes(traceUuid + RuntimeKeyString));
        return Convert.ToHexString(hash).ToLowerInvariant();
    }

    public static string NewTrace() => Guid.NewGuid().ToString();
}

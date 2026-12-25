using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;

namespace X1XPortalClient.Netflix;

/// <summary>
/// First slice of the Netflix MSL (Message Security Layer) port — the payload
/// encryption/signing primitives used by every MSL message.
/// Mirrors Lealdream/MSL modules/msl/base.py: encrypt()/sign()/gzip_compress():
///   • payload: JSON {ciphertext, keyid:"&lt;sender&gt;_&lt;mastertoken sequencenumber&gt;",
///     sha256:"AA==", iv} — AES-CBC (PKCS#7) with the negotiated encryption key
///   • signature: base64(HMAC-SHA256(signing key, text))
///   • GZIP compression: std base64 of the gzip stream
/// The rest of the MSL handshake (key exchange, master token parsing, CLCS)
/// will build on this in later rounds.
/// </summary>
public static class MslCrypto
{
    public static byte[] AesCbcEncrypt(byte[] key, byte[] iv, byte[] plaintext)
    {
        using var aes = Aes.Create();
        aes.Mode = CipherMode.CBC;
        aes.Padding = PaddingMode.PKCS7;
        aes.Key = key;
        aes.IV = iv;
        using var enc = aes.CreateEncryptor();
        return enc.TransformFinalBlock(plaintext, 0, plaintext.Length);
    }

    public static byte[] AesCbcDecrypt(byte[] key, byte[] iv, byte[] ciphertext)
    {
        using var aes = Aes.Create();
        aes.Mode = CipherMode.CBC;
        aes.Padding = PaddingMode.PKCS7;
        aes.Key = key;
        aes.IV = iv;
        using var dec = aes.CreateDecryptor();
        return dec.TransformFinalBlock(ciphertext, 0, ciphertext.Length);
    }

    public static string SignHmacSha256Base64(byte[] signingKey, string text)
    {
        using var hmac = new HMACSHA256(signingKey);
        return Convert.ToBase64String(hmac.ComputeHash(Encoding.UTF8.GetBytes(text)));
    }

    public static string GzipCompressBase64(byte[] data)
    {
        using var ms = new MemoryStream();
        using (var gz = new GZipStream(ms, CompressionLevel.Optimal, leaveOpen: true))
            gz.Write(data, 0, data.Length);
        return Convert.ToBase64String(ms.ToArray());
    }

    /// <summary>Build the MSL "payload chunk" JSON exactly like base.py encrypt().
    /// keyId = sender + "_" + the master token's sequencenumber.</summary>
    public static string EncryptPayloadChunk(string plaintext, byte[] encryptionKey, int masterTokenSequenceNumber,
        string sender, byte[]? iv = null)
    {
        iv ??= RandomNumberGenerator.GetBytes(16);
        var cipher = AesCbcEncrypt(encryptionKey, iv, Encoding.UTF8.GetBytes(plaintext));
        return "{\"ciphertext\":\"" + Convert.ToBase64String(cipher) + "\",\"keyid\":\"" +
               sender + "_" + masterTokenSequenceNumber.ToString() + "\",\"sha256\":\"AA==\",\"iv\":\"" +
               Convert.ToBase64String(iv) + "\"}";
    }

    /// <summary>Parse an MSL payload chunk (ciphertext/iv/keyid/sha256) and decrypt it.</summary>
    public static string DecryptPayloadChunk(string chunkJson, byte[] encryptionKey)
    {
        using var doc = System.Text.Json.JsonDocument.Parse(chunkJson);
        var root = doc.RootElement;
        var ct = Convert.FromBase64String(root.GetProperty("ciphertext").GetString()!);
        var iv = Convert.FromBase64String(root.GetProperty("iv").GetString()!);
        return Encoding.UTF8.GetString(AesCbcDecrypt(encryptionKey, iv, ct));
    }
}

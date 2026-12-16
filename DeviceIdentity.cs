using System.Security.Cryptography;
using System.Text;

namespace X1XPortalClient;

/// <summary>
/// Port of com.interactive.brasiliptv.app.FocuzIdentityHelper: the original app
/// NEVER sends real hardware data — it generates a complete synthetic profile
/// from a random seed (persisted once per install) and sends that instead.
/// This class reproduces the algorithm so this client presents the same kind of
/// (stable, synthetic) identity.
/// </summary>
public sealed class DeviceIdentity
{
    private const string Salt = "com.interactive.brasiliptv.focuz_salt_v1";

    public string Seed { get; }
    public string Mac { get; }
    public string Serial { get; }
    public string EmmcCid { get; }
    public string DrmId { get; }
    public string ShortHash { get; }

    // Fixed build profile of the synthetic device (Amlogic S905X3 reference board).
    public const string Brand = "Amlogic";
    public const string Manufacturer = "Amlogic";
    public const string Model = "S905X3";
    public const string Product = "franklin";
    public const string Device = "franklin";
    public const string Board = "franklin";
    public const string Hardware = "amlogic";
    public const string Tags = "release-keys";
    public const string VerId = "RQ3A.211001.001";

    public string Display => $"RQ3A.211001.{ShortHash}";
    public string Host => $"abuild-{ShortHash}";
    public string Fingerprint =>
        $"Amlogic/franklin/franklin:11/RQ3A.211001.001/{ShortHash}:user/release-keys";

    private DeviceIdentity(string seed, byte[] digest)
    {
        Seed = seed;
        ShortHash = Convert.ToHexString(digest, 0, 4).ToLowerInvariant();
        Mac = string.Format(System.Globalization.CultureInfo.InvariantCulture,
            "02:{0:x2}:{1:x2}:{2:x2}:{3:x2}:{4:x2}", digest[0], digest[1], digest[2], digest[3], digest[4]);
        Serial = "A9" + Mac.Replace(":", "");
        EmmcCid = "MMC,AJTD4R," + Convert.ToHexString(digest, 0, 16).ToLowerInvariant();
        DrmId = Convert.ToBase64String(SHA256.HashData(Encoding.UTF8.GetBytes(seed + Salt + ":drm_v1")));
    }

    /// <summary>ensureProfile — reuse the persisted seed, or generate a new one.</summary>
    public static DeviceIdentity FromSeed(string? seed)
    {
        if (string.IsNullOrWhiteSpace(seed))
            seed = Guid.NewGuid().ToString().Replace("-", "");
        var digest = SHA256.HashData(Encoding.UTF8.GetBytes(seed + Salt));
        return new DeviceIdentity(seed, digest);
    }
}

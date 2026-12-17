namespace X1XPortalClient.Portal;

/// <summary>Constants recovered from magis.js (anonymous session).</summary>
public static class AnonymousConstants
{
    public const string SnTokenSalt = "ntFT65w6itH!lHCPw7D=@qnsFC5adD28";
    public const string FixedMac = "02:00:00:00:00:00";
    public const string FixedReserve1 = "583442714b345572434a4d5769637461545a735936413d3d";
    public const string SharedEmail = "kinoplayer@outlook.es";
    public const string SharedPasswordRaw = "Cris2337677";
    public const string SharedPasswordSalt = "cloudstream";

    public const string KinoSeedUrl = "https://x.xkplugins.site/seed";
    public const string KinoBearerDefault = "UPdTgzYTsjit9K1MvT_KbCMnXOLOXeeWn3fYzluESfY";
    public const string SeedUrl = "https://raw.githubusercontent.com/cristianco7/XUPER-HYDRA-PORT-WEBOS/seeds/seeds.json";

    public const string GeoBlocked = "portal100024";
    public static readonly HashSet<string> SessionDead = new()
    {
        "aaa100027", "aaa100028", "aaa100080", "aaa100082", "aaa100083", "portal200001",
    };

    public const int SeedMax = 200;
    public const long SeedMinLifeMs = 300_000;
    public const int SeedRescueRounds = 3;
    public const int SeedLowPool = 10;
    public const long SeedPoolFreshMs = 600_000;
    public const long SeedRefreshCooldownMs = 10_000;
    public const long SeedFailedCooldownMs = 30_000;
    public const long DeadSeedMs = 21_600_000;
    public const long SessionMaxAgeMs = 21_600_000;

    public const string SeedPoolFile = "seed-pool.json";
    public const string SeedDeadFile = "seed-pool-dead.json";

    // Live-specific constants (magis.js resolveLive + signO3)
    public const long LiveResolveCacheMs = 120_000;   // 2 min
    public const int LiveResolveCacheMax = 40;

    /// <summary>Bytes appended to the sign_o3 input before hashing (magis.js LIVE_SALT).
    /// "salt3333=4" (10 ASCII) + 11 binary.</summary>
    public static readonly byte[] LiveSalt = new byte[]
    {
        115, 97, 108, 116, 51, 51, 51, 51, 61, 52,
        152, 13, 10, 21, 50, 201, 195, 130, 23, 8, 192,
    };
}
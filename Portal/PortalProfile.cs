namespace X1XPortalClient.Portal;

/// <summary>App identity profile — authenticated vs. anonymous (magis.js).</summary>
public sealed record PortalProfile
{
    public required string AppId { get; init; }
    public required string ApkVer { get; init; }
    public required string SpkgVer { get; init; }
    public required string AppVersion { get; init; }
    public required string UserAgent { get; init; }

    public string? LoginType { get; init; }
    public string? HardwareInfo { get; init; }
    public string? Model { get; init; }
    public string? Product { get; init; }
    public string? B29 { get; init; }
    public string? Reserve1 { get; init; }
    public string? DrmId { get; init; }
    public int? SdkVer { get; init; }
    public string? SysVersion { get; init; }

    public string? FixedPortalCode { get; init; }
    public bool Anonymous { get; init; }

    /// <summary>Hosts used for request rotation. Null = use PrimaryServer/BackupServer.</summary>
    public string[]? RotatingHosts { get; init; }

    public static readonly PortalProfile Authenticated = new()
    {
        AppId = "com.xutv.x1x",
        ApkVer = "49920",
        SpkgVer = "2026-10-21 15:40:39_28_9_4.4.146",
        AppVersion = "4.4.146",
        UserAgent = "okhttp/3.12.0",
        Anonymous = false,
    };

    public static readonly PortalProfile AnonymousProfile = new()
    {
        AppId = "com.android.msandroid",
        ApkVer = "49920",
        SpkgVer = "2024-12-06 10:43:45_33_13_",
        AppVersion = "49920",
        UserAgent = "okhttp/3.12.12",
        LoginType = "2",
        HardwareInfo = "ranchu",
        Model = "sdk_gphone64_arm64",
        Product = "sdk_gphone64_arm64",
        B29 = "",
        Reserve1 = AnonymousConstants.FixedReserve1,
        DrmId = "0iSGEyv2EqiS/nqI/I3hqdu12irw5Q3/uqrWvRFx9bM=",
        SdkVer = 33,
        SysVersion = "2024-12-06 10:43:45_33_13_",
        FixedPortalCode = "masnew",
        Anonymous = true,
        RotatingHosts = new[]
        {
            "edastu.udigkkrc.com",
            "brkhzs.udigkkrc.com",
            "mptec.dhkrxuzcy.com",
            "ftmrmy.jdfey0cd.com",
            "fuxok.nguvmqhpk.com",
            "eajmnp.hcgv1dt8.com",
            "hinumz.a878kkoyc.com",
            "krdwvd.swcaw7qx.com",
            "osuhk.m3x8o50te.com",
            "oogoy.f30c96w8.com",
        },
    };
}
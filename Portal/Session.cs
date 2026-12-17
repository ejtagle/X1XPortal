namespace X1XPortalClient.Portal;

/// <summary>Session state. userId/userToken/portalCode ride in every request body.</summary>
public sealed class Session
{
    private readonly object _gate = new();

    public string UserId { get; private set; } = "";
    public string UserToken { get; private set; } = "";
    public string PortalCode { get; private set; } = "";
    public string Sn { get; set; } = "";

    /// <summary>True when the current session came from a pooled seed (seed rescue).</summary>
    public bool IsSeed { get; set; }

    /// <summary>The seed currently in use (only when IsSeed is true).</summary>
    public SeedEntry? CurrentSeed { get; set; }

    /// <summary>True when the current session came from the shared-account login.</summary>
    public bool IsShared { get; set; }

    public string AccountType { get; set; } = "";
    public int HeartbeatSeconds { get; set; } = 300;
    public long TokenExpiresAtUnix { get; private set; }

    public bool HasSession
    {
        get { lock (_gate) return UserId.Length > 0 && UserToken.Length > 0; }
    }

    public void Install(string userId, string userToken, string portalCode)
    {
        lock (_gate)
        {
            UserId = userId;
            UserToken = userToken;
            PortalCode = portalCode;
        }
    }

    public void RotateToken(string newToken)
    {
        lock (_gate) UserToken = newToken;
    }

    public void Extend(long availableSeconds)
    {
        lock (_gate) TokenExpiresAtUnix = DateTimeOffset.UtcNow.ToUnixTimeSeconds() + availableSeconds;
    }

    public void TouchSession()
    {
        lock (_gate) TokenExpiresAtUnix = DateTimeOffset.UtcNow.ToUnixTimeSeconds() + 15 * 60;
    }

    public void Reset()
    {
        lock (_gate)
        {
            UserId = "";
            UserToken = "";
            PortalCode = "";
            Sn = "";
            IsSeed = false;
            CurrentSeed = null;
            IsShared = false;
            TokenExpiresAtUnix = 0;
        }
    }
}
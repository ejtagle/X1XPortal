namespace X1XPortalClient.Portal;

/// <summary>
/// In-memory session (cc.m0): userId / userToken / portalCode ride inside every
/// encrypted request body — there is no Authorization header. The token is
/// rotated by the heartbeat.
/// </summary>
public sealed class Session
{
    private readonly object _gate = new();

    public string UserId { get; private set; } = "";
    public string UserToken { get; private set; } = "";
    public string PortalCode { get; private set; } = "";

    /// <summary>Server-assigned accountType — persisted by the original app ("account_type") and replayed at login.</summary>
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
            TokenExpiresAtUnix = 0;
        }
    }
}

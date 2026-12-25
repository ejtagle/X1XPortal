namespace X1XPortalClient.Abstractions;

/// <summary>
/// Optional capability of an <see cref="IAuthConfigurable"/> component: sign in
/// by scanning a QR code with the provider's mobile app ("device link").
///
/// The flow: <see cref="StartQrLoginAsync"/> asks the provider for a login
/// session and returns the payload to show as a QR code (and optionally a short
/// code to type).  The user scans it / approves the device on their phone.  The
/// host then polls <see cref="PollQrLoginAsync"/> until the provider reports
/// Confirmed with the credentials to persist — the host stores them exactly
/// like the ones typed into the credentials dialog and applies them through
/// <see cref="IAuthConfigurable.ConfigureAsync"/>.
/// </summary>
public interface IQrLoginProvider
{
    /// <summary>Starts a new QR-login session. Returns null when the provider
    /// cannot start one (network error, endpoint refused, unsupported).</summary>
    Task<QrLoginStart?> StartQrLoginAsync(CancellationToken ct);

    /// <summary>Polls a session returned by <see cref="StartQrLoginAsync"/>.
    /// Confirmed carries the credentials to persist (usually in
    /// <see cref="ProviderCredentials.Token"/>).</summary>
    Task<QrLoginResult> PollQrLoginAsync(string loginId, CancellationToken ct);
}

/// <summary>A started QR-login session.
/// <paramref name="LoginId"/> is the provider's opaque handle (passed back to
/// PollQrLoginAsync); <paramref name="Payload"/> is the text to encode into the
/// QR code — usually a URL opened by the phone or the provider's login token.
/// <paramref name="DisplayCode"/> is an optional short code the user types on
/// the phone (when the provider uses a link code rather than pure scanning).</summary>
public sealed record QrLoginStart(
    string LoginId,
    string Payload,
    DateTimeOffset ExpiresAt,
    string? Instructions = null,
    string? DisplayCode = null);

public enum QrLoginState
{
    /// <summary>Still waiting for the phone / user.</summary>
    Pending,
    /// <summary>The user approved; <see cref="QrLoginResult.Credentials"/> is set.</summary>
    Confirmed,
    /// <summary>The QR code / code expired — start a new session.</summary>
    Expired,
    /// <summary>Unexpected answer or transport error.</summary>
    Failed,
}

public sealed record QrLoginResult(
    QrLoginState State,
    ProviderCredentials? Credentials = null,
    string? Message = null)
{
    public static QrLoginResult Pending(string? message = null) => new(QrLoginState.Pending, null, message);
    public static QrLoginResult Expired(string? message = null) => new(QrLoginState.Expired, null, message);
    public static QrLoginResult Failed(string? message = null) => new(QrLoginState.Failed, null, message);
    public static QrLoginResult Confirmed(ProviderCredentials credentials) => new(QrLoginState.Confirmed, credentials);
}

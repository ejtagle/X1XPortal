namespace X1XPortalClient.Playback;

/// <summary>Starts playback-only WireGuard proxy sessions for a country, using
/// the WireGuard profiles stored in <see cref="AppSettings.WireGuardProxies"/>.</summary>
public static class PlaybackProxies
{
    public static WireGuardProxyConfig? FindProfile(AppSettings settings, string? country)
    {
        if (string.IsNullOrWhiteSpace(country)) return null;
        return settings.WireGuardProxies.FirstOrDefault(w =>
            string.Equals(w.Country, country, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>Starts a playback-only WireGuard tunnel + loopback SOCKS5 proxy
    /// when a profile for <paramref name="country"/> exists; null otherwise.</summary>
    public static async Task<PlaybackProxySession?> TryStartAsync(AppSettings settings, string? country,
        CancellationToken ct = default)
    {
        var profile = FindProfile(settings, country);
        if (profile is null || string.IsNullOrWhiteSpace(profile.ConfigText)) return null;
        return await PlaybackProxySession.StartAsync(profile.ConfigText, profile.Country, ct).ConfigureAwait(false);
    }
}

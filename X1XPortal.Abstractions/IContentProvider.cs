namespace X1XPortalClient.Abstractions;

/// <summary>What kind of content a search hit points at.</summary>
public enum ProviderSearchKind
{
    Vod,
    Live,
}

/// <summary>One search result from any provider. The UI renders these generically;
/// <see cref="ProviderId"/> picks the row icon and routes selection back to the
/// originating provider.</summary>
public sealed record ProviderSearchHit(
    string ProviderId,
    string ProviderName,
    ProviderSearchKind Kind,
    string ItemId,
    string Title,
    string? Subtitle,        // author / channel / secondary line
    string? DurationText,
    string? ExtraText,       // views, quality hints, …
    string? ThumbnailUrl);

/// <summary>One selectable quality. <see cref="Payload"/> is opaque provider data
/// handed back to <see cref="IPlayableContentProvider.StartPlaybackAsync"/> — the
/// UI only shows <see cref="Label"/>.</summary>
public sealed record ProviderQualityOption(string Label, int Height, long Bitrate, string Payload)
{
    public override string ToString() => Label;
}

/// <summary>One selectable audio track (original mix or a dub).</summary>
public sealed record ProviderAudioOption(string Label, bool IsDefault, string Payload)
{
    public override string ToString() => Label;
}

/// <summary>One selectable subtitle track.</summary>
public sealed record ProviderSubtitleOption(string Label, string Payload)
{
    public override string ToString() => Label;
}

/// <summary>Ad / sponsor skip marker (SponsorBlock-style).</summary>
public sealed record ProviderSkipSegment(string Category, double Start, double End);

/// <summary>Everything the details panel needs for one piece of content.</summary>
public sealed record ProviderContentDetails(
    string Title,
    string? Author,
    long LengthSeconds,
    bool IsLive,
    string? Description,
    IReadOnlyList<ProviderQualityOption> Qualities,
    IReadOnlyList<ProviderAudioOption> Audios,
    IReadOnlyList<ProviderSubtitleOption> Subtitles,
    IReadOnlyList<ProviderSkipSegment> SkipSegments);

/// <summary>A started playback: the URLs to hand the external player plus the
/// skip markers. SABR-style providers pump their loopback source internally and
/// expose its endpoints here. Disposed when the player process exits.</summary>
public interface ProviderPlaybackSession : IAsyncDisposable
{
    string PrimaryUrl { get; }
    string? SecondaryUrl { get; }
    string Label { get; }
    bool IsLive { get; }
    string? SubtitlePath { get; }
}

/// <summary>A direct-URL live channel contributed by a community/IPTV-list
/// provider. Merged into the live channel list alongside portal channels;
/// plays through the direct-URL path (optionally via the local proxy for
/// custom headers).</summary>
public sealed record ProviderLiveChannel(
    string ChannelCode,
    string Name,
    string? Category,
    string? Quality,
    string? Tags,
    string? IconUrl,
    string DirectUrl,
    IReadOnlyDictionary<string, string>? Headers,
    string Source,
    string? Format);

/// <summary>A provider that contributes direct-URL live channels (community
/// IPTV lists, etc.). Loaded in the background and merged into the live list;
/// never blocks the portal catalogue. Implementations must have a public
/// parameterless constructor.</summary>
public interface ILiveChannelListProvider : IDisposable
{
    string Id { get; }
    string DisplayName { get; }

    /// <summary>Returns the provider's channels. Must not throw on network
    /// failure — return what is available (possibly empty).</summary>
    Task<IReadOnlyList<ProviderLiveChannel>> GetChannelsAsync(CancellationToken ct);
}

/// <summary>One scheduled TV program in an electronic program guide.</summary>
public sealed record ProviderProgram(
    string Title,
    DateTimeOffset Start,
    DateTimeOffset End,
    string? Description);

/// <summary>The guide (schedule) for one live channel. <see cref="ChannelCode"/>
/// matches the <see cref="ProviderLiveChannel.ChannelCode"/> of the channel the
/// schedule belongs to, so the UI can join guide data onto live channels.</summary>
public sealed record ProviderEpgChannel(
    string ChannelCode,
    string Name,
    IReadOnlyList<ProviderProgram> Programs);

/// <summary>A provider that contributes an electronic program guide for the
/// live channels it (or its sibling list provider) exposes. Loaded in the
/// background and merged into the Guide tab; never blocks the portal
/// catalogue. Implementations must have a public parameterless constructor.</summary>
public interface IEpgProvider : IDisposable
{
    string Id { get; }
    string DisplayName { get; }

    /// <summary>Returns the channel schedules. Must not throw on network
    /// failure — return what is available (possibly empty).</summary>
    Task<IReadOnlyList<ProviderEpgChannel>> GetGuideAsync(CancellationToken ct);
}

/// <summary>A dynamically-loadable content provider (search only).</summary>
public interface IContentProvider : IDisposable
{
    /// <summary>Stable identifier (e.g. "youtube"); routes hits and selection.</summary>
    string Id { get; }

    /// <summary>User-facing name shown in status lines.</summary>
    string DisplayName { get; }

    Task<IReadOnlyList<ProviderSearchHit>> SearchAsync(string query, CancellationToken ct);
}

/// <summary>Optional capability: a provider that can expose a default
/// "suggested"/trending feed without a query. The Movies &amp; Series tab
/// fetches these in the background (cached on disk via ListCache, restored at
/// startup) and merges them into the all-sources suggestions list, each row
/// tagged with the provider's icon. Providers without a catalogue feed simply
/// do not implement this interface.</summary>
public interface IRecommendedContentProvider : IContentProvider
{
    Task<IReadOnlyList<ProviderSearchHit>> GetRecommendedAsync(CancellationToken ct);
}

/// <summary>A provider that can also load content and start playback.
/// Implementations must have a public parameterless constructor — the plugin
/// host activates them by reflection.</summary>
public interface IPlayableContentProvider : IContentProvider
{
    /// <summary>Resolve one item into details (qualities / audio / subtitles /
    /// skip segments). Null when the item is not anonymously playable.</summary>
    Task<ProviderContentDetails?> GetContentAsync(string itemId, CancellationToken ct);

    /// <summary>Start playback for the selected rendition. The session owns any
    /// loopback source and must be disposed when playback ends.</summary>
    Task<ProviderPlaybackSession?> StartPlaybackAsync(
        string itemId,
        ProviderQualityOption quality,
        ProviderAudioOption? audio,
        ProviderSubtitleOption? subtitle,
        CancellationToken ct);
}

/// <summary>Credentials the UI can hand to a provider that supports
/// non-anonymous access (account services like Plex/MercadoPlay would use
/// UserName+Password; token-based services use Token). Stored per provider id
/// in the app settings; anonymous providers never see it.</summary>
public sealed class ProviderCredentials
{
    public string UserName { get; set; } = "";
    public string Password { get; set; } = "";
    public string? Token { get; set; }
}

/// <summary>Optional capability: a provider that accepts credentials from the
/// UI instead of working only anonymously. The host calls ConfigureAsync once
/// at startup (when stored credentials exist) and whenever the user changes
/// them in the provider-login dialog. Providers that work anonymously simply
/// do not implement this interface (Pluto TV, YouTube, community lists).</summary>
public interface IAuthConfigurableProvider : IContentProvider, IAuthConfigurable
{
}

/// <summary>Credential-handling capability shared by content providers and the
/// portal backend: the UI renders a credentials form from AuthKinds/AuthHint
/// (never hardcoded per component) and hands stored credentials to
/// ConfigureAsync at startup and after edits in the provider-login dialog.
/// Components that work anonymously simply do not implement it.</summary>
public interface IAuthConfigurable
{
    /// <summary>Stable identifier used as the credentials key (e.g. "portal").</summary>
    string Id { get; }

    /// <summary>User-facing name shown in the credentials dialog.</summary>
    string DisplayName { get; }

    /// <summary>What credential types this component accepts. The UI renders
    /// its credentials form from this — requirements are never hardcoded in
    /// the UI, so unknown/newer components work without recompiling it.</summary>
    ProviderAuthKind AuthKinds { get; }

    /// <summary>One-line hint for the user next to the fields (e.g.
    /// "plex.tv email + password — anonymous free tier needs no account").
    /// Null = no hint.</summary>
    string? AuthHint { get; }

    /// <summary>Apply the credentials (e.g. exchange them for a session
    /// token). Return false when the credentials were rejected — the component
    /// keeps its previous state and the UI reports the failure.</summary>
    Task<bool> ConfigureAsync(ProviderCredentials credentials, CancellationToken ct);
}

/// <summary>Credential types a provider may accept. Flags: the UI shows one
/// field group per set flag and hides the rest.</summary>
[Flags]
public enum ProviderAuthKind
{
    /// <summary>The provider needs no credentials (anonymous route only).</summary>
    None = 0,
    /// <summary>Username/email + password.</summary>
    UserPassword = 1,
    /// <summary>A bearer/JWT/session token pasted by the user.</summary>
    Token = 2,
}

/// <summary>UI-side persistence service for providers that must remember
/// derived state (e.g. a session token obtained from a login). Providers never
/// touch disk or the registry themselves — the UI owns persistence and offers
/// this service to providers that implement <see cref="IStoreAwareProvider"/>.
/// Keys are scoped per provider by the UI.</summary>
public interface IProviderStore
{
    string? Get(string key);
    void Set(string key, string value);
    void Remove(string key);
}

/// <summary>Optional capability: the UI attaches an <see cref="IProviderStore"/>
/// (before the first ConfigureAsync) to providers that need UI-managed
/// persistence. Providers that keep everything in memory ignore it.</summary>
public interface IStoreAwareProvider
{
    void AttachStore(IProviderStore store);
}

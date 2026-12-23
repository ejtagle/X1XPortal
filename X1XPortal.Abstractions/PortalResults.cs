namespace X1XPortalClient.Portal;

/// <summary>Resolved live-channel stream (portal aggregation: primary + backups).</summary>
public sealed record LiveStreamResult
{
    public required string Url { get; init; }
    public string Name { get; init; } = "";
    public string Mime { get; init; } = "application/x-mpegurl";
    public Dictionary<string, string> Headers { get; init; } = new();
    public List<string> BackupUrls { get; init; } = new();
}

/// <summary>Resolved VOD stream with quality/codec info and backup sources.</summary>
public sealed record VodStreamResult
{
    public required string Url { get; init; }
    public required string Mime { get; init; }
    public string Codec { get; init; } = "";
    public string Quality { get; init; } = "";
    public string Audio { get; init; } = "";
    public string Name { get; init; } = "";
    public Dictionary<string, string> Headers { get; init; } = new();
    public List<(string Url, Dictionary<string, string>? Headers)> BackupUrls { get; init; } = new();
    public List<SubtitleInfo> Subtitles { get; init; } = new();
}

public sealed record SubtitleInfo(string Lang, string Url, string Format);
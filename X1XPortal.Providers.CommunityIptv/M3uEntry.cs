using System.Text.RegularExpressions;

namespace X1XPortalClient.CommunityIptv;

/// <summary>One entry of a community M3U playlist (world_ip_tv / iptv-org).</summary>
public sealed partial class M3uEntry
{
    public required string Name { get; init; }
    public required string Url { get; init; }
    public string Logo { get; init; } = "";
    public string Group { get; init; } = "";
    public string TvgId { get; init; } = "";
    /// <summary>Per-entry HTTP headers (from #EXTVLCOPT lines), e.g. User-Agent / Referer.</summary>
    public Dictionary<string, string> Headers { get; init; } = new(StringComparer.OrdinalIgnoreCase);

    [GeneratedRegex(@"(?<key>[A-Za-z0-9_-]+)=""(?<value>([^""\\]|\\.)*)""")]
    private static partial Regex AttrRegex();

    /// <summary>Parses an extended M3U document (best-effort; malformed lines are skipped).</summary>
    public static List<M3uEntry> Parse(string text)
    {
        var result = new List<M3uEntry>();
        string pendingName = "";
        string pendingLogo = "", pendingGroup = "", pendingTvgId = "";
        var pendingHeaders = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        using var reader = new StringReader(text);
        while (reader.ReadLine() is { } rawLine)
        {
            var line = rawLine.Trim();
            if (line.Length == 0) continue;

            if (line.StartsWith("#EXTINF", StringComparison.OrdinalIgnoreCase))
            {
                // #EXTINF:-1 attrsâ€¦,Display name â€” attributes are quoted, so find
                // the first comma that is NOT inside a quoted value.
                var comma = IndexOfNameComma(line);
                pendingName = comma >= 0 ? line[(comma + 1)..].Trim() : "";
                pendingLogo = pendingGroup = pendingTvgId = "";
                pendingHeaders.Clear();
                if (comma > "#EXTINF:".Length)
                {
                    var attrs = line["#EXTINF:".Length..comma];
                    pendingLogo = AttrValue(attrs, "tvg-logo") ?? "";
                    pendingGroup = AttrValue(attrs, "group-title") ?? "";
                    pendingTvgId = AttrValue(attrs, "tvg-id") ?? "";
                }
            }
            else if (line.StartsWith("#EXTVLCOPT:", StringComparison.OrdinalIgnoreCase))
            {
                // #EXTVLCOPT:http-user-agent=â€¦  /  #EXTVLCOPT:referer=â€¦
                var kv = line["#EXTVLCOPT:".Length..];
                var eq = kv.IndexOf('=');
                if (eq > 0)
                {
                    var key = kv[..eq].Trim();
                    var value = kv[(eq + 1)..].Trim();
                    if (key.Equals("http-user-agent", StringComparison.OrdinalIgnoreCase)) key = "User-Agent";
                    else if (key.Equals("http-referrer", StringComparison.OrdinalIgnoreCase)) key = "Referer";
                    pendingHeaders[key] = value;
                }
            }
            else if (line.StartsWith('#'))
            {
                continue;   // other directives are ignored
            }
            else if (IsPlayableUrl(line))
            {
                var name = pendingName;
                if (name.Length == 0)
                {
                    // Derive something readable from the URL when the title is missing.
                    try { name = new Uri(line).Host; } catch { name = line; }
                }
                result.Add(new M3uEntry
                {
                    Name = name,
                    Url = line,
                    Logo = pendingLogo,
                    Group = pendingGroup,
                    TvgId = pendingTvgId,
                    Headers = new Dictionary<string, string>(pendingHeaders, StringComparer.OrdinalIgnoreCase),
                });
                pendingName = "";
                pendingLogo = pendingGroup = pendingTvgId = "";
                pendingHeaders.Clear();
            }
        }
        return result;
    }

    /// <summary>Finds the comma that separates attributes from the display name,
    /// ignoring commas inside quoted attribute values.</summary>
    private static int IndexOfNameComma(string line)
    {
        var inQuotes = false;
        for (var i = 0; i < line.Length; i++)
        {
            if (line[i] == '"') inQuotes = !inQuotes;
            else if (line[i] == ',' && !inQuotes) return i;
        }
        return -1;
    }

    private static string? AttrValue(string attrs, string key)
    {
        foreach (Match m in AttrRegex().Matches(attrs))
            if (m.Groups["key"].Value.Equals(key, StringComparison.OrdinalIgnoreCase))
                return m.Groups["value"].Value.Replace("\\\"", "\"");
        return null;
    }

    private static bool IsPlayableUrl(string url) =>
        url.StartsWith("http://", StringComparison.OrdinalIgnoreCase)
        || url.StartsWith("https://", StringComparison.OrdinalIgnoreCase)
        || url.StartsWith("rtmp://", StringComparison.OrdinalIgnoreCase)
        || url.StartsWith("rtsp://", StringComparison.OrdinalIgnoreCase)
        || url.StartsWith("udp://", StringComparison.OrdinalIgnoreCase)
        || url.StartsWith("rtp://", StringComparison.OrdinalIgnoreCase);
}


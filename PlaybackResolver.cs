using System.Text;
using X1XPortalClient.Portal;

namespace X1XPortalClient;

/// <summary>One playable variant — playCode x license, bound to a CDN by tag.</summary>
public sealed record PlaySource(
    string Title,
    string PlayCode,       // liveAddress.playCode / movieList.contentId
    string License,        // licenseList[].license
    string Tag,             // license tag — matches a CDN entry's url_list tags
    string Quality,
    string Format)          // AVFormat / videoFormat
{
    public override string ToString() => Title;
}

/// <summary>One candidate stream URL handed to VLC.</summary>
public sealed record Candidate(string Name, string Url, string Detail)
{
    public override string ToString() => Name;
}

/// <summary>
/// Builds playable candidate URLs for VLC.
///
/// Honest limitation (also documented in the API reference): in the original
/// app the final stream URL is assembled by the native Ranger SDK
/// (libranger-jni.so, P2P-CDN aware) from playCode x license x the CDN list —
/// the Java layer never sees the template. This resolver builds candidates
/// from the observed data model using configurable templates, and surfaces
/// every raw parameter so the working pattern can be identified once and
/// pinned in the settings file.
/// </summary>
public static class PlaybackResolver
{
    public const string DefaultLiveTemplate = "{main_addr}/{playCode}.{ext}?license={license}&token={token}&{gslb_params}";
    public const string DefaultVodTemplate = "{main_addr}/{playCode}.{ext}?license={license}&token={token}&{gslb_params}";

    /// <summary>
    /// Build the ordered candidate list for one play source against the CDN list.
    /// Strategy: (1) CDN entries whose url_list tags match the license tag first,
    /// then all others; (2) for each entry, the URL template, the spare address
    /// variant, and any "link=" parameter carried by a url_list URL.
    /// </summary>
    public static List<Candidate> BuildCandidates(PlaySource source, SlbInfoData? slb, string template)
    {
        var result = new List<Candidate>();
        if (slb?.CdnList is not { Count: > 0 }) return result;

        var ext = GuessExtension(source.Format);
        var ordered = slb.CdnList
            .OrderByDescending(c => !string.IsNullOrEmpty(source.Tag) && c.AllTags().Contains(source.Tag))
            .ThenByDescending(c => c.Weight ?? 0);

        foreach (var cdn in ordered)
        {
            var matched = !string.IsNullOrEmpty(source.Tag) && cdn.AllTags().Contains(source.Tag);
            var label = $"{cdn.Tag ?? ""} ({CdnTypeName(cdn.CdnType)}){(matched ? " •tag-match" : "")}";

            var main = cdn.MainAddr?.TrimEnd('/');
            if (!string.IsNullOrEmpty(main))
            {
                var url = ApplyTemplate(template, source, cdn, ext, main);
                result.Add(new Candidate($"{label} — main", url, Describe(source, cdn)));
            }

            var spare = cdn.SparedAddr?.TrimEnd('/');
            if (!string.IsNullOrEmpty(spare) && spare != main)
            {
                var url = ApplyTemplate(template, source, cdn, ext, spare);
                result.Add(new Candidate($"{label} — spare", url, Describe(source, cdn)));
            }

            // url_list entries may carry signed query parameters; use them directly.
            if (cdn.UrlList is { Count: > 0 })
            {
                foreach (var u in cdn.UrlList)
                {
                    if (string.IsNullOrWhiteSpace(u.Url)) continue;
                    var link = QueryParam(u.Url, "link");
                    if (!string.IsNullOrEmpty(link))
                    {
                        var linkUrl = ApplyTemplate(link, source, cdn, ext, main);
                        result.Add(new Candidate($"{label} — link", linkUrl, u.Url));
                    }
                    else if (u.Url.StartsWith("http", StringComparison.OrdinalIgnoreCase))
                    {
                        result.Add(new Candidate($"{label} — url_list[{u.Tag}]", u.Url, u.Url));
                    }
                }
            }
        }
        return result;
    }

    private static string ApplyTemplate(string template, PlaySource source, CdnEntry cdn, string ext, string? baseAddress)
    {
        var url = template
            .Replace("{main_addr}", baseAddress ?? "")
            .Replace("{spared_addr}", cdn.SparedAddr?.TrimEnd('/') ?? "")
            .Replace("{playCode}", source.PlayCode)
            .Replace("{license}", source.License)
            .Replace("{token}", cdn.Token ?? "")
            .Replace("{gslb_params}", cdn.GslbParams ?? "")
            .Replace("{cdn_id}", cdn.CdnId ?? "")
            .Replace("{tag}", source.Tag)
            .Replace("{ext}", ext);
        // Drop the empty query tail produced when optional parameters are absent.
        while (url.Contains("&&")) url = url.Replace("&&", "&");
        url = url.TrimEnd('&', '?');
        return url;
    }

    public static string GuessExtension(string? format)
    {
        var f = (format ?? "").Trim();
        if (f.Contains("hls", StringComparison.OrdinalIgnoreCase) || f.Contains("m3u8", StringComparison.OrdinalIgnoreCase)) return "m3u8";
        if (f.Length == 0) return "m3u8";
        return f.ToLowerInvariant().StartsWith(".") ? f[1..] : f.ToLowerInvariant();
    }

    /// <summary>p0.b — extract a query parameter value from a URL string (faithful to the original helper).</summary>
    public static string? QueryParam(string url, string field)
    {
        try
        {
            var at = url.IndexOf(field + "=", StringComparison.OrdinalIgnoreCase);
            if (at < 0) return null;
            var eq = url.IndexOf('=', at);
            var amp = url.IndexOf('&', at);
            var value = amp < 0 ? url[(eq + 1)..] : url[(eq + 1)..amp];
            return Uri.UnescapeDataString(value);
        }
        catch { return null; }
    }

    public static string CdnTypeName(string? digital) => digital switch
    {
        "1" => "icdn",
        "2" => "wangsu",
        "3" => "qiniu",
        "4" => "aws",
        "5" => "pcdn",
        "6" => "peerstar",
        _ => digital ?? "?",
    };

    private static string Describe(PlaySource s, CdnEntry c)
    {
        var sb = new StringBuilder();
        sb.Append("playCode=").Append(s.PlayCode);
        sb.Append("  license=").Append(Shorten(s.License, 24));
        sb.Append("  tag=").Append(s.Tag);
        sb.Append("  token=").Append(Shorten(c.Token, 24));
        sb.Append("  gslb=").Append(c.GslbParams);
        return sb.ToString();
    }

    private static string Shorten(string? s, int max) =>
        string.IsNullOrEmpty(s) ? "" : s.Length <= max ? s : s[..max] + "…";
}

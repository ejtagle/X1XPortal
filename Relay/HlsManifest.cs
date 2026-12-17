using System.Text;
using System.Text.RegularExpressions;

namespace X1XPortalClient.Relay;

/// <summary>Port of proxy.js rewriteHlsManifest().</summary>
public sealed class HlsManifest
{
    public Dictionary<string, long>? HlsSeqMap;
    public long HlsSeqNext;

    private static readonly Regex ExtInfRe = new(@"^#EXTINF", RegexOptions.Compiled);
    private static readonly Regex TargetRe = new(@"^#EXT-X-TARGETDURATION:\s*([\d.]+)", RegexOptions.Compiled);

    public string Rewrite(string manifest, string token, string baseUrl, string originalUrl,
                          bool isLive, bool is247)
    {
        var lines = manifest.Replace("\uFEFF", "").Split(new[] { "\r\n", "\n" }, StringSplitOptions.None);

        // 1. Rewrite segment URIs + URI="..." attributes to go through /hls/{token}/{b64url}
        for (var i = 0; i < lines.Length; i++)
        {
            var s = lines[i];
            if (string.IsNullOrEmpty(s)) continue;
            if (s[0] != '#') lines[i] = HlsChildUrl(token, baseUrl, originalUrl, s);
            else if (s.Contains("URI="))
                lines[i] = Regex.Replace(s, @"URI=(""|')([^""']+)\1", m =>
                {
                    var q = m.Groups[1].Value;
                    var url = m.Groups[2].Value;
                    return $"URI={q}{HlsChildUrl(token, baseUrl, originalUrl, url)}{q}";
                });
        }

        // 2. Detection
        var finite = false;
        var isMaster = false;
        double target = 0;
        var segStarts = new List<int>();
        for (var i = 0; i < lines.Length; i++)
        {
            var s = lines[i] ?? "";
            if (s.StartsWith("#EXT-X-PLAYLIST-TYPE:VOD") || s.StartsWith("#EXT-X-ENDLIST")) finite = true;
            if (s.Contains("-STREAM-INF") || s.StartsWith("#EXT-X-MEDIA:")) isMaster = true;
            var m = TargetRe.Match(s);
            if (m.Success) target = double.TryParse(m.Groups[1].Value, out var t) ? t : 0;
            if (ExtInfRe.IsMatch(s)) segStarts.Add(i);
        }

        // 3. 24/7 live: short window + #EXT-X-START
        if (isLive && is247 && !finite)
        {
            if (segStarts.Count >= 5)
            {
                var drop = (int)Math.Ceiling(10 / (target > 0 ? target : 5));
                drop = Math.Clamp(drop, 1, 3);
                if (drop > segStarts.Count - 3) drop = segStarts.Count - 3;
                if (drop > 0)
                {
                    var cutAt = segStarts[drop];
                    var head = lines.Take(segStarts[0]).ToList();
                    var keyTag = ""; var mapTag = ""; var discDropped = 0;
                    for (var i = segStarts[0]; i < cutAt; i++)
                    {
                        var s = lines[i] ?? "";
                        if (s.StartsWith("#EXT-X-KEY:")) keyTag = s;
                        if (s.StartsWith("#EXT-X-MAP:")) mapTag = s;
                        if (s.StartsWith("#EXT-X-DISCONTINUITY")) discDropped++;
                    }
                    for (var i = 0; i < head.Count; i++)
                    {
                        var s = head[i] ?? "";
                        if (s.StartsWith("#EXT-X-MEDIA-SEQUENCE:"))
                            head[i] = "#EXT-X-MEDIA-SEQUENCE:" + ((long.TryParse(s[22..], out var n) ? n : 0) + drop);
                        if (s.StartsWith("#EXT-X-DISCONTINUITY-SEQUENCE:"))
                            head[i] = "#EXT-X-DISCONTINUITY-SEQUENCE:" + ((long.TryParse(s[30..], out var n2) ? n2 : 0) + discDropped);
                    }
                    if (keyTag.Length > 0) head.Add(keyTag);
                    if (mapTag.Length > 0) head.Add(mapTag);
                    lines = head.Concat(lines.Skip(cutAt)).ToArray();
                }
            }
            int startAt = -1, headerAt = 0;
            for (var i = 0; i < lines.Length; i++)
            {
                var s = lines[i] ?? "";
                if (s.StartsWith("#EXT-X-START:")) startAt = i;
                if (s.StartsWith("#EXT-X-VERSION:") || s.StartsWith("#EXT-X-TARGETDURATION:")
                    || s.StartsWith("#EXT-X-MEDIA-SEQUENCE:") || s.StartsWith("#EXT-X-PLAYLIST-TYPE:"))
                    headerAt = i;
            }
            var list = lines.ToList();
            if (startAt >= 0) { list.RemoveAt(startAt); if (startAt < headerAt) headerAt--; }
            list.Insert(headerAt + 1, "#EXT-X-START:TIME-OFFSET=-15");
            lines = list.ToArray();
        }

        // 4. Monotonic sequence renumbering for all live
        if (!finite && !isMaster && isLive)
        {
            var segKeys = new List<string>();
            var occ = new Dictionary<string, int>(StringComparer.Ordinal);
            int msLineAt = -1;
            for (var i = 0; i < lines.Length; i++)
            {
                var s = lines[i] ?? "";
                if (s.Length > 0 && s[0] != '#')
                {
                    // Key on the upstream URL *without its query string*: signed/rotating tokens
                    // would otherwise make every segment look new on each refresh, making
                    // MEDIA-SEQUENCE jump by a full window and stalling the player.
                    var key = SegmentKey(s);
                    if (!occ.ContainsKey(key)) occ[key] = 0;
                    occ[key]++;
                    segKeys.Add(occ[key] > 1 ? $"{key}#{occ[key]}" : key);
                }
                if (s.StartsWith("#EXT-X-MEDIA-SEQUENCE:")) msLineAt = i;
            }
            if (segKeys.Count > 0)
            {
                if (HlsSeqMap is null)
                {
                    HlsSeqMap = new Dictionary<string, long>(StringComparer.Ordinal);
                    HlsSeqNext = msLineAt >= 0 && long.TryParse(lines[msLineAt][22..], out var msInit) ? msInit : 0;
                }
                foreach (var k in segKeys)
                    if (!HlsSeqMap.ContainsKey(k)) HlsSeqMap[k] = HlsSeqNext++;
                var newMs = HlsSeqMap[segKeys[0]];
                if (msLineAt >= 0) lines[msLineAt] = "#EXT-X-MEDIA-SEQUENCE:" + newMs;
                else
                {
                    var list = lines.ToList();
                    list.Insert(1, "#EXT-X-MEDIA-SEQUENCE:" + newMs);
                    lines = list.ToArray();
                }
                foreach (var k in HlsSeqMap.Keys.ToList())
                    if (HlsSeqMap[k] < newMs - 60) HlsSeqMap.Remove(k);
            }
        }
        return string.Join("\n", lines);
    }

    /// <summary>Stable identity of a rewritten segment line: decoded upstream URL minus query/fragment.</summary>
    private static string SegmentKey(string line)
    {
        try
        {
            var slash = line.LastIndexOf('/');
            var url = FromBase64Url(slash >= 0 ? line[(slash + 1)..] : line);
            var q = url.IndexOfAny(new[] { '?', '#' });
            return q >= 0 ? url[..q] : url;
        }
        catch { return line; }
    }

    private static string HlsChildUrl(string token, string baseUrl, string originalUrl, string relUrl)
    {
        if (string.IsNullOrEmpty(relUrl) || relUrl.StartsWith("data:")) return relUrl;
        string abs;
        try { abs = new Uri(new Uri(originalUrl), relUrl).ToString(); }
        catch { return relUrl; }
        return $"{baseUrl}/hls/{token}/{Base64Url(abs)}";
    }

    public static string Base64Url(string s)
    {
        return Convert.ToBase64String(Encoding.UTF8.GetBytes(s))
            .Replace('+', '-').Replace('/', '_').TrimEnd('=');
    }

    public static string FromBase64Url(string s)
    {
        var b = s.Replace('-', '+').Replace('_', '/');
        while (b.Length % 4 != 0) b += "=";
        return Encoding.UTF8.GetString(Convert.FromBase64String(b));
    }
}
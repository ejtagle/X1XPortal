// Shared Widevine-DASH helpers for the provider CDM stacks (Flow, Prime
// Video, ...): MPD track selection + clear-manifest synthesis, tenc
// parsing, and init-segment rewriting (encv/enca -> avc1/mp4a, drop sinf).
// The loopback servers and license glue stay per-provider (they are
// coupled to each provider's client). Extracted from FlowDashCdm;
// PrimeDashCdm shares this copy now.
using System.Buffers.Binary;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace X1XPortalClient.DashCdm;

/// <summary>One selected track: loopback route index, template and key info.</summary>
    /// <summary>One selected track: loopback route index, template and key info.</summary>
    public sealed record DashTrackPlan(
        bool IsVideo,
        string? Lang,
        string InitUrl,
        string MediaTemplate,
        int StartNumber,
        byte[]? Kid,
        string? PsshBase64,
        int PerSampleIvSize,
        byte[] ConstantIv);


/// <summary>MPD parsing + clear-manifest synthesis for the loopback server.</summary>
public static class DashMpd
{
    private const string WidevinePss = "edef8ba9-79d6-4ace-a3c8-27dcd51d21ed";

    public static List<DashTrackPlan>? ParseTracks(
        string mpdText, string mpdBase, int maxHeight, out List<DashTrackPlan> audioTracks)
    {
        audioTracks = new List<DashTrackPlan>();
        var periodMatches = Regex.Matches(mpdText, "<Period[^>]*>([\\s\\S]*?)</Period>");
        foreach (Match pm in periodMatches)
        {
            var period = pm.Groups[1].Value;
            var asMatches = Regex.Matches(period, "<AdaptationSet[^>]*>([\\s\\S]*?)</AdaptationSet>");
            foreach (Match asm in asMatches)
            {
                var asTag = asm.Value.Substring(0, asm.Value.IndexOf('>') + 1);
                var asBody = asm.Groups[1].Value;
                var isVideo = asTag.Contains("mimeType=\"video/", StringComparison.Ordinal);
                var isAudio = asTag.Contains("mimeType=\"audio/", StringComparison.Ordinal);
                if (!isVideo && !isAudio) continue;

                var langM = Regex.Match(asTag, "lang=\"([^\"]+)\"");
                var lang = langM.Success ? langM.Groups[1].Value : null;

                string? kid = null, pssh = null;
                var cpMatches = Regex.Matches(asBody, "<ContentProtection[^>]*?(/>|>[\\s\\S]*?</ContentProtection>)");
                foreach (Match cp in cpMatches)
                {
                    var cpText = cp.Value;
                    var kidM = Regex.Match(cpText, "default_KID=\"([0-9a-fA-F-]+)\"");
                    if (kidM.Success) kid = kidM.Groups[1].Value.Replace("-", "");
                    if (cpText.Contains(WidevinePss, StringComparison.Ordinal))
                    {
                        var psshM = Regex.Match(cpText, "<cenc:pssh[^>]*>([^<]+)</cenc:pssh>");
                        if (psshM.Success) pssh = psshM.Groups[1].Value.Trim();
                    }
                }
                byte[]? kidBytes = null;
                if (kid is { Length: 32 })
                {
                    try { kidBytes = Convert.FromHexString(kid); } catch { kidBytes = null; }
                }

                var repMatches = Regex.Matches(asBody, "<Representation[^>]*?(/>|>[\\s\\S]*?</Representation>)");
                Match? chosen = null;
                if (isVideo)
                {
                    var bestH = -1;
                    foreach (Match rep in repMatches)
                    {
                        var hM = Regex.Match(rep.Value, "height=\"(\\d+)\"");
                        if (!hM.Success) continue;
                        var h = int.Parse(hM.Groups[1].Value, CultureInfo.InvariantCulture);
                        if (h <= maxHeight && h > bestH) { bestH = h; chosen = rep; }
                    }
                    if (chosen is null && repMatches.Count > 0) chosen = repMatches[0];
                }
                else if (repMatches.Count > 0) chosen = repMatches[0];
                if (chosen is null) continue;

                var segTM = Regex.Match(chosen.Value, "<SegmentTemplate[^>]*?(/>|>[\\s\\S]*?</SegmentTemplate>)");
                if (!segTM.Success) continue;
                var initM = Regex.Match(segTM.Value, "initialization=\"([^\"]+)\"");
                var mediaM = Regex.Match(segTM.Value, "media=\"([^\"]+)\"");
                var startM = Regex.Match(segTM.Value, "startNumber=\"(\\d+)\"");
                if (!initM.Success || !mediaM.Success) continue;

                var initUrl = new Uri(new Uri(mpdBase), initM.Groups[1].Value).ToString();
                var plan = new DashTrackPlan(
                    isVideo, lang, initUrl, mediaM.Groups[1].Value,
                    startM.Success ? int.Parse(startM.Groups[1].Value, CultureInfo.InvariantCulture) : 1,
                    kidBytes, pssh, 0, Array.Empty<byte>());
                if (isVideo) return new List<DashTrackPlan> { plan };
                audioTracks.Add(plan);
            }
        }
        return null;
    }

    /// <summary>Synthesize the clear manifest: route every SegmentTemplate URL
    /// through the loopback server and strip ContentProtection.</summary>
    public static string Synthesize(string mpdText, IReadOnlyList<DashTrackPlan> videoPlans,
        IReadOnlyList<DashTrackPlan> audioPlans, string mpdBase)
    {
        var sb = new StringBuilder(mpdText.Length);
        var pos = 0;
        foreach (Match m in Regex.Matches(mpdText, "<SegmentTemplate[^>]*?(/>|>[\\s\\S]*?</SegmentTemplate>)"))
        {
            sb.Append(mpdText, pos, m.Index - pos);
            var seg = m.Value;
            var initM = Regex.Match(seg, "initialization=\"([^\"]+)\"");
            if (initM.Success)
            {
                var initUrl = new Uri(new Uri(mpdBase), initM.Groups[1].Value).ToString();
                var route = videoPlans.FirstOrDefault(p => p.InitUrl == initUrl);
                var isVideo = route is not null;
                if (route is null) route = audioPlans.FirstOrDefault(p => p.InitUrl == initUrl);
                if (route is not null)
                {
                    var idx = 0;
                    if (!isVideo)
                    {
                        for (var ai = 0; ai < audioPlans.Count; ai++)
                            if (audioPlans[ai].InitUrl == initUrl) { idx = 1 + ai; break; }
                    }
                    seg = Regex.Replace(seg, "initialization=\"[^\"]+\"", $"initialization=\"/t/{idx}/init\"");
                    seg = Regex.Replace(seg, "media=\"[^\"]+\"", $"media=\"/t/{idx}/$Number$\"");
                }
            }
            sb.Append(seg);
            pos = m.Index + m.Length;
        }
        sb.Append(mpdText, pos, mpdText.Length - pos);
        var result = sb.ToString();
        result = Regex.Replace(result, "<ContentProtection[^>]*?(/>|>[\\s\\S]*?</ContentProtection>)", "");
        return result;
    }
}


/// <summary>The tenc box of an encrypted sample entry: encryption defaults and
/// the per-sample IV size.</summary>
public sealed class DashTencInfo
{
    public bool IsEncrypted = true;
    public int PerSampleIvSize;
    public byte[] Kid = Array.Empty<byte>();
    public byte[] ConstantIv = Array.Empty<byte>();

    public static DashTencInfo? Parse(byte[] init)
    {
        for (var i = 4; i + 8 <= init.Length; i++)
        {
            if (!(init[i] == (byte)'t' && init[i + 1] == (byte)'e' && init[i + 2] == (byte)'n' && init[i + 3] == (byte)'c'))
                continue;
            var size = BinaryPrimitives.ReadUInt32BigEndian(init.AsSpan(i - 4, 4));
            if (size < 22 || i + size > init.Length) continue;
            var version = init[i + 4];
            var o = i + 8;
            if (version == 0) o += 1; // reserved
            o += 2; // crypt + skip byte
            var isEnc = init[o]; o += 1;
            var perIv = init[o]; o += 1;
            if (o + 16 > init.Length) continue;
            var kid = init.AsSpan(o, 16).ToArray(); o += 16;
            byte[] constIv = Array.Empty<byte>();
            if (perIv == 0 && o < init.Length)
            {
                var cSize = init[o]; o += 1;
                if (cSize > 0 && o + cSize <= init.Length) constIv = init.AsSpan(o, cSize).ToArray();
            }
            return new DashTencInfo { IsEncrypted = isEnc != 0, PerSampleIvSize = perIv, Kid = kid, ConstantIv = constIv };
        }
        return null;
    }
}


/// <summary>Init-segment / box helpers shared by the CDM stacks.</summary>
public static class DashInit
{
    /// <summary>Find the first pssh box whose system_id matches the hex string.</summary>
    public static byte[]? FindPssh(byte[] data, string systemHex)
    {
        var sys = new byte[16];
        for (var i = 0; i < 16; i++) sys[i] = Convert.ToByte(systemHex.Substring(i * 2, 2), 16);
        for (var off = 0; off + 8 <= data.Length; off++)
        {
            if (!(data[off + 4] == (byte)'p' && data[off + 5] == (byte)'s' && data[off + 6] == (byte)'s' && data[off + 7] == (byte)'h'))
                continue;
            var size = BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(off, 4));
            if (size < 32 || off + size > data.Length) continue;
            if (!data.AsSpan(off + 8, 16).SequenceEqual(sys)) continue;
            return data.AsSpan(off, (int)size).ToArray();
        }
        return null;
    }

    /// <summary>Rewrite an encrypted init segment so the player sees a clear
    /// track: encv→avc1/mp4a, drop the sinf child. Sample lengths are
    /// unchanged, so all offsets remain valid.</summary>
    public static byte[] ConvertInitToClear(byte[] init)
    {
        var data = init.ToArray();
        var stsd = FindBox(data, 0, data.Length, "stsd");
        if (stsd < 0) return data;
        var entry = FindSampleEntry(data, stsd, out var entryType, out var entrySize, out var childrenOffset);
        if (entry < 0 || (entryType != "encv" && entryType != "enca")) return data;

        // patch the type to the clear codec
        var clearType = entryType == "encv" ? "avc1" : "mp4a";
        data[entry + 4] = (byte)clearType[0];
        data[entry + 5] = (byte)clearType[1];
        data[entry + 6] = (byte)clearType[2];
        data[entry + 7] = (byte)clearType[3];

        // rebuild the entry keeping every child except sinf
        var co = childrenOffset;
        var entryEnd = entry + entrySize;
        var newChildren = new List<byte[]>();
        while (co + 8 <= entryEnd)
        {
            var cs = BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(co, 4));
            if (cs < 8 || co + cs > entryEnd) break;
            var ct = Encoding.ASCII.GetString(data, co + 4, 4);
            if (ct != "sinf") newChildren.Add(data.AsSpan(co, (int)cs).ToArray());
            co += (int)cs;
        }
        var childrenLen = newChildren.Sum(c => c.Length);
        var fixedLen = childrenOffset - entry; // entry header + fixed part
        var newEntrySize = fixedLen + childrenLen;
        var rebuilt = new byte[newEntrySize];
        Array.Copy(data, entry, rebuilt, 0, fixedLen);
        var p = fixedLen;
        foreach (var c in newChildren) { Array.Copy(c, 0, rebuilt, p, c.Length); p += c.Length; }
        BinaryPrimitives.WriteUInt32BigEndian(rebuilt.AsSpan(0, 4), (uint)newEntrySize);

        var before = data.AsSpan(0, entry).ToArray();
        var after = data.AsSpan(entry + entrySize).ToArray();
        var result = new byte[before.Length + rebuilt.Length + after.Length];
        Array.Copy(before, 0, result, 0, before.Length);
        Array.Copy(rebuilt, 0, result, before.Length, rebuilt.Length);
        Array.Copy(after, 0, result, before.Length + rebuilt.Length, after.Length);

        // shrink the ancestor box sizes (moov, trak, stbl, stsd)
        var delta = entrySize - newEntrySize;
        var moov = FindBox(result, 0, result.Length, "moov");
        if (moov >= 0) ShrinkAncestors(result, moov, delta);
        return result;
    }

    private static void ShrinkAncestors(byte[] data, int rootOff, int delta)
    {
        var moovSize = (int)BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(rootOff, 4));
        var trak = FindBox(data, rootOff, rootOff + moovSize, "trak");
        if (trak < 0) return;
        var trakSize = (int)BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(trak, 4));
        var stbl = FindBox(data, trak, trak + trakSize, "stbl");
        if (stbl < 0) return;
        var stblSize = (int)BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(stbl, 4));
        var stsd = FindBox(data, stbl, stbl + stblSize, "stsd");
        if (stsd < 0) return;
        foreach (var off in new[] { rootOff, trak, stbl, stsd })
        {
            var size = (int)BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(off, 4));
            if (size >= delta) BinaryPrimitives.WriteUInt32BigEndian(data.AsSpan(off, 4), (uint)(size - delta));
        }
    }

    private static int FindBox(byte[] data, int start, int end, string type)
    {
        for (var i = start; i + 8 <= end; i++)
        {
            if (!(data[i] == (byte)type[0] && data[i + 1] == (byte)type[1] && data[i + 2] == (byte)type[2] && data[i + 3] == (byte)type[3]))
                continue;
            var size = BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(i - 4, 4));
            if (size >= 8 && i - 4 + size <= end) return i - 4;
        }
        return -1;
    }

    private static int FindSampleEntry(byte[] data, int stsdOff, out string type, out int size, out int childrenOffset)
    {
        type = ""; size = 0; childrenOffset = 0;
        var count = (int)BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(stsdOff + 12, 4));
        var o = stsdOff + 16;
        for (var i = 0; i < count && o + 8 <= data.Length; i++)
        {
            var es = (int)BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(o, 4));
            var et = Encoding.ASCII.GetString(data, o + 4, 4);
            if (es < 8 || o + es > data.Length) break;
            if (et is "encv" or "enca")
            {
                type = et; size = es;
                // visual sample entry: 8-byte box header + 78 bytes fixed part;
                // audio sample entry: 8-byte box header + 8 reserved + 8 sound header
                childrenOffset = et == "encv" ? o + 8 + 78 : o + 8 + 8 + 8;
                return o;
            }
            o += es;
        }
        return -1;
    }

}

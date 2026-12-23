using System.Globalization;
using System.Xml;

namespace X1XPortalClient.Abstractions;

/// <summary>
/// Tolerant XMLTV guide parser for the community EPG feeds (mjh.nz publishes
/// Pluto TV and Plex guides in XMLTV format, refreshed daily). Flat
/// <see cref="XmlReader"/> state machine over &lt;channel&gt;/&lt;programme&gt;
/// elements; unknown/foreign elements are descended into harmlessly, malformed
/// timestamps drop the programme.
/// </summary>
public static class XmltvGuide
{
    /// <summary>Parses an XMLTV document. Programmes are sorted by start time
    /// per channel; channels without programmes are kept (empty lists).</summary>
    public static List<ProviderEpgChannel> Parse(string xml)
    {
        var channels = new Dictionary<string, ProviderEpgChannel>(StringComparer.Ordinal);
        var order = new List<string>();
        string? lastChannel = null;

        // current programme being accumulated
        string? progCh = null;
        DateTimeOffset progStart = default, progStop = default;
        string progTitle = "";
        string? progDesc = null;
        var inProgramme = false;

        using var reader = XmlReader.Create(new StringReader(xml), new XmlReaderSettings
        {
            DtdProcessing = DtdProcessing.Ignore,
            XmlResolver = null,
        });

        while (reader.Read())
        {
            if (reader.NodeType == XmlNodeType.Element)
            {
                switch (reader.LocalName)
                {
                    case "channel":
                        var id = reader.GetAttribute("id");
                        if (!string.IsNullOrEmpty(id))
                        {
                            if (!channels.ContainsKey(id))
                            {
                                channels[id] = new ProviderEpgChannel(id, id, new List<ProviderProgram>());
                                order.Add(id);
                            }
                            lastChannel = id;
                        }
                        break;

                    case "display-name":
                        // first display-name of a channel wins (mjh emits one)
                        if (lastChannel is { } lc && channels.TryGetValue(lc, out var ch0) && ch0.Name == lc)
                        {
                            var name = reader.ReadElementContentAsString();
                            if (!string.IsNullOrWhiteSpace(name))
                                channels[lc] = ch0 with { Name = name.Trim() };
                        }
                        break;

                    case "programme":
                        progCh = reader.GetAttribute("channel");
                        var startAttr = reader.GetAttribute("start");
                        var stopAttr = reader.GetAttribute("stop");
                        inProgramme = !string.IsNullOrEmpty(progCh)
                            && TryParseXmltvTime(startAttr ?? "", out progStart)
                            && TryParseXmltvTime(stopAttr ?? "", out progStop)
                            && progStop > progStart;
                        progTitle = "";
                        progDesc = null;
                        break;

                    case "title":
                        if (inProgramme && progTitle.Length == 0)
                            progTitle = reader.ReadElementContentAsString().Trim();
                        break;

                    case "desc":
                        if (inProgramme && progDesc is null)
                            progDesc = reader.ReadElementContentAsString().Trim();
                        break;
                }
            }
            else if (reader.NodeType == XmlNodeType.EndElement && reader.LocalName == "programme" && inProgramme)
            {
                if (!channels.TryGetValue(progCh!, out var ch))
                {
                    ch = new ProviderEpgChannel(progCh!, progCh!, new List<ProviderProgram>());
                    channels[progCh!] = ch;
                    order.Add(progCh!);
                }
                var list = (List<ProviderProgram>)ch.Programs;
                var title = progTitle.Length > 0 ? progTitle : "(programme)";
                list.Add(new ProviderProgram(title, progStart, progStop, progDesc is { Length: > 0 } ? progDesc : null));
                inProgramme = false;
            }
        }

        var result = new List<ProviderEpgChannel>(order.Count);
        foreach (var id in order)
        {
            var ch = channels[id];
            var sorted = ch.Programs.OrderBy(p => p.Start).ToList();
            result.Add(ch with { Programs = sorted });
        }
        return result;
    }

    /// <summary>XMLTV timestamps look like "20261220234700 +0000"; a few feeds
    /// omit the offset (then UTC is assumed) and some use ISO-8601.</summary>
    private static bool TryParseXmltvTime(string s, out DateTimeOffset value)
    {
        value = default;
        if (string.IsNullOrEmpty(s)) return false;
        if (DateTimeOffset.TryParseExact(s, "yyyyMMddHHmmss zzz", CultureInfo.InvariantCulture,
                DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out value))
            return true;
        if (DateTimeOffset.TryParseExact(s, "yyyyMMddHHmmss", CultureInfo.InvariantCulture,
                DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out value))
            return true;
        return DateTimeOffset.TryParse(s, CultureInfo.InvariantCulture,
            DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out value);
    }
}

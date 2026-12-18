using System.Text.RegularExpressions;
using X1XPortalClient.Portal;

namespace X1XPortalClient.UI;

/// <summary>Maps a live-category name to an emoji flag (Windows 11 renders
/// country flags via Segoe UI Emoji; Windows 10 shows the two-letter code).</summary>
public static class CountryFlag
{
    private static readonly (string Code, string[] Names)[] Map =
    {
        ("AR", new[]{"argentina"}),
        ("CL", new[]{"chile"}),
        ("MX", new[]{"mexico","méxico"}),
        ("CO", new[]{"colombia"}),
        ("PE", new[]{"peru","perú"}),
        ("VE", new[]{"venezuela"}),
        ("EC", new[]{"ecuador"}),
        ("UY", new[]{"uruguay"}),
        ("PY", new[]{"paraguay"}),
        ("BO", new[]{"bolivia"}),
        ("BR", new[]{"brasil","brazil"}),
        ("ES", new[]{"españa","espana","spain"}),
        ("US", new[]{"usa","estados unidos","united states","eeuu"}),
        ("CR", new[]{"costa rica"}),
        ("PA", new[]{"panamá","panama"}),
        ("DO", new[]{"república dominicana","republica dominicana","dominican"}),
        ("GT", new[]{"guatemala"}),
        ("HN", new[]{"honduras"}),
        ("SV", new[]{"el salvador"}),
        ("NI", new[]{"nicaragua"}),
        ("CU", new[]{"cuba"}),
        ("PR", new[]{"puerto rico"}),
        ("IT", new[]{"italia","italy"}),
        ("FR", new[]{"francia","france"}),
        ("PT", new[]{"portugal"}),
        ("GB", new[]{"reino unido","uk","united kingdom"}),
        ("CA", new[]{"canadá","canada"}),
        ("JP", new[]{"japón","japon","japan"}),
        ("CN", new[]{"china"}),
        ("KR", new[]{"corea","korea"}),
        ("IN", new[]{"india"}),
        ("AU", new[]{"australia"}),
        ("DE", new[]{"alemania","germany"}),
        ("NL", new[]{"países bajos","paises bajos","netherlands"}),
        ("BE", new[]{"bélgica","belgica","belgium"}),
        ("CH", new[]{"suiza","switzerland"}),
        ("AT", new[]{"austria"}),
        ("SE", new[]{"suecia","sweden"}),
        ("NO", new[]{"noruega","norway"}),
        ("DK", new[]{"dinamarca","denmark"}),
        ("FI", new[]{"finlandia","finland"}),
        ("PL", new[]{"polonia","poland"}),
        ("RU", new[]{"rusia","russia"}),
        ("TR", new[]{"turquía","turquia","turkey"}),
        ("EG", new[]{"egipto","egypt"}),
        ("ZA", new[]{"sudáfrica","sudafrica"}),
        ("IL", new[]{"israel"}),
        ("SA", new[]{"arabia saudita","saudi"}),
        ("AE", new[]{"emiratos","uae"}),
    };

    /// <summary>Returns an emoji flag if the category matches a country name, otherwise empty.</summary>
    public static string GetFlag(string? categoryName)
    {
        if (string.IsNullOrWhiteSpace(categoryName)) return "";
        var norm = Regex.Replace(categoryName.ToLowerInvariant(), @"\s+", " ").Trim();

        foreach (var (code, names) in Map)
            foreach (var n in names)
                if (norm == n || norm.Contains(n))
                    return CodeToFlag(code);

        // Community IPTV categories use English country names ("United States",
        // "Argentina", …) — resolve them through the ISO name map and retry.
        var code2 = CountryNames.CodeOf(norm);
        if (code2 is not null) return CodeToFlag(code2);
        return "";
    }

    private static string CodeToFlag(string code)
    {
        if (code.Length != 2) return "";
        var first = 0x1F1E6 + (code[0] - 'A');
        var second = 0x1F1E6 + (code[1] - 'A');
        return char.ConvertFromUtf32(first) + char.ConvertFromUtf32(second);
    }
}
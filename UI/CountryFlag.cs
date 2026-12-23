using System.Text.RegularExpressions;
using X1XPortalClient.Abstractions;

namespace X1XPortalClient.UI;

/// <summary>Maps a live-category name to the ISO 3166-1 alpha-2 code of the
/// country it stands for; FlagImage turns that code into the embedded flag
/// bitmap shown in the category tree. Null when the category is not a
/// country.</summary>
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

    /// <summary>ISO 3166-1 alpha-2 code ("AR", "US", …) when the category
    /// matches a country name, null otherwise.</summary>
    public static string? GetFlag(string? categoryName)
    {
        if (string.IsNullOrWhiteSpace(categoryName)) return null;
        var norm = Regex.Replace(categoryName.ToLowerInvariant(), @"\s+", " ").Trim();

        foreach (var (code, names) in Map)
            foreach (var n in names)
                if (norm == n || norm.Contains(n))
                    return code;

        // Community IPTV categories use English country names ("United States",
        // "Argentina", …) — resolve them through the ISO name map and retry.
        return CountryNames.CodeOf(norm)?.ToUpperInvariant();
    }
}

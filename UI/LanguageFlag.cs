namespace X1XPortalClient.UI;

/// <summary>Maps ISO 639 language codes / language names to emoji flags.</summary>
public static class LanguageFlag
{
    private static readonly Dictionary<string, string> Map = new(StringComparer.OrdinalIgnoreCase)
    {
        ["es"] = "ES", ["spa"] = "ES", ["esp"] = "ES",
        ["es-es"] = "ES", ["español"] = "ES", ["spanish"] = "ES", ["castellano"] = "ES",

        ["en"] = "GB", ["eng"] = "GB", ["ing"] = "GB", ["english"] = "GB", ["inglés"] = "GB", ["ingles"] = "GB",
        ["en-us"] = "US", ["en-gb"] = "GB",

        ["pt"] = "PT", ["por"] = "PT", ["bra"] = "PT", ["portugués"] = "PT", ["portugues"] = "PT", ["portuguese"] = "PT",
        ["pt-br"] = "BR",

        ["fr"] = "FR", ["fra"] = "FR", ["fre"] = "FR", ["français"] = "FR", ["french"] = "FR",
        ["de"] = "DE", ["deu"] = "DE", ["ger"] = "DE", ["deutsch"] = "DE", ["german"] = "DE",
        ["it"] = "IT", ["ita"] = "IT", ["italiano"] = "IT", ["italian"] = "IT",
        ["ru"] = "RU", ["rus"] = "RU", ["russian"] = "RU",
        ["ja"] = "JP", ["jpn"] = "JP", ["japanese"] = "JP",
        ["zh"] = "CN", ["zho"] = "CN", ["chi"] = "CN", ["cmn"] = "CN", ["chinese"] = "CN",
        ["ko"] = "KR", ["kor"] = "KR", ["korean"] = "KR",
        ["ar"] = "SA", ["ara"] = "SA", ["arabic"] = "SA",
        ["hi"] = "IN", ["hin"] = "IN", ["hindi"] = "IN",
        ["tr"] = "TR", ["tur"] = "TR", ["turkish"] = "TR",
        ["pl"] = "PL", ["pol"] = "PL", ["polish"] = "PL",
        ["nl"] = "NL", ["nld"] = "NL", ["dut"] = "NL", ["dutch"] = "NL",
        ["sv"] = "SE", ["swe"] = "SE", ["swedish"] = "SE",
        ["no"] = "NO", ["nor"] = "NO", ["norwegian"] = "NO",
        ["da"] = "DK", ["dan"] = "DK", ["danish"] = "DK",
        ["fi"] = "FI", ["fin"] = "FI", ["finnish"] = "FI",
        ["cs"] = "CZ", ["ces"] = "CZ", ["cze"] = "CZ", ["czech"] = "CZ",
        ["el"] = "GR", ["ell"] = "GR", ["gre"] = "GR", ["greek"] = "GR",
        ["he"] = "IL", ["heb"] = "IL", ["hebrew"] = "IL",
        ["th"] = "TH", ["tha"] = "TH", ["thai"] = "TH",
        ["vi"] = "VN", ["vie"] = "VN", ["vietnamese"] = "VN",
        ["id"] = "ID", ["ind"] = "ID", ["indonesian"] = "ID",
        ["uk"] = "UA", ["ukr"] = "UA", ["ukrainian"] = "UA",
        ["ro"] = "RO", ["ron"] = "RO", ["rum"] = "RO", ["romanian"] = "RO",
        ["hu"] = "HU", ["hun"] = "HU", ["hungarian"] = "HU",
        ["bg"] = "BG", ["bul"] = "BG", ["bulgarian"] = "BG",
        ["ca"] = "ES", ["cat"] = "ES", ["catalan"] = "ES",
        ["eu"] = "ES", ["eus"] = "ES", ["basque"] = "ES",
        ["gl"] = "ES", ["glg"] = "ES", ["galician"] = "ES",

        // LATAM — these descriptors appear in portal audioInfo strings
        ["lat"] = "AR", ["latino"] = "AR", ["es-lat"] = "AR", ["es-419"] = "AR",
        ["latam"] = "AR",
    };

    /// <summary>Returns an emoji flag for a language code/name, or "" if unknown.</summary>
    public static string GetFlag(string? langOrName)
    {
        if (string.IsNullOrWhiteSpace(langOrName)) return "";
        var s = langOrName.Trim().ToLowerInvariant();
        // strip after first delimiter ("es-MX" → "es")
        var dash = s.IndexOfAny(new[] { '-', '_', ' ' });
        var primary = dash > 0 ? s[..dash] : s;

        if (Map.TryGetValue(s, out var cc)) return CodeToFlag(cc);
        if (Map.TryGetValue(primary, out cc)) return CodeToFlag(cc);
        return "";
    }

    public static string CodeToFlag(string countryCode)
    {
        if (countryCode.Length != 2) return "";
        var first = 0x1F1E6 + (countryCode[0] - 'A');
        var second = 0x1F1E6 + (countryCode[1] - 'A');
        return char.ConvertFromUtf32(first) + char.ConvertFromUtf32(second);
    }
}
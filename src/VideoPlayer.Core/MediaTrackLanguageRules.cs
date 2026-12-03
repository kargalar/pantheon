using System.Globalization;
using System.Text.RegularExpressions;

namespace VideoPlayer.Core;

public static partial class MediaTrackLanguageRules
{
    private static readonly Dictionary<string, string> LanguageLabels = new(StringComparer.OrdinalIgnoreCase);
    private static readonly Dictionary<string, string> IsoLanguageCodes = new(StringComparer.OrdinalIgnoreCase);

    static MediaTrackLanguageRules()
    {
        foreach (var culture in CultureInfo.GetCultures(CultureTypes.NeutralCultures))
        {
            var code = culture.TwoLetterISOLanguageName;
            IsoLanguageCodes.TryAdd(code, code);
            IsoLanguageCodes.TryAdd(culture.ThreeLetterISOLanguageName, code);
        }

        AddAliases("tr", "tur turkish türkçe turkce türk");
        AddAliases("en", "eng english ingilizce");
        AddAliases("de", "deu ger german deutsch almanca");
        AddAliases("fr", "fra fre french français francais fransızca fransizca");
        AddAliases("es", "spa spanish español espanol castellano ispanyolca");
        AddAliases("it", "ita italian italiano italyanca");
        AddAliases("pt", "por portuguese português portugues portekizce");
        AddAliases("ru", "rus russian русский rusça rusca");
        AddAliases("ar", "ara arabic العربية arapça arapca");
        AddAliases("ja", "jpn japanese 日本語 japonca");
        AddAliases("ko", "kor korean 한국어 korece");
        AddAliases("zh", "zho chi cmn chinese 中文 简体中文 繁體中文 汉语 漢語 çince cince");
    }

    public static bool Matches(string preferredLanguage, string? language, string? title)
    {
        var preferredCode = GetTagCode(preferredLanguage);
        if (preferredCode is null) return false;

        if (GetTagCode(language) is { } taggedCode) return taggedCode == preferredCode;
        return GetTitleCodes(title).Contains(preferredCode);
    }

    public static string? Identify(string? language, string? title)
    {
        if (GetTagCode(language) is { } taggedCode) return taggedCode;

        var titleCodes = GetTitleCodes(title).Distinct().Take(2).ToArray();
        return titleCodes.Length == 1 ? titleCodes[0] : null;
    }

    private static void AddAliases(string code, string aliases)
    {
        LanguageLabels.Add(code, code);
        foreach (var alias in aliases.Split(' ')) LanguageLabels.Add(alias, code);
    }

    private static string? GetTagCode(string? language)
    {
        var tag = (language ?? "").Trim().Split('-', '_')[0].ToLowerInvariant();
        if (tag is "und" or "unk" or "mul" or "mis" or "zxx") return null;

        return GetLabelCode(tag) ?? IsoLanguageCodes.GetValueOrDefault(tag)
            ?? (tag.Length is 2 or 3 && tag.All(char.IsAsciiLetter) ? tag : null);
    }

    private static IEnumerable<string> GetTitleCodes(string? title) => string.IsNullOrWhiteSpace(title)
        ? []
        : LabelSeparator().Split(title).Select(GetLabelCode).OfType<string>();

    private static string? GetLabelCode(string label) => LanguageLabels.GetValueOrDefault(label.Replace('İ', 'i'));

    [GeneratedRegex(@"[^\p{L}\p{N}\p{M}]+")]
    private static partial Regex LabelSeparator();
}

namespace VideoPlayer.Core;

public static class TurkishSubtitleRules
{
    public static bool IsTurkish(string? language, string? title, string? externalPath)
    {
        var tag = language?.Trim();
        if (!string.IsNullOrEmpty(tag) && !tag.Equals("und", StringComparison.OrdinalIgnoreCase))
            return MediaTrackLanguageRules.Matches("tr", tag, null);

        return MediaTrackLanguageRules.Matches("tr", tag, title)
            || MediaTrackLanguageRules.Matches("tr", tag, Path.GetFileNameWithoutExtension(externalPath));
    }
}

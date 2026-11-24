using System.Text.RegularExpressions;

namespace VideoPlayer.Core;

public static partial class TurkishSubtitleRules
{
    public static bool IsTurkish(string? language, string? title, string? externalPath)
    {
        var tag = language?.Trim();
        if (!string.IsNullOrEmpty(tag) && !tag.Equals("und", StringComparison.OrdinalIgnoreCase))
            return IsTurkishLabel(tag.Split('-', '_')[0]);

        return HasTurkishLabel(title) || HasTurkishLabel(Path.GetFileNameWithoutExtension(externalPath));
    }

    private static bool HasTurkishLabel(string? value) =>
        !string.IsNullOrEmpty(value) && LabelSeparator().Split(value).Any(IsTurkishLabel);

    private static bool IsTurkishLabel(string value) =>
        value.ToLowerInvariant() is "tr" or "tur" or "turkish" or "türkçe" or "turkce" or "türk";

    [GeneratedRegex(@"[^\p{L}\p{N}]+")]
    private static partial Regex LabelSeparator();
}

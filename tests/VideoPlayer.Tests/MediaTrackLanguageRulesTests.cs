using VideoPlayer.Core;
using Xunit;

namespace VideoPlayer.Tests;

public sealed class MediaTrackLanguageRulesTests
{
    [Theory]
    [InlineData("tr", "tr", "", true)]
    [InlineData("tr", " TUR ", "", true)]
    [InlineData("tr", "tr-TR", "", true)]
    [InlineData("tr", "und", "Türkçe [SDH]", true)]
    [InlineData("tr", "UND", "(TR) Tam", true)]
    [InlineData("tr", "", "Turkish - Full", true)]
    [InlineData("tr", "", "Turn it up", false)]
    [InlineData("tr", "eng", "Türkçe", false)]
    [InlineData("tr", "pol", "Türkçe", false)]
    [InlineData("de", "ger", "Deutsch", true)]
    [InlineData("en", "en_US", "", true)]
    [InlineData("zh-CN", "zho", "中文", true)]
    [InlineData("ja", null, "日本語", true)]
    [InlineData("pl", "pol", "", true)]
    [InlineData("swa", "sw-KE", "", true)]
    public void MatchesLanguageTagsAndUnambiguousTitleLabels(string preferred, string? tag, string title, bool expected)
    {
        Assert.Equal(expected, MediaTrackLanguageRules.Matches(preferred, tag, title));
    }

    [Theory]
    [InlineData("tr-TR", "English", "tr")]
    [InlineData("tur", "", "tr")]
    [InlineData("und", "Türkçe Dublaj [TR]", "tr")]
    [InlineData("", "English / Türkçe", null)]
    [InlineData("pol", "", "pl")]
    [InlineData(null, "Original 5.1", null)]
    public void IdentifiesAnExplicitLanguageOrUnambiguousTitle(string? tag, string title, string? expected)
    {
        Assert.Equal(expected, MediaTrackLanguageRules.Identify(tag, title));
    }
}

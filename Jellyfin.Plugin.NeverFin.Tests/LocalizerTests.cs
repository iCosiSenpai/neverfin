using System.Text.RegularExpressions;
using Jellyfin.Plugin.NeverFin.Localization;
using Xunit;

namespace Jellyfin.Plugin.NeverFin.Tests;

public partial class LocalizerTests
{
    private readonly Localizer _localizer = new();

    [Fact]
    public void Languages_IncludeEnglishAndItalian() => Assert.Subset(_localizer.Languages.ToHashSet(), new HashSet<string> { "en", "it" });

    [Fact]
    public void EveryLanguage_TranslatesEveryText_WithTheSamePlaceholders()
    {
        foreach (var language in _localizer.Languages)
        {
            using var stream = typeof(Localizer).Assembly.GetManifestResourceStream($"Jellyfin.Plugin.NeverFin.Localization.{language}.json")!;
            var texts = System.Text.Json.JsonSerializer.Deserialize<Dictionary<string, string>>(stream)!;
            Assert.Equal(_localizer.All("en", string.Empty).Keys.Order(), texts.Keys.Order());
            foreach (var (key, text) in texts)
            {
                Assert.False(string.IsNullOrWhiteSpace(text), $"{language} {key}");
                Assert.Equal(Placeholders(_localizer.Get("en", key)), Placeholders(text));
            }
        }
    }

    [Theory]
    [InlineData("it", "it-IT", "en")]
    [InlineData("it", "auto", "it")]
    [InlineData("en", "xx", null)]
    [InlineData("it", "IT_it", null)]
    public void Choose_TakesTheFirstAvailable(string expected, string first, string? second)
        => Assert.Equal(expected, _localizer.Choose(first, second));

    [Fact]
    public void Get_FillsPlaceholders_AndFallsBackToEnglish()
    {
        Assert.Equal("7 of 9 series have an ID NeverFin can use.", _localizer.Get("en", "page.library.some", ("recognised", 7), ("total", 9)));
        Assert.Equal(_localizer.Get("en", "page.retry"), _localizer.Get("xx", "page.retry"));
        Assert.Equal("no.such.key", _localizer.Get("en", "no.such.key"));
    }

    private static string[] Placeholders(string text) => [.. Placeholder().Matches(text).Select(m => m.Value).Distinct().Order()];

    [GeneratedRegex(@"\{\w+\}")]
    private static partial Regex Placeholder();
}

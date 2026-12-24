using System.Text.RegularExpressions;
using Jellyfin.Plugin.NeverFin.Delivery;
using Jellyfin.Plugin.NeverFin.Localization;
using Jellyfin.Plugin.NeverFin.Telegram;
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

    /// <summary>The page builds some keys from what the server answers, so both sides are checked here.</summary>
    [Fact]
    public void EveryTextThePageAsksFor_Exists()
    {
        using var stream = typeof(Localizer).Assembly.GetManifestResourceStream("Jellyfin.Plugin.NeverFin.Web.neverfin.js")!;
        var known = _localizer.All("en", "page.");
        var asked = PageKey().Matches(new StreamReader(stream).ReadToEnd()).Select(m => m.Groups[1].Value)
            .Concat(new[] { "sent", "popup", "waiting.item", "failed", "quiet" }.Select(k => "page.activity." + k))
            .Concat(Enum.GetValues<TelegramProblem>().Select(p => "page.problem." + Courier.Reason(p)))
            .Concat(new[] { "shape", "server", "sources", "internal", "nochannel", "notover", "unclear" }.Select(r => "page.problem." + r))
            .ToHashSet();
        Assert.True(asked.Count > 60, "the keys are not being read from the page any more");
        Assert.Empty(asked.Except(known.Keys));
        Assert.Empty(known.Keys.Except(asked));
    }

    private static string[] Placeholders(string text) => [.. Placeholder().Matches(text).Select(m => m.Value).Distinct().Order()];

    [GeneratedRegex(@"'(page\.[\w.]*\w)'")]
    private static partial Regex PageKey();

    [GeneratedRegex(@"\{\w+\}")]
    private static partial Regex Placeholder();
}

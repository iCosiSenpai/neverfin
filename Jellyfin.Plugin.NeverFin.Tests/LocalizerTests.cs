using System.Text.RegularExpressions;
using Jellyfin.Plugin.NeverFin.Channels;
using Jellyfin.Plugin.NeverFin.Localization;
using Jellyfin.Plugin.NeverFin.Storage;
using Jellyfin.Plugin.NeverFin.Writing;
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
        Assert.Equal("NeverFin recognises 7 series out of 9.", _localizer.Get("en", "page.library.some", ("recognised", 7), ("total", 9)));
        Assert.Equal(_localizer.Get("en", "page.retry"), _localizer.Get("xx", "page.retry"));
        Assert.Equal("no.such.key", _localizer.Get("en", "no.such.key"));
    }

    /// <summary>The pages build some keys from what the server answers, so both sides are checked here.</summary>
    [Fact]
    public void EveryTextThePagesAskFor_Exists()
    {
        var known = _localizer.All("en", "page.").Keys.ToHashSet();
        var asked = typeof(Localizer).Assembly.GetManifestResourceNames().Where(n => n.EndsWith(".js", StringComparison.Ordinal))
            .SelectMany(n => PageKey().Matches(new StreamReader(typeof(Localizer).Assembly.GetManifestResourceStream(n)!).ReadToEnd()))
            .Select(m => m.Groups[1].Value)
            .Concat(new[] { "sent", "popup", "waiting", "planned", "failed", "quiet" }.SelectMany(k => new[] { "page.activity." + k, "page.activity.my." + k }))
            .Concat(Enum.GetValues<ChannelProblem>().Select(p => "page.problem." + ChannelException.KeyOf(p)))
            .Concat(new[] { "sources", "internal", "nochannel", "notover", "unclear", "notanime", "adult", "anilist", "anilist.manga", "nobook", "needsanime", "novel", "number", "pasttheend", "empty", "again", "changed", "disabled", "code", "often", "unwanted", "nothing", "zone", "hours", "my.unwanted", "skipped", "my.skipped", "signin", "signedout", "request", "crowd", "full", "noshow" }.Select(r => "page.problem." + r))
            .Concat(Choices.Profiles.SelectMany(p => new[] { "page.choices." + p, $"page.choices.{p}.about" }))
            .Concat(Choices.AllEvents.Append(Choices.Now).Append(Choices.Daily).Append(Choices.Weekly).Select(c => "page.choices." + c))
            .Concat(Choices.AllWorks.Select(w => "page.choices.works." + w)).Concat(Choices.AllNews.Select(n => "page.choices.news." + n))
            .Concat(new[] { Choices.LastEpisode, Choices.AllEpisodes }.Select(e => "page.choices.ends." + e))
            .Concat(new[] { Series.Follow, Series.Read, Series.Skip }.SelectMany(m => new[] { "", ".on", ".off" }.Select(e => "page.series." + m + e)).Concat(["page.series.gone", "page.series.follow.nowhere", "page.series.follow.unwanted"]))
            .Concat(Instructions.Tones.Select(t => "page.ai.tone." + t))
            .Concat(AiProvider.All.SelectMany(p => p.Fields).Select(f => "page.ai.field." + f.Name))
            .Concat(["page.choices.screen", "page.choices.follow"])
            .Concat(new[] { "hello", "channel", "connect", "ai", "choices", "earlier", "done" }.SelectMany(s => new[] { "page.setup." + s, $"page.setup.{s}.say" }))
            .Concat(new[] { ("iphone", 3), ("android", 3), ("computer", 2) }.SelectMany(d => Enumerable.Range(1, d.Item2).SelectMany(n => new[] { $"page.app.{d.Item1}.{n}", $"page.app.{d.Item1}.{n}.title" })))
            .Concat(Enumerable.Range(1, 3).SelectMany(n => new[] { $"page.help.how{n}", $"page.help.how{n}.more" }))
            .Concat(Enumerable.Range(1, 6).SelectMany(n => new[] { $"page.help.q{n}", $"page.help.a{n}" }))
            .ToHashSet();
        Assert.True(asked.Count > 100, "the keys are not being read from the pages any more");
        Assert.Empty(asked.Except(known));
        var unused = known.Except(asked).Where(k => !ChannelTests.Channels.Select(c => c.Id).Concat(AiProvider.All.Select(p => p.Id)).Any(id => k.StartsWith($"page.{id}.", StringComparison.Ordinal))).ToList();
        Assert.Empty(unused);
    }

    /// <summary>A channel without its instructions is not finished: every one explains itself, its fields and what to do when nothing arrives.</summary>
    [Fact]
    public void EveryChannel_HasItsGuide()
    {
        var known = _localizer.All("en", "page.").Keys.ToHashSet();
        foreach (var channel in ChannelTests.Channels)
        {
            var needed = channel.Fields.Append(channel.PersonField).OfType<ChannelField>().Select(f => "field." + f.Name)
                .Concat(channel.Fields.SelectMany(f => f.Options.Select(o => $"field.{f.Name}.{o}")).Where(k => known.Contains($"page.{channel.Id}.{k}")))
                .Concat(["name", "best", "about", "setup.1", "missing"])
                .Concat(channel.ConnectBy == ConnectBy.Code ? [] : ["connect.1"])
                .Concat(channel.Fields.Any(f => f.IsAdvanced) ? ["advanced"] : [])
                .Select(k => $"page.{channel.Id}.{k}")
                .ToList();
            Assert.Empty(needed.Except(known));
            Assert.DoesNotContain(known.Where(k => k.StartsWith($"page.{channel.Id}.", StringComparison.Ordinal)).Except(needed), k => !GuideKey().IsMatch(k));
        }
    }

    /// <summary>An AI without its instructions is not finished either.</summary>
    [Fact]
    public void EveryAiProvider_HasItsGuide()
    {
        var known = _localizer.All("en", "page.").Keys.ToHashSet();
        foreach (var provider in AiProvider.All)
        {
            var needed = new[] { "name", "best", "about", "setup.1" }.Select(k => $"page.{provider.Id}.{k}").ToList();
            Assert.Empty(needed.Except(known));
            Assert.DoesNotContain(known.Where(k => k.StartsWith($"page.{provider.Id}.", StringComparison.Ordinal)).Except(needed), k => !AiGuideKey().IsMatch(k));
        }
    }

    /// <summary>In a guide every step has its title, and only the last one may do without a way to go on.</summary>
    [Fact]
    public void EveryStepOfAGuide_HasItsTitle()
    {
        foreach (var language in _localizer.Languages)
        {
            var texts = _localizer.All(language, "page.");
            var guided = texts.Keys.Where(k => k.EndsWith(".1.title", StringComparison.Ordinal)).Select(k => k[..^".1.title".Length]).ToList();
            Assert.True(guided.Count > 20);
            foreach (var guide in guided)
            {
                var steps = Enumerable.Range(1, 9).TakeWhile(n => texts.ContainsKey($"{guide}.{n}")).ToList();
                Assert.True(steps.Count > 1, $"{language} {guide} has one step: it needs no title");
                Assert.All(steps, n => Assert.True(texts.ContainsKey($"{guide}.{n}.title"), $"{language} {guide}.{n}"));
                Assert.DoesNotContain(texts.Keys, k => k.StartsWith($"{guide}.{steps.Count + 1}", StringComparison.Ordinal));
            }
        }
    }

    private static string[] Placeholders(string text) => [.. Placeholder().Matches(text).Select(m => m.Value).Distinct().Order()];

    [GeneratedRegex(@"\.(setup|connect|subscribe|android|iphone|gmail|icloud)\.\d(\.title|\.copy)?$|\.email\.(choose|change|gmail|icloud|other)$|\.code$|\.secret$|\.advanced\.help$|\.problem\.(shape|server|token|blocked|again|refused|unreachable|other)$")]
    private static partial Regex GuideKey();

    [GeneratedRegex(@"\.setup\.\d(\.title|\.copy)?$|\.problem\.(token|unreachable|model|credit|answer)$")]
    private static partial Regex AiGuideKey();

    [GeneratedRegex(@"'(page\.[\w.]*\w)'")]
    private static partial Regex PageKey();

    [GeneratedRegex(@"\{\w+\}")]
    private static partial Regex Placeholder();
}

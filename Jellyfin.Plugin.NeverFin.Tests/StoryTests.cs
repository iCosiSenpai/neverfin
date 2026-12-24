using System.Net;
using System.Text.Json.Nodes;
using Jellyfin.Plugin.NeverFin.Localization;
using Jellyfin.Plugin.NeverFin.Messages;
using Jellyfin.Plugin.NeverFin.Sources;
using Jellyfin.Plugin.NeverFin.Story;
using Xunit;

namespace Jellyfin.Plugin.NeverFin.Tests;

/// <summary>
/// From the finished season to the words, on real data.
/// </summary>
public class StoryTests
{
    private static readonly FinishedItem _soloLeveling2 = new(2, 13, 389597, null, null, null);

    private readonly FakeSources _fake = new();

    [Fact]
    public async Task SoloLeveling_SaysWhatThePromptAsksFor()
    {
        var english = await WriteAsync("en", "Solo Leveling", _soloLeveling2);
        Assert.Equal(
            """
            You finished Solo Leveling, season 2
            # Continue reading
            Solo Leveling (manhwa)
            From chapter 111
            90 of 200 chapters left, 15 volumes, complete
            Also: Solo Leveling: Ragnarok (sequel), Solo Leveling: Arise (spin-off)
            # Watch next
            Solo Leveling: Beyond the System (sequel, film, announced)
            Data: MangaUpdates, AniList
            """,
            english.Full);
        Assert.Equal("The story goes on in the manhwa, from chapter 111. 90 chapters left.", english.Short);

        var italian = await WriteAsync("it", "Solo Leveling", _soloLeveling2);
        Assert.Contains("Dal capitolo 111\nRestano 90 capitoli su 200, 15 volumi, opera conclusa", italian.Full, StringComparison.Ordinal);
    }

    [Fact]
    public async Task LightNovel_ShowsTheNovelAndTheManga()
    {
        var text = await WriteAsync("en", "Mushoku Tensei", new FinishedItem(1, 23, 371310, null, null, null));
        Assert.Contains("(Novel) (light novel)\nFrom volume 7\n26 volumes, complete", text.Full, StringComparison.Ordinal);
        Assert.Contains("(manga)\nFrom chapter 52 (volume 11)\n25 volumes", text.Full, StringComparison.Ordinal);
        Assert.Contains("Mushoku Tensei: Jobless Reincarnation Season 2 (sequel, series, 2023)", text.Full, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Novel_ChapterNumbersRestart_NeverNamesTheNextChapter()
    {
        var text = await WriteAsync("en", "Mushoku Tensei", new FinishedItem(3, 14, 371310, null, null, null));
        Assert.Contains("The anime stops at volume 15, chapter 5: continue from there", text.Full, StringComparison.Ordinal);
        Assert.DoesNotContain("hapter 6", text.Full, StringComparison.Ordinal);
    }

    /// <summary>R-015: the text of MangaUpdates is shown as it is, and no chapter is claimed.</summary>
    [Fact]
    public async Task DemonSlayer_SeasonsCountedDifferently_IsToBeConfirmed()
    {
        var text = await WriteAsync("en", "Demon Slayer", new FinishedItem(3, 11, 348545, null, null, null));
        Assert.Contains("to be confirmed. MangaUpdates says the anime ends at: “Vol 7, Chap 54 Page 4 (S1) / Vol 11, Chap 97 (S2)", text.Full, StringComparison.Ordinal);
        Assert.DoesNotContain("From chapter", text.Full, StringComparison.Ordinal);
        Assert.Equal("The story goes on in the manga Kimetsu no Yaiba.", text.Short);
    }

    [Fact]
    public async Task Film_NothingButExtrasLeft()
    {
        var text = await WriteAsync("en", "A Silent Voice", new FinishedItem(null, 0, null, 378064, null, null));
        Assert.StartsWith("You finished A Silent Voice\n", text.Full, StringComparison.Ordinal);
        Assert.Contains("From chapter 58\nMangaUpdates adds: “Heavily abridged, Skips Chap 58-62”", text.Full, StringComparison.Ordinal);
    }

    [Fact]
    public async Task OriginalAnime_SaysThereIsNoBook()
    {
        var text = await WriteAsync("en", "Lycoris Recoil", new FinishedItem(1, 13, 414057, null, null, null));
        Assert.Contains("This is an original anime", text.Full, StringComparison.Ordinal);
        Assert.Contains("Lycoris Recoil -Friends are thieves of time.- (side story, web series, 2025)", text.Full, StringComparison.Ordinal);
        Assert.Contains("(Shinsaku Animation) (related, announced)", text.Full, StringComparison.Ordinal);
        Assert.Empty(text.Short);
    }

    [Fact]
    public async Task WholeStoryCovered_SaysNothingIsLeft()
        => Assert.Contains("nothing left to read", (await WriteAsync("en", "Attack on Titan", new FinishedItem(4, 30, 267440, null, null, null))).Full, StringComparison.Ordinal);

    /// <summary>R-001: without data there is a sentence, and no number.</summary>
    [Fact]
    public async Task NothingKnown_SaysSo()
    {
        _fake.Instead["api.mangabaka.org"] = () => new HttpResponseMessage(HttpStatusCode.NotFound);
        var text = await WriteAsync("en", "Solo Leveling", _soloLeveling2);
        Assert.Contains("The book it comes from: not available", text.Full, StringComparison.Ordinal);
        Assert.DoesNotContain(text.Full.Split('\n').Skip(1), l => l.Any(char.IsDigit));
    }

    [Fact]
    public async Task MangaUpdatesDown_UsesTheCopyOfMangaBaka()
    {
        _fake.Instead["api.mangaupdates.com"] = () => new HttpResponseMessage(HttpStatusCode.ServiceUnavailable);
        var text = await WriteAsync("en", "Solo Leveling", _soloLeveling2);
        Assert.Contains("From chapter 111", text.Full, StringComparison.Ordinal);
        Assert.EndsWith("Data: MangaBaka, AniList", text.Full, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("graphql.anilist.co")]
    [InlineData("raw.githubusercontent.com")]
    [InlineData("api.mangabaka.org")]
    public async Task SourceDown_IsAnErrorAndNotAnEmptyAnswer(string host)
    {
        _fake.Instead[host] = () => throw new HttpRequestException("no network");
        await Assert.ThrowsAsync<SourceException>(() => new StoryResolver(_fake.Create()).ResolveAsync(_soloLeveling2, default));
        _fake.Instead[host] = () => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("<html>maintenance</html>") };
        await Assert.ThrowsAsync<SourceException>(() => new StoryResolver(_fake.Create()).ResolveAsync(_soloLeveling2, default));
    }

    [Theory]
    [InlineData("status", "RELEASING", Outcome.JustAired)]
    [InlineData("status", "HIATUS", Outcome.NotOver)]
    [InlineData("isAdult", "true", Outcome.Adult)]
    public async Task NoMessage_WhenTheSeasonIsNotOverOrIsForAdults(string field, string value, Outcome outcome)
    {
        _fake.ChangeAnime = m => m[field] = value == "true" ? true : value;
        Assert.Equal((outcome, null), await new StoryResolver(_fake.Create()).ResolveAsync(_soloLeveling2, default));
    }

    [Fact]
    public async Task NoMessage_WhenThereIsNothingToRecognise()
    {
        var resolver = new StoryResolver(_fake.Create());
        Assert.Equal(Outcome.NotAnime, (await resolver.ResolveAsync(new FinishedItem(1, 10, 1, 1, null, null), default)).Outcome);
        Assert.Equal(Outcome.Unclear, (await resolver.ResolveAsync(new FinishedItem(1, 8, 81797, null, null, null), default)).Outcome);
        Assert.Equal(Outcome.NotOver, (await resolver.ResolveAsync(_soloLeveling2 with { LastEpisode = 9 }, default)).Outcome);
    }

    [Fact]
    public async Task AdultBook_IsLeftOut()
    {
        _fake.Instead["api.mangabaka.org"] = () =>
        {
            var answer = JsonNode.Parse(FakeSources.Fixture("books.json"))!["mangabaka"]!["105398"]!;
            answer["data"]!["series"]![0]!["content_rating"] = "erotica";
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(answer.ToJsonString()) };
        };
        Assert.Empty((await new StoryResolver(_fake.Create()).ResolveAsync(_soloLeveling2, default)).Story!.Books);
    }

    [Theory]
    [InlineData("6z1uqw7", 15180124327L)]
    [InlineData(null, null)]
    [InlineData("../x", null)]
    public void FromBase36_ReadsMangaUpdatesIds(string? text, long? id) => Assert.Equal(id, AnimeSources.FromBase36(text));

    private async Task<(string Full, string Short)> WriteAsync(string language, string title, FinishedItem item)
    {
        var (outcome, story) = await new StoryResolver(_fake.Create()).ResolveAsync(item, default);
        Assert.Equal(Outcome.Found, outcome);
        var message = new MessageWriter(new Localizer()).Write(language, title, item.Season, story!);
        var lines = message.Sections.SelectMany(s => s.Lines.Select(l => l.Text + l.Rest).Prepend("# " + s.Heading));
        return (string.Join('\n', lines.Prepend(message.Title).Append(message.Footer)), message.Brief);
    }
}

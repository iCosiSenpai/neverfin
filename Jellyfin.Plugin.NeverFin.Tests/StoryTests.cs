using System.Net;
using System.Text.Json.Nodes;
using Jellyfin.Plugin.NeverFin.Localization;
using Jellyfin.Plugin.NeverFin.Messages;
using Jellyfin.Plugin.NeverFin.Sources;
using Jellyfin.Plugin.NeverFin.Story;
using Microsoft.Extensions.Logging.Abstractions;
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

    /// <summary>The spin-off is of the first season, and nothing says so on the page of the third. What came before is not proposed.</summary>
    [Fact]
    public async Task LaterSeason_NamesTheSpinOffsOfTheOthers()
    {
        var text = await WriteAsync("en", "Attack on Titan", new FinishedItem(3, 22, 267440, null, null, null));
        Assert.Contains(
            """
            # Watch next
            Attack on Titan Final Season (sequel, series, 2020)
            Attack on Titan Final Season Part 2 (sequel, series, 2022)
            Attack on Titan Final Season THE FINAL CHAPTERS Special 1 (sequel, special, 2023)
            Attack on Titan: Junior High (spin-off, series, 2015)
            """,
            text.Full,
            StringComparison.Ordinal);
        Assert.Matches("and [0-9]+ more on AniList", text.Full);
        Assert.DoesNotContain("No Regrets", text.Full, StringComparison.Ordinal);
        Assert.DoesNotContain("Season 2", text.Full, StringComparison.Ordinal);
    }

    /// <summary>A prequel that came out later is something to watch; one that was there before is where the story comes from.</summary>
    [Fact]
    public async Task Prequel_IsNamedWhenItCameLater()
        => Assert.Contains("Attack on Titan: No Regrets (prequel, OVA, 2014)", (await WriteAsync("en", "Attack on Titan", new FinishedItem(1, 25, 267440, null, null, null))).Full, StringComparison.Ordinal);

    /// <summary>
    /// As on the pages of Black Butler and Dragon Ball: another version of what was finished goes on with seasons of its
    /// own, a film only tells a season again, and so does a series on television, which is a new version.
    /// </summary>
    [Fact]
    public async Task Story_GoesOnThroughAnotherVersion_WithoutTheFilmsThatRepeatIt()
    {
        static JsonObject Node(int id, string format = "TV") => new() { ["id"] = id, ["type"] = "ANIME", ["format"] = format, ["status"] = "FINISHED", ["source"] = "ORIGINAL", ["title"] = new JsonObject { ["english"] = "Part " + (id - 700000) }, ["startDate"] = new JsonObject { ["year"] = 2000 + (id % 10), ["month"] = 1, ["day"] = 1 } };
        void Add(JsonObject one, params (string Relation, JsonObject Node)[] edges)
        {
            one["relations"] = new JsonObject { ["edges"] = new JsonArray([.. edges.Select(e => new JsonObject { ["relationType"] = e.Relation, ["node"] = e.Node })]) };
            _fake.Extra.Add(one);
        }

        Add(Node(700001), ("SEQUEL", Node(700002)), ("SEQUEL", Node(700003)), ("SUMMARY", Node(700005, "MOVIE")), ("SUMMARY", Node(700006)));
        Add(Node(700002), ("PREQUEL", Node(700001)), ("ALTERNATIVE", Node(700003)), ("SPIN_OFF", Node(700006)));
        Add(Node(700003), ("PREQUEL", Node(700005, "MOVIE")), ("SEQUEL", Node(700004)));
        Add(Node(700004), ("PREQUEL", Node(700003)));
        Add(Node(700005, "MOVIE"), ("SEQUEL", Node(700003)));
        var resolver = new StoryResolver(_fake.Create(), TimeProvider.System, NullLogger<StoryResolver>.Instance);
        var story = (await resolver.MeetAsync(700002, default))!.Value.Story;
        Assert.Equal([(700004, "SEQUEL"), (700006, "SPIN_OFF"), (700003, "ALTERNATIVE")], story.Watch.Where(w => w.Relation != WatchStory.Itself).Select(w => (w.Anime.Id, w.Relation)));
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
        Assert.Contains("After volume 15, chapter 5", text.Full, StringComparison.Ordinal);
        Assert.DoesNotContain("hapter 6", text.Full, StringComparison.Ordinal);
    }

    /// <summary>
    /// TheTVDB has the Mugen Train arc as season 2, MangaUpdates counts it with the film: its "S2" is season 3 here.
    /// The order of release proves it, because AniList says that the arc tells a film again.
    /// </summary>
    [Fact]
    public async Task DemonSlayer_SeasonsCountedDifferently_AreCountedInOrder()
    {
        var text = await WriteAsync("en", "Demon Slayer", new FinishedItem(3, 11, 348545, null, null, null));
        Assert.Contains("From chapter 98", text.Full, StringComparison.Ordinal);
        Assert.StartsWith("The story goes on in the manga, from chapter 98.", text.Short, StringComparison.Ordinal);
    }

    /// <summary>R-001: what is not known is never announced, and the words of the source are not copied.</summary>
    [Fact]
    public async Task DemonSlayer_TheArcOfTheFilm_SaysSomethingTrue()
    {
        var text = await WriteAsync("en", "Demon Slayer", new FinishedItem(2, 7, 348545, null, null, null));
        Assert.DoesNotContain("Vol ", text.Full, StringComparison.Ordinal);
        Assert.DoesNotContain("available", text.Full, StringComparison.Ordinal);
        Assert.Contains("Read it from the start", text.Full, StringComparison.Ordinal);
        Assert.Equal("To read: Kimetsu no Yaiba (manga).", text.Short);
    }

    [Fact]
    public async Task Film_NothingButExtrasLeft()
    {
        var text = await WriteAsync("en", "A Silent Voice", new FinishedItem(null, 0, null, 378064, null, null));
        Assert.StartsWith("You finished A Silent Voice\n", text.Full, StringComparison.Ordinal);
        Assert.Contains("From chapter 58\nThe anime skips chapters 58-62. The anime shortens some parts", text.Full, StringComparison.Ordinal);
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

    /// <summary>The anime ends with the book. AniList counts 961 chapters there, and 110: another way of counting.</summary>
    [Theory]
    [InlineData("Tomo-chan", "8 Volumes (Complete)", "Vol 8, Chap 56", 953, 961)]
    [InlineData("Banana Fish", "19 Volumes (Complete)", "Vol 19, Chap 47", 0, 110)]
    [InlineData("the two sources agree, but count something else", "8 Volumes (Complete)", "Vol 8, Chap 56", 961, 961)]
    public void LastVolume_NeverInventsChaptersLeft(string title, string status, string end, int latest, int aniList)
    {
        var text = Write(title, status, end, latest, aniList);
        Assert.Contains("The anime reaches the last volume", text.Full, StringComparison.Ordinal);
        Assert.DoesNotContain("From chapter", text.Full, StringComparison.Ordinal);
        Assert.DoesNotContain(" left,", text.Full, StringComparison.Ordinal);
        Assert.Equal("The anime reaches the last volume of the manga.", text.Short);
    }

    [Theory]
    [InlineData("11 Volumes (Complete)", "Vol 11, Chap 44", 44, 44, "nothing left to read", "The anime covers the whole manga.")]
    [InlineData("16 Volumes (Complete)", "Vol 16, Chap 101", 101, 201, "nothing left to read", "The anime covers the whole manga.")] // Mob Psycho 100: AniList counts in another way
    [InlineData("8 Volumes (Complete)", "Vol 8, Chap 65", 65, 76, "nothing left to read", "The anime covers the whole manga.")] // You and I Are Polar Opposites
    [InlineData("5 Volumes (Complete)", "Vol 5", null, null, "nothing left to read", "The anime covers the whole manga.")]
    [InlineData("7 Volumes (Complete)", "Vol 7, Chap 57", 62, 64, "From chapter 58\n5 of 62 chapters left", "The story goes on in the manga, from chapter 58. 5 chapters left.")]
    [InlineData("20 Volumes (Complete)", "Vol 3, Chap 20", 1, 181, "From chapter 21\n20 volumes, complete", "The story goes on in the manga, from chapter 21.")]
    [InlineData("20 Volumes (Complete)", "Vol 3, Chap 200", 62, 62, "From chapter 201\n20 volumes, complete", "The story goes on in the manga, from chapter 201.")]
    public void ChaptersLeft_OnlyWhenCertain(string status, string end, int? latest, int? aniList, string expected, string brief)
    {
        var text = Write("X", status, end, latest, aniList);
        Assert.Contains(expected, text.Full, StringComparison.Ordinal);
        Assert.Equal(brief, text.Short);
    }

    /// <summary>The last volume is reached by the season and by something else together: whoever has seen only one is told about the other.</summary>
    [Fact]
    public void LastVolume_SharedWithSomethingElse_NamesIt()
    {
        var text = Write("Horimiya", "17 Volumes (Complete)", "Vol 17, Chap 127 (S1 + The Missing Pieces)", 127, null);
        const string Line = "Once you have seen “The Missing Pieces” too: there is nothing left to read";
        Assert.Contains(Line, text.Full, StringComparison.Ordinal);
        Assert.DoesNotContain("The anime", text.Full, StringComparison.Ordinal);
        Assert.Equal(Line + ".", text.Short);
    }

    [Fact]
    public async Task WholeStoryCovered_SaysNothingIsLeft()
        => Assert.Contains("nothing left to read", (await WriteAsync("en", "Attack on Titan", new FinishedItem(4, 30, 267440, null, null, null))).Full, StringComparison.Ordinal);

    /// <summary>R-001: when nobody else knows the book, AniList still has its title.</summary>
    [Fact]
    public async Task NothingKnown_SaysWhatHelps()
    {
        _fake.Instead["api.mangabaka.org"] = () => new HttpResponseMessage(HttpStatusCode.NotFound);
        var text = await WriteAsync("en", "Solo Leveling", _soloLeveling2);
        Assert.Contains("\nRead it from the start, so you miss nothing", text.Full, StringComparison.Ordinal);
        Assert.EndsWith("Data: AniList", text.Full, StringComparison.Ordinal);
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
        await Assert.ThrowsAsync<SourceException>(() => new StoryResolver(_fake.Create(), TimeProvider.System, NullLogger<StoryResolver>.Instance).ResolveAsync(_soloLeveling2, null, default));
        _fake.Instead[host] = () => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("<html>maintenance</html>") };
        await Assert.ThrowsAsync<SourceException>(() => new StoryResolver(_fake.Create(), TimeProvider.System, NullLogger<StoryResolver>.Instance).ResolveAsync(_soloLeveling2, null, default));
    }

    [Theory]
    [InlineData("status", "RELEASING", Outcome.JustAired)]
    [InlineData("status", "HIATUS", Outcome.NotOver)]
    [InlineData("isAdult", "true", Outcome.Adult)]
    public async Task NoMessage_WhenTheSeasonIsNotOverOrIsForAdults(string field, string value, Outcome outcome)
    {
        _fake.ChangeAnime = m => m[field] = value == "true" ? true : value;
        Assert.Equal((outcome, null), await new StoryResolver(_fake.Create(), TimeProvider.System, NullLogger<StoryResolver>.Instance).ResolveAsync(_soloLeveling2, null, default));
    }

    [Fact]
    public async Task NoMessage_WhenThereIsNothingToRecognise()
    {
        var resolver = new StoryResolver(_fake.Create(), TimeProvider.System, NullLogger<StoryResolver>.Instance);
        Assert.Equal(Outcome.NotAnime, (await resolver.ResolveAsync(new FinishedItem(1, 10, 1, 1, null, null), null, default)).Outcome);
        Assert.Equal(Outcome.Unclear, (await resolver.ResolveAsync(new FinishedItem(1, 8, 81797, null, null, null), null, default)).Outcome);
    }

    /// <summary>The season is over for everybody, but the library stops at episode 9: until 0.5.0 this was only "not over". R-053.</summary>
    [Fact]
    public async Task LibraryThatStopsBeforeTheEnd_IsIncomplete()
    {
        var (outcome, story) = await new StoryResolver(_fake.Create(), TimeProvider.System, NullLogger<StoryResolver>.Instance).ResolveAsync(_soloLeveling2 with { LastEpisode = 9 }, null, default);
        Assert.Equal((Outcome.Incomplete, new EpisodeRange(1, 13)), (outcome, story!.Episodes));
    }

    [Fact]
    public async Task PornographicBook_IsLeftOut() => Assert.Empty((await RatedAsync("pornographic")).Books);

    /// <summary>Berserk, Goblin Slayer and Domestic Girlfriend are "erotica" there: not for a child, but not pornography.</summary>
    [Fact]
    public async Task ViolentOrRacyBook_IsOnlyForWhoHasNoParentalControl() => Assert.False(Assert.Single((await RatedAsync("erotica")).Books).Book.IsForEveryone);

    private async Task<AnimeStory> RatedAsync(string rating)
    {
        _fake.Instead["api.mangabaka.org"] = () =>
        {
            var answer = JsonNode.Parse(FakeSources.Fixture("books.json"))!["mangabaka"]!["105398"]!;
            answer["data"]!["series"]![0]!["content_rating"] = rating;
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(answer.ToJsonString()) };
        };
        return (await new StoryResolver(_fake.Create(), TimeProvider.System, NullLogger<StoryResolver>.Instance).ResolveAsync(_soloLeveling2, null, default)).Story!;
    }

    [Theory]
    [InlineData("6z1uqw7", 15180124327L)]
    [InlineData(null, null)]
    [InlineData("../x", null)]
    public void FromBase36_ReadsMangaUpdatesIds(string? text, long? id) => Assert.Equal(id, AnimeSources.FromBase36(text));

    private static (string Full, string Short) Write(string title, string status, string end, int? latest, int? aniList)
    {
        var isComplete = BookLength.IsComplete(status, false);
        var book = new BookData("MangaUpdates", new Uri("https://www.mangaupdates.com"), title, "Manga", isComplete, status, latest, null, end, false, true, []);
        var place = new SeasonPlace(1, false, 1, 1, new HashSet<int> { 1 }, 1);
        var story = new AnimeStory(1, false, [new BookStory(1, book, SeasonEnd.Find(null, end, place), BookLength.Read(status, isComplete, latest, aniList))], []);
        return Texts(new MessageWriter(new Localizer()).Write("en", title, 1, story));
    }

    private static (string Full, string Short) Texts(Message message)
    {
        var lines = message.Sections.SelectMany(s => s.Lines.Select(l => l.Text + l.Rest).Prepend("# " + s.Heading));
        return (string.Join('\n', lines.Prepend(message.Title).Append(message.Footer)), message.Brief);
    }

    private async Task<(string Full, string Short)> WriteAsync(string language, string title, FinishedItem item)
    {
        var (outcome, story) = await new StoryResolver(_fake.Create(), TimeProvider.System, NullLogger<StoryResolver>.Instance).ResolveAsync(item, null, default);
        Assert.Equal(Outcome.Found, outcome);
        return Texts(new MessageWriter(new Localizer()).Write(language, title, item.Season, story!));
    }

    /// <summary>What nobody expected in the data of one series must not take the news of the others away.</summary>
    [Fact]
    public async Task Refresh_OneThatCannotBeRead_DoesNotStopTheOthers()
    {
        const int SoloLeveling = 176496;
        const int Titan = 16498;
        _fake.ChangeBook = (id, _) =>
        {
            if (id == "23393951235")
            {
                throw new FormatException("a strange number");
            }
        };
        var stories = await new StoryResolver(_fake.Create(), TimeProvider.System, NullLogger<StoryResolver>.Instance).RefreshAsync(new Dictionary<int, IReadOnlyList<int>> { [Titan] = [53390], [SoloLeveling] = [105398] }, default);
        Assert.Contains(SoloLeveling, stories.Keys);
        Assert.DoesNotContain(Titan, stories.Keys);
    }
}

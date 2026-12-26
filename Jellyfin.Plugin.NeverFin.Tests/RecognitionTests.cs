using System.Text.Json;
using Jellyfin.Plugin.NeverFin.Library;
using Jellyfin.Plugin.NeverFin.Sources;
using Jellyfin.Plugin.NeverFin.Story;
using MediaBrowser.Controller.Entities.TV;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Jellyfin.Plugin.NeverFin.Tests;

/// <summary>
/// Series without an ID. The answers of AniList are real, collected on 2026-12-26.
/// </summary>
public class RecognitionTests
{
    private static readonly JsonSerializerOptions _web = new(JsonSerializerDefaults.Web);

    private static readonly AniListMedia[] _all = JsonSerializer.Deserialize<AniListMedia[]>(
        File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", "names.json")), _web)!;

    [Theory]
    [InlineData("Uma Musume: Pretty Derby", null, 2018, 98514)]
    [InlineData("DanMachi", "Dungeon ni Deai wo Motomeru no wa Machigatteiru Darou ka", 2015, 20920)]
    [InlineData("DanMachi", null, 2015, 20920)] // only among the other names
    [InlineData("Gekkan Shoujo Nozaki-kun", null, 2014, 20668)]
    [InlineData("gekkan shoujo nozaki kun (2014)", null, null, 20668)]
    [InlineData("Our Dating Story: The Experienced You and The Inexperienced Me", null, 2023, 154459)]
    [InlineData("Journal with Witch", "Ikoku Nikki", 2026, 177385)]
    [InlineData("Dungeon ni Deai o Motomeru no wa Machigatteiru Darou ka", null, 2015, 20920)] // "wo" and "o"
    [InlineData("Danmachi II", null, 2019, 101167)]
    [InlineData("Uma Musume: Pretty Derby", null, 2009, null)] // the same title and another year: something else
    [InlineData("Uma Musume", null, 2018, null)] // only a part of the title
    [InlineData("Nozaki", null, 2014, null)]
    [InlineData("Breaking Bad", null, 2008, null)]
    [InlineData("Gekkan Shoujo Nozaki-kun", null, null, null)] // without a year it could also be a series with actors
    [InlineData("Journal with Witch", null, 2025, null)] // and so with another year
    public void Choose_OnlyTheVerySameTitleAndYear(string name, string? original, int? year, int? anime)
        => Assert.Equal(anime, new LibraryName(name, original, year, false).Choose(_all));

    /// <summary>When the library says that it is animation, a year that is missing or almost right is enough.</summary>
    [Theory]
    [InlineData("Gekkan Shoujo Nozaki-kun", null, 20668)]
    [InlineData("Journal with Witch", 2025, 177385)] // it came out there a year later, and nothing else fits
    [InlineData("Journal with Witch", 2023, null)]
    public void Choose_Animation_NeedsLess(string name, int? year, int? anime)
        => Assert.Equal(anime, new LibraryName(name, null, year, false) { IsAnimation = true }.Choose(_all));

    /// <summary>The old series and the new one: AniList puts the year in the title of the second.</summary>
    [Theory]
    [InlineData("Fruits Basket", 2001, 1)]
    [InlineData("Fruits Basket", 2019, 2)]
    [InlineData("Fruits Basket (2019)", null, 2)]
    [InlineData("Fruits Basket (2019)", 2019, 2)]
    [InlineData("Fruits Basket", null, null)]
    public void Choose_ARemake_IsAnotherAnime(string name, int? year, int? anime)
    {
        AniListMedia One(int id, string title, int from) => new() { Id = id, Format = "TV", Title = new AniListTitle(title, null, null), StartDate = new AniListDate(from, 4, 1) };
        Assert.Equal(anime, new LibraryName(name, null, year, false) { IsAnimation = true }.Choose([One(1, "Fruits Basket", 2001), One(2, "Fruits Basket (2019)", 2019)]));
    }

    [Fact]
    public void Choose_TwoThatFit_IsNotAGuess()
    {
        AniListMedia One(int id, string format = "TV") => new() { Id = id, Format = format, Title = new AniListTitle("Same", null, null), StartDate = new AniListDate(2020, 1, 1) };
        var name = new LibraryName("Same", null, 2020, false);
        Assert.Null(name.Choose([One(1), One(2)]));
        Assert.Equal(1, name.Choose([One(1), One(2, "SPECIAL"), One(3, "MOVIE")]));
        Assert.Equal(3, (name with { IsFilm = true }).Choose([One(1), One(3, "MOVIE")]));
    }

    [Theory]
    [InlineData("SPY×FAMILY", "Spy x Family")]
    [InlineData("Pokémon", "POKEMON")]
    [InlineData("Monthly Girls’ Nozaki-kun", "Monthly Girls' Nozaki kun")]
    public void Plain_IgnoresHowItIsWritten(string a, string b) => Assert.Equal(LibraryName.Plain(a), LibraryName.Plain(b));

    /// <summary>Without any ID the story is the same as with it, and later seasons are found through the first.</summary>
    [Fact]
    public async Task Resolve_WithoutIds_FindsTheSameStory()
    {
        var fake = new FakeSources();
        var resolver = new StoryResolver(fake.Create(), TimeProvider.System, NullLogger<StoryResolver>.Instance);
        var item = new FinishedItem(2, 13, null, null, null, null) { Name = new LibraryName("Solo Leveling", null, 2024, false) };
        var (outcome, story) = await resolver.ResolveAsync(item, null, default);
        Assert.Equal((Outcome.Found, 111), (outcome, story?.Books[0].End.NextChapter));

        Assert.Equal(Outcome.NotAnime, (await resolver.ResolveAsync(item with { Name = new LibraryName("Solo Levelling", null, 2024, false) }, null, default)).Outcome);
        Assert.Equal(Outcome.NotAnime, (await resolver.ResolveAsync(item with { Name = null }, null, default)).Outcome);
    }

    /// <summary>The titles of a library are nobody's business, unless there is no other way.</summary>
    [Theory]
    [InlineData(null, null, 2010, "", true)]
    [InlineData("Tvdb", "1", 2010, "Animation", false)]
    [InlineData("Tvdb", "1", 0, "Drama", false)]
    [InlineData("Tvdb", "1", 0, "Animazione", true)]
    [InlineData("AniDB", "1", 2010, "Anime", false)]
    [InlineData("another-provider", "x", 2010, "", true)]
    public void NameOf_IsKeptForWhatHasNoOtherWay(string? provider, string? id, int year, string genre, bool isLookedFor)
    {
        var series = new Series { Name = "A", ProductionYear = year == 0 ? DateTime.UtcNow.Year : year, Genres = [genre] };
        if (provider is not null)
        {
            series.ProviderIds[provider] = id!;
        }

        Assert.Equal(isLookedFor, JellyfinLibrary.NameOf(series) is not null);
    }

    /// <summary>The lists learn a new season some weeks later: AniList knows already what comes after the last one.</summary>
    [Fact]
    public void Next_FindsASeasonTheListsDoNotHave()
    {
        AniListMedia sequel = new() { Id = 2, Type = "ANIME", Format = "TV", Episodes = 12, Status = "FINISHED" };
        AniListMedia One(params AniListMedia[] after) => new() { Id = 1, Type = "ANIME", Format = "TV", Episodes = 12, Relations = new AniListRelations([.. after.Select(a => new AniListEdge("SEQUEL", a))]) };
        AnimeIds[] franchise = [new(1, "TV", 100, 1, 0, 200, 1)];
        AnimeIds? Next(FinishedItem item, AniListMedia first) => SeasonMapping.Next(franchise, new Dictionary<int, AniListMedia> { [1] = first }, item);

        Assert.Equal(new AnimeIds(2, "TV", 100, 2, 0, 200, 2), Next(new FinishedItem(2, 12, 100, null, null, null), One(sequel)));
        Assert.Null(Next(new FinishedItem(2, 11, 100, null, null, null), One(sequel))); // not all of it
        Assert.Null(Next(new FinishedItem(3, 12, 100, null, null, null), One(sequel))); // one is missing in between
        Assert.Null(Next(new FinishedItem(1, 12, 100, null, null, null), One(sequel)));
        Assert.Null(Next(new FinishedItem(2, 12, 100, null, null, null), One(sequel, sequel with { Id = 3 })));
    }

    [Fact]
    public async Task Look_AnswersAtOnce_AndLearnsInTheMeantime()
    {
        var fake = new FakeSources();
        fake.Extra.Add(JsonSerializer.SerializeToNode(_all.Single(m => m.Id == 177385), _web)!);
        using var recognition = new Recognition(fake.Create(), TimeProvider.System, NullLogger<Recognition>.Instance);
        LibraryName[] names = [new("Journal with Witch", null, 2026, false), new("My holidays", null, 2026, false)];
        Assert.Empty(recognition.Look(names));
        for (var i = 0; i < 200 && recognition.IsWorking; i++)
        {
            await Task.Delay(50);
        }

        var known = recognition.Look(names);
        Assert.Equal((177385, null), (known[names[0]], known[names[1]]));
        Assert.False(recognition.IsWorking);
    }

    /// <summary>Whoever turns the search off, or removes everything, must not see the rest of the queue go out.</summary>
    [Fact]
    public async Task Forget_StopsTheQueue()
    {
        var fake = new FakeSources();
        using var recognition = new Recognition(fake.Create(time: TimeProvider.System), TimeProvider.System, NullLogger<Recognition>.Instance);
        var names = Enumerable.Range(0, 50).Select(i => new LibraryName("My holidays " + i, null, 2026, false)).ToList();
        recognition.Look(names);
        for (var i = 0; i < 100 && fake.Asked.Count == 0; i++)
        {
            await Task.Delay(20);
        }

        await recognition.ForgetAsync();
        Assert.False(recognition.IsWorking);
        var asked = fake.Asked.Count;
        await Task.Delay(300);
        Assert.InRange(asked, 1, 5);
        Assert.Equal(asked, fake.Asked.Count);
    }

    /// <summary>A disk that is full is not a reason to fail for who turns the search off.</summary>
    [Fact]
    public async Task Forget_AfterAnErrorNobodyExpected_DoesNotFail()
    {
        var fake = new FakeSources();
        fake.Instead["graphql.anilist.co"] = () => throw new IOException("No space left on device");
        using var recognition = new Recognition(fake.Create(), TimeProvider.System, NullLogger<Recognition>.Instance);
        recognition.Look([new("One", null, 2026, false)]);
        await recognition.WaitAsync(TimeSpan.FromSeconds(5), default);
        Assert.True(recognition.IsPaused);
        await recognition.ForgetAsync();
        Assert.False(recognition.IsPaused);
    }

    /// <summary>The page asks how it is going every few seconds: AniList must not hear it each time.</summary>
    [Fact]
    public async Task Look_AniListDoesNotAnswer_WaitsBeforeAskingAgain()
    {
        var fake = new FakeSources();
        fake.Instead["graphql.anilist.co"] = () => new HttpResponseMessage(System.Net.HttpStatusCode.InternalServerError);
        using var recognition = new Recognition(fake.Create(), TimeProvider.System, NullLogger<Recognition>.Instance);
        for (var i = 0; i < 10; i++)
        {
            Assert.Empty(recognition.Look([new("One", null, 2026, false), new("Two", null, 2026, false)]));
            await recognition.WaitAsync(TimeSpan.FromSeconds(5), default);
        }

        Assert.True(recognition.IsPaused);
        Assert.Single(fake.Asked);
    }
}

using Jellyfin.Plugin.NeverFin.Api;
using Jellyfin.Plugin.NeverFin.Channels;
using Jellyfin.Plugin.NeverFin.Delivery;
using Jellyfin.Plugin.NeverFin.Library;
using Jellyfin.Plugin.NeverFin.Localization;
using Jellyfin.Plugin.NeverFin.Messages;
using Jellyfin.Plugin.NeverFin.Sources;
using Jellyfin.Plugin.NeverFin.Storage;
using Jellyfin.Plugin.NeverFin.Story;
using Jellyfin.Plugin.NeverFin.Web;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Jellyfin.Plugin.NeverFin.Tests;

/// <summary>R-016: what the admin says always wins, and never seems saved when it changes nothing.</summary>
public sealed class CorrectionTests : IDisposable
{
    private static readonly FinishedItem _mushoku = new(1, 23, 371310, null, null, null);

    private readonly FakeSources _fake = new();
    private readonly FakeLibrary _library = new();
    private readonly Store _store = new(Directory.CreateTempSubdirectory("neverfin").FullName, NullLogger.Instance);
    private readonly Guid _item = Guid.NewGuid();
    private readonly Courier _courier;
    private readonly SeasonNotes _notes;

    public CorrectionTests()
    {
        var folder = Directory.CreateTempSubdirectory("neverfin").FullName;
        var localizer = new Localizer();
        _courier = new Courier(
            _store, _library, new SourceClient(_fake, folder, TimeProvider.System, NullLogger.Instance), new StoryResolver(_fake.Create(), TimeProvider.System, NullLogger<StoryResolver>.Instance), new MessageWriter(localizer), Ai.None(_store), new ChannelList([]), new WebScreens(), localizer, () => "auto", TimeProvider.System, NullLogger<Courier>.Instance);
        _notes = new SeasonNotes(_library, new StoryResolver(_fake.Create(), TimeProvider.System, NullLogger<StoryResolver>.Instance), _store, new MessageWriter(localizer), localizer, () => false, () => "auto", TimeProvider.System, NullLogger<SeasonNotes>.Instance);
    }

    public void Dispose()
    {
        _courier.Dispose();
        _notes.Dispose();
    }

    /// <summary>Another season with a better number of episodes, a special, a library numbered in a row, a series without IDs.</summary>
    [Theory]
    [InlineData(3, 13, 305075, 103223)]
    [InlineData(4, 12, 102261, 21520)]
    [InlineData(2, 37, 267440, 20958)]
    [InlineData(1, 6, null, 179706)]
    public async Task Anime_IsTakenAsItIs(int season, int lastEpisode, int? tvdb, int anime)
    {
        var item = new FinishedItem(season, lastEpisode, tvdb, null, null, null);
        var (outcome, story) = await new StoryResolver(_fake.Create(), TimeProvider.System, NullLogger<StoryResolver>.Instance).ResolveAsync(item, new Correction(_item, "x", item, anime, null, null, null), default);
        Assert.Equal((Outcome.Found, anime), (outcome, story?.AniListId));
    }

    [Fact]
    public async Task Anime_StillAiring_IsNotAnnounced()
    {
        _fake.ChangeAnime = m => m["status"] = (int)m["id"]! == 103223 ? "RELEASING" : m["status"]!.GetValue<string>();
        var item = new FinishedItem(3, 12, 305075, null, null, null);
        Assert.Equal(Outcome.JustAired, (await new StoryResolver(_fake.Create(), TimeProvider.System, NullLogger<StoryResolver>.Instance).ResolveAsync(item, new Correction(_item, "x", item, 103223, null, null, null), default)).Outcome);
    }

    [Fact]
    public async Task Anime_ThatDoesNotExist_IsRefused()
    {
        _library.Items[_item] = _mushoku;
        Assert.Equal("anilist", await SaveAsync(new CorrectionDto("999999999", null, null, null)));
        Assert.Empty(_store.Read(s => s.Corrections.ToList()));
    }

    [Fact]
    public async Task Numbers_AreAboutTheChosenBook()
    {
        _library.Items[_item] = _mushoku;
        var books = (await PreviewAsync()).Books;
        Assert.Equal([true, false], books.Select(b => b.IsNovel));

        // A chapter alone says nothing about a novel, and would change nothing.
        Assert.Equal("novel", await SaveAsync(new CorrectionDto(null, null, 60, null, books[0].Id)));
        Assert.False((await PreviewAsync()).IsCorrected);

        Assert.Null(await SaveAsync(new CorrectionDto(null, null, 60, 12, books[1].Id)));
        var text = Text(await PreviewAsync());
        Assert.Contains("From volume 7", text, StringComparison.Ordinal);
        Assert.Contains("From chapter 61", text, StringComparison.Ordinal);

        Assert.Null(await SaveAsync(new CorrectionDto(null, null, null, 9, books[0].Id)));
        text = Text(await PreviewAsync());
        Assert.Contains("From volume 10", text, StringComparison.Ordinal);
        Assert.Contains("From chapter 52", text, StringComparison.Ordinal);

        Assert.Null(await SaveAsync(new CorrectionDto(null, null, null, null)));
        Assert.Empty(_store.Read(s => s.Corrections.ToList()));
    }

    /// <summary>What is waiting for the evening or for Sunday is corrected too, also when the admin changes their mind.</summary>
    [Fact]
    public async Task Correction_ReachesTheMessagesThatAreWaiting()
    {
        _library.Items[_item] = _mushoku;
        var story = (await new StoryResolver(_fake.Create(), TimeProvider.System, NullLogger<StoryResolver>.Instance).ResolveAsync(_mushoku, null, default)).Story!;
        _store.Change(s => s.Outbox.Add(new OutgoingMessage(Guid.NewGuid(), Guid.NewGuid(), "k", "x", default, 0, default) { Story = new ToldStory("x", 1, story, _item) }));
        SeasonEnd End() => _store.Read(s => s.Outbox[0].Story!.Story.Books[1].End);
        var before = End();
        Assert.Null(await SaveAsync(new CorrectionDto(null, null, null, 12, story.Books[1].AniListId)));
        Assert.NotEqual(before, End());
        Assert.Null(await SaveAsync(new CorrectionDto(null, null, null, null)));
        Assert.Equal(before, End());
    }

    [Fact]
    public async Task Numbers_WithoutABook_AreExplained()
    {
        _library.Items[_item] = new FinishedItem(1, 13, 414057, null, 143270, null);
        Assert.Equal("nobook", await SaveAsync(new CorrectionDto(null, null, 60, null)));
    }

    /// <summary>A number cannot help when nobody knows which anime it is about: it would look saved and do nothing.</summary>
    [Fact]
    public async Task Numbers_WithoutTheAnime_AreRefused()
    {
        _library.Items[_item] = new FinishedItem(7, 8, 389597, null, null, null);
        Assert.Equal("unclear", (await PreviewAsync()).Problem);
        var answer = (await Controller().Save(_item, new CorrectionDto(null, null, 60, null), default)).Value!;
        Assert.Equal(("needsanime", "Anime"), (answer.Problem, answer.Field));
        Assert.Empty(_store.Read(s => s.Corrections.ToList()));
    }

    /// <summary>Solo Leveling is complete and ends long before chapter 900.</summary>
    [Fact]
    public async Task Numbers_PastTheEnd_AreRefused()
    {
        _library.Items[_item] = new FinishedItem(2, 13, 389597, null, null, null);
        var book = Assert.Single((await PreviewAsync()).Books);
        Assert.Equal(110, book.Chapter); // what the page shows next to the fields
        var answer = (await Controller().Save(_item, new CorrectionDto(null, null, 900, null), default)).Value!;
        Assert.Equal(("pasttheend", "Chapter"), (answer.Problem, answer.Field));
        answer = (await Controller().Save(_item, new CorrectionDto(null, null, 120, 90), default)).Value!;
        Assert.Equal(("pasttheend", "Volume"), (answer.Problem, answer.Field));
        Assert.Null(await SaveAsync(new CorrectionDto(null, null, 120, null)));
        Assert.Equal(120, Assert.Single((await PreviewAsync()).Books).Chapter);
    }

    /// <summary>Without the last episodes there is no book yet to check the numbers with: they are for when the end comes.</summary>
    [Fact]
    public async Task Numbers_BeforeTheEndIsInTheLibrary_AreKept()
    {
        _library.Items[_item] = new FinishedItem(2, 8, 389597, null, null, null);
        Assert.Null(await SaveAsync(new CorrectionDto(null, "https://anilist.co/manga/105398", 109, null)));
        _library.Items[_item] = new FinishedItem(2, 13, 389597, null, null, null);
        Assert.Equal(109, Assert.Single((await PreviewAsync()).Books).Chapter);
    }

    /// <summary>The page explains how to take the doubt away: naming the anime.</summary>
    [Fact]
    public async Task Doubt_GoesAway_WhenTheAnimeIsNamed()
    {
        _library.Items[_item] = new FinishedItem(2, 12, 389597, null, null, null);
        var preview = await PreviewAsync();
        Assert.True(preview.IsDoubtful);
        Assert.StartsWith("To be confirmed, you may be missing the ending. The story goes on in the manhwa, from chapter 111.", preview.Message!.Brief, StringComparison.Ordinal);
        Assert.Null(await SaveAsync(new CorrectionDto(preview.Anime, null, null, null)));
        preview = await PreviewAsync();
        Assert.False(preview.IsDoubtful);
        Assert.StartsWith("The story goes on", preview.Message!.Brief, StringComparison.Ordinal);
    }

    [Fact]
    public void IsAbout_TheSameSeason_HoweverItIsNamed()
    {
        var onlyTmdb = Of(new FinishedItem(1, 12, null, 65942, null, null));
        Assert.True(onlyTmdb.IsAbout(Media(new FinishedItem(1, 25, 305089, 65942, null, null))));
        Assert.False(onlyTmdb.IsAbout(Media(new FinishedItem(2, 25, 305089, 65942, null, null))));
        Assert.False(onlyTmdb.IsAbout(Media(new FinishedItem(1, 25, 305089, null, null, null))));

        // Two series in the library, one on TheTVDB: the ID of AniList tells them apart.
        var second = Of(new FinishedItem(1, 12, 267440, null, 20958, null));
        Assert.False(second.IsAbout(Media(new FinishedItem(1, 25, 267440, null, 16498, null))));
        Assert.True(second.IsAbout(Media(new FinishedItem(1, 12, 267440, null, 20958, null))));

        // Without any ID only the item itself is left.
        var nothing = new FinishedItem(1, 12, null, null, null, null);
        Assert.False(Of(nothing).IsAbout(Media(nothing)));
        Assert.True(Of(nothing).IsAbout(new LibraryMedia(_item, "x", true, nothing, [])));
    }

    /// <summary>The admin finds again what they corrected, also when Jellyfin gave it a new ID or it is gone.</summary>
    [Fact]
    public async Task Corrections_AreListed_AndCanBeTakenAway()
    {
        _library.Items[_item] = _mushoku;
        Assert.Null(await SaveAsync(new CorrectionDto(null, null, null, 7)));
        CorrectedDto Only() => Assert.Single(((IEnumerable<CorrectedDto>)((ObjectResult)Controller().GetAll().Result!).Value!).ToList());
        Assert.Equal(new CorrectedDto(_item, _item, "Solo Leveling", 1), Only());

        var again = Guid.NewGuid();
        _library.Items.Remove(_item);
        _library.Items[again] = _mushoku;
        _library.Found = [new LibraryEntry(Guid.NewGuid(), "Solo Leveling", 1, null), new LibraryEntry(again, "Solo Leveling", 1, null)];
        Assert.Equal(new CorrectedDto(again, _item, "Solo Leveling", 1), Only());

        _library.Items.Clear();
        Assert.Null(Only().Id);
        Assert.IsType<NotFoundResult>((await Controller().Save(_item, new CorrectionDto(null, null, 5, null), default)).Result);
        Assert.Null(await SaveAsync(new CorrectionDto(null, null, null, null)));
        Assert.Empty(_store.Read(s => s.Corrections.ToList()));
        Assert.IsType<NotFoundResult>((await Controller().Save(_item, new CorrectionDto(null, null, null, null), default)).Result);
    }

    private static LibraryMedia Media(FinishedItem item) => new(Guid.NewGuid(), "x", true, item, []);

    private static string Text(PreviewDto preview) => string.Join('\n', preview.Message!.Sections.SelectMany(s => s.Lines).Select(l => l.Text + l.Rest));

    private Correction Of(FinishedItem item) => new(_item, "x", item, null, null, 1, null);

    private CorrectionsController Controller() => new(_store, _library, new StoryResolver(_fake.Create(), TimeProvider.System, NullLogger<StoryResolver>.Instance), new MessageWriter(new Localizer()), new Localizer(), _courier, _notes, NullLogger<CorrectionsController>.Instance);

    private async Task<string?> SaveAsync(CorrectionDto correction) => (await Controller().Save(_item, correction, default)).Value!.Problem;

    private async Task<PreviewDto> PreviewAsync() => (await Controller().Get(_item, "en", default)).Value!;
}

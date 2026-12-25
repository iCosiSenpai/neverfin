using System.Security.Claims;
using System.Text.Json.Nodes;
using Jellyfin.Data.Enums;
using Jellyfin.Plugin.NeverFin.Api;
using Jellyfin.Plugin.NeverFin.Localization;
using Jellyfin.Plugin.NeverFin.Messages;
using Jellyfin.Plugin.NeverFin.Sources;
using Jellyfin.Plugin.NeverFin.Storage;
using Jellyfin.Plugin.NeverFin.Story;
using Jellyfin.Plugin.NeverFin.Web;
using MediaBrowser.Model.Dto;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Controllers;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Jellyfin.Plugin.NeverFin.Tests;

/// <summary>R-027: a line in the description of a season that never gets into Jellyfin's database.</summary>
public sealed class SeasonNotesTests : IDisposable
{
    private const string Line = "NeverFin: After this season the story goes on in the manhwa, from chapter 111.";

    private static readonly Guid _anna = Guid.NewGuid();
    private static readonly Guid _bimbo = Guid.NewGuid();
    private static readonly Guid _season = Guid.NewGuid();

    private readonly FakeSources _sources = new();
    private readonly FakeLibrary _library = new() { People = { [_anna] = false, [_bimbo] = true }, Items = { [_season] = new(2, 13, 389597, null, null, null) } };
    private readonly TestClock _clock = new();
    private readonly Store _store = new(Directory.CreateTempSubdirectory("neverfin").FullName, NullLogger.Instance);
    private readonly SeasonNotes _notes;
    private bool _isOn = true;

    public SeasonNotesTests()
        => _notes = Create(_library);

    public void Dispose() => _notes.Dispose();

    [Fact]
    public async Task Line_ComesAfterTheFirstTime_InTheLanguageOfTheReader()
    {
        Assert.Null(_notes.Find(_anna, _season, [])); // the page is not kept waiting
        Assert.Equal(Line, await FindAsync());
        Assert.Equal("NeverFin: Dopo questa stagione la storia continua nel libro (manhwa), dal capitolo 111.", _notes.Find(_anna, _season, ["it-IT", "en"]));

        // What a person chose for their messages counts more than their browser.
        _store.Change(s => s.People[_anna] = new Preferences { Language = "en" });
        Assert.Equal(Line, _notes.Find(_anna, _season, ["it-IT"]));
        Assert.Null(_notes.Find(Guid.NewGuid(), _season, []));

        _isOn = false;
        Assert.Null(_notes.Find(_anna, _season, []));
    }

    [Fact]
    public async Task ParentalControl_HidesWhatIsNotForEveryone()
    {
        await FindAsync();
        Assert.NotNull(_notes.Find(_bimbo, _season, []));

        var books = JsonNode.Parse(FakeSources.Fixture("books.json"))!["mangabaka"]!["105398"]!;
        books["data"]!["series"]![0]!["content_rating"] = "suggestive";
        _sources.Instead["api.mangabaka.org"] = () => new HttpResponseMessage(System.Net.HttpStatusCode.OK) { Content = new StringContent(books.ToJsonString()) };
        using var notes = Create(new FakeLibrary { People = { [_anna] = false, [_bimbo] = true }, Items = { [_season] = _library.Items[_season] } });
        await WaitAsync(() => notes.Find(_anna, _season, []) is not null);
        Assert.Null(notes.Find(_bimbo, _season, []));
    }

    [Fact]
    public async Task NotSureThatItIsTheEnd_SaysNothing()
    {
        _library.Items[_season] = _library.Items[_season] with { LastEpisode = 12 };
        _notes.Find(_anna, _season, []);
        await WaitAsync(() => _sources.Asked.ToList().Exists(a => a.Contains("mangaupdates", StringComparison.Ordinal)));
        await Task.Delay(100);
        Assert.Null(_notes.Find(_anna, _season, []));
    }

    [Fact]
    public async Task Correction_ChangesTheLine()
    {
        await FindAsync();
        var media = _library.Read(_season)!;
        _store.Change(s => s.Corrections.Add(new Correction(_season, media.Title, media.Finished, null, null, 120, null)));
        _notes.Forget();
        Assert.Equal(Line.Replace("111", "121", StringComparison.Ordinal), await FindAsync());
    }

    /// <summary>Whoever opens every season in a row does not leave the sources an endless queue.</summary>
    [Fact]
    public async Task LongQueue_TakesNoMore_UntilItIsShorter()
    {
        using var gate = new ManualResetEventSlim();
        using var isBusy = new ManualResetEventSlim();
        _sources.ChangeAnime = _ =>
        {
            isBusy.Set();
            gate.Wait();
        };
        var ids = Enumerable.Range(0, 100).Select(_ => Guid.NewGuid()).ToList();
        _library.Items[ids[0]] = _library.Items[ids[^1]] = _library.Items[_season];
        _notes.Find(_anna, ids[0], []);
        await WaitAsync(() => isBusy.IsSet); // from here on nobody else gets through until the gate opens
        ids.ForEach(id => _notes.Find(_anna, id, []));
        _notes.Find(_anna, _season, []);

        gate.Set();
        await WaitAsync(() => _notes.Find(_anna, ids[^1], []) is not null);
        await Task.Delay(50);
        Assert.Null(_notes.Find(_anna, _season, [])); // it was not in the queue: only now it is
        Assert.Equal(Line, await FindAsync());
    }

    /// <summary>Whoever goes through the library while a site is down must not make it worse.</summary>
    [Fact]
    public async Task SourcesDown_AskedAgainLater()
    {
        _sources.Instead["graphql.anilist.co"] = () => new HttpResponseMessage(System.Net.HttpStatusCode.InternalServerError);
        _notes.Find(_anna, _season, []);
        await WaitAsync(() => Asked() == 1);
        _notes.Find(_anna, _season, []);
        await Task.Delay(50);
        Assert.Equal(1, Asked());

        _sources.Instead.Clear();
        _clock.Now += TimeSpan.FromMinutes(16);
        Assert.Equal(Line, await FindAsync());

        int Asked()
        {
            lock (_sources.Asked)
            {
                return _sources.Asked.Count(a => a.Contains("anilist", StringComparison.Ordinal));
            }
        }
    }

    [Theory]
    [InlineData(null, Line)]
    [InlineData("", Line)]
    [InlineData("Jinwoo gets stronger.", "Jinwoo gets stronger.\n\n" + Line)]
    [InlineData("Jinwoo gets stronger.\n", "Jinwoo gets stronger.\n\n\n" + Line)]
    public void Line_GoesAwayAsItCame(string? overview, string shown)
    {
        Assert.Equal(shown, SeasonNotes.Add(overview, Line));
        Assert.Equal(overview ?? string.Empty, _notes.Remove(shown));
    }

    /// <summary>Some apps change the ends of the lines, and people write around it.</summary>
    [Theory]
    [InlineData("One.\r\n\r\n" + Line, "One.")]
    [InlineData("One.\n" + Line, "One.")]
    [InlineData("One.\n\n" + Line + "\n\nTwo.", "One.\n\nTwo.")]
    [InlineData("One.\n\n" + Line + " A note of mine: see chapter 4.", "One. A note of mine: see chapter 4.")]
    [InlineData(Line + "\n\nTwo.", "Two.")]
    [InlineData("One. " + Line, "One.")]
    [InlineData("One.\n\nNeverFin: Dopo questa stagione la storia continua nel libro (light novel), dal volume 9. Nota.", "One. Nota.")]
    [InlineData("One.\n\nNeverFin: a line I wrote myself.", "One.\n\nNeverFin: a line I wrote myself.")]
    [InlineData("I read about it in NeverFin: a plugin.", "I read about it in NeverFin: a plugin.")]
    [InlineData(null, null)]
    public void Line_IsRecognised(string? sent, string? saved) => Assert.Equal(saved, _notes.Remove(sent));

    [Fact]
    public async Task Filter_AddsTheLine_OnlyToTheSeasonThatIsOpen()
    {
        await FindAsync();
        Assert.Equal("Old.\n\n" + Line, await OpenAsync("GetItem", Season(), null));
        Assert.Equal("Old.\n\n" + Line, await OpenAsync("GetItemLegacy", Season(), _anna));

        Assert.Equal("Old.", await OpenAsync("GetItem", Season(), Guid.NewGuid())); // somebody who is not there
        Assert.Equal("Old.", await OpenAsync("GetItem", Season(), null, Guid.Empty)); // an API key
        Assert.Equal("Old.", await OpenAsync("GetIntros", Season(), null));
        Assert.Equal("Old.", await OpenAsync("GetItem", new BaseItemDto { Id = _season, Type = BaseItemKind.Series, IndexNumber = 1, Overview = "Old." }, null));

        _library.Items.Clear();
        _library.People.Clear();
        Assert.Equal("Old.", await OpenAsync("GetItem", Season(), null));

        static BaseItemDto Season() => new() { Id = _season, Type = BaseItemKind.Season, IndexNumber = 2, Overview = "Old." };
    }

    /// <summary>The point where the metadata could be spoiled: an admin opens a season, changes something else and saves.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)] // turned off while the page was open
    public async Task Filter_NothingOfOursIsSaved(bool isOn)
    {
        _isOn = isOn;
        var sent = new BaseItemDto { Id = _season, Name = "Season 2", Overview = "New.\n\n" + Line };
        string? saved = null;
        await RunAsync("ItemUpdate", "UpdateItem", new() { ["itemId"] = _season, ["request"] = sent }, _anna, () =>
        {
            saved = sent.Overview;
            return new NoContentResult();
        }, _notes);
        Assert.Equal("New.", saved);
    }

    private SeasonNotes Create(FakeLibrary library)
        => new(library, new StoryResolver(_sources.Create(), _clock, NullLogger<StoryResolver>.Instance), _store, new MessageWriter(new Localizer()), new Localizer(), () => _isOn, () => "auto", _clock, NullLogger<SeasonNotes>.Instance);

    private static async Task<IActionResult?> RunAsync(string controller, string action, Dictionary<string, object?> arguments, Guid reader, Func<IActionResult> answer, SeasonNotes? notes = null)
    {
        var http = new DefaultHttpContext { User = new ClaimsPrincipal(new ClaimsIdentity([new Claim(MeController.UserClaim, reader.ToString("N"))])) };
        var context = new ActionContext(http, new RouteData(), new ControllerActionDescriptor { ControllerName = controller, ActionName = action });
        ActionExecutedContext? done = null;
        await new SeasonNotesFilter(notes!, NullLogger<SeasonNotesFilter>.Instance).OnActionExecutionAsync(
            new ActionExecutingContext(context, [], arguments, new object()),
            () => Task.FromResult(done = new ActionExecutedContext(context, [], new object()) { Result = answer() }));
        return done!.Result;
    }

    private async Task<string?> OpenAsync(string action, BaseItemDto item, Guid? asked, Guid? reader = null)
        => ((BaseItemDto)((ObjectResult)(await RunAsync("UserLibrary", action, new() { ["userId"] = asked, ["itemId"] = item.Id }, reader ?? _anna, () => new ObjectResult(item), _notes))!).Value!).Overview;

    private async Task<string?> FindAsync()
    {
        string? line = null;
        await WaitAsync(() => (line = _notes.Find(_anna, _season, [])) is not null);
        return line;
    }

    private static async Task WaitAsync(Func<bool> isDone)
    {
        for (var i = 0; i < 500 && !isDone(); i++)
        {
            await Task.Delay(10);
        }

        Assert.True(isDone());
    }
}

using System.Globalization;
using System.Net;
using Jellyfin.Plugin.NeverFin.Channels;
using Jellyfin.Plugin.NeverFin.Delivery;
using Jellyfin.Plugin.NeverFin.Library;
using Jellyfin.Plugin.NeverFin.Localization;
using Jellyfin.Plugin.NeverFin.Messages;
using Jellyfin.Plugin.NeverFin.Sources;
using Jellyfin.Plugin.NeverFin.Storage;
using Jellyfin.Plugin.NeverFin.Story;
using Jellyfin.Plugin.NeverFin.Telegram;
using Jellyfin.Plugin.NeverFin.Watching;
using Jellyfin.Plugin.NeverFin.Web;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Jellyfin.Plugin.NeverFin.Tests;

public sealed class CourierTests : IAsyncLifetime
{
    private static readonly Guid _anna = Guid.NewGuid();
    private static readonly Guid _bimbo = Guid.NewGuid();
    private static readonly Guid _lastEpisode = Guid.NewGuid();
    private static readonly FinishedItem _season = new(2, 13, 389597, null, null, null);

    private readonly string _folder = Directory.CreateTempSubdirectory("neverfin").FullName;
    private readonly FakeTelegram _telegram = new();
    private readonly FakeWeb _ntfy = new();
    private readonly FakeSources _sources = new();
    private readonly FakeLibrary _library = new() { People = { [_anna] = false, [_bimbo] = true }, Items = { [_lastEpisode] = _season } };
    private readonly TestClock _clock = new();
    private readonly WebScreens _screens = new();
    private Store _store;
    private Courier _courier;

    public CourierTests()
    {
        (_store, _courier) = Start();
        _store.SetSettings("telegram", _telegram.Settings);
        Link(_anna, 42, "it");
    }

    public Task InitializeAsync() => Task.CompletedTask;

    public async Task DisposeAsync()
    {
        _courier.Dispose();
        await _telegram.DisposeAsync();
    }

    [Fact]
    public async Task FinishedSeason_ReachesThePhoneAndTheScreen_Once()
    {
        _courier.Finished(_anna, _lastEpisode, "tv");
        await _courier.WorkAsync(default);
        var (chat, text) = Assert.Single(_telegram.Sent);
        Assert.Equal(42, chat);
        Assert.StartsWith("<b>Hai finito Solo Leveling, stagione 2</b>", text, StringComparison.Ordinal);
        Assert.Contains("Dal capitolo 111", text, StringComparison.Ordinal);
        Assert.Equal(("tv", "You finished Solo Leveling, season 2", "The story goes on in the manhwa, from chapter 111. 90 chapters left."), Assert.Single(_library.Shown));

        // Watching it again, even after a restart.
        Restart();
        _courier.Finished(_anna, _lastEpisode, "tv");
        await _courier.WorkAsync(default);
        Assert.Single(_telegram.Sent);
        Assert.Single(_library.Shown);
        Assert.Empty(_store.Read(s => s.Finished.ToList()));
    }

    /// <summary>After a restart, or when the sources come back, several stories are ready one after the other: one message.</summary>
    [Fact]
    public async Task StoriesOfTheSamePerson_WaitForEachOther()
    {
        var story = (await new StoryResolver(_sources.Create(), _clock, NullLogger<StoryResolver>.Instance).ResolveAsync(_season, null, default)).Story!;
        _store.Change(s => s.Outbox.Add(new OutgoingMessage(Guid.NewGuid(), _anna, "first", "Solo Leveling S2", _clock.Now, 0, _clock.Now, "telegram") { Story = new ToldStory("Solo Leveling", 2, story, _lastEpisode) }));
        var other = Guid.NewGuid();
        _library.Items[other] = new FinishedItem(1, 25, 267440, null, null, null);
        _courier.Finished(_anna, other, null);
        await _courier.SendDueAsync(default); // the second story is still being looked for
        Assert.Empty(_telegram.Sent);

        await _courier.WorkAsync(default);
        Assert.Contains("2 novità per te", Assert.Single(_telegram.Sent).Text, StringComparison.Ordinal);
    }

    /// <summary>A season that cannot be read must not hold back for ever what is ready for the same person.</summary>
    [Fact]
    public async Task SeasonThatCannotBeRead_DoesNotHoldBackTheOthers()
    {
        var broken = Guid.NewGuid();
        _library.Broken = broken;
        _courier.Finished(_anna, broken, null);
        _courier.Finished(_anna, _lastEpisode, null);
        await _courier.WorkAsync(default);
        Assert.Single(_telegram.Sent);
        Assert.Equal(1, Assert.Single(_store.Read(s => s.Finished.ToList())).Attempts); // tried again later, and one day given up
    }

    /// <summary>The page that played the episode gets everything, with the buttons, and no second line on top of it.</summary>
    [Fact]
    public async Task InTheBrowser_TheWholeMessage_InsteadOfTheLine()
    {
        _library.Screen = new Screen("browser", true);
        var page = _screens.WaitAsync(_anna, "browser", "it-IT", TimeSpan.FromSeconds(30), default);
        _courier.Finished(_anna, _lastEpisode, "web");
        await _courier.WorkAsync(default);
        var (language, message) = (await page)!;
        Assert.Equal(("it", "Hai finito Solo Leveling, stagione 2"), (language, message.Title)); // the language of the page, not of the server
        Assert.Contains(message.Sections.SelectMany(s => s.Lines), l => l.Text.Contains("capitolo 111", StringComparison.Ordinal));
        Assert.Equal(["follow", "read", "skip"], Assert.Single(message.Buttons).Select(b => b.Mark));
        Assert.Empty(_library.Shown);
        Assert.Single(_telegram.Sent); // the phone hears about it all the same
        Assert.Single(_store.Read(s => s.Activity.Where(a => a.Kind == "popup").ToList()));

        // The buttons work: the series is already among theirs.
        Assert.NotNull(_store.Press(_anna, message.Buttons[0][0].Anime, "follow", true));
    }

    /// <summary>An old page, or an app, does not come: it gets the line.</summary>
    [Theory]
    [InlineData(true, false)] // there is no script
    [InlineData(false, true)] // there is, but this is not a browser
    public async Task WithoutThePage_TheLine(bool isBrowser, bool isInstalled)
    {
        _library.Screen = new Screen("device", isBrowser);
        _screens.IsInstalled = isInstalled;
        var watch = System.Diagnostics.Stopwatch.StartNew();
        _courier.Finished(_anna, _lastEpisode, "tv");
        await _courier.WorkAsync(default);
        Assert.Single(_library.Shown);
        Assert.InRange(watch.Elapsed.TotalSeconds, 0, 3.5); // nobody is waited for
    }

    [Fact]
    public async Task TelegramDown_SendsLater_EvenAfterARestart()
    {
        _telegram.Error = (502, "Bad Gateway", null);
        _courier.Finished(_anna, _lastEpisode, null);
        await _courier.WorkAsync(default);
        await _courier.WorkAsync(default); // too early: nothing is tried
        Assert.Equal(1, Assert.Single(_store.Read(s => s.Outbox.ToList())).Attempts);

        Restart();
        _telegram.Error = null;
        _clock.Now += TimeSpan.FromMinutes(1);
        await _courier.WorkAsync(default);
        Assert.Single(_telegram.Sent);
        Assert.Equal(["sent", "waiting"], _store.Read(s => s.Activity.Select(a => a.Kind).ToList()));
    }

    [Fact]
    public async Task NoInternet_KeepsTheSeason_AndGivesUpAfterThreeDays()
    {
        _sources.Instead["graphql.anilist.co"] = () => throw new HttpRequestException("no network");
        _courier.Finished(_anna, _lastEpisode, "tv");
        await _courier.WorkAsync(default);
        Restart();
        Assert.Single(_store.Read(s => s.Finished.ToList()));

        for (var hour = 0; hour < 80; hour++)
        {
            _clock.Now += TimeSpan.FromHours(1);
            await _courier.WorkAsync(default);
        }

        Assert.Empty(_store.Read(s => s.Finished.ToList()));
        Assert.Equal([("failed", "sources"), ("waiting", "sources")], _store.Read(s => s.Activity.Select(a => (a.Kind, a.Reason!)).ToList()));
        Assert.Empty(_telegram.Sent);
    }

    [Fact]
    public async Task InternetBack_SendsTheMessage_ButNoPopupHoursLater()
    {
        _sources.Instead["api.mangabaka.org"] = () => throw new HttpRequestException("no network");
        _courier.Finished(_anna, _lastEpisode, "tv");
        await _courier.WorkAsync(default);
        _sources.Instead.Clear();
        _clock.Now += TimeSpan.FromHours(2);
        await _courier.WorkAsync(default);
        Assert.Single(_telegram.Sent);
        Assert.Empty(_library.Shown);
    }

    [Fact]
    public async Task BlockedBot_IsReportedAndNotTriedForever()
    {
        _telegram.Error = (403, "Forbidden: bot was blocked by the user", null);
        _courier.Finished(_anna, _lastEpisode, null);
        await _courier.WorkAsync(default);
        Assert.Empty(_store.Read(s => s.Outbox.ToList()));
        Assert.Equal(("failed", "blocked"), _store.Read(s => (s.Activity[0].Kind, s.Activity[0].Reason)));
    }

    /// <summary>Apprise says "not all of them": who did receive the message must not receive it seventeen times.</summary>
    [Fact]
    public async Task RefusedBehindApprise_IsTriedOnlyAFewTimes()
    {
        _store.Change(s => s.Connections.Clear());
        _store.SetSettings("apprise", new ChannelSettings { Values = { ["server"] = "http://apprise:8000" } });
        _store.Change(s => s.Connect(new Connection(_anna, "apprise", "tgram://TEST-ONLY/1/2", "tgram", "it", _clock.Now)));
        _ntfy.Answer = () => FakeWeb.Text(System.Net.HttpStatusCode.FailedDependency, "{}");
        _courier.Finished(_anna, _lastEpisode, null);
        for (var hour = 0; hour < 80; hour++)
        {
            await _courier.WorkAsync(default);
            _clock.Now += TimeSpan.FromHours(1);
        }

        Assert.Equal(3, _ntfy.Requests.Count);
        Assert.Equal(("failed", "refused"), _store.Read(s => (s.Activity[0].Kind, s.Activity[0].Reason)));
    }

    [Fact]
    public async Task NoLinkedChat_IsNotCountedAsTold()
    {
        _store.Change(s => s.Connections.Clear());
        _courier.Finished(_anna, _lastEpisode, null);
        await _courier.WorkAsync(default);
        Assert.Equal("nochannel", _store.Read(s => s.Activity[0].Reason));

        Link(_anna, 42, "it");
        _courier.Finished(_anna, _lastEpisode, null);
        await _courier.WorkAsync(default);
        Assert.Single(_telegram.Sent);
    }

    [Fact]
    public async Task SeveralUsers_EachGetTheirOwn()
    {
        Link(_bimbo, 7, "en");
        _library.People[_bimbo] = false;
        _courier.Finished(_anna, _lastEpisode, null);
        _courier.Finished(_bimbo, _lastEpisode, null);
        await _courier.WorkAsync(default);
        Assert.Equal([7, 42], _telegram.Sent.Select(m => m.Chat).Order());
        Assert.Contains(_telegram.Sent, m => m.Chat == 7 && m.Text.Contains("You finished", StringComparison.Ordinal));
    }

    /// <summary>R-017: with parental control, only what the user can already see is named.</summary>
    [Fact]
    public async Task RestrictedUser_GetsNoTitlesFromOutsideTheLibrary()
    {
        Link(_bimbo, 7, "en");
        _courier.Finished(_bimbo, _lastEpisode, null);
        await _courier.WorkAsync(default);
        var text = Assert.Single(_telegram.Sent).Text;
        Assert.Contains("From chapter 111", text, StringComparison.Ordinal); // rated safe
        Assert.DoesNotContain("Beyond the System", text, StringComparison.Ordinal);
        Assert.DoesNotContain("Watch next", text, StringComparison.Ordinal);
        Assert.DoesNotContain("Also", text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task HiddenInTheLibrary_IsNotNamed()
    {
        _library.Items[_lastEpisode] = new FinishedItem(1, 23, 371310, null, null, null); // Mushoku Tensei, whose season 2 is in the ID lists
        _library.Presence = Presence.Hidden;
        _courier.Finished(_anna, _lastEpisode, null);
        await _courier.WorkAsync(default);
        Assert.DoesNotContain("Season 2", Assert.Single(_telegram.Sent).Text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task AlreadyInTheLibrary_SaysSo()
    {
        _library.Items[_lastEpisode] = new FinishedItem(1, 23, 371310, null, null, null);
        _library.Presence = Presence.Visible;
        _courier.Finished(_anna, _lastEpisode, null);
        await _courier.WorkAsync(default);
        Assert.Contains("Season 2</a> (seguito, serie, 2023, nella tua libreria)", Assert.Single(_telegram.Sent).Text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task SeasonStillAiring_WaitsForTheEnd()
    {
        _sources.ChangeAnime = m => m["status"] = "RELEASING";
        _courier.Finished(_anna, _lastEpisode, null);
        await _courier.WorkAsync(default);
        Assert.Empty(_telegram.Sent);
        _sources.ChangeAnime = null;
        Restart(); // also empties the cache, which has its own clock here
        _clock.Now += TimeSpan.FromHours(6);
        await _courier.WorkAsync(default);
        Assert.Single(_telegram.Sent);
    }

    [Fact]
    public async Task DeletedUserOrItem_IsForgotten()
    {
        _courier.Finished(Guid.NewGuid(), _lastEpisode, null);
        _courier.Finished(_anna, Guid.NewGuid(), null);
        await _courier.WorkAsync(default);
        Assert.Empty(_store.Read(s => s.Finished.ToList()));
        Assert.Empty(_telegram.Sent);
    }

    /// <summary>The admin moves to another bot while a message waits: it goes out once the phone is linked again.</summary>
    [Fact]
    public async Task BotChanged_KeepsTheMessageUntilThePhoneIsLinkedAgain()
    {
        _telegram.Error = (401, "Unauthorized", null);
        _courier.Finished(_anna, _lastEpisode, null);
        await _courier.WorkAsync(default);
        _telegram.Error = null;
        _store.Change(s => s.Connections.Clear());
        _courier.RetryNow();
        await _courier.WorkAsync(default);
        Assert.Empty(_telegram.Sent);
        Link(_anna, 43, "it");
        await _courier.WorkAsync(default);
        Assert.Equal(43, Assert.Single(_telegram.Sent).Chat);
    }

    /// <summary>Whoever disconnects and connects again to put things right does not lose what was waiting.</summary>
    [Fact]
    public async Task ConnectedAgain_GetsWhatWasWaiting()
    {
        _telegram.Error = (502, "Bad Gateway", null);
        _courier.Finished(_anna, _lastEpisode, null);
        await _courier.WorkAsync(default);
        _store.Change(s => s.Disconnect(_anna, "telegram"));
        _telegram.Error = null;
        Link(_anna, 42, "it");
        _courier.RetryNow();
        await _courier.WorkAsync(default);
        Assert.Single(_telegram.Sent);
    }

    /// <summary>The admin takes a channel away: what was waiting there takes another way as soon as there is one.</summary>
    [Fact]
    public async Task ChannelRemovedWhileAMessageWaits_AnotherOneTakesItsPlace()
    {
        _telegram.Error = (502, "Bad Gateway", null);
        _courier.Finished(_anna, _lastEpisode, null);
        await _courier.WorkAsync(default);
        _store.Change(s => s.Remove("telegram"));
        _store.SetSettings("telegram", null);
        _clock.Now += TimeSpan.FromMinutes(1);
        await _courier.WorkAsync(default);
        Assert.Single(_store.Read(s => s.Outbox.ToList()));

        _store.SetSettings("ntfy", new ChannelSettings { Values = { ["server"] = "https://ntfy.example" } });
        _store.Change(s => s.Connect(new Connection(_anna, "ntfy", "neverfin-x", "ntfy.example", null, _clock.Now)));
        await _courier.WorkAsync(default);
        await _courier.WorkAsync(default);
        Assert.Single(_ntfy.Requests);
        Assert.Empty(_store.Read(s => s.Outbox.ToList()));
        Assert.EndsWith(":ntfy", Assert.Single(_store.Read(s => s.Notified.Keys.ToList())), StringComparison.Ordinal);
    }

    /// <summary>Nobody connects again: after three days it is given up, and watching the season again is another chance.</summary>
    [Fact]
    public async Task NoChannelAnyMore_IsGivenUpAfterThreeDays()
    {
        _telegram.Error = (502, "Bad Gateway", null);
        _courier.Finished(_anna, _lastEpisode, null);
        await _courier.WorkAsync(default);
        _store.Change(s => s.Disconnect(_anna, "telegram"));
        for (var hour = 0; hour < 80; hour++)
        {
            _clock.Now += TimeSpan.FromHours(1);
            await _courier.WorkAsync(default);
        }

        Assert.Equal((0, 0), _store.Read(s => (s.Outbox.Count, s.Notified.Count)));
        Assert.Equal(("failed", "nochannel"), _store.Read(s => (s.Activity[0].Kind, s.Activity[0].Reason)));
    }

    [Fact]
    public async Task NeverDelivered_CanBeToldAgain()
    {
        _telegram.Error = (403, "Forbidden: bot was blocked by the user", null);
        _courier.Finished(_anna, _lastEpisode, null);
        await _courier.WorkAsync(default);
        Assert.Equal("failed", _store.Read(s => s.Activity[0].Kind));
        _telegram.Error = null;
        _courier.Finished(_anna, _lastEpisode, null);
        await _courier.WorkAsync(default);
        Assert.Single(_telegram.Sent);
    }

    [Fact]
    public async Task ToldOnThePhone_IsNotRepeatedOnAScreenLater()
    {
        _courier.Finished(_anna, _lastEpisode, null);
        await _courier.WorkAsync(default);
        _courier.Finished(_anna, _lastEpisode, "tv");
        await _courier.WorkAsync(default);
        Assert.Single(_telegram.Sent);
        Assert.Empty(_library.Shown);
    }

    [Fact]
    public async Task UnlinkedWhileTheStoryIsBeingFound_GetsNothing()
    {
        _courier.Finished(_anna, _lastEpisode, "tv");
        _sources.ChangeAnime = _ => _store.Change(s => s.Forget(_anna, "someone"));
        await _courier.WorkAsync(default);
        Assert.Empty(_telegram.Sent);
        Assert.Empty(_library.Shown);
        Assert.Equal((0, 0, 0, 0, 0), _store.Read(s => (s.Connections.Count, s.Finished.Count, s.Outbox.Count, s.Notified.Count, s.Activity.Count)));
    }

    /// <summary>Whoever deletes their data while a message leaves must not find a line about it afterwards.</summary>
    [Fact]
    public async Task ForgottenWhileAMessageLeaves_LeavesNoTrace()
    {
        _store.SetSettings("ntfy", new ChannelSettings { Values = { ["server"] = "https://ntfy.example" } });
        _store.Change(s =>
        {
            s.Connections.Clear();
            s.Connect(new Connection(_anna, "ntfy", "neverfin-x", "ntfy.example", null, _clock.Now));
        });
        _ntfy.Answer = () =>
        {
            _store.Forget(_anna, "someone");
            return FakeWeb.Text(System.Net.HttpStatusCode.OK, "{\"id\":\"abc\"}");
        };
        _courier.Finished(_anna, _lastEpisode, null);
        await _courier.WorkAsync(default);
        Assert.Single(_ntfy.Requests);
        Assert.Equal((0, 0, 0), _store.Read(s => (s.Outbox.Count, s.Notified.Count, s.Activity.Count)));
    }

    /// <summary>Each channel stands on its own: one that is down does not hold back the others, and nothing arrives twice.</summary>
    [Fact]
    public async Task SeveralChannels_EachOnItsOwn()
    {
        _store.SetSettings("ntfy", new ChannelSettings { Values = { ["server"] = "https://ntfy.example" } });
        _store.Change(s => s.Connect(new Connection(_anna, "ntfy", "neverfin-x", "ntfy.example", null, _clock.Now)));
        _telegram.Error = (502, "Bad Gateway", null);
        _courier.Finished(_anna, _lastEpisode, null);
        await _courier.WorkAsync(default);
        Assert.Single(_ntfy.Requests);
        _telegram.Error = null;
        _clock.Now += TimeSpan.FromMinutes(1);
        await _courier.WorkAsync(default);
        Assert.Single(_ntfy.Requests);
        Assert.Single(_telegram.Sent);
        Assert.Equal(["telegram", "ntfy"], _store.Read(s => s.Activity.Where(a => a.Kind == "sent").Select(a => a.Channel!).ToList()));
    }

    [Fact]
    public async Task ChannelAddedLater_DoesNotRepeatOldNews()
    {
        _courier.Finished(_anna, _lastEpisode, null);
        await _courier.WorkAsync(default);
        _store.SetSettings("ntfy", new ChannelSettings { Values = { ["server"] = "https://ntfy.example" } });
        _store.Change(s => s.Connect(new Connection(_anna, "ntfy", "neverfin-x", "ntfy.example", null, _clock.Now)));
        _courier.Finished(_anna, _lastEpisode, null);
        await _courier.WorkAsync(default);
        Assert.Empty(_ntfy.Requests);
    }

    [Fact]
    public async Task LanguageChosenByThePerson_Wins()
    {
        _store.Change(s => s.People[_anna] = new Preferences("en"));
        _courier.Finished(_anna, _lastEpisode, null);
        await _courier.WorkAsync(default);
        Assert.Contains("You finished", Assert.Single(_telegram.Sent).Text, StringComparison.Ordinal);
    }

    /// <summary>R-016: what the admin says wins over what the sources say, and changes nothing else.</summary>
    [Fact]
    public async Task Correction_ChangesTheMessage()
    {
        _store.Change(s => s.Corrections.Add(new Correction(Guid.NewGuid(), "Solo Leveling", new FinishedItem(2, 13, 389597, null, null, null), null, null, 120, null)));
        _courier.Finished(_anna, _lastEpisode, null);
        await _courier.WorkAsync(default);
        var text = Assert.Single(_telegram.Sent).Text;
        Assert.Contains("Dal capitolo 121", text, StringComparison.Ordinal);
        Assert.DoesNotContain("111", text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task PopupThatFails_DoesNotStopTheMessage()
    {
        _library.PopupFails = true;
        _courier.Finished(_anna, _lastEpisode, "tv");
        await _courier.WorkAsync(default);
        Assert.Single(_telegram.Sent);
    }

    /// <summary>R-017: Jellyfin believes a person who says to have watched something that is hidden from them.</summary>
    [Fact]
    public async Task WhatAPersonMayNotSee_IsNotTold()
    {
        _library.Secret.Add(_lastEpisode);
        _courier.Finished(_anna, _lastEpisode, "tv");
        await _courier.WorkAsync(default);
        await _courier.PrepareTextsAsync(_anna, _lastEpisode, default);
        Assert.Empty(_telegram.Sent);
        Assert.Empty(_library.Shown);
        Assert.Equal((0, 0, 0), _store.Read(s => (s.Activity.Count, s.Series.Count, s.Finished.Count)));
    }

    /// <summary>With a full disk nothing can be saved: what left must not leave again at every round.</summary>
    [Fact]
    public async Task FullDisk_DoesNotSendTheSameMessageForEver()
    {
        Directory.CreateDirectory(Path.Combine(_folder, "state.json.tmp", "x"));
        try
        {
            _courier.Finished(_anna, _lastEpisode, null);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
        }

        for (var i = 0; i < 6; i++)
        {
            try
            {
                await _courier.WorkAsync(default);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
            }

            _clock.Now += TimeSpan.FromHours(1);
        }

        Assert.Single(_telegram.Sent);
        Directory.Delete(Path.Combine(_folder, "state.json.tmp"), true);
        await _courier.WorkAsync(default);
        Restart();
        await _courier.WorkAsync(default);
        Assert.Single(_telegram.Sent);
    }

    [Fact]
    public void MarksByHand_OneSeasonIsNews_ManyAreNot()
    {
        var marks = new MarkCollector(TimeSpan.FromSeconds(60));
        var (one, two, last) = (new MarkCollector.Season(Guid.NewGuid(), 1), new MarkCollector.Season(Guid.NewGuid(), 1), Guid.NewGuid());
        marks.Add(_anna, one, new(Guid.NewGuid(), 11), _clock.Now);
        marks.Add(_anna, one, new(last, 12), _clock.Now.AddSeconds(1));
        marks.Add(_anna, one, new(Guid.NewGuid(), 1), _clock.Now.AddSeconds(30));
        Assert.Empty(marks.Take(_clock.Now.AddSeconds(89)));
        Assert.Equal([(_anna, last)], marks.Take(_clock.Now.AddSeconds(90)));
        Assert.True(marks.IsEmpty);

        marks.Add(_anna, one, new(last, 12), _clock.Now);
        marks.Add(_anna, two, new(last, 12), _clock.Now);
        marks.Add(_bimbo, one with { Number = 2 }, new(last, 12), _clock.Now);
        marks.Add(_bimbo, one, new(last, 12), _clock.Now);
        Assert.Empty(marks.Take(_clock.Now.AddHours(1)));
        Assert.True(marks.IsEmpty);
    }

    private (Store Store, Courier Courier) Start()
    {
        var store = new Store(_folder, NullLogger.Instance);
        var localizer = new Localizer();
        var courier = new Courier(
            store,
            _library,
            new SourceClient(_sources, Path.Combine(_folder, "cache"), _clock, NullLogger.Instance),
            new StoryResolver(_sources.Create(), TimeProvider.System, NullLogger<StoryResolver>.Instance),
            new MessageWriter(localizer),
            Ai.None(store),
            new ChannelList([new TelegramChannel(_telegram.Client), new NtfyChannel(_ntfy.Http), new AppriseChannel(_ntfy.Http)]),
            _screens,
            localizer,
            () => "auto",
            _clock,
            NullLogger<Courier>.Instance);
        return (store, courier);
    }

    private void Restart()
    {
        _courier.Dispose();
        (_store, _courier) = Start();
    }

    private void Link(Guid user, long chat, string language)
        => _store.Change(s => s.Connect(new Connection(user, "telegram", chat.ToString(CultureInfo.InvariantCulture), "x", language, _clock.Now)));
}

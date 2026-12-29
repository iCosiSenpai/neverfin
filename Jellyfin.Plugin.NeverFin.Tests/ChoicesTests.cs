using System.Globalization;
using System.Net;
using System.Text.Json;
using Jellyfin.Plugin.NeverFin.Channels;
using Jellyfin.Plugin.NeverFin.Delivery;
using Jellyfin.Plugin.NeverFin.Following;
using Jellyfin.Plugin.NeverFin.Localization;
using Jellyfin.Plugin.NeverFin.Messages;
using Jellyfin.Plugin.NeverFin.Sources;
using Jellyfin.Plugin.NeverFin.Storage;
using Jellyfin.Plugin.NeverFin.Story;
using Jellyfin.Plugin.NeverFin.Telegram;
using Jellyfin.Plugin.NeverFin.Web;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Jellyfin.Plugin.NeverFin.Tests;

/// <summary>What a person chose to know, where and when. R-040, R-041.</summary>
public sealed class ChoicesTests : IDisposable
{
    private static readonly Guid _anna = Guid.NewGuid();
    private static readonly Guid _solo = Guid.NewGuid();
    private static readonly Guid _mushoku = Guid.NewGuid();
    private static readonly Guid _original = Guid.NewGuid();
    private static readonly TimeZoneInfo _rome = TimeZoneInfo.FindSystemTimeZoneById("Europe/Rome");

    private readonly string _folder = Directory.CreateTempSubdirectory("neverfin").FullName;
    private readonly FakeWeb _ntfy = new();
    private readonly FakeWeb _discord = new();
    private readonly FakeSources _sources = new();
    private readonly TestClock _clock = new(); // Thursday 24 December 2026, 13:00 in Rome
    private readonly FakeLibrary _library = new()
    {
        People = { [_anna] = false },
        Items =
        {
            [_solo] = new FinishedItem(2, 13, 389597, null, null, null),
            [_mushoku] = new FinishedItem(1, 23, 371310, null, null, null),
            [_original] = new FinishedItem(1, 13, 414057, null, null, null), // no book, something else to watch
        },
    };

    private Store _store;
    private Courier _courier;

    public ChoicesTests()
    {
        (_store, _courier) = Start();
        _store.SetSettings("ntfy", new ChannelSettings { Values = { ["server"] = "https://ntfy.example" } });
        _store.SetSettings("discord", new ChannelSettings());
        _store.Change(s =>
        {
            s.Connect(new Connection(_anna, "ntfy", "neverfin-x", "ntfy", null, _clock.Now));
            s.Connect(new Connection(_anna, "discord", "https://discord.com/api/webhooks/1/x", "#anime", null, _clock.Now));
        });
    }

    public void Dispose()
    {
        _courier.Dispose();
        _ntfy.Http.Dispose();
        _discord.Http.Dispose();
    }

    [Theory]
    [InlineData("now", 0, 19, "2026-12-24T13:00", "2026-12-24T13:00")]
    [InlineData("daily", 0, 19, "2026-12-24T13:00", "2026-12-24T19:00")]
    [InlineData("daily", 0, 13, "2026-12-24T13:00", "2026-12-25T13:00")] // not the one that is happening
    [InlineData("daily", 0, 0, "2026-12-31T23:59", "2027-01-01T00:00")]
    [InlineData("weekly", 0, 19, "2026-12-24T13:00", "2026-12-27T19:00")]
    [InlineData("weekly", 4, 12, "2026-12-24T13:00", "2026-12-31T12:00")]
    [InlineData("daily", 0, 2, "2027-03-27T13:00", "2027-03-28T03:00")] // at two the clocks go to three
    [InlineData("daily", 0, 19, "2027-10-30T20:00", "2027-10-31T19:00")] // a day of 25 hours
    public void First_IsTheNextAppointment(string when, int day, int hour, string now, string expected)
        => Assert.Equal(Rome(expected), Schedule.First(new Choices { When = when, Day = day, Hour = hour }, Rome(now), _rome));

    [Theory]
    [InlineData(22, 8, "2026-12-24T21:59", null)]
    [InlineData(22, 8, "2026-12-24T22:00", "2026-12-25T08:00")]
    [InlineData(22, 8, "2026-12-25T07:59", "2026-12-25T08:00")]
    [InlineData(22, 8, "2026-12-25T08:00", null)]
    [InlineData(9, 18, "2026-12-24T13:00", "2026-12-24T18:00")]
    [InlineData(9, 18, "2026-12-24T18:00", null)]
    [InlineData(7, 7, "2026-12-24T07:30", null)] // no hours at all
    [InlineData(1, 2, "2027-03-28T01:30", "2027-03-28T03:00")] // two o'clock does not exist
    public void QuietHours_Hold(int from, int to, string now, string? until)
        => Assert.Equal(until is null ? null : Rome(until), Schedule.Hold(new Choices { QuietFrom = from, QuietTo = to }, Rome(now), _rome, [], [Rome(now)]));

    [Fact]
    public void DailyLimit_CountsTheDayOfThePerson()
    {
        var choices = new Choices { MaxPerDay = 2 };
        var sent = new[] { Rome("2026-12-23T23:30"), Rome("2026-12-24T00:30") };
        DateTimeOffset? Hold(string now, string due, params DateTimeOffset[] more) => Schedule.Hold(choices, Rome(now), _rome, [.. sent, .. more], [Rome(due)]);
        Assert.Null(Hold("2026-12-24T13:00", "2026-12-24T13:00"));
        var third = Rome("2026-12-24T12:00");
        Assert.Equal(Rome("2026-12-25T09:00"), Hold("2026-12-24T13:00", "2026-12-24T13:00", third));

        // The one that did not fit in waits for the morning; the first of the new day does not.
        Assert.Equal(Rome("2026-12-25T09:00"), Hold("2026-12-25T00:30", "2026-12-24T13:00", third));
        Assert.Null(Hold("2026-12-25T00:30", "2026-12-25T00:30", third));
        Assert.Null(Hold("2026-12-25T09:00", "2026-12-24T13:00", third));
    }

    /// <summary>R-040. Rows: what the profile says about a book, about something to watch only, and on the screen.</summary>
    [Theory]
    [InlineData("essential", true, false, false)]
    [InlineData("recommended", true, true, true)]
    [InlineData("everything", true, true, true)]
    public async Task Profile_DecidesWhatIsTold(string profile, bool book, bool watch, bool screen)
    {
        Choose(new Choices { Profile = profile });
        await FinishAsync(_solo);
        Assert.Equal(book ? 1 : 0, _ntfy.Requests.Count);
        var text = Text(_ntfy);
        Assert.Contains("From chapter 111", text, StringComparison.Ordinal);
        Assert.Equal(profile != "essential", text.Contains("Beyond the System", StringComparison.Ordinal));
        Assert.Equal(screen, _library.Shown.Count == 1);
        await FinishAsync(_original);
        Assert.Equal(watch ? 2 : 1, _ntfy.Requests.Count);
        if (!watch)
        {
            Assert.Equal(("quiet", "unwanted"), _store.Read(s => (s.Activity[0].Kind, s.Activity[0].Reason)));
        }
    }

    /// <summary>Starting from a profile and changing nothing changes nothing.</summary>
    [Theory]
    [InlineData(Choices.Essential)]
    [InlineData(Choices.Recommended)]
    [InlineData(Choices.Everything)]
    public void SpelledOut_IsTheSame(string profile)
    {
        var (choices, same) = (new Choices { Profile = profile }, Choices.SpellOut(profile));
        Assert.True(same.IsValid([]));
        Assert.All(Choices.AllEvents, e => Assert.Equal(choices.Where(e), same.Where(e)));
        Assert.Equal((choices.IsBrief(), choices.FollowsAll(), choices.IsOnScreen()), (same.IsBrief(), same.FollowsAll(), same.IsOnScreen()));
    }

    /// <summary>What a person does not want is left out, and "there is nothing else" is not said in its place.</summary>
    [Fact]
    public async Task HiddenWorks_AreLeftOut_WithoutSayingThatThereIsNothing()
    {
        Choose(new Choices { Profile = Choices.Custom, HiddenWorks = [Choices.Seasons] });
        await FinishAsync(_solo);
        Assert.Contains("From chapter 111", Text(_ntfy), StringComparison.Ordinal);
        Assert.DoesNotContain("Beyond the System", Text(_ntfy), StringComparison.Ordinal);
        Assert.DoesNotContain("AniList lists nothing", Text(_ntfy), StringComparison.Ordinal);

        // Only side stories and related works, and not a word about them: no message at all, not one that says it is over.
        Choose(new Choices { Profile = Choices.Custom, HiddenWorks = [Choices.Extras, Choices.Others], Events = new Dictionary<string, string> { [Choices.Read] = Choices.Nowhere, [Choices.Over] = Choices.Everywhere } });
        await FinishAsync(_original);
        Assert.Single(_ntfy.Requests);
        Assert.Equal(("quiet", "unwanted"), _store.Read(s => (s.Activity[0].Kind, s.Activity[0].Reason)));
    }

    [Theory]
    [InlineData("[\"films\"]", "[]", "last", false)]
    [InlineData("[]", "[\"rumours\"]", "last", false)]
    [InlineData("null", "[]", "last", false)]
    [InlineData("[]", "[]", "never", false)]
    [InlineData("[\"spinoffs\",\"others\"]", "[\"volume\",\"here\"]", "all", true)]
    public void IsValid_OnlyWhatThePageOffers(string works, string news, string ends, bool expected)
        => Assert.Equal(expected, JsonSerializer.Deserialize<Choices>($$"""{"HiddenWorks":{{works}},"HiddenNews":{{news}},"Ends":"{{ends}}"}""")!.IsValid([]));

    /// <summary>The example follows the choices: what would not arrive is not in it.</summary>
    [Fact]
    public void Showcase_ShowsWhatWouldArrive()
    {
        var localizer = new Localizer();
        (Message? End, Message? News) Show(Choices choices) => new Showcase(new MessageWriter(localizer), localizer).Write(choices, "en", _clock.Now);
        static string All(Message? message) => string.Join('\n', message!.Sections.SelectMany(s => s.Lines).Select(l => l.Text + l.Rest));

        var (end, news) = Show(new Choices());
        Assert.Contains("From chapter 41", All(end), StringComparison.Ordinal);
        Assert.Contains("Night Watch (spin-off", All(end), StringComparison.Ordinal);
        Assert.Equal(4, news!.Sections.Sum(s => s.Lines.Count));
        Assert.DoesNotContain(end!.Sections.Concat(news.Sections).SelectMany(s => s.Lines), l => l.Link is not null);

        (end, news) = Show(Choices.SpellOut(Choices.Recommended) with { HiddenWorks = [Choices.SpinOffs], HiddenNews = [News.Volume, News.Dated] });
        Assert.DoesNotContain("Night Watch", All(end), StringComparison.Ordinal);
        Assert.Equal("The Paper Lighthouse: First Snow (side story, OVA): it is in your library", All(news));

        (end, news) = Show(Choices.SpellOut(Choices.Essential) with { HiddenNews = Choices.AllNews });
        Assert.DoesNotContain("The Island", All(end), StringComparison.Ordinal);
        Assert.Null(news);
    }

    /// <summary>R-041: each thing on its own channel. When that channel goes away, the others take its place.</summary>
    [Fact]
    public async Task Custom_EachThingOnItsChannel()
    {
        Choose(new Choices { Profile = Choices.Custom, OnScreen = false, Events = new Dictionary<string, string> { ["read"] = "ntfy", ["watch"] = "discord" } });
        await FinishAsync(_solo);
        Assert.Contains("From chapter 111", Text(_ntfy), StringComparison.Ordinal);
        Assert.DoesNotContain("Beyond the System", Text(_ntfy), StringComparison.Ordinal);
        Assert.Contains("Beyond the System", Text(_discord), StringComparison.Ordinal);
        Assert.DoesNotContain("From chapter 111", Text(_discord), StringComparison.Ordinal);
        Assert.Empty(_library.Shown);

        _store.Change(s => s.Disconnect(_anna, "ntfy"));
        await FinishAsync(_mushoku);
        Assert.Contains("From volume 7", Text(_discord), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Daily_ArrivesTogether_EvenAfterARestart()
    {
        Choose(new Choices { When = Choices.Daily, Hour = 19 });
        await FinishAsync(_solo);
        _clock.Now += TimeSpan.FromHours(2);
        await FinishAsync(_mushoku);
        Assert.Empty(_ntfy.Requests);
        Assert.Equal(2, _store.Read(s => s.Activity.Count(a => a is { Kind: "planned", Channel: "ntfy" })));
        _courier.RetryNow(); // the admin saved a channel: nobody asked for these now
        await _courier.WorkAsync(default);
        Assert.Empty(_ntfy.Requests);

        (_store, _courier) = Restart();
        _clock.Now = Rome("2026-12-24T19:00");
        await _courier.WorkAsync(default);
        var body = Assert.Single(_ntfy.Requests).Body;
        Assert.Equal("2 updates for you", body.GetProperty("title").GetString());
        var text = body.GetProperty("message").GetString()!;
        Assert.InRange(text.IndexOf("From chapter 111", StringComparison.Ordinal), 0, text.IndexOf("From volume 7", StringComparison.Ordinal));
        Assert.Empty(_store.Read(s => s.Outbox.ToList()));
        Assert.Equal(2, _store.Read(s => s.Activity.Count(a => a is { Kind: "sent", Channel: "ntfy" })));
    }

    [Fact]
    public async Task ChangedMind_TheMessageLeavesAtOnce()
    {
        Choose(new Choices { When = Choices.Weekly });
        await FinishAsync(_solo);
        Assert.Empty(_ntfy.Requests);
        Choose(new Choices());
        _courier.Reschedule();
        await _courier.WorkAsync(default);
        Assert.Single(_ntfy.Requests);
    }

    /// <summary>What is waiting follows the new choice too: a channel that is not wanted any more gets nothing.</summary>
    [Fact]
    public async Task ChangedMind_AlsoCountsForWhatIsWaiting()
    {
        Choose(new Choices { When = Choices.Weekly });
        await FinishAsync(_solo);
        Assert.Equal(2, _store.Read(s => s.Outbox.Count));
        Choose(Only("ntfy", "ntfy"));
        _courier.Reschedule();
        await _courier.WorkAsync(default);
        Assert.Single(_ntfy.Requests);
        Assert.Empty(_discord.Requests);
        Assert.Empty(_store.Read(s => s.Outbox.ToList()));

        // Moved to another channel, it is not lost; moved where it was told already, it is not told twice.
        Choose(Only("discord", "discord") with { When = Choices.Weekly });
        await FinishAsync(_mushoku);
        Assert.Equal("discord", Assert.Single(_store.Read(s => s.Outbox.ToList())).Channel);
        Choose(Only("ntfy", "ntfy") with { When = Choices.Weekly });
        _courier.Reschedule();
        Choose(Only("ntfy", "ntfy"));
        _courier.Reschedule();
        await _courier.WorkAsync(default);
        Assert.Equal(2, _ntfy.Requests.Count);
        Assert.Empty(_discord.Requests);
        Choose(new Choices());
        await FinishAsync(_mushoku);
        Assert.Equal(2, _ntfy.Requests.Count);
        Assert.Empty(_discord.Requests);
    }

    [Fact]
    public async Task NothingWanted_NothingLeaves()
    {
        Choose(new Choices { When = Choices.Daily });
        await FinishAsync(_solo);
        Choose(Only(Choices.Nowhere, Choices.Nowhere));
        _courier.Reschedule();
        await _courier.WorkAsync(default);
        Assert.Empty(_store.Read(s => s.Outbox.ToList()));
        Assert.Empty(_ntfy.Requests);
        Assert.Empty(_discord.Requests);
    }

    /// <summary>What a person may see, and in which language, is decided when the message leaves.</summary>
    [Fact]
    public async Task ParentalControlAndLanguage_CountAsTheyAreWhenItLeaves()
    {
        Choose(new Choices { When = Choices.Daily });
        await FinishAsync(_solo);
        _library.People[_anna] = true;
        _store.Change(s => s.People[_anna] = s.People[_anna] with { Language = "it" });
        _clock.Now = Rome("2026-12-24T19:00");
        await _courier.WorkAsync(default);
        Assert.Contains("Dal capitolo 111", Text(_ntfy), StringComparison.Ordinal);
        Assert.DoesNotContain("Beyond the System", Text(_ntfy), StringComparison.Ordinal);
    }

    /// <summary>The channel is replaced before the weekly appointment: the message arrives on the new one.</summary>
    [Fact]
    public async Task ChannelReplacedWhileWaiting_ArrivesOnTheNewOne()
    {
        _store.Change(s => s.Disconnect(_anna, "discord"));
        Choose(new Choices { When = Choices.Daily });
        await FinishAsync(_solo);
        _store.Change(s =>
        {
            s.Disconnect(_anna, "ntfy");
            s.Connect(new Connection(_anna, "discord", "https://discord.com/api/webhooks/1/x", "#anime", null, _clock.Now));
        });
        _clock.Now = Rome("2026-12-24T19:00");
        await _courier.WorkAsync(default);
        Assert.Single(_discord.Requests);
        Assert.Empty(_ntfy.Requests);
        Assert.Empty(_store.Read(s => s.Outbox.ToList()));
    }

    /// <summary>One thing here and another there, decided while both wait: each channel says only its own.</summary>
    [Fact]
    public async Task PartsMovedWhileWaiting_EachChannelSaysItsOwn()
    {
        Choose(new Choices { When = Choices.Daily });
        await FinishAsync(_solo);
        Choose(Only("ntfy", "discord") with { When = Choices.Daily });
        _courier.Reschedule();
        _clock.Now = Rome("2026-12-24T19:00");
        await _courier.WorkAsync(default);
        Assert.DoesNotContain("Beyond the System", Text(_ntfy), StringComparison.Ordinal);
        Assert.DoesNotContain("From chapter 111", Text(_discord), StringComparison.Ordinal);
    }

    /// <summary>An old message that keeps failing must not take a new one with it.</summary>
    [Fact]
    public async Task OldMessageGivenUp_TheNewOneStillHasItsTime()
    {
        Choose(Only("ntfy", "ntfy"));
        _ntfy.Answer = () => FakeWeb.Text(HttpStatusCode.BadGateway, string.Empty);
        await FinishAsync(_solo);
        for (var hour = 0; hour < 71; hour++)
        {
            _clock.Now += TimeSpan.FromHours(1);
            await _courier.WorkAsync(default);
        }

        await FinishAsync(_mushoku);
        _courier.RetryNow();
        await _courier.WorkAsync(default);
        var left = Assert.Single(_store.Read(s => s.Outbox.ToList()));
        Assert.InRange(left.Attempts, 1, 2);
        _ntfy.Answer = new FakeWeb().Answer;
        _courier.RetryNow();
        await _courier.WorkAsync(default);
        Assert.Contains("From volume 7", Text(_ntfy), StringComparison.Ordinal);
    }

    /// <summary>The service refuses the content: only the story it does not like is lost.</summary>
    [Fact]
    public async Task OneStoryRefused_TheOthersArrive()
    {
        _store.Change(s => s.Disconnect(_anna, "discord"));
        Choose(new Choices { When = Choices.Daily });
        await FinishAsync(_solo);
        await FinishAsync(_mushoku);
        await FinishAsync(_original);
        var answer = _ntfy.Answer;
        _ntfy.Answer = () => _ntfy.Requests.Last().Body.GetRawText().Contains("From volume 7", StringComparison.Ordinal) ? FakeWeb.Text(HttpStatusCode.BadRequest, "{}") : answer();
        _clock.Now = Rome("2026-12-24T19:00");
        await _courier.WorkAsync(default);
        Assert.Empty(_store.Read(s => s.Outbox.ToList()));
        Assert.Equal((2, 1), _store.Read(s => (s.Activity.Count(a => a.Kind == "sent"), s.Activity.Count(a => a.Kind == "failed"))));
    }

    /// <summary>The server was off for days after the appointment, and the network is late too: the three days begin at the first failure.</summary>
    [Fact]
    public async Task ServerOffAfterTheAppointment_IsTriedMoreThanOnce()
    {
        Choose(new Choices { When = Choices.Daily });
        await FinishAsync(_solo);
        _ntfy.Answer = () => FakeWeb.Text(HttpStatusCode.BadGateway, string.Empty);
        _clock.Now += TimeSpan.FromDays(5);
        await _courier.WorkAsync(default);
        Assert.Contains(_store.Read(s => s.Outbox.ToList()), m => m.Channel == "ntfy");
        _ntfy.Answer = new FakeWeb().Answer;
        _clock.Now += TimeSpan.FromMinutes(2);
        await _courier.WorkAsync(default);
        Assert.Empty(_store.Read(s => s.Outbox.ToList()));
    }

    /// <summary>Silence every night must not start the three days again.</summary>
    [Fact]
    public async Task BrokenChannel_WithQuietHours_IsStillGivenUp()
    {
        Choose(Only("ntfy", "ntfy") with { QuietFrom = 22, QuietTo = 8 });
        _ntfy.Answer = () => FakeWeb.Text(HttpStatusCode.BadGateway, string.Empty);
        await FinishAsync(_solo);
        for (var hour = 0; hour < 96; hour++)
        {
            _clock.Now += TimeSpan.FromHours(1);
            await _courier.WorkAsync(default);
        }

        Assert.Empty(_store.Read(s => s.Outbox.ToList()));
        Assert.Equal("failed", _store.Read(s => s.Activity[0].Kind));
    }

    /// <summary>The digest is ready but it is quiet: saving again must not send it to next week.</summary>
    [Fact]
    public async Task SavedAgainAfterTheAppointment_StillArrivesAtTheEndOfTheSilence()
    {
        var choices = new Choices { When = Choices.Weekly, Day = 4, Hour = 23, QuietFrom = 22, QuietTo = 8 };
        Choose(choices);
        await FinishAsync(_solo);
        _clock.Now = Rome("2026-12-24T23:30");
        await _courier.WorkAsync(default);
        Choose(choices);
        _courier.Reschedule();
        await _courier.WorkAsync(default);
        Assert.Empty(_ntfy.Requests);
        _clock.Now = Rome("2026-12-25T08:00");
        await _courier.WorkAsync(default);
        Assert.Single(_ntfy.Requests);
    }

    /// <summary>Somebody who finishes something every night must not leave behind what the limit stopped.</summary>
    [Fact]
    public async Task HeldByTheLimit_LeavesWithTheNextOne()
    {
        Choose(Only("ntfy", "ntfy") with { MaxPerDay = 1 });
        await FinishAsync(_solo);
        await FinishAsync(_mushoku);
        Assert.Equal(("planned", "ntfy"), _store.Read(s => (s.Activity[0].Kind, s.Activity[0].Channel)));
        _clock.Now = Rome("2026-12-25T00:30");
        await _courier.WorkAsync(default);
        Assert.Single(_ntfy.Requests);
        await FinishAsync(_original);
        Assert.Equal(2, _ntfy.Requests.Count);
        Assert.Contains("From volume 7", Text(_ntfy), StringComparison.Ordinal);
        Assert.Empty(_store.Read(s => s.Outbox.ToList()));
    }

    /// <summary>The line on the screen says nothing the person chose not to know.</summary>
    [Theory]
    [InlineData("none", "ntfy", 1)]
    [InlineData("none", "none", 0)]
    public async Task Screen_RespectsTheChoices(string read, string watch, int lines)
    {
        _library.Presence = Jellyfin.Plugin.NeverFin.Library.Presence.Visible;
        Choose(Only(read, watch) with { OnScreen = true });
        await FinishAsync(_mushoku);
        Assert.Equal(lines, _library.Shown.Count);
        Assert.All(_library.Shown, s => Assert.StartsWith("Next in your library", s.Text, StringComparison.Ordinal));
    }

    /// <summary>Somebody removes their data while the round is writing to another person, then connects again.</summary>
    [Fact]
    public async Task Forgotten_DuringTheRound_NothingLeaves()
    {
        var bruno = Guid.NewGuid();
        _library.People[bruno] = false;
        _store.Change(s => s.Connect(new Connection(bruno, "discord", "https://discord.com/api/webhooks/2/x", "#anime", null, _clock.Now)));
        Choose(new Choices { When = Choices.Daily });
        _store.Change(s => s.People[bruno] = s.People[_anna]);
        await FinishAsync(_solo);
        _courier.Finished(bruno, _solo, null);
        await _courier.WorkAsync(default);
        var answer = _ntfy.Answer;
        _ntfy.Answer = () =>
        {
            _store.Forget(bruno, "someone");
            _store.Change(s => s.Connect(new Connection(bruno, "discord", "https://discord.com/api/webhooks/3/x", "#new", null, _clock.Now)));
            return answer();
        };
        _clock.Now = Rome("2026-12-24T19:00");
        await _courier.WorkAsync(default);
        Assert.Single(_ntfy.Requests);
        Assert.DoesNotContain(_discord.Requests, r => r.Address.Contains("/3/", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Forgotten_WhileTheScreenShowsTheLine_NothingIsLeftBehind()
    {
        _library.WhileShowing = () => _store.Forget(_anna, "someone");
        await FinishAsync(_solo);
        Assert.Single(_library.Shown);
        Assert.Equal((0, 0), _store.Read(s => (s.Notified.Count, s.Activity.Count)));
        Assert.DoesNotContain(_anna.ToString(), await File.ReadAllTextAsync(Path.Combine(_folder, "state.json")), StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>The title of a series becomes a heading, and anybody can edit it on a public site.</summary>
    [Fact]
    public void Headings_CannotBecomeLinksOrMentions()
    {
        var digest = new MessageWriter(new Localizer()).Combine("en", [new Message("<@everyone> www.evil.example", string.Empty, [], string.Empty), Message.Notice("b")]);
        Assert.DoesNotContain("@everyone", TextFormat.Body(digest, 1000, true), StringComparison.Ordinal);
        Assert.DoesNotContain("www.evil", TextFormat.Body(digest, 1000, true), StringComparison.Ordinal);
        Assert.DoesNotContain("evil.example", TelegramFormat.Format(digest), StringComparison.Ordinal);
    }

    [Fact]
    public async Task QuietHours_HoldTheMessage_AndNotTheScreen()
    {
        Choose(new Choices { QuietFrom = 9, QuietTo = 18 });
        await FinishAsync(_solo);
        Assert.Empty(_ntfy.Requests);
        Assert.Single(_library.Shown); // who is watching is awake
        _clock.Now = Rome("2026-12-24T18:00");
        await _courier.WorkAsync(default);
        Assert.Single(_ntfy.Requests);
    }

    [Fact]
    public async Task OverTheDailyLimit_TheRestArrivesTogetherInTheMorning()
    {
        Choose(new Choices { MaxPerDay = 1 });
        await FinishAsync(_solo);
        await FinishAsync(_mushoku);
        await FinishAsync(_original);
        Assert.Single(_ntfy.Requests);
        _clock.Now = Rome("2026-12-25T08:59");
        await _courier.WorkAsync(default);
        Assert.Single(_ntfy.Requests);
        _clock.Now = Rome("2026-12-25T09:00");
        await _courier.WorkAsync(default);
        Assert.Equal(2, _ntfy.Requests.Count);
        Assert.Equal("2 updates for you", _ntfy.Requests.Last().Body.GetProperty("title").GetString());
    }

    /// <summary>A week of waiting is a choice, not a failure: the three days begin when the message is due.</summary>
    [Fact]
    public async Task WeeklyMessage_ThatDoesNotLeave_StillHasItsThreeDays()
    {
        Choose(new Choices { When = Choices.Weekly, Day = 3, Hour = 12 }); // in six days
        await FinishAsync(_solo);
        _ntfy.Answer = () => FakeWeb.Text(HttpStatusCode.BadGateway, string.Empty);
        _clock.Now = Rome("2026-12-30T12:00");
        await _courier.WorkAsync(default);
        Assert.Equal(1, _store.Read(s => s.Outbox.Single(m => m.Channel == "ntfy").Attempts));
        _ntfy.Answer = new FakeWeb().Answer;
        _clock.Now += TimeSpan.FromHours(1);
        await _courier.WorkAsync(default);
        Assert.Equal(2, _ntfy.Requests.Count);
        Assert.Empty(_store.Read(s => s.Outbox.ToList()));
    }

    /// <summary>Together they would not fit in what the service takes: nothing is cut off, one more message leaves.</summary>
    [Fact]
    public async Task ManyStories_AreSplitWhereTheServiceEnds()
    {
        Choose(new Choices { When = Choices.Daily });
        await FinishAsync(_solo);
        _store.Change(s =>
        {
            var one = s.Outbox.Single(m => m.Channel == "ntfy");
            for (var i = 0; i < 30; i++)
            {
                s.Outbox.Add(one with { Id = Guid.NewGuid(), Story = one.Story! with { Title = $"Story {i}." } });
            }
        });
        _clock.Now = Rome("2026-12-24T19:00");
        await _courier.WorkAsync(default);
        var all = string.Concat(_ntfy.Requests.Select(r => r.Body.GetProperty("message").GetString()));
        Assert.InRange(_ntfy.Requests.Count, 2, 10);
        Assert.Equal(1, _store.Read(s => s.Deliveries.Count(d => d.Channel == "ntfy"))); // divided, it is still one
        Assert.All(Enumerable.Range(0, 30), i => Assert.Contains($"Story {i}.,", all, StringComparison.Ordinal));
        Assert.Empty(_store.Read(s => s.Outbox.ToList()));
    }

    [Fact]
    public void Together_HasTheSameId_WhenItIsTriedAgain()
    {
        var writer = new MessageWriter(new Localizer());
        var (a, b) = (Message.Notice("a"), Message.Notice("b"));
        Assert.Equal(a.Id, writer.Combine("en", [a]).Id);
        Assert.Equal("a\nb", writer.Combine("en", [a with { Title = "a", Brief = string.Empty }, b with { Title = "b", Brief = string.Empty }]).Brief);
        Assert.Equal(writer.Combine("en", [a, b]).Id, writer.Combine("en", [a, b]).Id);
        Assert.NotEqual(writer.Combine("en", [a, b]).Id, writer.Combine("en", [a]).Id);
    }

    /// <summary>A state written by 0.4.0 has none of these: everybody starts from the recommended profile, at once.</summary>
    [Fact]
    public void Upgrade_From040_ChangesNothing()
    {
        File.WriteAllText(Path.Combine(_folder, "state.json"), $$"""{"People":{"{{_anna}}":{"Language":"it"} },"Connections":[],"Outbox":[],"Finished":[],"Notified":{},"Activity":[]}""");
        var choices = new Store(_folder, NullLogger.Instance).Read(s => (s.People[_anna].Language, s.ChoicesOf(_anna), s.Reserved.Count, s.Deliveries.Count));
        Assert.Equal(("it", Choices.Recommended, Choices.Now, 0, 0), (choices.Language, choices.Item2.Profile, choices.Item2.When, choices.Item3, choices.Item4));
    }

    /// <summary>A story waits on disk for days: it must come back as it was.</summary>
    [Fact]
    public async Task WaitingStory_SurvivesARestart()
    {
        Choose(new Choices { When = Choices.Weekly });
        await FinishAsync(_solo);
        var before = _store.Read(s => s.Outbox[0].Story!.Story);
        var after = JsonSerializer.Deserialize<AnimeStory>(JsonSerializer.Serialize(before))!;
        var writer = new MessageWriter(new Localizer());
        Assert.Equal(writer.Write("en", "x", 2, before).Sections.SelectMany(s => s.Lines), writer.Write("en", "x", 2, after).Sections.SelectMany(s => s.Lines));
    }

    /// <summary>A mistake with one person must not stop the queue of the others, and does not last forever.</summary>
    [Fact]
    public async Task OnePersonsMistake_DoesNotStopTheOthers()
    {
        var bruno = Guid.NewGuid();
        _library.People[bruno] = false;
        _store.Change(s => s.Connect(new Connection(bruno, "ntfy", "neverfin-b", "ntfy", null, _clock.Now)));
        Choose(new Choices { When = Choices.Daily });
        await FinishAsync(_mushoku);
        _courier.Finished(bruno, _solo, null);
        _library.Broken = _anna;
        _clock.Now = Rome("2026-12-24T19:00");
        await _courier.WorkAsync(default);
        Assert.Equal("neverfin-b", Assert.Single(_ntfy.Requests).Body.GetProperty("topic").GetString());
        Assert.Contains(_store.Read(s => s.Activity.ToList()), a => a.Kind == "waiting" && a.Reason == "internal");
        for (var hour = 0; hour < 80; hour++)
        {
            _clock.Now += TimeSpan.FromHours(1);
            await _courier.WorkAsync(default);
        }

        Assert.Empty(_store.Read(s => s.Outbox.ToList()));
        Assert.Equal("failed", _store.Read(s => s.Activity[0].Kind));
    }

    /// <summary>Whoever allows messages only early in the morning never reaches nine o'clock.</summary>
    [Fact]
    public async Task OnlyEarlyMorning_WithALimit_DoesNotWaitForever()
    {
        Choose(Only("ntfy", "ntfy") with { QuietFrom = 9, QuietTo = 7, MaxPerDay = 1 });
        _clock.Now = Rome("2026-12-24T07:30");
        await FinishAsync(_solo);
        await FinishAsync(_mushoku);
        Assert.Single(_ntfy.Requests);
        _clock.Now = Rome("2026-12-26T07:00");
        await _courier.WorkAsync(default);
        Assert.Equal(2, _ntfy.Requests.Count);
    }

    /// <summary>The only sequel is in a library this person cannot open: for them there is nothing else.</summary>
    [Fact]
    public async Task OnlyAHiddenSequel_ThereIsNothingElse()
    {
        _store.Change(s => s.Disconnect(_anna, "discord"));
        Choose(new Choices { When = Choices.Daily });
        await FinishAsync(_mushoku);
        var watch = _store.Read(s => s.Outbox[0].Story!.Story.Watch.Where(w => w.Ids is not null).Take(1).ToList());
        _store.Change(s => s.Outbox.Clear());
        await FinishAsync(_original);
        _store.Change(s => s.Outbox[0] = s.Outbox[0] with { Story = s.Outbox[0].Story! with { Story = s.Outbox[0].Story!.Story with { Watch = watch } } });
        _library.Presence = Jellyfin.Plugin.NeverFin.Library.Presence.Hidden;
        var choices = Only(Choices.Nowhere, Choices.Nowhere);
        Choose(choices with { Events = new Dictionary<string, string>(choices.Events) { ["over"] = "ntfy" } });
        _clock.Now = Rome("2026-12-24T19:00");
        await _courier.WorkAsync(default);
        Assert.Single(_ntfy.Requests);
    }

    /// <summary>What left once is closed once, also when the disk is full.</summary>
    [Fact]
    public async Task DiskFull_TheDigestIsNotRepeated()
    {
        _store.Change(s => s.Disconnect(_anna, "discord"));
        Choose(new Choices { When = Choices.Daily });
        await FinishAsync(_solo);
        await FinishAsync(_mushoku);
        await FinishAsync(_original);
        _clock.Now = Rome("2026-12-24T19:00");
        Directory.CreateDirectory(Path.Combine(_folder, "state.json.tmp"));
        for (var round = 0; round < 4; round++)
        {
            await _courier.WorkAsync(default);
        }

        Assert.Single(_ntfy.Requests);
    }

    /// <summary>The second part of a digest does not count as another message, and does not wait for tomorrow.</summary>
    [Fact]
    public async Task SecondPartFailsOnce_IsRetriedAtOnce_DespiteTheLimit()
    {
        await ManyAsync(12);
        var asked = 0;
        var right = _ntfy.Answer;
        _ntfy.Answer = () => ++asked == 2 ? FakeWeb.Text(HttpStatusCode.BadGateway, string.Empty) : right();
        await _courier.WorkAsync(default);
        Assert.NotEmpty(_store.Read(s => s.Outbox.ToList()));
        _clock.Now += TimeSpan.FromMinutes(2);
        await _courier.WorkAsync(default);
        Assert.Empty(_store.Read(s => s.Outbox.ToList()));
        Assert.Single(_store.Read(s => s.Deliveries.ToList()));
    }

    /// <summary>Only what arrives counts for the limit.</summary>
    [Fact]
    public async Task RefusedForGood_DoesNotUseUpTheDay()
    {
        Choose(Only("ntfy", "ntfy") with { MaxPerDay = 1 });
        var right = _ntfy.Answer;
        _ntfy.Answer = () => FakeWeb.Text(HttpStatusCode.BadRequest, "{}");
        await FinishAsync(_solo);
        Assert.Empty(_store.Read(s => s.Deliveries.ToList()));
        _ntfy.Answer = right;
        await FinishAsync(_mushoku);
        Assert.Contains("From volume 7", Text(_ntfy), StringComparison.Ordinal);
    }

    [Fact]
    public async Task DividedAfterARefusal_IsCountedOnce()
    {
        _store.Change(s => s.Disconnect(_anna, "discord"));
        Choose(new Choices { When = Choices.Daily, MaxPerDay = 1 });
        await FinishAsync(_solo);
        await FinishAsync(_mushoku);
        await FinishAsync(_original);
        var (asked, right) = (0, _ntfy.Answer);
        _ntfy.Answer = () => ++asked switch { 1 => FakeWeb.Text(HttpStatusCode.BadRequest, "{}"), 4 => FakeWeb.Text(HttpStatusCode.BadGateway, string.Empty), _ => right() };
        _clock.Now = Rome("2026-12-24T19:00");
        await _courier.WorkAsync(default);
        Assert.Equal((1, 1), _store.Read(s => (s.Deliveries.Count, s.Outbox.Count)));
        _clock.Now += TimeSpan.FromMinutes(2);
        await _courier.WorkAsync(default);
        Assert.Equal((1, 0), _store.Read(s => (s.Deliveries.Count, s.Outbox.Count)));
    }

    [Fact]
    public async Task DisconnectedBetweenTwoParts_TheRestDoesNotLeave()
    {
        await ManyAsync(12);
        var right = _ntfy.Answer;
        _ntfy.Answer = () =>
        {
            _store.Change(s => s.Disconnect(_anna, "ntfy"));
            return right();
        };
        await _courier.WorkAsync(default);
        Assert.Single(_ntfy.Requests);
    }

    /// <summary>The three days are for sending a message, not for waiting for its channel.</summary>
    [Fact]
    public async Task ChannelBack_AtTheLastMoment_OneFailureIsNotTheEnd()
    {
        _store.Change(s => s.Disconnect(_anna, "discord"));
        Choose(new Choices { When = Choices.Daily });
        await FinishAsync(_solo);
        _store.Change(s => s.Disconnect(_anna, "ntfy"));
        _clock.Now = Rome("2026-12-24T19:00");
        await _courier.WorkAsync(default);
        _clock.Now += TimeSpan.FromDays(3) - TimeSpan.FromSeconds(30);
        _store.Change(s => s.Connect(new Connection(_anna, "ntfy", "neverfin-x", "ntfy", null, _clock.Now)));
        _ntfy.Answer = () => FakeWeb.Text(HttpStatusCode.BadGateway, string.Empty);
        await _courier.WorkAsync(default);
        Assert.Single(_store.Read(s => s.Outbox.ToList()));
    }

    /// <summary>The admin fixes the channel while an old attempt is still failing: it is tried again now, not in six hours.</summary>
    [Fact]
    public async Task RetryNow_DuringAnAttempt_IsNotForgotten()
    {
        Choose(Only("ntfy", "ntfy"));
        _ntfy.Answer = () => FakeWeb.Text(HttpStatusCode.BadGateway, string.Empty);
        await FinishAsync(_solo);
        _store.Change(s => s.Outbox = [.. s.Outbox.Select(m => m with { Attempts = 5, NextTry = _clock.Now })]);
        _ntfy.Answer = () =>
        {
            _clock.Now += TimeSpan.FromSeconds(10);
            _courier.RetryNow();
            return FakeWeb.Text(HttpStatusCode.BadGateway, string.Empty);
        };
        await _courier.WorkAsync(default);
        Assert.Equal(_clock.Now, _store.Read(s => s.Outbox[0].NextTry));
    }

    /// <summary>R-016: the admin corrects a season while its message is waiting for Sunday.</summary>
    [Fact]
    public async Task Corrected_WhileItWaits_TellsTheRightChapter()
    {
        Choose(new Choices { When = Choices.Weekly });
        await FinishAsync(_solo);
        await FinishAsync(_mushoku);
        var correction = new Correction(_solo, "Solo Leveling", _library.Items[_solo], null, null, 150, null);
        _store.Change(s => s.Corrections.Add(correction));
        await _courier.CorrectAsync(correction, new Dictionary<Guid, int>(), default);
        _clock.Now = Rome("2026-12-27T19:00");
        await _courier.WorkAsync(default);
        Assert.Contains("From chapter 151", Text(_ntfy), StringComparison.Ordinal);
        Assert.Contains("From volume 7", Text(_ntfy), StringComparison.Ordinal);
    }

    private static DateTimeOffset Rome(string local)
    {
        var time = DateTime.Parse(local, CultureInfo.InvariantCulture);
        return new DateTimeOffset(time, _rome.GetUtcOffset(time));
    }

    private static Choices Only(string read, string watch)
        => new() { Profile = Choices.Custom, Events = new Dictionary<string, string> { ["read"] = read, ["watch"] = watch, ["over"] = Choices.Nowhere } };

    private static string Text(FakeWeb web) => web.Requests.Last().Body.GetRawText();

    private void Choose(Choices choices) => _store.Change(s => s.People[_anna] = new Preferences("en", choices with { Zone = "Europe/Rome" }));

    /// <summary>A digest that does not fit in one message, with a limit of one a day, ready to leave.</summary>
    private async Task ManyAsync(int count)
    {
        _store.Change(s => s.Disconnect(_anna, "discord"));
        Choose(new Choices { When = Choices.Daily, MaxPerDay = 1 });
        await FinishAsync(_solo);
        _store.Change(s =>
        {
            var one = s.Outbox.Single();
            s.Outbox.AddRange(Enumerable.Range(0, count).Select(i => one with { Id = Guid.NewGuid(), Story = one.Story! with { Title = $"Story {i}." } }));
        });
        _clock.Now = Rome("2026-12-24T19:00");
    }

    private async Task FinishAsync(Guid item)
    {
        _courier.Finished(_anna, item, "tv");
        await _courier.WorkAsync(default);
    }

    private (Store Store, Courier Courier) Restart()
    {
        _courier.Dispose();
        return Start();
    }

    private (Store Store, Courier Courier) Start()
    {
        var store = new Store(_folder, NullLogger.Instance);
        var localizer = new Localizer();
        return (store, new Courier(
            store,
            _library,
            new SourceClient(_sources, Path.Combine(_folder, "cache"), _clock, NullLogger.Instance),
            new StoryResolver(_sources.Create(), TimeProvider.System, NullLogger<StoryResolver>.Instance),
            new MessageWriter(localizer),
            Ai.None(store),
            new ChannelList([new NtfyChannel(_ntfy.Http), new DiscordChannel(_discord.Http)]),
            new WebScreens(),
            localizer,
            () => "auto",
            _clock,
            NullLogger<Courier>.Instance));
    }
}

using System.Globalization;
using System.Net;
using Jellyfin.Plugin.NeverFin.Channels;
using Jellyfin.Plugin.NeverFin.Delivery;
using Jellyfin.Plugin.NeverFin.Localization;
using Jellyfin.Plugin.NeverFin.Messages;
using Jellyfin.Plugin.NeverFin.Sources;
using Jellyfin.Plugin.NeverFin.Storage;
using Jellyfin.Plugin.NeverFin.Story;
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
        => Assert.Equal(until is null ? null : Rome(until), Schedule.Hold(new Choices { QuietFrom = from, QuietTo = to }, Rome(now), _rome, []));

    [Fact]
    public void DailyLimit_CountsTheDayOfThePerson()
    {
        var choices = new Choices { MaxPerDay = 2 };
        var sent = new[] { Rome("2026-12-23T23:30"), Rome("2026-12-24T00:30") };
        Assert.Null(Schedule.Hold(choices, Rome("2026-12-24T13:00"), _rome, sent));
        Assert.Equal(Rome("2026-12-25T09:00"), Schedule.Hold(choices, Rome("2026-12-24T13:00"), _rome, [.. sent, Rome("2026-12-24T12:00")]));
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
        _courier.Reschedule(Guid.NewGuid()); // somebody else
        await _courier.WorkAsync(default);
        Assert.Empty(_ntfy.Requests);
        _courier.Reschedule(_anna);
        await _courier.WorkAsync(default);
        Assert.Single(_ntfy.Requests);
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
                s.Outbox.Add(one with { Id = Guid.NewGuid(), Content = one.Content! with { Title = $"Story {i}." } });
            }
        });
        _clock.Now = Rome("2026-12-24T19:00");
        await _courier.WorkAsync(default);
        var all = string.Concat(_ntfy.Requests.Select(r => r.Body.GetProperty("message").GetString()));
        Assert.InRange(_ntfy.Requests.Count, 2, 10);
        Assert.All(Enumerable.Range(0, 30), i => Assert.Contains($"Story {i}.", all, StringComparison.Ordinal));
        Assert.Empty(_store.Read(s => s.Outbox.ToList()));
    }

    [Fact]
    public void Together_HasTheSameId_WhenItIsTriedAgain()
    {
        var writer = new MessageWriter(new Localizer());
        var (a, b) = (Message.Notice("a"), Message.Notice("b"));
        Assert.Equal(a.Id, writer.Combine("en", [a]).Id);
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

    private static DateTimeOffset Rome(string local)
    {
        var time = DateTime.Parse(local, CultureInfo.InvariantCulture);
        return new DateTimeOffset(time, _rome.GetUtcOffset(time));
    }

    private static string Text(FakeWeb web) => web.Requests.Last().Body.GetRawText();

    private void Choose(Choices choices) => _store.Change(s => s.People[_anna] = new Preferences("en", choices with { Zone = "Europe/Rome" }));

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
            new StoryResolver(_sources.Create()),
            new MessageWriter(localizer),
            new ChannelList([new NtfyChannel(_ntfy.Http), new DiscordChannel(_discord.Http)]),
            localizer,
            () => "auto",
            _clock,
            NullLogger<Courier>.Instance));
    }
}

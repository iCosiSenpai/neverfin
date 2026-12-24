using System.Net;
using Jellyfin.Plugin.NeverFin.Delivery;
using Jellyfin.Plugin.NeverFin.Library;
using Jellyfin.Plugin.NeverFin.Localization;
using Jellyfin.Plugin.NeverFin.Messages;
using Jellyfin.Plugin.NeverFin.Sources;
using Jellyfin.Plugin.NeverFin.Storage;
using Jellyfin.Plugin.NeverFin.Story;
using Jellyfin.Plugin.NeverFin.Watching;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Jellyfin.Plugin.NeverFin.Tests;

public sealed class CourierTests : IAsyncLifetime
{
    private static readonly Guid _anna = Guid.NewGuid();
    private static readonly Guid _bimbo = Guid.NewGuid();
    private static readonly Guid _lastEpisode = Guid.NewGuid();

    private readonly string _folder = Directory.CreateTempSubdirectory("neverfin").FullName;
    private readonly FakeTelegram _telegram = new();
    private readonly FakeSources _sources = new();
    private readonly FakeLibrary _library = new();
    private readonly TestClock _clock = new();
    private Store _store;
    private Courier _courier;

    public CourierTests()
    {
        (_store, _courier) = Start();
        _store.SetBot(_telegram.Bot);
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

    [Fact]
    public async Task NoLinkedChat_IsNotCountedAsTold()
    {
        _store.Change(s => s.Links.Clear());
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
        _library.Restricted.Clear();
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
        _library.Item = new FinishedItem(1, 23, 371310, null, null, null); // Mushoku Tensei, whose season 2 is in the ID lists
        _library.Presence = Presence.Hidden;
        _courier.Finished(_anna, _lastEpisode, null);
        await _courier.WorkAsync(default);
        Assert.DoesNotContain("Season 2", Assert.Single(_telegram.Sent).Text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task AlreadyInTheLibrary_SaysSo()
    {
        _library.Item = new FinishedItem(1, 23, 371310, null, null, null);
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
        _store.Change(s => s.Links.Clear());
        _courier.RetryNow();
        await _courier.WorkAsync(default);
        Assert.Empty(_telegram.Sent);
        Link(_anna, 43, "it");
        await _courier.WorkAsync(default);
        Assert.Equal(43, Assert.Single(_telegram.Sent).Chat);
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
        Assert.Equal((0, 0, 0, 0, 0), _store.Read(s => (s.Links.Count, s.Finished.Count, s.Outbox.Count, s.Notified.Count, s.Activity.Count)));
    }

    [Fact]
    public async Task PopupThatFails_DoesNotStopTheMessage()
    {
        _library.PopupFails = true;
        _courier.Finished(_anna, _lastEpisode, "tv");
        await _courier.WorkAsync(default);
        Assert.Single(_telegram.Sent);
    }

    [Fact]
    public void MarksByHand_OneSeasonIsNews_ManyAreNot()
    {
        var marks = new MarkCollector(TimeSpan.FromSeconds(60));
        var (season, other, last) = (Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
        marks.Add(_anna, season, null, _clock.Now);
        marks.Add(_anna, season, last, _clock.Now.AddSeconds(1));
        marks.Add(_anna, season, null, _clock.Now.AddSeconds(30));
        Assert.Empty(marks.Take(_clock.Now.AddSeconds(89)));
        Assert.Equal([(_anna, last)], marks.Take(_clock.Now.AddSeconds(90)));
        Assert.True(marks.IsEmpty);

        marks.Add(_anna, season, last, _clock.Now);
        marks.Add(_anna, other, last, _clock.Now);
        marks.Add(_bimbo, season, null, _clock.Now); // not the last episode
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
            new StoryResolver(_sources.Create()),
            new MessageWriter(localizer),
            _telegram.Client,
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
        => _store.Change(s => s.Links.Add(new TelegramLink(user, chat, "x", language, _clock.Now)));

    private sealed class FakeLibrary : ILibrary
    {
        public string Language => "en-US";

        public HashSet<Guid> Restricted { get; } = [_bimbo];

        public FinishedItem Item { get; set; } = new(2, 13, 389597, null, null, null);

        public Presence Presence { get; set; }

        public bool PopupFails { get; set; }

        public List<(string Session, string Title, string Text)> Shown { get; } = [];

        public LibraryMedia? Read(Guid itemId)
            => itemId == _lastEpisode ? new LibraryMedia(Guid.NewGuid(), "Solo Leveling", true, Item) : null;

        public LibraryUser? GetUser(Guid userId)
            => userId == _anna || userId == _bimbo ? new LibraryUser("someone", Restricted.Contains(userId)) : null;

        public Presence Find(Guid userId, AnimeIds ids, int? episodes) => Presence;

        public Task<bool> ShowAsync(Guid userId, string sessionId, string title, string text, CancellationToken cancellationToken)
        {
            if (PopupFails)
            {
                throw new InvalidOperationException("the session is gone");
            }

            Shown.Add((sessionId, title, text));
            return Task.FromResult(true);
        }
    }
}

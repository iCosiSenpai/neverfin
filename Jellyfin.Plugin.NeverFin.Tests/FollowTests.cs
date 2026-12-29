using System.Text.Json.Nodes;
using Jellyfin.Plugin.NeverFin.Channels;
using Jellyfin.Plugin.NeverFin.Delivery;
using Jellyfin.Plugin.NeverFin.Following;
using Jellyfin.Plugin.NeverFin.Library;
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

/// <summary>Following a series, its news, its buttons and the episodes that are missing. R-028, R-050 to R-053.</summary>
public sealed class FollowTests : IAsyncLifetime
{
    private const int SoloOne = 151807;
    private const int SoloTwo = 176496;
    private const int Beyond = 213846; // announced, without a date
    private const int SoloBook = 105398;
    private const int Titan = 20958; // the second season of another story

    private static readonly Guid _anna = Guid.NewGuid();
    private static readonly Guid _one = Guid.NewGuid();
    private static readonly Guid _two = Guid.NewGuid();
    private static readonly DateTimeOffset _today = new(2026, 12, 24, 12, 0, 0, TimeSpan.Zero);

    private readonly string _folder = Directory.CreateTempSubdirectory("neverfin").FullName;
    private readonly FakeTelegram _telegram = new();
    private readonly FakeWeb _ntfy = new();
    private readonly FakeSources _sources = new();
    private readonly TestClock _clock = new();
    private readonly FakeLibrary _library = new()
    {
        People = { [_anna] = false },
        Items = { [_one] = new FinishedItem(1, 12, 389597, null, null, null), [_two] = new FinishedItem(2, 13, 389597, null, null, null) },
    };

    private readonly Store _store;
    private readonly TelegramLinker _linker;
    private Courier _courier;

    public FollowTests()
    {
        var localizer = new Localizer();
        _store = new Store(_folder, NullLogger.Instance);
        _store.SetSettings("telegram", _telegram.Settings);
        _store.Change(s =>
        {
            s.Connect(new Connection(_anna, "telegram", "42", "@anna", "en", _clock.Now));
            s.People[_anna] = new Preferences("en");
        });
        _linker = new TelegramLinker(_telegram.Client, _store, localizer, _clock, NullLogger<TelegramLinker>.Instance);
        _courier = NewCourier();
    }

    private Series Mine => _store.Read(s => s.Series.OrderByDescending(x => x.At).First());

    private string Last => _telegram.Sent.Last().Text;

    public Task InitializeAsync() => Task.CompletedTask;

    public async Task DisposeAsync()
    {
        await _linker.CancelAsync();
        _courier.Dispose();
        _ntfy.Http.Dispose();
        await _telegram.DisposeAsync();
    }

    [Theory]
    [InlineData("NOT_YET_RELEASED", null, false, "", "announced")]
    [InlineData("NOT_YET_RELEASED", "2027-01-10", false, "", "dated")]
    [InlineData("NOT_YET_RELEASED", "2027-01-10", false, "a1", "dated")]
    [InlineData("NOT_YET_RELEASED", "2027-02-10", false, "a1 a1:2027-01-10", "dated")] // put off
    [InlineData("NOT_YET_RELEASED", "2027-01", false, "a1 a1:2027-01-10", null)] // it says less than before
    [InlineData("NOT_YET_RELEASED", "2027-01-10", false, "a1 a1:2027-01", "dated")] // it says more
    [InlineData("NOT_YET_RELEASED", "2027", false, "a1", null)]
    [InlineData("NOT_YET_RELEASED", "2027-01-10", false, "a1 a1:2027-01-10", null)]
    [InlineData("RELEASING", "2026-12-20", false, "a1 a1:2026-12-20", "out")]
    [InlineData("RELEASING", "2026-12-20", false, "a1 a1:2026-12-20 a1:out", null)]
    [InlineData("FINISHED", "2020-01-05", false, "", null)] // it did not come out now: only the link is new
    [InlineData("RELEASING", "2026-12-20", true, "a1", "here")] // one line, the one that matters most
    [InlineData("RELEASING", "2026-12-20", true, "a1 a1:out a1:here", null)]
    [InlineData("RELEASING", "2026-12-20", false, "a1 a1:out a1:here", null)] // the disk was not there for a moment
    [InlineData(null, null, false, "a1", null)]
    public void Compare_Anime(string? status, string? date, bool isHere, string known, string? expected)
    {
        var parts = date?.Split('-').Select(int.Parse).ToArray() ?? [];
        var anime = new AniListMedia { Id = 1, Status = status, StartDate = new AniListDate(parts.ElementAtOrDefault(0) is > 0 and var y ? y : null, parts.ElementAtOrDefault(1) is > 0 and var m ? m : null, parts.ElementAtOrDefault(2) is > 0 and var d ? d : null) };
        var story = new AnimeStory(9, false, [], [new WatchStory("SEQUEL", anime, null, isHere)]);
        var (news, now) = News.Compare(story, known.Split(' ', StringSplitOptions.RemoveEmptyEntries), _today, _ => true);
        Assert.Equal(expected, news.GetValueOrDefault("a1"));

        // Whatever was said, it is not said again; and what disappears and comes back is not new.
        Assert.Empty(News.Compare(story, now, _today, _ => true).New);
        Assert.Empty(News.Compare(story with { Watch = [] }, now, _today, _ => true).New);
        Assert.Equal(now, News.Compare(story with { Watch = [] }, now, _today, _ => true).Known);
    }

    [Theory]
    [InlineData("MangaUpdates", 16, "b5:15", "volume", "b5:16")]
    [InlineData("MangaUpdates", 15, "b5:15", null, "b5:15")]
    [InlineData("MangaUpdates", 3, "b5:15", null, "b5:15")] // somebody wrote it wrong: it will not be news when they put it right
    [InlineData("MangaUpdates", 15, "", null, "b5:15")]
    [InlineData("MangaUpdates", null, "b5:15", null, "b5:15")]
    [InlineData("MangaBaka", 40, "b5:15", null, "b5:15")] // it counts something else
    public void Compare_Volumes(string source, int? volumes, string known, string? expected, string after)
    {
        var book = new BookData(source, new Uri("https://x.example"), "x", "Manga", false, string.Empty, null, null, null, false, true, []);
        var story = new AnimeStory(9, false, [new BookStory(5, book, new SeasonEnd(Certainty.Missing, string.Empty), new BookLength(null, volumes))], []);
        var (news, now) = News.Compare(story, known.Split(' ', StringSplitOptions.RemoveEmptyEntries), _today, _ => true);
        Assert.Equal((expected, after), (news.GetValueOrDefault("b5"), string.Join(' ', now)));
    }

    /// <summary>The whole life of a sequel, one message for each thing that really happens.</summary>
    [Fact]
    public async Task Followed_HearsEveryStepOnce()
    {
        await FinishAsync(_two);
        Follow(SoloTwo);
        await RoundAsync();
        Assert.Single(_telegram.Sent); // "announced" was in the first message

        Sequel("NOT_YET_RELEASED", 2027, 1, 10);
        await RoundAsync(days: 2);
        Assert.Contains("News about Solo Leveling", Last, StringComparison.Ordinal);
        Assert.Contains("Beyond the System", Last, StringComparison.Ordinal);
        Assert.Contains("expected: 10 January 2027", Last, StringComparison.Ordinal);

        _sources.ChangeAnime = one => (one["relations"]!["edges"] as JsonArray)!.Clear(); // AniList loses it for a day
        await RoundAsync(days: 2);
        Sequel("NOT_YET_RELEASED", 2027, 1, 10);
        await RoundAsync(days: 2);
        Assert.Equal(2, _telegram.Sent.Count);

        Sequel("FINISHED", 2027, 1, 10);
        await RoundAsync(days: 20);
        Assert.Contains("it is out", Last, StringComparison.Ordinal);
        await RoundAsync(days: 20);
        Assert.Equal(3, _telegram.Sent.Count);
        Assert.Equal(3, _store.Read(s => s.Activity.Count(a => a.Kind == "sent")));
    }

    /// <summary>What arrives in the library is noticed at the next round, without waiting for the day of the series.</summary>
    [Fact]
    public async Task ArrivedInTheLibrary_IsToldAtOnce_AndOnce()
    {
        await FinishAsync(_one);
        Follow(SoloOne);
        await RoundAsync();
        Assert.Single(_telegram.Sent); // "Beyond the System" is the sequel of the sequel: old news, not told

        _library.Presence = Presence.Visible;
        var asked = _sources.Asked.Count;
        await RoundAsync(hours: 1);
        Assert.Contains("it is in your library", Last, StringComparison.Ordinal);
        Assert.Equal(2, _telegram.Sent.Count);
        Assert.True(_sources.Asked.Count > asked);

        asked = _sources.Asked.Count;
        await RoundAsync(hours: 1);
        Assert.Equal((2, asked + 1), (_telegram.Sent.Count, _sources.Asked.Count)); // only the list of IDs
    }

    [Fact]
    public async Task NewVolume_IsTold_UnlessTheBookWasRead()
    {
        await FinishAsync(_two);
        Follow(SoloTwo);
        await RoundAsync();
        var volumes = 16;
        _sources.ChangeBook = (_, book) => book["status"] = $"{volumes} Volumes (Ongoing)";
        await RoundAsync(days: 20);
        Assert.Contains("volume 16 is out in its home country", Last, StringComparison.Ordinal);

        _store.Change(s => s.Press(_anna, SoloTwo, Series.Read, true));
        volumes = 17;
        await RoundAsync(days: 20);
        Assert.Equal(2, _telegram.Sent.Count);
    }

    [Fact]
    public async Task NobodyFollows_NobodyIsAsked()
    {
        FollowOnlyWhenAsked();
        await FinishAsync(_two);
        var asked = _sources.Asked.Count;
        await RoundAsync(days: 30);
        Assert.Equal(asked, _sources.Asked.Count);
        Assert.False(Mine.IsFollowed);
    }

    /// <summary>A service that is down is not news, and does not make anything look new later.</summary>
    [Fact]
    public async Task ServiceDown_SaysNothing_AndTriesAgain()
    {
        await FinishAsync(_two);
        Follow(SoloTwo);
        await RoundAsync();
        var before = Mine;
        _sources.Instead["graphql.anilist.co"] = () => new HttpResponseMessage(System.Net.HttpStatusCode.InternalServerError);
        await RoundAsync(days: 20);
        Assert.Equal((before.NextCheck, 1), (Mine.NextCheck, _telegram.Sent.Count));
        _sources.Instead.Clear();
        await RoundAsync();
        Assert.True(Mine.NextCheck > _clock.Now);
        Assert.Single(_telegram.Sent);
    }

    /// <summary>A mistake with one person must not take the news of the others away.</summary>
    [Fact]
    public async Task OnePersonsMistake_DoesNotStopTheNewsOfTheOthers()
    {
        var bruno = Guid.NewGuid();
        await FinishAsync(_one);
        Follow(SoloOne);
        _library.People[bruno] = false;
        _store.Change(s =>
        {
            s.Connect(new Connection(bruno, "telegram", "43", "@bruno", "en", _clock.Now));
            s.People[bruno] = new Preferences("en");
            s.Series.Add(Mine with { UserId = bruno });
        });
        await RoundAsync();
        Assert.Single(_telegram.Sent);
        _library.Broken = _anna;
        _library.Presence = Presence.Visible;
        await RoundAsync(days: 20);
        Assert.Equal((2, 43), (_telegram.Sent.Count, _telegram.Sent.Last().Chat));
        _library.Broken = null;
        await RoundAsync();
        Assert.Equal((3, 42), (_telegram.Sent.Count, _telegram.Sent.Last().Chat));
    }

    /// <summary>Series that are over are looked at rarely, and not all on the same day. R-051.</summary>
    [Fact]
    public async Task NextCheck_DependsOnWhatCanHappen()
    {
        await FinishAsync(_two);
        Follow(SoloTwo);
        await RoundAsync();
        Assert.InRange((Mine.NextCheck!.Value - _clock.Now).TotalDays, 0.8, 1.2);

        Sequel("FINISHED", 2020, 1, 10);
        await RoundAsync(days: 2);
        Assert.InRange((Mine.NextCheck!.Value - _clock.Now).TotalDays, 11.8, 16.2);
        var asked = _sources.Asked.Count;
        await RoundAsync(days: 5);
        Assert.Equal(asked + 1, _sources.Asked.Count);
    }

    /// <summary>What was said about a season is still true for the next one, and only the last one is followed.</summary>
    [Fact]
    public async Task NextSeason_InheritsWhatWasSaid()
    {
        await FinishAsync(_one);
        Follow(SoloOne);
        _store.Change(s => s.Press(_anna, SoloOne, Series.Read, true));
        _clock.Now += TimeSpan.FromDays(3);
        await FinishAsync(_two);
        Assert.Equal((SoloTwo, "follow read"), (Mine.Anime, string.Join(' ', Mine.Marks)));
        Assert.Equal("read", string.Join(' ', _store.Read(s => s.Series.Single(x => x.Anime == SoloOne).Marks)));
        Assert.DoesNotContain("chapter", Last, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("Beyond the System", Last, StringComparison.Ordinal);
    }

    /// <summary>Who starts from the choices of the beginning follows what they finish, until they say no. D-016.</summary>
    [Fact]
    public async Task FollowedByItself_UntilThePersonStops()
    {
        await FinishAsync(_one);
        Assert.True(Mine.IsFollowed);
        _store.Change(s => s.Press(_anna, SoloOne, Series.Follow, false));
        _clock.Now += TimeSpan.FromDays(3);
        await FinishAsync(_two);
        Assert.Equal((SoloTwo, false, true), (Mine.Anime, Mine.IsFollowed, Mine.IsLeft));

        _store.Change(s => s.Press(_anna, SoloTwo, Series.Follow, true));
        Assert.DoesNotContain(_store.Read(s => s.Series.ToList()), s => s.IsLeft);
        Assert.Equal([SoloTwo], _store.Read(s => s.Series.Where(x => x.IsFollowed).Select(x => x.Anime).ToList()));
    }

    /// <summary>"I will write to you about it again" must be true; not for a series they had left.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task SkipTakenBack_FollowsAgain_UnlessTheyHadStopped(bool hadStopped)
    {
        await FinishAsync(_two);
        if (hadStopped)
        {
            _store.Change(s => s.Press(_anna, SoloTwo, Series.Follow, false));
        }

        _store.Change(s => s.Press(_anna, SoloTwo, Series.Skip, true));
        Assert.False(Mine.IsFollowed);
        _store.Change(s => s.Press(_anna, SoloTwo, Series.Skip, false));
        Assert.Equal((!hadStopped, false), (Mine.IsFollowed, Mine.IsSkipped));
    }

    [Fact]
    public async Task Skipped_SaysNothingMore()
    {
        _store.Change(s => s.People[_anna] = new Preferences("en", new Choices { When = Choices.Daily, Zone = "UTC" }));
        await FinishAsync(_one);
        Assert.Single(_store.Read(s => s.Outbox.ToList()));
        _store.Change(s => s.Press(_anna, SoloOne, Series.Skip, true));
        Assert.Empty(_store.Read(s => s.Outbox.ToList())); // also what was waiting
        await FinishAsync(_two);
        Assert.Empty(_store.Read(s => s.Outbox.ToList()));
        Assert.Equal("skipped", _store.Read(s => s.Activity[0].Reason));
    }

    [Theory]
    [InlineData(Choices.Everything, false, true)]
    [InlineData(Choices.Custom, true, true)]
    [InlineData(Choices.Custom, false, false)]
    [InlineData(Choices.Recommended, false, true)]
    [InlineData(Choices.Essential, true, false)]
    public async Task FollowsAll_IsAChoice(string profile, bool follow, bool expected)
    {
        _store.Change(s => s.People[_anna] = new Preferences("en", new Choices { Profile = profile, Follow = follow }));
        await FinishAsync(_two);
        Assert.Equal(expected, Mine.IsFollowed);
    }

    /// <summary>
    /// What was finished before NeverFin came is followed without a word; then only what really happens is told. Of a story
    /// only the season seen last is followed.
    /// </summary>
    [Fact]
    public async Task FinishedEarlier_IsFollowedInSilence()
    {
        var lycoris = Guid.NewGuid();
        _library.Items[lycoris] = new FinishedItem(1, 13, 414057, null, null, null);
        _library.SeenBefore[_one] = _today.AddYears(-1);
        _library.SeenBefore[_two] = _today.AddMonths(-1);
        _library.SeenBefore[lycoris] = _today.AddMonths(-2);
        Assert.Equal(3, (await NewShelf().AddEarlierAsync(_anna, default)).Added);
        Assert.Equal([SoloTwo, 143270], _store.Read(s => s.Series.Where(x => x.IsFollowed).OrderByDescending(x => x.At).Select(x => x.Anime).ToList()));
        Assert.Equal(0, (await NewShelf().AddEarlierAsync(_anna, default)).Added); // pressed twice

        await RoundAsync();
        Assert.Empty(_telegram.Sent);
        Sequel("NOT_YET_RELEASED", 2027, 1, 10);
        await RoundAsync(days: 2);
        Assert.Contains("expected: 10 January 2027", Assert.Single(_telegram.Sent).Text, StringComparison.Ordinal);
    }

    /// <summary>An anime that is not out yet can be followed: that it came out is the news.</summary>
    [Fact]
    public async Task AddedByHand_BeforeItIsOut_IsTold()
    {
        Sequel("NOT_YET_RELEASED", 2027, 1, 10);
        _sources.Extra.Add(new JsonObject { ["id"] = Beyond, ["type"] = "ANIME", ["status"] = "NOT_YET_RELEASED", ["title"] = new JsonObject { ["english"] = "Solo Leveling: Beyond the System" } });
        Assert.Equal(Shelf.Outcome.Added, await NewShelf().AddAsync(_anna, Beyond, default));
        Assert.Equal(Shelf.Outcome.Unknown, await NewShelf().AddAsync(_anna, 999_999_999, default));
        await RoundAsync();
        Assert.Empty(_telegram.Sent); // the page said it

        Sequel("FINISHED", 2027, 1, 10);
        await RoundAsync(days: 20);
        Assert.Contains("Beyond the System</a>: it is out", Last, StringComparison.Ordinal);
        await RoundAsync(days: 20);
        Assert.Single(_telegram.Sent);
    }

    /// <summary>The button of the page wins over what was said long ago, and a series that is there already is not there twice.</summary>
    [Fact]
    public async Task AddedByHand_WhatWasLeft_IsFollowedAgain()
    {
        await FinishAsync(_two);
        _store.Change(s => s.Press(_anna, SoloTwo, Series.Skip, true));
        Assert.Equal(Shelf.Outcome.Added, await NewShelf().AddAsync(_anna, SoloTwo, default));
        Assert.Equal((true, false, false, 2), (Mine.IsFollowed, Mine.IsSkipped, Mine.IsAdded, Mine.Season));
        _store.Change(s => s.Press(_anna, SoloTwo, Series.Follow, false));
        Assert.Equal(Shelf.Outcome.Added, await NewShelf().AddAsync(_anna, SoloOne, default));
        Assert.Equal([SoloOne], _store.Read(s => s.Series.Where(x => x.IsFollowed).Select(x => x.Anime).ToList()));
    }

    /// <summary>What the person has seen already is neither proposed nor news.</summary>
    [Fact]
    public async Task AlreadySeen_IsNotProposed()
    {
        _library.Presence = Presence.Seen;
        await FinishAsync(_one);
        Assert.Contains("Beyond the System", Last, StringComparison.Ordinal);
        Assert.DoesNotContain("Arise from the Shadow", Last, StringComparison.Ordinal);
        await RoundAsync();
        Assert.Single(_telegram.Sent);
    }

    /// <summary>Who watches something while it is on air knows that it came out: next week's episode is not that news.</summary>
    [Theory]
    [InlineData("finished")]
    [InlineData("earlier")]
    [InlineData("added")]
    public async Task WatchedEveryWeek_IsNotToldItCameOut(string how)
    {
        void Two(string status) => _sources.ChangeAnime = one =>
        {
            var edges = one["relations"]!["edges"]!.AsArray();
            edges.Where(e => (int)e!["node"]!["id"]! == Beyond).ToList().ForEach(e => edges.Remove(e));
            foreach (var node in edges.Select(e => e!["node"]!).Append(one).Where(n => (int)n["id"]! == SoloTwo))
            {
                node["status"] = status;
                node["startDate"] = new JsonObject { ["year"] = 2027, ["month"] = 1, ["day"] = 5 };
            }
        };
        Two(how == "finished" ? "NOT_YET_RELEASED" : "RELEASING");
        _library.SeenBefore[_one] = _today.AddYears(-1);
        _library.Presence = how == "finished" ? Presence.Absent : Presence.Seen;
        await (how switch
        {
            "finished" => FinishAsync(_one),
            "earlier" => NewShelf().AddEarlierAsync(_anna, default),
            _ => NewShelf().AddAsync(_anna, SoloTwo, default),
        });
        await RoundAsync();
        var told = _telegram.Sent.Count;
        _clock.Now = new DateTimeOffset(2027, 1, 5, 23, 0, 0, TimeSpan.Zero);
        Two("RELEASING");
        _library.Presence = Presence.Seen; // the first episode arrived and was watched on the same evening
        await RoundAsync();
        await RoundAsync(days: 2);
        _library.Presence = Presence.Visible; // the next one
        await RoundAsync(days: 5);
        await RoundAsync(days: 2);
        Assert.Equal(told, _telegram.Sent.Count);
    }

    /// <summary>One piece of news may be of two kinds: hiding one of them does not hide the other.</summary>
    [Theory]
    [InlineData("here", "out")]
    [InlineData("dated", "announced")]
    [InlineData("volume", "here")]
    public void HiddenKind_DoesNotHideTheOther(string hidden, string expected)
    {
        var choices = Choices.SpellOut(Choices.Recommended) with { HiddenNews = [hidden] };
        var anime = expected == "announced"
            ? new AniListMedia { Id = 1, Status = "NOT_YET_RELEASED", StartDate = new AniListDate(2027, 4, 5) }
            : new AniListMedia { Id = 1, Status = "RELEASING", StartDate = new AniListDate(2026, 12, 20) };
        var story = new AnimeStory(9, false, [], [new WatchStory("SEQUEL", anime, null, expected != "announced")]);
        var (news, _) = News.Compare(story, expected == "announced" ? [] : ["a1", "a1:2026-12-20"], _today, _ => true, choices.WantsNews);
        Assert.Equal(expected, news["a1"]);
        Assert.Single(choices.Keep(story, news).Watch);
    }

    /// <summary>The film that tells the first season again is the one before the second, on AniList: it is not news to anybody.</summary>
    [Fact]
    public async Task RecapOfWhatWasSeen_IsNotProposed()
    {
        await FinishAsync(_one);
        Assert.Contains("Arise from the Shadow", Last, StringComparison.Ordinal);
        Assert.DoesNotContain("ReAwakening", Last, StringComparison.Ordinal);
    }

    /// <summary>An old season that is added does not take the place of the one seen last.</summary>
    [Fact]
    public async Task FinishedEarlier_LeavesTheLastSeasonInItsPlace()
    {
        await FinishAsync(_two);
        _library.SeenBefore[_one] = _today.AddYears(-1);
        _library.SeenBefore[_two] = _today;
        Assert.Equal((1, 0), await NewShelf().AddEarlierAsync(_anna, default) is var (added, left, unclear) && unclear.Count == 0 ? (added, left) : default);
        Assert.Equal([SoloTwo], _store.Read(s => s.Series.Where(x => x.IsFollowed).Select(x => x.Anime).ToList()));
        Assert.Equal(2, _store.Read(s => s.Series.Count));
    }

    /// <summary>What does not fit in one go is said, and comes with the next one. So is what nobody can tell.</summary>
    [Fact]
    public async Task FinishedEarlier_MoreThanOneGo()
    {
        var known = JsonNode.Parse(FakeSources.Fixture("anilist.json"))!.AsArray().Select(m => (int)m!["id"]!).ToHashSet();
        var many = JsonNode.Parse(FakeSources.Fixture("anime-ids.json"))!.AsArray().Select(e => (int?)e!["anilist_id"]).OfType<int>().Distinct().Where(i => i is not (SoloOne or SoloTwo)).ToList();
        foreach (var (id, i) in many.Select((id, i) => (id, i)))
        {
            var item = Guid.NewGuid();
            _library.Items[item] = new FinishedItem(null, 0, null, null, id, null);
            _library.SeenBefore[item] = _today.AddDays(-i);
            if (!known.Contains(id))
            {
                _sources.Extra.Add(new JsonObject { ["id"] = id, ["type"] = "ANIME", ["status"] = "FINISHED", ["title"] = new JsonObject { ["english"] = "A" + id } });
            }
        }

        var first = await NewShelf().AddEarlierAsync(_anna, default);
        var second = await NewShelf().AddEarlierAsync(_anna, default);
        Assert.Equal(many.Count - 100, first.Left);
        Assert.InRange(first.Added, 90, 100); // some are on air
        Assert.InRange(second.Added, first.Left - 3, first.Left);
        Assert.Equal(0, second.Left);
    }

    /// <summary>Two parts in the same season of the library: each line speaks of its own.</summary>
    [Fact]
    public async Task Describe_TheSeasonHasGrown_StillSpeaksOfThatPart()
    {
        await FinishAsync(_one);
        var before = await _courier.DescribeAsync(Mine, "en", default);
        _library.Items[_one] = new FinishedItem(1, 25, 389597, null, null, null);
        var after = await _courier.DescribeAsync(Mine, "en", default);
        Assert.Equal(before!.Sections.SelectMany(s => s.Lines).Select(l => l.Text + l.Rest), after!.Sections.SelectMany(s => s.Lines).Select(l => l.Text + l.Rest));
    }

    /// <summary>The versions before 0.10.0 did not write which season of the library it was, but what the admin says still counts.</summary>
    [Fact]
    public async Task Describe_AnOldSeries_UsesTheCorrection()
    {
        await FinishAsync(_two);
        _store.Change(s => s.Corrections.Add(new Correction(_two, Mine.Title, _library.Items[_two], null, null, 150, null)));
        static string All(Message? message) => string.Join('\n', message!.Sections.SelectMany(s => s.Lines).Select(l => l.Text + l.Rest));
        Assert.Contains("From chapter 151", All(await _courier.DescribeAsync(Mine, "en", default)), StringComparison.Ordinal);
        Assert.Contains("From chapter 151", All(await _courier.DescribeAsync(Mine with { ItemId = null }, "en", default)), StringComparison.Ordinal);
        _store.Change(s => s.Press(_anna, SoloTwo, Series.Read, true));
        Assert.DoesNotContain("From chapter", All(await _courier.DescribeAsync(Mine, "en", default)), StringComparison.Ordinal);
    }

    /// <summary>AniList lists more, but they have seen it: "nothing else" would not be true.</summary>
    [Fact]
    public async Task RestAlreadySeen_IsSaid()
    {
        _sources.ChangeAnime = one =>
        {
            var edges = one["relations"]!["edges"]!.AsArray();
            edges.Where(e => (int)e!["node"]!["id"]! == Beyond).ToList().ForEach(e => edges.Remove(e));
        };
        _library.Presence = Presence.Seen;
        await FinishAsync(_one);
        Assert.DoesNotContain("lists nothing else", Last, StringComparison.Ordinal);
        Assert.Contains("already seen the rest", Last, StringComparison.Ordinal);
    }

    /// <summary>A child is not told what is not in their library, but the day it comes it is news, however old it is.</summary>
    [Theory]
    [InlineData(Presence.Absent)]
    [InlineData(Presence.Hidden)]
    public async Task UnderLimits_AnOldSeasonThatArrives_IsNews(Presence before)
    {
        _library.People[_anna] = true;
        _library.Presence = before;
        _store.Change(s => s.Remember(new Series(_anna, SoloOne, "Solo Leveling", 1, _today.AddDays(-10), [], [SoloTwo], []) { IsFollowed = true, NextCheck = _today }));
        await RoundAsync();
        await RoundAsync(days: 20);
        Assert.Empty(_telegram.Sent);
        _library.Presence = Presence.Visible;
        await RoundAsync();
        Assert.Contains("Arise from the Shadow", Last, StringComparison.Ordinal);
        await RoundAsync(days: 20);
        Assert.Single(_telegram.Sent);
    }

    /// <summary>The versions before 0.10.0 did not write which season it was: the limits that came later count all the same.</summary>
    [Fact]
    public async Task UnderLimits_AnOldSeriesThatIsHidden_IsNotNamed()
    {
        await FinishAsync(_two);
        _library.People[_anna] = true;
        _library.Found = [new LibraryEntry(_two, Mine.Title, 2, 2025)];
        var old = Mine with { ItemId = null };
        Assert.False(_library.IsHidden(_library.GetUser(_anna)!, old));
        _library.Secret.Add(_two);
        Assert.True(_library.IsHidden(_library.GetUser(_anna)!, old));
    }

    /// <summary>Four parts without a book, the last one finished with 0.9.2: only the others show that it is one story, and they had left it.</summary>
    [Theory]
    [InlineData(Series.Skip, true)]
    [InlineData(Series.Follow, false)]
    public async Task FinishedEarlier_DoesNotTakeUpWhatWasLeft(string mark, bool isOn)
    {
        Chain(900001, 4);
        for (var i = 0; i < 3; i++)
        {
            Film(900001 + i, _today.AddYears(-3 + i));
        }

        _store.Change(s =>
        {
            s.Remember(new Series(_anna, 900004, "A", null, _today.AddDays(-3), [], [900003], ["a900003"]) { IsFollowed = true });
            s.Press(_anna, 900004, mark, isOn);
        });
        Assert.Equal(3, (await NewShelf().AddEarlierAsync(_anna, default)).Added);
        Assert.All(_store.Read(s => s.Series.ToList()), x => Assert.Equal((false, mark == Series.Skip, mark == Series.Follow), (x.IsFollowed, x.IsSkipped, x.IsLeft)));
    }

    /// <summary>Two far parts of a story, one followed without asking and one they are not interested in: what they said counts.</summary>
    [Fact]
    public async Task FinishedEarlier_NotInterested_WinsOverFollowedByItself()
    {
        Chain(900001, 5);
        for (var i = 1; i < 4; i++)
        {
            Film(900001 + i, _today.AddYears(-3).AddDays(i));
        }

        _store.Change(s =>
        {
            s.Remember(new Series(_anna, 900001, "A", null, _today.AddDays(-5), [], [900002], ["a900002"]) { IsFollowed = true });
            s.Remember(new Series(_anna, 900005, "A", null, _today.AddDays(-3), [], [900004], ["a900004"]) { IsFollowed = true });
            s.Press(_anna, 900005, Series.Skip, true);
        });
        Assert.Equal(3, (await NewShelf().AddEarlierAsync(_anna, default)).Added);
        Assert.All(_store.Read(s => s.Series.ToList()), x => Assert.Equal((false, true), (x.IsFollowed, x.IsSkipped)));
    }

    /// <summary>The library was made again: the series are found under their new IDs, and do not take the place of the others.</summary>
    [Fact]
    public async Task FinishedEarlier_TheLibraryWasMadeAgain_FindsThemUnderTheNewIds()
    {
        await FinishAsync(_two);
        _store.Change(s => s.Series = s.Series.ConvertAll(x => x with { ItemId = Guid.NewGuid() }));
        _library.SeenBefore[_two] = _today;
        Assert.Equal(0, (await NewShelf().AddEarlierAsync(_anna, default)).Added);
        Assert.Equal(_two, Mine.ItemId);
    }

    /// <summary>More seasons than are kept when nobody says anything about them: pressing again gets to the end.</summary>
    [Fact]
    public async Task FinishedEarlier_ManySeasons_GetsToTheEnd()
    {
        for (var i = 0; i < 60; i++)
        {
            Chain(800000 + (i * 10), 4);
            for (var j = 0; j < 4; j++)
            {
                Film(800000 + (i * 10) + j, _today.AddDays(-(i * 10) - (4 - j)));
            }
        }

        var presses = new List<(int, int)>();
        for (var i = 0; i < 4; i++)
        {
            var (added, left, _) = await NewShelf().AddEarlierAsync(_anna, default);
            presses.Add((added, left));
        }

        Assert.Equal([(100, 140), (100, 40), (40, 0), (0, 0)], presses);
        Assert.Equal((240, 60), _store.Read(s => (s.Series.Count, s.Series.Count(x => x.IsFollowed))));
    }

    /// <summary>A season that could be more than one is named to who asks, and the admin finds it among what needs a word: once, however many times they press.</summary>
    [Fact]
    public async Task FinishedEarlier_ASeasonThatIsNotClear_IsLeftForTheAdmin()
    {
        var item = Guid.NewGuid();
        _library.Items[item] = new FinishedItem(9, 3, 389597, null, null, null); // no season nine there
        _library.SeenBefore[item] = _today;
        for (var i = 0; i < 2; i++)
        {
            Assert.Equal(["Solo Leveling"], (await NewShelf().AddEarlierAsync(_anna, default)).Unclear);
        }

        Assert.Equal([new UnclearSeason(item, "Solo Leveling S9")], _store.Read(s => s.Unclear.ToList()));
        Assert.Empty(_store.Read(s => s.Activity.ToList())); // what happened to them is another thing

        // Somebody put its episodes in order: it is clear now, and leaves the list.
        _library.Items[item] = _library.Items[_two];
        Assert.Equal(1, (await NewShelf().AddEarlierAsync(_anna, default)).Added);
        Assert.Empty(_store.Read(s => s.Unclear.ToList()));
    }

    /// <summary>A season too new for the lists of IDs is found through the one before, here as at the end of a season.</summary>
    [Fact]
    public async Task FinishedEarlier_ASeasonTooNewForTheLists_IsAdded()
    {
        const int SoloThree = 900003;
        JsonObject Third() => new()
        {
            ["id"] = SoloThree,
            ["type"] = "ANIME",
            ["format"] = "TV",
            ["status"] = "FINISHED",
            ["episodes"] = 12,
            ["title"] = new JsonObject { ["english"] = "Solo Leveling Season 3" },
            ["startDate"] = new JsonObject { ["year"] = 2026, ["month"] = 1, ["day"] = 1 },
        };
        _sources.Extra.Add(Third());
        _sources.ChangeAnime = m =>
        {
            if ((int)m["id"]! == SoloTwo)
            {
                m["relations"]!["edges"]!.AsArray().Add(new JsonObject { ["relationType"] = "SEQUEL", ["node"] = Third() });
            }
        };
        var item = Guid.NewGuid();
        _library.Items[item] = new FinishedItem(3, 12, 389597, null, null, null);
        _library.SeenBefore[item] = _today;
        var (added, _, unclear) = await NewShelf().AddEarlierAsync(_anna, default);
        Assert.Equal((1, 0, SoloThree), (added, unclear.Count, Mine.Anime));
    }

    /// <summary>However many seasons are not clear, the others are reached: by pressing again, and without being told to press for ever.</summary>
    [Theory]
    [InlineData(130)]
    [InlineData(620)]
    public async Task FinishedEarlier_ManyThatAreNotClear_DoNotHideTheOthers(int count)
    {
        for (var i = 0; i < count; i++)
        {
            var item = Guid.NewGuid();
            _library.Items[item] = new FinishedItem(9 + i, 3, 389597, null, null, null);
            _library.SeenBefore[item] = _today.AddDays(-i);
        }

        _library.SeenBefore[_two] = _today.AddYears(-3);
        var presses = new List<(int Added, int Left)>();
        do
        {
            var (added, left, _) = await NewShelf().AddEarlierAsync(_anna, default);
            presses.Add((added, left));
        }
        while (presses[^1].Left > 0 && presses.Count < 10);

        Assert.Equal((1, 0), presses[^1]);
        Assert.Equal(count, _store.Read(s => s.Unclear.Count));
    }

    /// <summary>What was said with 0.10.0 did not say of which series.</summary>
    [Fact]
    public async Task Correction_FromBefore_IsForTheWholeSeriesToo()
    {
        var (one, two, series) = (Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
        _library.Items[one] = new FinishedItem(1, 12, null, null, null, null);
        _library.Items[two] = new FinishedItem(2, 13, null, null, null, null);
        (_library.SeriesOf[one], _library.SeriesOf[two]) = (series, series);
        _store.Change(s => s.Corrections.Add(new Correction(one, "Solo Leveling", _library.Items[one], SoloOne, null, null, null)));
        using var stop = new CancellationTokenSource();
        await _courier.StartAsync(stop.Token);
        for (var i = 0; i < 100 && _store.Read(s => s.Corrections[0].SeriesId) is null; i++)
        {
            await Task.Delay(20);
        }

        await _courier.StopAsync(default);
        Assert.Equal(series, _store.Read(s => s.Corrections[0].SeriesId));
        await FinishAsync(two);
        Assert.Equal(SoloTwo, Mine.Anime);
    }

    /// <summary>Films of the family and series that are not anime never take the place of what can be added.</summary>
    [Fact]
    public async Task FinishedEarlier_ManyThatAreNotAnime_DoNotHideTheOthers()
    {
        for (var i = 0; i < 120; i++)
        {
            var film = Guid.NewGuid();
            _library.Items[film] = new FinishedItem(null, 0, null, null, null, null) { Name = new LibraryName("Holidays " + i, null, 2020, true) };
            _library.SeenBefore[film] = _today.AddDays(-i);
        }

        _library.SeenBefore[_two] = _today.AddYears(-3);
        var (added, left, unclear) = await NewShelf().AddEarlierAsync(_anna, default);
        Assert.Equal((1, 0, 0), (added, left, unclear.Count));
    }

    /// <summary>The library does not know what they are, and the admin said it: two series, each its own.</summary>
    [Fact]
    public async Task FinishedEarlier_WithoutAnId_TheCorrectionCounts()
    {
        foreach (var anime in new[] { SoloOne, SoloTwo })
        {
            var item = Guid.NewGuid();
            _library.Items[item] = new FinishedItem(1, 12, null, null, null, null);
            _library.SeenBefore[item] = _today.AddYears(-1);
            _store.Change(s => s.Corrections.Add(new Correction(item, "Solo Leveling", _library.Items[item], anime, null, null, null)));
        }

        Assert.Equal(2, (await NewShelf().AddEarlierAsync(_anna, default)).Added);
    }

    /// <summary>No ID and a title that AniList does not have: the admin says what the first season is, and the second is known too.</summary>
    [Fact]
    public async Task WithoutAnId_OneCorrection_IsForTheWholeSeries()
    {
        LibraryName name = new("A title of our own", null, 2024, false);
        var (one, two, again) = (Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
        _library.Items[one] = new FinishedItem(1, 12, null, null, null, null) { Name = name };
        _library.Items[two] = new FinishedItem(2, 13, null, null, null, null) { Name = name };
        _library.Items[again] = _library.Items[one];
        await FinishAsync(two);
        Assert.Empty(_store.Read(s => s.Series.ToList()));

        _store.Change(s => s.Corrections.Add(new Correction(one, "Solo Leveling", _library.Items[one], SoloOne, null, null, null)));
        await FinishAsync(two);
        Assert.Equal(SoloTwo, Mine.Anime);

        // The library was made again: the title and the year say that it is the same series.
        Assert.Equal(SoloOne, _store.Read(s => s.FindCorrection(_library.Read(again)!))?.Anime);
        foreach (var year in new int?[] { 1999, null })
        {
            _library.Items[again] = _library.Items[one] with { Name = name with { Year = year } };
            Assert.Null(_store.Read(s => s.FindCorrection(_library.Read(again)!)));
            Assert.Null(_store.Read(s => s.Complete(_library.Read(again)!)).Finished.Kin);
        }
    }

    /// <summary>Two series with one title and no year, such as an anime and its version with actors: only the library can tell them apart.</summary>
    [Fact]
    public async Task WithoutAnId_TwoWithTheSameTitle_DoNotShareACorrection()
    {
        var (one, two, other, series) = (Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
        _library.Items[one] = _library.Items[other] = new FinishedItem(1, 12, null, null, null, null);
        _library.Items[two] = new FinishedItem(2, 13, null, null, null, null);
        (_library.SeriesOf[one], _library.SeriesOf[two], _library.SeriesOf[other]) = (series, series, Guid.NewGuid());
        _store.Change(s => s.Corrections.Add(new Correction(one, "Solo Leveling", _library.Items[one], SoloOne, null, null, null) { SeriesId = series }));
        await FinishAsync(other);
        Assert.Empty(_store.Read(s => s.Series.ToList()));
        await FinishAsync(two);
        Assert.Equal(SoloTwo, Mine.Anime);
    }

    /// <summary>The title was understood, and it is about the book that nobody answers: that is written like for all the others.</summary>
    [Fact]
    public async Task OnlyATitle_AnotherSourceIsDown_IsSaid()
    {
        var item = Guid.NewGuid();
        _library.Items[item] = new FinishedItem(1, 12, null, null, null, null) { Name = new LibraryName("Solo Leveling", null, 2024, false) };
        _sources.Instead["api.mangabaka.org"] = () => new HttpResponseMessage(System.Net.HttpStatusCode.InternalServerError);
        await FinishAsync(item);
        Assert.Equal(("waiting", "sources"), _store.Read(s => (s.Activity[0].Kind, s.Activity[0].Reason)));
    }

    /// <summary>A film of the family has only a title: while AniList is down nobody knows that, and nothing is written about it.</summary>
    [Fact]
    public async Task OnlyATitle_AniListIsDown_WaitsWithoutAWord()
    {
        var film = Guid.NewGuid();
        _library.Items[film] = new FinishedItem(null, 0, null, null, null, null) { Name = new LibraryName("Holidays", null, 2020, true) };
        _sources.Instead["graphql.anilist.co"] = () => new HttpResponseMessage(System.Net.HttpStatusCode.InternalServerError);
        await FinishAsync(film);
        Assert.Equal((1, 0), _store.Read(s => (s.Finished.Count, s.Activity.Count)));
    }

    /// <summary>The titles could not be looked for: it is not true that there is nothing else.</summary>
    [Fact]
    public async Task FinishedEarlier_AniListIsDown_SaysSo()
    {
        var item = Guid.NewGuid();
        _library.Items[item] = new FinishedItem(1, 12, null, null, null, null) { Name = new LibraryName("Something", null, 2020, false) };
        _library.SeenBefore[item] = _today;
        _sources.Instead["graphql.anilist.co"] = () => new HttpResponseMessage(System.Net.HttpStatusCode.InternalServerError);
        await Assert.ThrowsAsync<SourceException>(() => NewShelf().AddEarlierAsync(_anna, default));
    }

    /// <summary>Somebody else is forgotten while the sources answer: it has nothing to do with this person.</summary>
    [Fact]
    public async Task AddedWhileSomebodyElseIsForgotten_Stays()
    {
        _sources.ChangeAnime = _ => _store.Forget(Guid.NewGuid(), "somebody");
        Assert.Equal(Shelf.Outcome.Added, await NewShelf().AddAsync(_anna, SoloOne, default));
        Assert.Single(_store.Read(s => s.Series.ToList()));
    }

    /// <summary>Two series with the same name in the library: what was said about one is not about the other.</summary>
    [Fact]
    public async Task Describe_ANamesake_DoesNotTakeItsCorrection()
    {
        await FinishAsync(_two);
        _store.Change(s => s.Corrections.Add(new Correction(Guid.NewGuid(), Mine.Title, new FinishedItem(2, 13, 999, null, null, null), null, null, 150, null)));
        async Task<string> OldAsync() => string.Join('\n', (await _courier.DescribeAsync(Mine with { ItemId = null }, "en", default))!.Sections.SelectMany(s => s.Lines).Select(l => l.Text));
        Assert.Contains("chapter 151", await OldAsync(), StringComparison.Ordinal);
        _library.Found = [new LibraryEntry(_two, Mine.Title, 2, 2024), new LibraryEntry(Guid.NewGuid(), Mine.Title, 2, 2010)];
        Assert.DoesNotContain("chapter 151", await OldAsync(), StringComparison.Ordinal);
    }

    private void Chain(int from, int count)
    {
        static JsonObject Node(int id) => new() { ["id"] = id, ["type"] = "ANIME", ["format"] = "TV", ["status"] = "FINISHED", ["source"] = "ORIGINAL", ["title"] = new JsonObject { ["english"] = "A" + id }, ["startDate"] = new JsonObject { ["year"] = 2000 + (id % 10), ["month"] = 1, ["day"] = 1 } };
        for (var i = from; i < from + count; i++)
        {
            var edges = new JsonArray();
            foreach (var (relation, other) in new[] { ("PREQUEL", i - 1), ("SEQUEL", i + 1) }.Where(r => r.Item2 >= from && r.Item2 < from + count))
            {
                edges.Add(new JsonObject { ["relationType"] = relation, ["node"] = Node(other) });
            }

            var one = Node(i);
            one["relations"] = new JsonObject { ["edges"] = edges };
            _sources.Extra.Add(one);
        }
    }

    private void Film(int anime, DateTimeOffset seenAt)
    {
        var item = Guid.NewGuid();
        _library.Items[item] = new FinishedItem(null, 0, null, null, anime, null);
        _library.SeenBefore[item] = seenAt;
    }

    /// <summary>The limits came after the season was finished: not even its title is said any more, and nobody is asked about it.</summary>
    [Fact]
    public async Task HiddenLater_IsNotNamedAnyMore()
    {
        await FinishAsync(_two);
        Sequel("NOT_YET_RELEASED", 2027, 1, 10);
        _library.Secret.Add(_two);
        Assert.Null(await _courier.DescribeAsync(Mine, "en", default));
        var asked = _sources.Asked.Count(a => a.Contains("anilist", StringComparison.Ordinal));
        await RoundAsync(days: 20);
        Assert.Single(_telegram.Sent);
        Assert.Equal(asked, _sources.Asked.Count(a => a.Contains("anilist", StringComparison.Ordinal)));

        _library.Secret.Clear();
        _store.Change(s => s.People[_anna] = new Preferences("en", new Choices { When = "daily", Hour = 20 }));
        await RoundAsync(days: 1); // the news waits for the evening
        Assert.NotEmpty(_store.Read(s => s.Outbox.ToList()));
        _library.Secret.Add(_two);
        await RoundAsync(days: 1);
        Assert.Single(_telegram.Sent);
    }

    /// <summary>Whoever asks to be forgotten while an anime is being added stays forgotten.</summary>
    [Fact]
    public async Task Forgotten_WhileAdding_StaysForgotten()
    {
        _library.SeenBefore[_one] = _today.AddYears(-1);
        _sources.ChangeAnime = _ => _store.Forget(_anna, "anna");
        await NewShelf().AddAsync(_anna, SoloOne, default);
        await NewShelf().AddEarlierAsync(_anna, default);
        Assert.Empty(_store.Read(s => s.Series.ToList()));
    }

    /// <summary>Each anime added by hand is looked at from time to time: there is a limit, and leaving some makes room.</summary>
    [Fact]
    public async Task AddedByHand_NotWithoutEnd()
    {
        _store.Change(s =>
        {
            for (var i = 1; i <= Shelf.MaxAdded; i++)
            {
                s.Series.Add(new Series(_anna, i, "x", null, _today, [], [], []) { IsAdded = true, IsFollowed = true });
            }
        });
        Assert.Equal(Shelf.Outcome.Full, await NewShelf().AddAsync(_anna, SoloOne, default));
        Assert.Equal(Shelf.Outcome.Added, await NewShelf().AddAsync(_anna, 7, default)); // it is there already
        _store.Press(_anna, 7, Series.Follow, false);
        Assert.Equal(Shelf.Outcome.Added, await NewShelf().AddAsync(_anna, SoloOne, default));
    }

    /// <summary>The stories in one pass are the same as those found one at a time.</summary>
    [Fact]
    public void ByStory_FindsTheSameStories()
    {
        var random = new Random(7);
        int[] Some(int from) => [.. Enumerable.Range(0, random.Next(3)).Select(_ => from + random.Next(60))];
        for (var round = 0; round < 50; round++)
        {
            var state = new State { Series = [.. Enumerable.Range(0, 40).Select(i => new Series(_anna, i, "x", i, _today, Some(1000), Some(0), []))] };
            var stories = Series.ByStory(state.Series);
            Assert.Equal(state.Series.OrderBy(s => s.Anime), stories.SelectMany(s => s).OrderBy(s => s.Anime));
            Assert.All(stories, s => Assert.Equal(state.SameStory(s[0]).Select(x => x.Anime).Order(), s.Select(x => x.Anime)));
            Assert.Equal(stories.Select(s => s[0].Anime).Order(), stories.Select(s => s[0].Anime));
        }
    }

    /// <summary>The kinds of news and of works a person does not want are known all the same: changing their mind brings no old news.</summary>
    [Fact]
    public async Task HiddenNews_AreNotToldLaterEither()
    {
        var choices = Choices.SpellOut(Choices.Recommended);
        void Choose(Choices now) => _store.Change(s => s.People[_anna] = new Preferences("en", now));
        Choose(choices with { HiddenNews = [News.Dated] });
        await FinishAsync(_two);
        Sequel("NOT_YET_RELEASED", 2027, 1, 10);
        await RoundAsync(days: 2);
        Assert.Single(_telegram.Sent);
        Assert.Equal(("quiet", "unwanted"), _store.Read(s => (s.Activity[0].Kind, s.Activity[0].Reason)));
        Choose(choices);
        await RoundAsync(days: 2);
        Assert.Single(_telegram.Sent);

        Choose(choices with { HiddenWorks = [Choices.Seasons] });
        Sequel("FINISHED", 2027, 1, 10);
        await RoundAsync(days: 20);
        Assert.Single(_telegram.Sent);
    }

    /// <summary>What comes next, for somebody who asks from the page: also for a series that is not in the library.</summary>
    [Fact]
    public async Task Describe_SaysWhatComesNext()
    {
        await FinishAsync(_two);
        static string All(Message? message) => string.Join('\n', message!.Sections.SelectMany(s => s.Lines).Select(l => l.Text + l.Rest));
        Assert.Contains("From chapter 111", All(await _courier.DescribeAsync(Mine, "en", default)), StringComparison.Ordinal);
        Assert.Contains("Dal capitolo 111", All(await _courier.DescribeAsync(Mine with { ItemId = null }, "it", default)), StringComparison.Ordinal);
        _library.Items.Remove(_two); // deleted after it was seen
        Assert.Contains("From chapter 111", All(await _courier.DescribeAsync(Mine, "en", default)), StringComparison.Ordinal);
        _library.People[_anna] = true;
        Assert.DoesNotContain("Beyond", All(await _courier.DescribeAsync(Mine, "en", default)), StringComparison.Ordinal);
    }

    /// <summary>The last episodes are not in the library: it is said once, and the end is told when it comes. R-053.</summary>
    [Fact]
    public async Task LastEpisodesMissing_AreNamed_AndTheEndIsToldLater()
    {
        // Two folders that say the same: TheTVDB and TMDB cut this season at the same point.
        _library.Items[_two] = new FinishedItem(2, 9, 389597, null, null, null);
        _library.Episodes[_two] = [.. Enumerable.Range(1, 9).Where(n => n != 4)];
        await FinishAsync(_two);
        Assert.Contains("season 2: it does not end here", Last, StringComparison.Ordinal);
        Assert.Contains("has 13 episodes", Last, StringComparison.Ordinal);
        Assert.Contains("4, 10-13", Last, StringComparison.Ordinal);
        Assert.Empty(_store.Read(s => s.Series.ToList()));

        await FinishAsync(_two);
        Assert.Single(_telegram.Sent);
        _library.Items[_two] = new FinishedItem(2, 13, 389597, null, null, null);
        _library.Episodes.Clear();
        await FinishAsync(_two);
        Assert.Contains("From chapter 111", Last, StringComparison.Ordinal);
    }

    /// <summary>
    /// AniList counts recaps and an episode 0 that others keep among the specials. Real ones: Monogatari Second Season,
    /// Mushishi Zoku Shou. Nobody can tell whether the end is missing, so the message says that too, and the real end is
    /// still told when it comes.
    /// </summary>
    [Theory]
    [InlineData(1, 12)]
    [InlineData(1, 10)]
    [InlineData(0, 12)]
    public async Task EndThatIsCountedDifferently_IsToBeConfirmed(int first, int last)
    {
        _library.Items[_two] = new FinishedItem(2, last, 389597, null, null, null);
        _library.Episodes[_two] = [.. Enumerable.Range(first, last - first + 1)];
        await FinishAsync(_two);
        Assert.Contains("You may have finished Solo Leveling, season 2", Last, StringComparison.Ordinal);
        Assert.Contains($"To be confirmed: the last episode in your library is number {last}, but by the data the season goes up to 13.", Last, StringComparison.Ordinal);
        Assert.Contains("From chapter 111", Last, StringComparison.Ordinal);

        await FinishAsync(_two);
        Assert.Single(_telegram.Sent);
        _library.Items[_two] = new FinishedItem(2, 13, 389597, null, null, null);
        _library.Episodes.Clear();
        await FinishAsync(_two);
        Assert.Contains("You finished Solo Leveling, season 2", Last, StringComparison.Ordinal);
        Assert.DoesNotContain("To be confirmed", Last, StringComparison.Ordinal);
    }

    /// <summary>
    /// When a season has just aired, the last episodes may be on their way. And AniList sees one season where others see
    /// two: Great Pretender.
    /// </summary>
    [Theory]
    [InlineData(1, 12, false)]
    [InlineData(1, 10, false)]
    [InlineData(1, 9, true)]
    public async Task EpisodesThatMayBeThere_AreNotCalledMissing(int first, int last, bool isLaterSeasonHere)
    {
        _sources.ChangeAnime = m =>
        {
            if ((int)m["id"]! == SoloTwo)
            {
                m["startDate"] = System.Text.Json.Nodes.JsonNode.Parse("""{"year":2026,"month":10,"day":4}""");
            }
        };
        _library.Items[_two] = new FinishedItem(2, last, 389597, null, null, null);
        _library.Episodes[_two] = [.. Enumerable.Range(first, last - first + 1)];
        if (isLaterSeasonHere)
        {
            _library.Items[Guid.NewGuid()] = new FinishedItem(3, 4, 389597, null, null, null);
        }

        await FinishAsync(_two);
        Assert.Empty(_telegram.Sent);
        Assert.Equal(("quiet", "notover", _two), _store.Read(s => (s.Activity[0].Kind, s.Activity[0].Reason, s.Activity[0].ItemId))); // the admin can look into it
    }

    /// <summary>High School DxD Hero: a list says that it begins one episode earlier than it does.</summary>
    [Fact]
    public async Task EpisodesNumberedFromZero_AreAllThere()
    {
        _library.Episodes[_two] = [.. Enumerable.Range(0, 14).Where(n => n != 5)];
        await FinishAsync(_two);
        Assert.Contains("From chapter 111", Last, StringComparison.Ordinal);
        Assert.DoesNotContain("does not have", Last, StringComparison.Ordinal);
    }

    /// <summary>A correction of the book does not make the missing episodes disappear from what is waiting.</summary>
    [Fact]
    public async Task EpisodesMissing_StayInAMessageThatIsCorrected()
    {
        _store.Change(s => s.People[_anna] = new Preferences("en", new Choices { When = Choices.Daily, Zone = "UTC" }));
        _library.Episodes[_two] = [.. Enumerable.Range(1, 13).Where(n => n != 5)];
        await FinishAsync(_two);
        var correction = new Correction(_two, "Solo Leveling", _library.Items[_two], null, null, 150, null);
        _store.Change(s => s.Corrections.Add(correction));
        await _courier.CorrectAsync(correction, new Dictionary<Guid, int>(), default);
        _clock.Now += TimeSpan.FromDays(1);
        await _courier.WorkAsync(default);
        Assert.Contains("From chapter 151", Last, StringComparison.Ordinal);
        Assert.Contains("does not have episode 5", Last, StringComparison.Ordinal);
    }

    /// <summary>R-016: what the admin says counts for the news too, for as long as they say it.</summary>
    [Fact]
    public async Task Corrected_IsFollowedAsWhatItIs()
    {
        await FinishAsync(_two);
        _store.Change(s => s.Press(_anna, SoloTwo, Series.Read, true));
        await RoundAsync();
        await CorrectAsync(_two, Titan);
        Assert.Equal((Titan, _two, "follow read"), (Mine.Anime, Mine.ItemId, string.Join(' ', Mine.Marks)));
        Assert.Single(_store.Read(s => s.Series.ToList()));

        Sequel("NOT_YET_RELEASED", 2027, 1, 10); // news of the wrong one
        await RoundAsync(days: 2);
        await RoundAsync(days: 2);
        Assert.DoesNotContain("Beyond", string.Concat(_telegram.Sent.Skip(1).Select(m => m.Text)), StringComparison.Ordinal);

        await FinishAsync(_two);
        Assert.Equal(Titan, Assert.Single(_store.Read(s => s.Series.ToList())).Anime);

        await CorrectAsync(_two, null);
        Assert.Equal((SoloTwo, "follow read"), (Assert.Single(_store.Read(s => s.Series.ToList())).Anime, string.Join(' ', Mine.Marks)));
    }

    /// <summary>What people said about the right one counts more than what they said about the wrong one, and only one of a story is followed.</summary>
    [Fact]
    public async Task Corrected_KeepsWhatWasSaidAboutTheRightOne()
    {
        await FinishAsync(_one);
        _clock.Now += TimeSpan.FromDays(1);
        await FinishAsync(_two);
        _store.Change(s => s.Series = s.Series.ConvertAll(x => x.Anime == SoloTwo ? x with { Anime = Titan, Books = [], Linked = [], IsFollowed = true } : x with { IsFollowed = false, IsLeft = true }));
        _store.Change(s => s.Replace(_two, Titan, (SoloTwo, [SoloBook], [SoloOne])));
        Assert.Equal((SoloTwo, false, true), (Mine.Anime, Mine.IsFollowed, Mine.IsLeft));
        Assert.Equal(2, _store.Read(s => s.Series.Count));

        // Nothing can be said about it: better nothing than the news of another one.
        _store.Change(s => s.Replace(_two, SoloTwo, null));
        Assert.Equal(SoloOne, Assert.Single(_store.Read(s => s.Series.ToList())).Anime);
    }

    /// <summary>A source that does not answer leaves things half done: saving the same correction again finishes the work.</summary>
    [Fact]
    public async Task Corrected_WhenASourceFails_IsPutRightByTheNextOne()
    {
        await FinishAsync(_two);
        await CorrectAsync(_two, Titan, beforeCorrecting: () =>
        {
            _sources.Instead["graphql.anilist.co"] = () => new HttpResponseMessage(System.Net.HttpStatusCode.InternalServerError);
            Restart();
        });
        Assert.Equal(SoloTwo, Mine.Anime);
        _sources.Instead.Clear();
        Restart();
        await CorrectAsync(_two, Titan);
        Assert.Equal(Titan, Assert.Single(_store.Read(s => s.Series.ToList())).Anime);
    }

    /// <summary>One that is still on air has no story yet: it takes the place of the wrong one, and leaves it, all the same.</summary>
    [Fact]
    public async Task Corrected_ToOneOnAir_AndBack()
    {
        await FinishAsync(_two);
        _sources.ChangeAnime = m => m["status"] = (int)m["id"]! == Titan ? "RELEASING" : m["status"]!.GetValue<string>();
        await CorrectAsync(_two, Titan);
        Assert.Equal(Titan, Assert.Single(_store.Read(s => s.Series.ToList())).Anime);
        await CorrectAsync(_two, null);
        Assert.Equal(SoloTwo, Assert.Single(_store.Read(s => s.Series.ToList())).Anime);
    }

    /// <summary>Taken away from a series nobody recognises: nothing is better than the news of another one.</summary>
    [Fact]
    public async Task Correction_TakenAwayFromWhatNobodyKnows_StopsTheNews()
    {
        _library.Items[_two] = new FinishedItem(2, 12, null, null, null, null);
        _store.Change(s => s.Corrections.Add(new Correction(_two, "Solo Leveling", _library.Items[_two], Titan, null, null, null)));
        await FinishAsync(_two);
        Assert.Equal((Titan, true), (Mine.Anime, Mine.IsFollowed));
        await CorrectAsync(_two, null);
        Assert.Empty(_store.Read(s => s.Series.ToList()));
    }

    /// <summary>The numbers of one season say nothing about another one, not even when nobody recognises that one any more.</summary>
    [Fact]
    public async Task Corrected_LeavesAloneTheOtherSeasons()
    {
        _library.SeriesOf[_one] = _library.SeriesOf[_two] = Guid.NewGuid();
        await FinishAsync(_two);
        _store.Change(s => s.Press(_anna, SoloTwo, Series.Read, true));
        _library.Items[_two] = new FinishedItem(7, 13, 389597, null, null, null); // numbered in another way since
        await CorrectAsync(_one, SoloOne);
        Assert.Equal((SoloTwo, "follow read"), (Assert.Single(_store.Read(s => s.Series.ToList())).Anime, string.Join(' ', Mine.Marks)));
    }

    /// <summary>Of a story only one season is marked as followed: the one that goes to another story is followed there too.</summary>
    [Fact]
    public async Task Corrected_OneOfTwoSeasons_BothStoriesAreFollowed()
    {
        await FinishAsync(_one);
        _clock.Now += TimeSpan.FromDays(1);
        await FinishAsync(_two);
        await CorrectAsync(_one, Titan);
        Assert.Equal([Titan, SoloTwo], _store.Read(s => s.Series.Where(x => x.IsFollowed).Select(x => x.Anime).Order().ToList()));
    }

    /// <summary>A season of the library that was one part of the story, and has another one now, was two things and both were finished.</summary>
    [Fact]
    public async Task Corrected_LeavesThePartThatWasFinishedBeforeItGrew()
    {
        await FinishAsync(_two);
        _store.Change(s => s.Series.Insert(0, s.Series[0] with { Anime = SoloOne, IsFollowed = false }));
        await CorrectAsync(_two, SoloTwo);
        Assert.Equal([SoloOne, SoloTwo], _store.Read(s => s.Series.Select(x => x.Anime).Order().ToList()));
    }

    /// <summary>R-012: a message that was corrected while it waited is the message about that season.</summary>
    [Fact]
    public async Task Corrected_WhileItWaits_IsNotToldAgain()
    {
        _store.Change(s => s.People[_anna] = new Preferences("en", new Choices { When = Choices.Daily, Zone = "UTC" }));
        await FinishAsync(_two);
        await CorrectAsync(_two, Titan);
        _clock.Now += TimeSpan.FromDays(1);
        await _courier.WorkAsync(default);
        Assert.Single(_telegram.Sent);
        await FinishAsync(_two);
        _clock.Now += TimeSpan.FromDays(1);
        await _courier.WorkAsync(default);
        Assert.Single(_telegram.Sent);
    }

    [Fact]
    public async Task EpisodeMissingInTheMiddle_IsAddedToTheMessage()
    {
        _library.Episodes[_two] = [.. Enumerable.Range(1, 13).Where(n => n != 5)];
        await FinishAsync(_two);
        Assert.Contains("From chapter 111", Last, StringComparison.Ordinal);
        Assert.Contains("does not have episode 5", Last, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Buttons_SayHowThingsAre_AndWorkOnlyFromTheRightChat()
    {
        FollowOnlyWhenAsked();
        await FinishAsync(_two);
        var buttons = _telegram.Keyboards.Single().Buttons;
        Assert.Equal(["Follow", "Already read", "Not interested"], buttons.Select(b => b.Text));
        Assert.All(buttons, b => Assert.InRange(System.Text.Encoding.UTF8.GetByteCount(b.Data), 1, 64));

        _linker.Listen();
        _telegram.Press(buttons[0].Data, chat: 666);
        _telegram.Press(buttons[0].Data, chat: 42, from: 666);
        _telegram.Press(buttons[0].Data, chat: 42, type: "group");
        _telegram.Press("follow:1:1:x");
        await TelegramTests.UntilAsync(() => _telegram.Answers.Count == 4);
        Assert.False(Mine.IsFollowed);
        Assert.All(_telegram.Answers, a => Assert.StartsWith("Questo pulsante", a, StringComparison.Ordinal));

        // Twice, as when the network is slow: it stays pressed.
        _telegram.Press(buttons[0].Data);
        _telegram.Press(buttons[0].Data);
        await TelegramTests.UntilAsync(() => _telegram.Keyboards.Count == 3);
        Assert.True(Mine.IsFollowed);
        Assert.Contains("I will write to you", _telegram.Answers.Last(), StringComparison.Ordinal);
        Assert.Equal(["\u2713 Follow", "Already read", "Not interested"], _telegram.Keyboards.Last().Buttons.Select(b => b.Text));

        _telegram.Press(_telegram.Keyboards.Last().Buttons[0].Data);
        await TelegramTests.UntilAsync(() => _telegram.Keyboards.Count == 4);
        Assert.False(Mine.IsFollowed);
        Assert.Equal(buttons, _telegram.Keyboards.Last().Buttons);
    }

    /// <summary>Each season left its own count of the volumes, and each count was news.</summary>
    [Fact]
    public async Task Volumes_AreToldOnce_AlsoAfterTwoSeasons()
    {
        var volumes = 14;
        _sources.ChangeBook = (_, b) => b["status"] = $"{volumes} Volumes (Ongoing)";
        await FinishAsync(_one);
        Follow(SoloOne);
        volumes = 15;
        _clock.Now += TimeSpan.FromDays(60);
        await FinishAsync(_two);
        await RoundAsync();
        foreach (var more in new[] { 16, 17 })
        {
            volumes = more;
            await RoundAsync(days: 20);
            await RoundAsync(days: 20);
            await RoundAsync(days: 20);
        }

        Assert.Equal((0, 1, 1), (Told("volume 15 is out"), Told("volume 16 is out"), Told("volume 17 is out")));
    }

    /// <summary>A button is about the whole story, whatever season it is under.</summary>
    [Theory]
    [InlineData(Series.Follow, true, 1)]
    [InlineData(Series.Follow, false, 0)]
    [InlineData(Series.Skip, true, 0)]
    public async Task ButtonOfAnEarlierSeason_IsAboutTheWholeStory(string mark, bool isOn, int expected)
    {
        await FinishAsync(_one);
        await FinishAsync(_two);
        Follow(SoloTwo);
        await RoundAsync();
        _store.Press(_anna, SoloOne, mark, isOn);
        Sequel("NOT_YET_RELEASED", 2027, 1, 10);
        await RoundAsync(days: 2);
        await RoundAsync(days: 2);
        Assert.Equal(expected, Told("10 January 2027"));
        Assert.DoesNotContain(_store.Read(s => s.Series.ToList()), s => s is { IsFollowed: true, IsSkipped: true });
    }

    /// <summary>An anime without a book: the first season was finished before anybody knew about the second.</summary>
    [Fact]
    public async Task OriginalAnime_IsOneStoryToo()
    {
        var isAnnounced = false;
        _sources.ChangeAnime = one =>
        {
            one["source"] = "ORIGINAL";
            var related = one["relations"]!["edges"]!.AsArray();
            foreach (var edge in related.Where(e => (string)e!["node"]!["type"]! == "MANGA" || (!isAnnounced && (int)one["id"]! == SoloOne && (int)e["node"]!["id"]! == SoloTwo)).ToList())
            {
                related.Remove(edge);
            }
        };
        await FinishAsync(_one);
        _store.Press(_anna, SoloOne, Series.Skip, true);
        isAnnounced = true;
        _clock.Now += TimeSpan.FromDays(90);
        await FinishAsync(_two);
        Assert.Equal((SoloTwo, true), (Mine.Anime, Mine.IsSkipped));

        Follow(SoloTwo);
        Assert.Equal([SoloTwo], _store.Read(s => s.Series.Where(x => x.IsFollowed).Select(x => x.Anime).ToList()));
        Assert.DoesNotContain(_store.Read(s => s.Series.ToList()), s => s.IsSkipped);
    }

    [Fact]
    public async Task News_WaitForAChannel()
    {
        await FinishAsync(_two);
        Follow(SoloTwo);
        await RoundAsync();
        _store.Change(s => s.Connections.Clear()); // the admin changes the bot
        Sequel("NOT_YET_RELEASED", 2027, 1, 10);
        await RoundAsync(days: 2);
        _store.Change(s => s.Connect(new Connection(_anna, "telegram", "42", "@anna", "en", _clock.Now)));
        await RoundAsync(days: 2);
        await RoundAsync(days: 20);
        Assert.Equal(1, Told("10 January 2027"));
    }

    /// <summary>It was announced when they finished, and came out long before they pressed the button.</summary>
    [Fact]
    public async Task FollowedLate_HearsWhatCameOutMeanwhile()
    {
        await FinishAsync(_two);
        _clock.Now += TimeSpan.FromDays(400);
        Sequel("FINISHED", 2027, 8, 20);
        Follow(SoloTwo);
        await RoundAsync();
        await RoundAsync(days: 20);
        Assert.Equal(1, Told("it is out"));
    }

    /// <summary>Another anime of the same book was followed: what was always there is not news.</summary>
    [Fact]
    public async Task AnotherAnimeOfTheSameBook_BringsNoOldNews()
    {
        _store.Change(s => s.Series.Add(new Series(_anna, 999999, "Old", 1, _clock.Now, [SoloBook], [], [$"b{SoloBook}:15"]) { IsFollowed = true, NextCheck = _clock.Now.AddDays(5) }));
        _library.Presence = Presence.Visible;
        _clock.Now += TimeSpan.FromDays(1);
        await FinishAsync(_one);
        var before = _telegram.Sent.Count;
        await RoundAsync(days: 6);
        Assert.True(Mine.IsFollowed);
        Assert.Equal(before, _telegram.Sent.Count);
    }

    /// <summary>The news are written, but wait for the evening: meanwhile things change.</summary>
    [Fact]
    public async Task NewsThatWait_FollowWhatHappensMeanwhile()
    {
        _store.Change(s => s.People[_anna] = new Preferences("en", new Choices { When = Choices.Daily, Zone = "UTC", Hour = 19 }));
        await FinishAsync(_one);
        Follow(SoloOne);
        await RoundAsync();
        await RoundAsync(days: 1);
        Sequel("NOT_YET_RELEASED", 2027, 1, 10);
        _sources.ChangeBook = (_, b) => b["status"] = "16 Volumes (Ongoing)";
        await RoundAsync(days: 2);
        await FinishAsync(_two); // the season after the one they followed
        _store.Press(_anna, SoloTwo, Series.Read, true);
        await RoundAsync(days: 1);
        Assert.Equal((1, 0), (Told("10 January 2027"), Told("volume 16")));
    }

    /// <summary>
    /// The last thing they finished is a film, whose page on AniList leads to no sequel: the next season is still news.
    /// Real ones: DanMachi V and its film, Laid-Back Camp and Room Camp.
    /// </summary>
    [Fact]
    public async Task FilmOfTheSameStory_DoesNotHideTheNextSeason()
    {
        const int Film = 20954; // it leads nowhere
        await FinishAsync(_two);
        Follow(SoloTwo);
        await RoundAsync();
        _clock.Now += TimeSpan.FromDays(1);
        _store.Change(s => s.Remember(s.Recall(new Series(_anna, Film, "Film", null, _clock.Now, [], [SoloTwo], []))));
        Assert.Equal((Film, true), (Mine.Anime, Mine.IsFollowed));
        await RoundAsync(days: 2);
        Assert.Equal(0, Told("News about"));

        Sequel("NOT_YET_RELEASED", 2027, 1, 10);
        _sources.ChangeBook = (_, b) => b["status"] = "16 Volumes (Ongoing)";
        await RoundAsync(days: 2);
        await RoundAsync(days: 20);
        Assert.Equal((1, 1), (Told("10 January 2027"), Told("volume 16")));
    }

    /// <summary>They go back to an earlier season just after something was announced, and before anybody looked.</summary>
    [Fact]
    public async Task FollowMovedBack_StillHearsWhatWasAnnounced()
    {
        _sources.ChangeAnime = one =>
        {
            var links = one["relations"]!["edges"]!.AsArray();
            links.Where(e => (int)e!["node"]!["id"]! == Beyond).ToList().ForEach(e => links.Remove(e));
        };
        await FinishAsync(_one);
        _clock.Now += TimeSpan.FromDays(1);
        await FinishAsync(_two);
        Follow(SoloTwo);
        await RoundAsync();
        _sources.ChangeAnime = null;
        Follow(SoloOne);
        await RoundAsync(days: 1);
        await RoundAsync(days: 20);
        Assert.Equal(1, Told("announced"));
    }

    /// <summary>They stop following the second season and follow again from the button of the first.</summary>
    [Fact]
    public async Task FollowedAgain_FromAnotherSeason_RepeatsNothing()
    {
        await FinishAsync(_one);
        Follow(SoloOne);
        await RoundAsync();
        _clock.Now += TimeSpan.FromDays(3);
        await FinishAsync(_two);
        Sequel("NOT_YET_RELEASED", 2027, 1, 10);
        await RoundAsync(days: 2);
        Assert.Equal(1, Told("10 January 2027"));
        _store.Press(_anna, SoloTwo, Series.Follow, false);
        _clock.Now += TimeSpan.FromDays(5);
        Follow(SoloOne);
        await RoundAsync(days: 1);
        await RoundAsync(days: 2);
        Assert.Equal(1, Told("10 January 2027"));
    }

    /// <summary>The second season was watched somewhere else.</summary>
    [Fact]
    public void FirstAndThirdSeason_AreOneStory()
    {
        _store.Change(s =>
        {
            s.Remember(s.Recall(new Series(_anna, 1, "x", 1, _clock.Now, [], [2], []) { IsFollowed = true }));
            s.Remember(s.Recall(new Series(_anna, 3, "x", 3, _clock.Now.AddDays(1), [], [4, 2], []) { IsFollowed = true }));
        });
        Assert.Equal(3, _store.Read(s => s.Series.Single(x => x.IsFollowed).Anime));
    }

    /// <summary>After a restart Telegram refuses the answer to an old press, but the button can still change.</summary>
    [Fact]
    public async Task LatePress_StillShowsOnTheButton()
    {
        FollowOnlyWhenAsked();
        await FinishAsync(_two);
        _telegram.FailingMethod = "answerCallbackQuery";
        _telegram.Error = (400, "Bad Request: query is too old and response timeout expired or query ID is invalid", null);
        _linker.Listen();
        _telegram.Press(_telegram.Keyboards.Single().Buttons[0].Data);
        await TelegramTests.UntilAsync(() => _telegram.Keyboards.Count == 2);
        Assert.Equal("\u2713 Follow", _telegram.Keyboards.Last().Buttons[0].Text);
    }

    /// <summary>The state is written on the disk every time it changes, and anybody can send a press they made up.</summary>
    [Fact]
    public async Task Buttons_ThatChangeNothing_AreNotWritten()
    {
        FollowOnlyWhenAsked();
        await FinishAsync(_two);
        var data = _telegram.Keyboards.Single().Buttons[0].Data;
        _store.Change(s => s.Press(_anna, SoloTwo, Series.Follow, true));
        var state = Path.Combine(_folder, "state.json");
        File.Delete(state);
        _linker.Listen();
        _telegram.Press(data);
        _telegram.Press(data, chat: 666);
        await TelegramTests.UntilAsync(() => _telegram.Answers.Count == 2);
        Assert.False(File.Exists(state));

        _telegram.Press(new Press(Series.Read, true, SoloTwo, _anna).ToString());
        await TelegramTests.UntilAsync(() => _telegram.Answers.Count == 3);
        Assert.True(File.Exists(state));
    }

    /// <summary>A chat may have been of somebody else before: their old messages must not say what they choose now.</summary>
    [Fact]
    public async Task Buttons_OfSomebodyElse_StayAsTheyWere()
    {
        var bruno = Guid.NewGuid();
        await FinishAsync(_two);
        _store.Change(s => s.Remember(new Series(bruno, SoloTwo, "x", 2, _today, [], [], []) { IsRead = true }));
        await _telegram.Client.SendAsync(_telegram.Bot, 42, "x", new TelegramButtons([[new TelegramButton("Already read", new Press(Series.Read, true, SoloTwo, bruno).ToString())]]), default);
        _linker.Listen();
        _telegram.Press(new Press(Series.Follow, true, SoloTwo, _anna).ToString());
        await TelegramTests.UntilAsync(() => _telegram.Keyboards.Last().Method == "editMessageReplyMarkup");
        Assert.Equal("Already read", _telegram.Keyboards.Last().Buttons.Single().Text);
    }

    [Fact]
    public async Task DisabledAccount_HearsNothing_UntilItIsBack()
    {
        await FinishAsync(_two);
        Follow(SoloTwo);
        await RoundAsync(days: 2);
        var before = _telegram.Sent.Count;
        _library.Disabled.Add(_anna);
        Sequel("NOT_YET_RELEASED", 2027, 1, 10);
        await RoundAsync(days: 2);
        await FinishAsync(_one);
        Assert.Equal(before, _telegram.Sent.Count);
        Assert.Empty(_store.Read(s => s.Outbox.ToList()));

        _library.Disabled.Clear();
        await RoundAsync(days: 2);
        Assert.Equal(before + 1, _telegram.Sent.Count);
        Assert.Contains("10 January 2027", Last, StringComparison.Ordinal);
    }

    /// <summary>Disabled while a message was waiting for its time.</summary>
    [Fact]
    public async Task DisabledAccount_DoesNotGetWhatWasWaiting()
    {
        _store.Change(s => s.People[_anna] = new Preferences("en", new Choices { When = Choices.Daily, Zone = "UTC" }));
        await FinishAsync(_two);
        Assert.Single(_store.Read(s => s.Outbox.ToList()));
        _library.Disabled.Add(_anna);
        _clock.Now += TimeSpan.FromDays(1);
        await _courier.WorkAsync(default);
        Assert.Empty(_telegram.Sent);
        Assert.Empty(_store.Read(s => s.Outbox.ToList()));
        Assert.Equal(("failed", "disabled"), _store.Read(s => (s.Activity[0].Kind, s.Activity[0].Reason)));
    }

    /// <summary>Two programs on the same bot disturb each other, so the buttons can be switched off.</summary>
    [Fact]
    public async Task ButtonsOff_NothingToPress_AndNobodyListens()
    {
        var settings = _telegram.Settings;
        settings.Values["buttons"] = "off";
        _store.SetSettings("telegram", settings);
        await FinishAsync(_two);
        Assert.Empty(_telegram.Keyboards);
        _telegram.FailingMethod = "getUpdates";
        _telegram.Error = (409, "Conflict", null);
        _linker.Listen();
        await Task.Delay(100);
        Assert.Equal(0, _telegram.Refused);
    }

    [Fact]
    public async Task Digest_HasOneButtonForEachStory()
    {
        _store.Change(s => s.People[_anna] = new Preferences("en", new Choices { Profile = Choices.Custom, When = Choices.Daily, Zone = "UTC" }));
        await FinishAsync(_one);
        await FinishAsync(_two);
        _clock.Now += TimeSpan.FromDays(1);
        await _courier.WorkAsync(default);
        Assert.Equal(["Follow: Solo Leveling S1", "Follow: Solo Leveling S2"], _telegram.Keyboards.Single().Buttons.Select(b => b.Text));
    }

    /// <summary>Where there are no buttons there is a link to the page, if the admin wrote its address.</summary>
    [Fact]
    public async Task ChannelWithoutButtons_HasALink()
    {
        _store.SetSettings("ntfy", new ChannelSettings { Values = { ["server"] = "https://ntfy.example" } });
        _store.Change(s =>
        {
            s.Disconnect(_anna, "telegram");
            s.Connect(new Connection(_anna, "ntfy", "neverfin-x", "ntfy", null, _clock.Now));
        });
        await FinishAsync(_one);
        Assert.DoesNotContain("Follow or silence", _ntfy.Requests.Last().Body.GetRawText(), StringComparison.Ordinal);
        _store.Change(s => s.Address = new Uri("http://nas.local:8096/NeverFin"));
        await FinishAsync(_two);
        var body = _ntfy.Requests.Last().Body;
        Assert.DoesNotContain("Follow or silence", body.GetProperty("message").GetString(), StringComparison.Ordinal);
        Assert.Equal("Follow or silence this series", body.GetProperty("actions").EnumerateArray().Last().GetProperty("label").GetString());
        Assert.Contains("mangaupdates.com", body.GetProperty("click").GetString(), StringComparison.Ordinal);
    }

    /// <summary>Every channel writes the link in its own way, and a digest writes it once.</summary>
    [Fact]
    public void Link_IsWrittenOnce_AndNotWhereItCannotBeOpened()
    {
        var one = new Message("A", string.Empty, [new MessageSection("H", [new MessageLine("text")]), new MessageSection(string.Empty, [new MessageLine("open", new Uri("http://nas.local/NeverFin")) { IsAction = true }])], "F");
        var both = new MessageWriter(new Localizer()).Combine("en", [one, one with { Title = "B", Id = Guid.NewGuid() }]);
        Assert.Single(both.Sections.SelectMany(s => s.Lines), l => l.IsAction);
        Assert.EndsWith("[open](http://nas.local/NeverFin)", MarkdownFormat.Body(both, 1000, "\n"), StringComparison.Ordinal);
        Assert.Contains("open\nhttp://nas.local/NeverFin", TextFormat.Body(both, 1000, true), StringComparison.Ordinal);
        Assert.DoesNotContain("open", TextFormat.Body(both, 1000, false), StringComparison.Ordinal);
        Assert.EndsWith("<a href=\"http://nas.local/NeverFin\">open</a>\n\n<i>F</i>", TelegramFormat.Format(both), StringComparison.Ordinal);
    }

    [Fact]
    public void Series_OldOnesWithoutAnythingToSay_AreForgotten()
    {
        _store.Change(s =>
        {
            for (var i = 0; i < 300; i++)
            {
                s.Remember(new Series(_anna, i, "x", 1, _today.AddDays(i), [], [], []) { IsSkipped = i == 0 });
            }
        });
        Assert.InRange(_store.Read(s => s.Series.Count), 50, 150);
        Assert.Contains(_store.Read(s => s.Series.ToList()), s => s.Anime == 0);
        _store.Forget(_anna, "anna");
        Assert.Empty(_store.Read(s => s.Series.ToList()));
    }

    /// <summary>The choices of the beginning follow by themselves what is finished; these are the same, without that.</summary>
    private Shelf NewShelf()
    {
        var sources = _sources.Create();
        return new Shelf(_store, _library, sources, new StoryResolver(sources, _clock, NullLogger<StoryResolver>.Instance), new Recognition(sources, _clock, NullLogger<Recognition>.Instance), _clock);
    }

    private void FollowOnlyWhenAsked() => _store.Change(s => s.People[_anna] = new Preferences("en", new Choices { Profile = Choices.Custom }));

    private void Follow(int anime) => Assert.NotNull(_store.Press(_anna, anime, Series.Follow, true));

    private int Told(string text) => _telegram.Sent.Sum(m => m.Text.Split(text).Length - 1);

    private void Sequel(string status, int year, int month, int day) => _sources.ChangeAnime = one =>
    {
        foreach (var node in (one["relations"]?["edges"]?.AsArray() ?? []).Select(e => e!["node"]!).Append(one).Where(n => (int)n["id"]! == Beyond))
        {
            node["status"] = status;
            node["startDate"] = new JsonObject { ["year"] = year, ["month"] = month, ["day"] = day };
        }
    };

    /// <summary>With answers that are not from the cache.</summary>
    private Courier NewCourier()
    {
        var localizer = new Localizer();
        return new Courier(
            _store,
            _library,
            new SourceClient(_sources, Path.Combine(_folder, "cache"), _clock, NullLogger.Instance),
            new StoryResolver(_sources.Create(), _clock, NullLogger<StoryResolver>.Instance),
            new MessageWriter(localizer),
            Ai.None(_store),
            new ChannelList([new TelegramChannel(_telegram.Client), new NtfyChannel(_ntfy.Http)]),
            new WebScreens(),
            localizer,
            () => "auto",
            _clock,
            NullLogger<Courier>.Instance);
    }

    /// <summary>What the page does when the admin saves a correction, or takes it away.</summary>
    private async Task CorrectAsync(Guid item, int? anime, Action? beforeCorrecting = null)
    {
        var correction = new Correction(item, "Solo Leveling", _library.Items[item], anime, null, null, null) { SeriesId = _library.Read(item)!.SeriesId };
        var before = await _courier.RecogniseAsync(correction, default);
        _store.Change(s =>
        {
            s.Corrections.RemoveAll(c => c.ItemId == item);
            if (anime is not null)
            {
                s.Corrections.Add(correction);
            }
        });
        beforeCorrecting?.Invoke();
        await _courier.CorrectAsync(correction, before, default);
    }

    private void Restart()
    {
        _courier.Dispose();
        _courier = NewCourier();
    }

    private async Task FinishAsync(Guid item)
    {
        Restart();
        _courier.Finished(_anna, item, null);
        await _courier.WorkAsync(default);
    }

    /// <summary>Time passes and the task of Jellyfin runs, with answers that are not from the cache.</summary>
    private async Task RoundAsync(int days = 0, int hours = 0)
    {
        _clock.Now += new TimeSpan(days, hours, 0, 0);
        var sources = _sources.Create();
        await new NewsRound(_store, _library, sources, new StoryResolver(sources, TimeProvider.System, NullLogger<StoryResolver>.Instance), _courier, _clock, NullLogger<NewsRound>.Instance).RunAsync(new Progress<double>(), default);
        await _courier.WorkAsync(default);
    }
}

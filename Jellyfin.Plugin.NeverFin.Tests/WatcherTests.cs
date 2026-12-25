using System.Reflection;
using Jellyfin.Database.Implementations.Entities;
using Jellyfin.Plugin.NeverFin.Delivery;
using Jellyfin.Plugin.NeverFin.Library;
using Jellyfin.Plugin.NeverFin.Storage;
using Jellyfin.Plugin.NeverFin.Watching;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.Movies;
using MediaBrowser.Controller.Entities.TV;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Persistence;
using MediaBrowser.Controller.Session;
using MediaBrowser.Model.Entities;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;
using Series = MediaBrowser.Controller.Entities.TV.Series;

namespace Jellyfin.Plugin.NeverFin.Tests;

/// <summary>What Jellyfin tells about marks made by hand, up to the season that gets a message.</summary>
public sealed class WatcherTests : IAsyncLifetime
{
    private static readonly Guid _anna = Guid.NewGuid();
    private static readonly Guid _bimbo = Guid.NewGuid();

    private readonly string _folder = Directory.CreateTempSubdirectory("neverfin").FullName;
    private readonly List<BaseItem> _items = [];
    private readonly HeldClock _clock = new();
    private readonly Stub _data;
    private readonly Stub _sessions;
    private readonly HashSet<Guid> _seen = [];
    private readonly Store _store;
    private readonly Courier _courier;
    private readonly Watcher _watcher;
    private readonly JellyfinLibrary _library;
    private Guid _broken;

    public WatcherTests()
    {
        var items = Stub.Of<ILibraryManager>(out var library);
        library.Answer = (method, arguments) => method switch
        {
            nameof(ILibraryManager.GetItemById) => (Guid)arguments[0]! == Guid.Empty ? throw new ArgumentException("Guid can't be empty") : _items.Find(i => i.Id == (Guid)arguments[0]!),
            nameof(ILibraryManager.GetItemList) => Find((InternalItemsQuery)arguments[0]!),
            _ => null,
        };
        BaseItem.LibraryManager = items;
        BaseItem.ItemRepository = Stub.Of<IItemRepository>(out var repository);
        repository.Answer = (method, _) => method == nameof(IItemRepository.GetItemList) ? new List<BaseItem>() : null;
        var sessions = Stub.Of<ISessionManager>(out _sessions);
        var users = Stub.Of<IUserManager>(out var people);
        people.Answer = (method, arguments) => method == nameof(IUserManager.GetUserById) ? new User("someone", "x", "x") { Id = (Guid)arguments[0]! } : null;
        var data = Stub.Of<IUserDataManager>(out _data);
        _store = new Store(_folder, NullLogger.Instance);
        _courier = new Courier(_store, null!, null!, null!, null!, Ai.None(_store), null!, null!, null!, () => "en", _clock, NullLogger<Courier>.Instance);
        _library = new JellyfinLibrary(items, users, sessions, data, null!);
        _watcher = new Watcher(sessions, data, _library, _courier, _clock, NullLogger<Watcher>.Instance);
    }

    public Task InitializeAsync() => _watcher.StartAsync(default);

    public async Task DisposeAsync()
    {
        await _watcher.StopAsync(default);
        _watcher.Dispose();
        _courier.Dispose();
        Directory.Delete(_folder, true);
    }

    [Fact]
    public async Task WholeSeason_IsNews()
    {
        var season = Episodes(1, 1, 12);
        Mark(_anna, season);
        Assert.Equal([(_anna, season[^1].Id)], await FinishedAsync());
    }

    /// <summary>The files are in the folder of the series, and Jellyfin has not made a season for them yet.</summary>
    [Fact]
    public void EpisodesInNoSeason_AreASeasonWithoutAnId()
    {
        var episodes = Episodes(1, 1, 12);
        _items.RemoveAll(i => i is Season);
        episodes.ForEach(e => e.SeasonId = Guid.Empty);
        var media = _library.Read(episodes[^1].Id);
        Assert.Equal((true, 12, (Guid?)null), (media!.IsLast, media.Finished.LastEpisode, media.ItemId));
        Assert.Null(_library.Read(media.Id));
        Assert.Null(_library.Picture(media.Id));
        Assert.False(_library.IsHidden(_anna, media.Id));
        Assert.False(_library.CanSee(_anna, media.Id));
        Assert.False(_library.HasLaterSeason(media.Id));
    }

    /// <summary>Jellyfin marks also the episodes that are missing, when it shows them: the end is the last one that is there.</summary>
    [Fact]
    public async Task MissingEpisodes_AreNotTheEnd()
    {
        var season = Episodes(1, 1, 12);
        Mark(_anna, [.. season, .. Episodes(1, 13, 24, season[0].SeriesId, isMissing: true)]);
        Assert.Equal([(_anna, season[^1].Id)], await FinishedAsync());
    }

    [Fact]
    public async Task HalfASeason_IsNotNews()
    {
        Mark(_anna, Episodes(1, 1, 12)[..^1]);
        Assert.Empty(await FinishedAsync());
    }

    [Fact]
    public async Task ManySeasons_AreNotNews()
    {
        var first = Episodes(1, 1, 12);
        Mark(_anna, [.. first, .. Episodes(2, 1, 12, first[0].SeriesId)]);
        Assert.Empty(await FinishedAsync());
    }

    /// <summary>Specials and files without a number come along with a series marked whole.</summary>
    [Fact]
    public async Task WhatHasNoPlace_DoesNotCount()
    {
        var season = Episodes(1, 1, 12);
        var extra = Episodes(2, 1, 2, season[0].SeriesId);
        extra.ForEach(e => e.IndexNumber = null);
        Mark(_anna, [.. season, .. Episodes(0, 1, 3, season[0].SeriesId), .. extra]);
        Assert.Equal([(_anna, season[^1].Id)], await FinishedAsync());
    }

    [Fact]
    public async Task LastFileWithTwoEpisodes_IsTheEnd()
    {
        var season = Episodes(1, 1, 11);
        season[^1].IndexNumberEnd = 12;
        Mark(_anna, season);
        Assert.Equal([(_anna, season[^1].Id)], await FinishedAsync());
    }

    /// <summary>Jellyfin marks the other versions of a film too.</summary>
    [Fact]
    public async Task FilmWithTwoVersions_IsOneFilm()
    {
        var film = new Movie { Id = Guid.NewGuid(), Name = "Film" };
        var other = new Movie { Id = Guid.NewGuid(), Name = "Film 4K", PrimaryVersionId = film.Id };
        _items.AddRange([film, other]);
        Mark(_anna, [film, other]);
        Assert.Equal([(_anna, film.Id)], await FinishedAsync());
    }

    [Fact]
    public async Task MarkTakenBack_IsNotNews()
    {
        var season = Episodes(1, 1, 12);
        Mark(_anna, season);
        Mark(_anna, season, isPlayed: false);
        Assert.Empty(await FinishedAsync());
    }

    /// <summary>What goes wrong for one person does not take the message away from another.</summary>
    [Fact]
    public async Task BrokenLibrary_ForOne_DoesNotStopTheOther()
    {
        var (one, two) = (Episodes(1, 1, 12), Episodes(1, 1, 12));
        _broken = one[0].SeriesId;
        Mark(_anna, one);
        Mark(_bimbo, two);
        Assert.Equal([(_bimbo, two[^1].Id)], await FinishedAsync());
    }

    /// <summary>For those who want to have seen every episode, the one that was missing is the end, whatever its number.</summary>
    [Fact]
    public async Task AllEpisodes_TheLastOneLeftIsTheEnd()
    {
        WantAll();
        var season = Episodes(1, 1, 12);
        _seen.UnionWith(season.Where(e => e.IndexNumber != 5).Select(e => e.Id));
        Play(_anna, season[^1]);
        Assert.Empty(await PlayedAsync());
        Play(_anna, season[4]);
        Assert.Equal([(_anna, season[4].Id)], await PlayedAsync());
    }

    /// <summary>Whoever starts again a season seen long ago has not finished it with the first episode.</summary>
    [Fact]
    public async Task AllEpisodes_SeenAgain_EndsWithTheLast()
    {
        WantAll();
        var season = Episodes(1, 1, 12);
        _seen.UnionWith(season.Select(e => e.Id));
        Play(_anna, season[0]);
        Assert.Empty(await PlayedAsync());
        Play(_anna, season[^1]);
        Assert.Equal([(_anna, season[^1].Id)], await PlayedAsync());
    }

    [Fact]
    public async Task AllEpisodes_MarkedByHand()
    {
        WantAll();
        var (whole, half) = (Episodes(1, 1, 12), Episodes(1, 1, 12));
        _seen.UnionWith([.. whole.Select(e => e.Id), .. half.Skip(1).Select(e => e.Id)]);
        Mark(_anna, [whole[2]]); // the only one that was missing
        Mark(_bimbo, [half[^1]]);
        Assert.Equal([(_anna, whole[2].Id)], await FinishedAsync());
    }

    /// <summary>Started again and left, then marked as not watched: when it is seen for real it is the end.</summary>
    [Fact]
    public async Task All_StartedAgainAndLeft_ThenSeen_IsTheEnd()
    {
        WantAll();
        var season = Episodes(1, 1, 12);
        _seen.UnionWith(season.Where(e => e.IndexNumber != 7).Select(e => e.Id));
        var user = new User("someone", "x", "x") { Id = _anna };
        _sessions.Raise(nameof(ISessionManager.PlaybackStart), new PlaybackProgressEventArgs { Item = season[4], Users = [user] });
        Assert.Empty(await PlayedAsync());
        _seen.Remove(season[4].Id);
        _seen.Add(season[6].Id);
        _sessions.Raise(nameof(ISessionManager.PlaybackStart), new PlaybackProgressEventArgs { Item = season[4], Users = [user] });
        Play(_anna, season[4]);
        Assert.Equal([(_anna, season[4].Id)], await PlayedAsync());
    }

    private void WantAll()
    {
        var choices = new Preferences("en", new Choices { Ends = Choices.AllEpisodes });
        _store.Change(s => (s.People[_anna], s.People[_bimbo]) = (choices, choices));
    }

    /// <summary>Someone plays something from the beginning to the end.</summary>
    private void Play(Guid who, BaseItem item)
    {
        var user = new User("someone", "x", "x") { Id = who };
        _sessions.Raise(nameof(ISessionManager.PlaybackStart), new PlaybackProgressEventArgs { Item = item, Users = [user] });
        _sessions.Raise(nameof(ISessionManager.PlaybackStopped), new PlaybackStopEventArgs { Item = item, Users = [user], PlayedToCompletion = true });
    }

    /// <summary>Waits until everything played so far was looked at: a film played later by someone else says when.</summary>
    private async Task<List<(Guid User, Guid Item)>> PlayedAsync()
    {
        var (someone, film) = (Guid.NewGuid(), new Movie { Id = Guid.NewGuid(), Name = "Later" });
        _items.Add(film);
        Play(someone, film);
        await UntilAsync(() => _store.Read(s => s.Finished.Exists(f => f.UserId == someone)));
        return _store.Read(s => s.Finished.Where(f => f.UserId == _anna).Select(f => (f.UserId, f.ItemId)).ToList());
    }

    private List<Episode> Episodes(int number, int from, int to, Guid? series = null, bool isMissing = false)
    {
        if (series is null)
        {
            _items.Add(new Series { Id = Guid.NewGuid(), Name = "Series" });
        }

        var id = series ?? _items[^1].Id;
        var season = new Season { Id = Guid.NewGuid(), Name = $"Season {number}", IndexNumber = number, SeriesId = id };
        _items.Add(season);
        var episodes = Enumerable.Range(from, to - from + 1).Select(n => new Episode { Id = Guid.NewGuid(), Name = $"Episode {n}", ParentIndexNumber = number, IndexNumber = n, SeriesId = id, SeasonId = season.Id, IsVirtualItem = isMissing }).ToList();
        _items.AddRange(episodes);
        return episodes;
    }

    private IReadOnlyList<BaseItem> Find(InternalItemsQuery query) => query.AncestorIds.Contains(_broken)
        ? throw new InvalidOperationException("database is locked")
        : [.. _items.OfType<Episode>().Where(e => query.AncestorIds.Contains(e.SeriesId) && e.ParentIndexNumber == query.ParentIndexNumber && e.IsVirtualItem == query.IsVirtualItem && (query.IsPlayed is not { } isPlayed || _seen.Contains(e.Id) == isPlayed))];

    private void Mark(Guid user, IReadOnlyList<BaseItem> items, bool isPlayed = true)
    {
        foreach (var item in items)
        {
            _data.Raise(nameof(IUserDataManager.UserDataSaved), new UserDataSaveEventArgs { UserId = user, Item = item, SaveReason = UserDataSaveReason.TogglePlayed, UserData = new UserItemData { Key = "key", Played = isPlayed } });
        }
    }

    /// <summary>Lets the time pass until everything marked so far was looked at: a film marked later by someone else says when.</summary>
    private async Task<List<(Guid User, Guid Item)>> FinishedAsync()
    {
        var (someone, film) = (Guid.NewGuid(), new Movie { Id = Guid.NewGuid(), Name = "Later" });
        _items.Add(film);
        _clock.Go();
        await UntilAsync(() => _clock.Passed >= TimeSpan.FromMinutes(1));
        Mark(someone, [film]);
        await UntilAsync(() => _store.Read(s => s.Finished.Any(f => f.UserId == someone)));
        return _store.Read(s => s.Finished.Where(f => f.UserId != someone).Select(f => (f.UserId, f.ItemId)).ToList());
    }

    private static async Task UntilAsync(Func<bool> condition)
    {
        for (var end = DateTime.UtcNow.AddSeconds(30); !condition(); await Task.Delay(5))
        {
            Assert.True(DateTime.UtcNow < end, "It never happened.");
        }
    }

    /// <summary>A clock that stands still until it is let go, and then does not make anyone wait.</summary>
    private sealed class HeldClock : TimeProvider
    {
        private static readonly DateTimeOffset _start = new(2026, 12, 25, 12, 0, 0, TimeSpan.Zero);
        private readonly TaskCompletionSource _go = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private long _passed;

        public TimeSpan Passed => TimeSpan.FromTicks(Interlocked.Read(ref _passed));

        public void Go() => _go.TrySetResult();

        public override DateTimeOffset GetUtcNow() => _start + Passed;

        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            _ = RingAsync();
            return System.CreateTimer(_ => { }, null, Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);

            async Task RingAsync()
            {
                await _go.Task;
                Interlocked.Add(ref _passed, dueTime.Ticks);
                callback(state);
            }
        }
    }
}

/// <summary>A part of Jellyfin that answers only what a test says, and raises its events when a test asks.</summary>
public class Stub : DispatchProxy
{
    private readonly Dictionary<string, Delegate> _events = [];

    /// <summary>Gets or sets what a method answers.</summary>
    public Func<string, object?[], object?> Answer { get; set; } = (_, _) => null;

    public static T Of<T>(out Stub stub)
        where T : class
    {
        var made = Create<T, Stub>();
        stub = (Stub)(object)made;
        return made;
    }

    public void Raise(string name, object arguments) => _events[name].DynamicInvoke(null, arguments);

    protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
    {
        ArgumentNullException.ThrowIfNull(targetMethod);
        if (targetMethod.Name.StartsWith("add_", StringComparison.Ordinal))
        {
            _events[targetMethod.Name[4..]] = (Delegate)args![0]!;
            return null;
        }

        return Answer(targetMethod.Name, args ?? []);
    }
}

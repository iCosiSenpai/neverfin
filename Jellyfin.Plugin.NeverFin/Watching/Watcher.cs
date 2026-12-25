using System.Threading.Channels;
using Jellyfin.Plugin.NeverFin.Delivery;
using Jellyfin.Plugin.NeverFin.Library;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.Movies;
using MediaBrowser.Controller.Entities.TV;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Session;
using MediaBrowser.Model.Entities;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.NeverFin.Watching;

/// <summary>
/// Notices when someone reaches the end of a season. Jellyfin's events only add a line to a queue here,
/// so playback never waits for NeverFin.
/// </summary>
/// <param name="sessions">Says when something was played to the end.</param>
/// <param name="userData">Says when something was marked as watched by hand.</param>
/// <param name="library">The library.</param>
/// <param name="courier">Takes care of what was finished.</param>
/// <param name="time">The clock.</param>
/// <param name="logger">The log.</param>
public sealed class Watcher(
    ISessionManager sessions,
    IUserDataManager userData,
    ILibrary library,
    Courier courier,
    TimeProvider time,
    ILogger<Watcher> logger) : BackgroundService
{
    private static readonly TimeSpan _tick = TimeSpan.FromSeconds(5);

    private readonly Channel<Seen> _queue = Channel.CreateBounded<Seen>(new BoundedChannelOptions(20_000) { FullMode = BoundedChannelFullMode.DropOldest, SingleReader = true });
    private readonly MarkCollector _marks = new(TimeSpan.FromSeconds(60));

    /// <summary>What somebody who wants to see every episode is watching for the second time: it completes nothing.</summary>
    private readonly HashSet<(Guid UserId, Guid ItemId)> _again = [];

    /// <inheritdoc />
    public override Task StartAsync(CancellationToken cancellationToken)
    {
        sessions.PlaybackStart += OnPlaybackStart;
        sessions.PlaybackStopped += OnPlaybackStopped;
        userData.UserDataSaved += OnUserDataSaved;
        return base.StartAsync(cancellationToken);
    }

    /// <inheritdoc />
    public override Task StopAsync(CancellationToken cancellationToken)
    {
        sessions.PlaybackStart -= OnPlaybackStart;
        sessions.PlaybackStopped -= OnPlaybackStopped;
        userData.UserDataSaved -= OnUserDataSaved;
        return base.StopAsync(cancellationToken);
    }

    /// <inheritdoc />
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                if (_marks.IsEmpty)
                {
                    await _queue.Reader.WaitToReadAsync(stoppingToken).ConfigureAwait(false);
                }
                else
                {
                    await Task.Delay(_tick, time, stoppingToken).ConfigureAwait(false);
                }

                while (_queue.Reader.TryRead(out var seen))
                {
                    Handle(seen);
                }

                foreach (var (user, item) in _marks.Take(time.GetUtcNow()))
                {
                    FinishMarked(user, item);
                }
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                return;
            }
            catch (Exception e)
            {
                logger.LogError(e, "NeverFin could not handle a watched item");
            }
        }
    }

    private void FinishMarked(Guid user, Guid item)
    {
        try
        {
            if (library.Read(item) is { } media && (courier.WaitsForAll(user) ? library.Unseen(user, item).Count == 0 : media.IsLast))
            {
                courier.Finished(user, item, null);
            }
        }
        catch (Exception e)
        {
            // The marks of the other people are already out of the collector: they must not be lost with this one.
            logger.LogError(e, "NeverFin could not handle an item marked as watched");
        }
    }

    private void Handle(Seen seen)
    {
        if (seen.Season is { } season)
        {
            if (seen.IsOver)
            {
                _marks.Add(seen.UserId, season, new MarkCollector.Mark(seen.ItemId, seen.Number), time.GetUtcNow());
            }
            else
            {
                _marks.Remove(seen.UserId, season, seen.ItemId);
            }
        }
        else if (IsEnd(seen))
        {
            if (seen.IsOver)
            {
                courier.Finished(seen.UserId, seen.ItemId, seen.SessionId);
            }
            else
            {
                courier.Started(seen.UserId, seen.ItemId);
            }
        }
    }

    /// <summary>
    /// Tells whether an episode is the one a person finishes a season with. For those who want to see them all it is the
    /// only one left, whatever its number.
    /// </summary>
    private bool IsEnd(Seen seen)
    {
        var media = library.Read(seen.ItemId);
        if (media is null || !courier.WaitsForAll(seen.UserId))
        {
            return media is { IsLast: true };
        }

        var (key, unseen) = ((seen.UserId, seen.ItemId), library.Unseen(seen.UserId, seen.ItemId));
        var isAgain = seen.IsOver ? _again.Contains(key) : !unseen.Contains(seen.ItemId);
        if (!seen.IsOver && isAgain)
        {
            _again.Add(key);
        }
        else
        {
            _again.Remove(key); // also when it was started again, left, and marked as not watched
        }

        return (media.IsLast || !isAgain) && unseen.All(id => id == seen.ItemId);
    }

    private void OnPlaybackStart(object? sender, PlaybackProgressEventArgs e)
    {
        if (IsStory(e.Item))
        {
            foreach (var user in e.Users)
            {
                _queue.Writer.TryWrite(new Seen(user.Id, e.Item.Id, e.Session?.Id, false));
            }
        }
    }

    private void OnPlaybackStopped(object? sender, PlaybackStopEventArgs e)
    {
        if (e.PlayedToCompletion && IsStory(e.Item))
        {
            foreach (var user in e.Users)
            {
                _queue.Writer.TryWrite(new Seen(user.Id, e.Item.Id, e.Session?.Id, true));
            }
        }
    }

    private void OnUserDataSaved(object? sender, UserDataSaveEventArgs e)
    {
        if (e.SaveReason == UserDataSaveReason.TogglePlayed && Place(e.Item) is var (season, number))
        {
            _queue.Writer.TryWrite(new Seen(e.UserId, e.Item.Id, null, e.UserData.Played, season, number));
        }
    }

    /// <summary>
    /// Tells which season an item is of, without asking the library: a season of a thousand episodes says so a thousand times.
    /// </summary>
    /// <returns>The season and the number of the episode; null for the specials, for what has no number and for the episodes that are only announced: Jellyfin marks those too.</returns>
    private static (MarkCollector.Season Season, int Number)? Place(BaseItem? item) => item switch
    {
        // Jellyfin marks the other versions of a film together with it.
        Movie film => (new MarkCollector.Season(film.PrimaryVersionId ?? film.Id, null), 0),
        Episode { IsVirtualItem: false, ParentIndexNumber: > 0 and var number } episode when JellyfinLibrary.LastNumber(episode) is > 0 and var last => (new MarkCollector.Season(episode.SeriesId, number), last),
        _ => null,
    };

    private static bool IsStory(BaseItem? item) => item is Episode or Movie;

    private readonly record struct Seen(Guid UserId, Guid ItemId, string? SessionId, bool IsOver, MarkCollector.Season? Season = null, int Number = 0);
}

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
                    courier.Finished(user, item, null);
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

    private void Handle(Seen seen)
    {
        if (library.Read(seen.ItemId) is not { } media)
        {
            return;
        }

        if (seen.How == How.Started)
        {
            if (media.IsLast)
            {
                courier.Started(seen.UserId, seen.ItemId);
            }
        }
        else if (seen.How == How.ByHand)
        {
            _marks.Add(seen.UserId, media.Id, media.IsLast ? seen.ItemId : null, time.GetUtcNow());
        }
        else if (media.IsLast)
        {
            courier.Finished(seen.UserId, seen.ItemId, seen.SessionId);
        }
    }

    private void OnPlaybackStart(object? sender, PlaybackProgressEventArgs e)
    {
        if (IsStory(e.Item))
        {
            foreach (var user in e.Users)
            {
                _queue.Writer.TryWrite(new Seen(user.Id, e.Item.Id, e.Session?.Id, How.Started));
            }
        }
    }

    private void OnPlaybackStopped(object? sender, PlaybackStopEventArgs e)
    {
        if (e.PlayedToCompletion && IsStory(e.Item))
        {
            foreach (var user in e.Users)
            {
                _queue.Writer.TryWrite(new Seen(user.Id, e.Item.Id, e.Session?.Id, How.Played));
            }
        }
    }

    private void OnUserDataSaved(object? sender, UserDataSaveEventArgs e)
    {
        if (e.SaveReason == UserDataSaveReason.TogglePlayed && e.UserData.Played && IsStory(e.Item))
        {
            _queue.Writer.TryWrite(new Seen(e.UserId, e.Item.Id, null, How.ByHand));
        }
    }

    private static bool IsStory(BaseItem? item) => item is Episode or Movie;

    private enum How
    {
        Started,
        Played,
        ByHand,
    }

    private readonly record struct Seen(Guid UserId, Guid ItemId, string? SessionId, How How);
}

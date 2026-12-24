using Jellyfin.Plugin.NeverFin.Library;
using Jellyfin.Plugin.NeverFin.Localization;
using Jellyfin.Plugin.NeverFin.Messages;
using Jellyfin.Plugin.NeverFin.Sources;
using Jellyfin.Plugin.NeverFin.Storage;
using Jellyfin.Plugin.NeverFin.Story;
using Jellyfin.Plugin.NeverFin.Telegram;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.NeverFin.Delivery;

/// <summary>
/// Finds the story of what was finished and delivers it. Everything waits on disk, so a restart or a
/// missing connection only delays it.
/// </summary>
/// <param name="store">Keeps what is waiting.</param>
/// <param name="library">The library.</param>
/// <param name="sources">The answers kept on disk.</param>
/// <param name="resolver">Finds the stories.</param>
/// <param name="writer">Writes the messages.</param>
/// <param name="telegram">Telegram.</param>
/// <param name="localizer">The texts.</param>
/// <param name="language">Gets the language the admin chose: "auto" or a code.</param>
/// <param name="time">The clock.</param>
/// <param name="logger">The log.</param>
public sealed class Courier(
    Store store,
    ILibrary library,
    SourceClient sources,
    StoryResolver resolver,
    MessageWriter writer,
    TelegramClient telegram,
    Localizer localizer,
    Func<string> language,
    TimeProvider time,
    ILogger<Courier> logger) : BackgroundService
{
    /// <summary>After this long, a story or a message is given up.</summary>
    public static readonly TimeSpan GiveUpAfter = TimeSpan.FromDays(3);

    private static readonly TimeSpan _tick = TimeSpan.FromSeconds(20);

    /// <summary>A line on the TV makes sense only while the person is still there.</summary>
    private static readonly TimeSpan _popupFor = TimeSpan.FromMinutes(5);

    private static readonly TimeSpan _keepAnswers = TimeSpan.FromDays(60);

    private static readonly TimeSpan[] _pauses =
    [
        TimeSpan.FromMinutes(1), TimeSpan.FromMinutes(5), TimeSpan.FromMinutes(15), TimeSpan.FromHours(1), TimeSpan.FromHours(3), TimeSpan.FromHours(6),
    ];

    private readonly SemaphoreSlim _wake = new(0, 1);

    /// <summary>
    /// Takes note that someone finished a season or a film.
    /// </summary>
    /// <param name="userId">The user.</param>
    /// <param name="itemId">The last episode or the film.</param>
    /// <param name="sessionId">The session that played it.</param>
    public void Finished(Guid userId, Guid itemId, string? sessionId)
    {
        var now = time.GetUtcNow();
        store.Change(s =>
        {
            s.Finished.RemoveAll(f => f.UserId == userId && f.ItemId == itemId);
            s.Finished.Add(new FinishedMedia(userId, itemId, sessionId, now, 0, now));
        });
        Wake();
    }

    /// <summary>
    /// Does everything that is due.
    /// </summary>
    /// <param name="cancellationToken">Stops the work.</param>
    /// <returns>A task.</returns>
    public async Task WorkAsync(CancellationToken cancellationToken)
    {
        foreach (var finished in store.Read(s => s.Finished.Where(f => f.NextTry <= time.GetUtcNow()).ToList()))
        {
            await PrepareAsync(finished, cancellationToken).ConfigureAwait(false);
        }

        foreach (var message in store.Read(s => s.Outbox.Where(m => m.NextTry <= time.GetUtcNow()).ToList()))
        {
            await SendAsync(message, cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// Tries again at once everything that is waiting, for example after the admin fixed the token.
    /// </summary>
    public void RetryNow()
    {
        var now = time.GetUtcNow();
        store.Change(s =>
        {
            s.Finished = [.. s.Finished.Select(f => f with { NextTry = now })];
            s.Outbox = [.. s.Outbox.Select(m => m with { NextTry = now })];
        });
        Wake();
    }

    /// <inheritdoc />
    public override void Dispose()
    {
        _wake.Dispose();
        base.Dispose();
    }

    /// <inheritdoc />
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        sources.CleanUp(_keepAnswers);
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await WorkAsync(stoppingToken).ConfigureAwait(false);
                await _wake.WaitAsync(_tick, stoppingToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                return;
            }
            catch (Exception e)
            {
                logger.LogError(e, "NeverFin could not finish its round");
                await Task.Delay(_tick, time, stoppingToken).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
            }
        }
    }

    private static TimeSpan Pause(int attempts) => _pauses[Math.Min(attempts, _pauses.Length - 1)];

    private void Wake()
    {
        if (_wake.CurrentCount == 0)
        {
            try
            {
                _wake.Release();
            }
            catch (SemaphoreFullException)
            {
                // Someone else just did.
            }
        }
    }

    private async Task PrepareAsync(FinishedMedia finished, CancellationToken cancellationToken)
    {
        if (library.GetUser(finished.UserId) is not { } user || library.Read(finished.ItemId) is not { } media)
        {
            Drop(finished);
            return;
        }

        var name = media.Finished.Season is { } season ? $"{media.Title} S{season}" : media.Title;
        try
        {
            var (outcome, story) = await resolver.ResolveAsync(media.Finished, cancellationToken).ConfigureAwait(false);
            switch (outcome)
            {
                case Outcome.Found:
                    await DeliverAsync(finished, user, media, name, story!, cancellationToken).ConfigureAwait(false);
                    break;
                case Outcome.JustAired:
                    Later(finished, user, name, TimeSpan.FromHours(6), "notover");
                    break;
                case Outcome.NotAnime or Outcome.Adult:
                    Drop(finished);
                    break;
                default:
                    Drop(finished, new Happening(time.GetUtcNow(), "quiet", user.Name, name, outcome == Outcome.Unclear ? "unclear" : "notover"));
                    break;
            }
        }
        catch (SourceException e)
        {
            logger.LogWarning("NeverFin will look for the story of {Title} again later: {Reason}", name, e.Message);
            Later(finished, user, name, Pause(finished.Attempts), "sources");
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            logger.LogError(e, "NeverFin could not find the story of {Title}", name);
            Later(finished, user, name, Pause(finished.Attempts), "internal");
        }
    }

    private async Task DeliverAsync(FinishedMedia finished, LibraryUser user, LibraryMedia media, string name, AnimeStory story, CancellationToken cancellationToken)
    {
        story = Tailor(finished.UserId, user, story);
        if (story.IsEmpty)
        {
            Drop(finished);
            return;
        }

        var now = time.GetUtcNow();
        var key = $"{finished.UserId:N}:{story.AniListId}:";
        var link = store.Read(s => s.Links.FirstOrDefault(l => l.UserId == finished.UserId));
        var html = link is null ? null : TelegramFormat.Format(writer.Write(LanguageFor(link.Language), media.Title, media.Finished.Season, story));

        // Saved together: after this, a restart can neither lose the message nor write it twice.
        var isStillWanted = false;
        var isNew = false;
        store.Change(s =>
        {
            // The person may have been unlinked meanwhile, or the admin asked to try again: then it is still in the list.
            isStillWanted = s.Finished.Remove(finished);
            if (!isStillWanted)
            {
                return;
            }

            isNew = !s.Notified.ContainsKey(key + "telegram");
            if (html is not null && s.Notified.TryAdd(key + "telegram", now))
            {
                s.Outbox.Add(new OutgoingMessage(Guid.NewGuid(), finished.UserId, key + "telegram", name, html, now, 0, now));
            }
            else if (link is null)
            {
                s.Add(new Happening(now, "quiet", user.Name, name, "nochannel"));
            }
        });

        if (!isStillWanted || !isNew || finished.SessionId is not { } session || now - finished.FinishedAt > _popupFor || store.Read(s => s.Notified.ContainsKey(key + "popup")))
        {
            return;
        }

        var popup = writer.Write(LanguageFor(null), media.Title, media.Finished.Season, story);
        try
        {
            if (popup.Brief.Length > 0 && await library.ShowAsync(finished.UserId, session, popup.Title, popup.Brief, cancellationToken).ConfigureAwait(false))
            {
                store.Change(s =>
                {
                    s.Notified[key + "popup"] = now;
                    s.Add(new Happening(now, "popup", user.Name, name));
                });
            }
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            // The popup is an extra: the message on the phone is already on its way.
            logger.LogWarning(e, "NeverFin could not show a message in Jellyfin");
        }
    }

    /// <summary>
    /// Leaves out what this user should not see, and marks what is already in the library.
    /// </summary>
    private AnimeStory Tailor(Guid userId, LibraryUser user, AnimeStory story)
    {
        var watch = story.Watch
            .Select(w => (Watch: w, Presence: w.Ids is null ? Presence.Absent : library.Find(userId, w.Ids, w.Anime.Episodes)))
            .Where(w => w.Presence != Presence.Hidden && !(user.IsRestricted && w.Presence == Presence.Absent))
            .Select(w => w.Watch with { InLibrary = w.Presence == Presence.Visible })
            .ToList();
        return user.IsRestricted
            ? story with { Watch = watch, Books = [.. story.Books.Where(b => b.Book.IsForEveryone).Select(b => b with { Book = b.Book with { Related = [] } })], IsFiltered = true }
            : story with { Watch = watch };
    }

    private async Task SendAsync(OutgoingMessage message, CancellationToken cancellationToken)
    {
        var user = library.GetUser(message.UserId)?.Name ?? string.Empty;
        var now = time.GetUtcNow();
        void Close(string kind, string? reason = null) => store.Change(s =>
        {
            s.Outbox.RemoveAll(m => m.Id == message.Id);
            if (kind == "failed")
            {
                // Never told: watching it again is another chance.
                s.Notified.Remove(message.Key);
            }

            s.Add(new Happening(now, kind, user, message.Title, reason));
        });

        if (store.Read(s => s.Links.FirstOrDefault(l => l.UserId == message.UserId)) is not { } link)
        {
            // The bot was changed: the message waits for the phone to be linked again.
            if (now - message.CreatedAt > GiveUpAfter)
            {
                Close("failed", "nochannel");
            }

            return;
        }

        var reason = "token";
        var pause = Pause(message.Attempts);
        try
        {
            if (store.Bot is { } bot)
            {
                await telegram.SendAsync(bot, link.ChatId, message.Html, cancellationToken).ConfigureAwait(false);
                Close("sent");
                return;
            }
        }
        catch (TelegramException e)
        {
            logger.LogWarning("NeverFin could not send a message: {Reason}", e.Message);
            reason = Reason(e.Problem);
            pause = e.RetryAfter ?? pause;
            if (e.Problem is TelegramProblem.Blocked or TelegramProblem.Other)
            {
                Close("failed", reason);
                return;
            }
        }

        if (now + pause - message.CreatedAt > GiveUpAfter)
        {
            Close("failed", reason);
            return;
        }

        store.Change(s =>
        {
            var index = s.Outbox.FindIndex(m => m.Id == message.Id);
            if (index >= 0)
            {
                s.Outbox[index] = message with { Attempts = message.Attempts + 1, NextTry = now + pause };
            }

            if (message.Attempts == 0)
            {
                s.Add(new Happening(now, "waiting", user, message.Title, reason));
            }
        });
    }

    /// <summary>
    /// Gets the name of a problem, as used in the texts of the page.
    /// </summary>
    /// <param name="problem">The problem.</param>
    /// <returns>The last part of the key of the text.</returns>
    public static string Reason(TelegramProblem problem) => problem.ToString().ToLowerInvariant();

    private string LanguageFor(string? person) => localizer.Choose(language(), person, library.Language);

    private void Drop(FinishedMedia finished, Happening? happening = null) => store.Change(s =>
    {
        s.Finished.Remove(finished);
        if (happening is not null)
        {
            s.Add(happening);
        }
    });

    private void Later(FinishedMedia finished, LibraryUser user, string name, TimeSpan pause, string reason)
    {
        var next = time.GetUtcNow() + pause;
        if (next - finished.FinishedAt > GiveUpAfter)
        {
            Drop(finished, new Happening(time.GetUtcNow(), reason == "notover" ? "quiet" : "failed", user.Name, name, reason));
            return;
        }

        store.Change(s =>
        {
            var index = s.Finished.IndexOf(finished);
            if (index >= 0)
            {
                s.Finished[index] = finished with { Attempts = finished.Attempts + 1, NextTry = next };
            }

            if (finished.Attempts == 0)
            {
                s.Add(new Happening(time.GetUtcNow(), "waiting", user.Name, name, reason));
            }
        });
    }
}

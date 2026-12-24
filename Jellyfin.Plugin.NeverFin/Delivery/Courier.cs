using System.Text;
using Jellyfin.Plugin.NeverFin.Channels;
using Jellyfin.Plugin.NeverFin.Library;
using Jellyfin.Plugin.NeverFin.Localization;
using Jellyfin.Plugin.NeverFin.Messages;
using Jellyfin.Plugin.NeverFin.Sources;
using Jellyfin.Plugin.NeverFin.Storage;
using Jellyfin.Plugin.NeverFin.Story;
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
/// <param name="channels">The ways to reach a person.</param>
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
    ChannelList channels,
    Localizer localizer,
    Func<string> language,
    TimeProvider time,
    ILogger<Courier> logger) : BackgroundService
{
    /// <summary>After this long, a story or a message is given up.</summary>
    public static readonly TimeSpan GiveUpAfter = TimeSpan.FromDays(3);

    private const string Popup = "popup";

    private const int MaxRefusals = 3;

    /// <summary>Room for the title of several stories together.</summary>
    private const int DigestTitle = 60;

    private static readonly TimeSpan _tick = TimeSpan.FromSeconds(20);

    /// <summary>A line on the TV makes sense only while the person is still there.</summary>
    private static readonly TimeSpan _popupFor = TimeSpan.FromMinutes(5);

    private static readonly TimeSpan _keepAnswers = TimeSpan.FromDays(60);

    /// <summary>Today, whatever the time zone.</summary>
    private static readonly TimeSpan _aDayAnywhere = TimeSpan.FromDays(2);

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

        foreach (var message in Due())
        {
            Route(message);
        }

        foreach (var (user, channel) in Due().Select(m => (m.UserId, m.Channel)).Distinct())
        {
            await SendAsync(user, channel, cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// Tries again at once everything that is waiting, for example after the admin fixed a channel.
    /// </summary>
    public void RetryNow()
    {
        var now = time.GetUtcNow();
        store.Change(s =>
        {
            s.Finished = [.. s.Finished.Select(f => f with { NextTry = now })];

            // The others are not late: they wait for the moment the person chose.
            s.Outbox = [.. s.Outbox.Select(m => m.Attempts > 0 ? m with { NextTry = now } : m)];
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

    /// <summary>
    /// Works out again when messages leave, because someone changed their mind. Those whose time has come only wait
    /// for the end of the silence or of the day, which are looked at every time.
    /// </summary>
    public void Reschedule()
    {
        var now = time.GetUtcNow();
        store.Change(s => s.Outbox = [.. s.Outbox.Select(m => m.Attempts == 0 && m.NextTry > now ? At(m, s.ChoicesOf(m.UserId), now) : m)]);
        Wake();
    }

    private OutgoingMessage At(OutgoingMessage message, Choices choices, DateTimeOffset now)
    {
        var due = Schedule.First(choices, now, choices.ZoneOr(time.LocalTimeZone));
        return message with { NextTry = due, Due = due };
    }

    private List<OutgoingMessage> Due()
    {
        var now = time.GetUtcNow();
        return store.Read(s => s.Outbox.Where(m => m.NextTry <= now).OrderBy(m => m.CreatedAt).ToList());
    }

    /// <summary>
    /// Checks that a message can still go where it was meant to, now that its time has come. When the person has left that
    /// channel, or does not want it there any more, another one takes its place, unless it was told there already.
    /// </summary>
    private void Route(OutgoingMessage message)
    {
        var usable = channels.Usable(store, message.UserId);
        var choices = store.Read(s => s.ChoicesOf(message.UserId));
        bool IsWanted(string channel) => message.Story is not { } told || PartsFor(choices, told.Story, channel, usable) is not null;
        var isHere = usable.Any(c => c.Channel == message.Channel);
        if (isHere && IsWanted(message.Channel))
        {
            return;
        }

        var story = message.Key[..(message.Key.LastIndexOf(':') + 1)];
        var other = usable.FirstOrDefault(c => IsWanted(c.Channel) && !store.Read(s => s.Notified.ContainsKey(story + c.Channel)))?.Channel;
        if (other is null)
        {
            // On a channel that is not there it still waits, in case the person connects again.
            if (isHere)
            {
                Drop(message, "unwanted");
            }

            return;
        }

        store.Change(s =>
        {
            var index = s.Outbox.FindIndex(m => m.Id == message.Id);
            if (index >= 0)
            {
                s.Outbox[index] = message with { Channel = other, Key = story + other, Attempts = 0, FailingSince = null, NextTry = message.Due ?? message.CreatedAt };
                s.Notified.Remove(message.Key);
                s.Notified[story + other] = message.CreatedAt;
            }
        });
    }

    /// <summary>
    /// Gives up a message that nobody wants: it was not told, so watching it again is another chance.
    /// </summary>
    private void Drop(OutgoingMessage message, string reason) => store.Change(s =>
    {
        if (s.Outbox.RemoveAll(m => m.Id == message.Id) > 0)
        {
            s.Notified.Remove(message.Key);
            s.Add(new Happening(time.GetUtcNow(), "quiet", library.GetUser(message.UserId)?.Name ?? string.Empty, message.Title, reason, message.UserId, message.Channel));
        }
    });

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
            var (outcome, story) = await resolver.ResolveAsync(media.Finished, store.Read(s => s.FindCorrection(media)), cancellationToken).ConfigureAwait(false);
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
                    Drop(finished, new Happening(time.GetUtcNow(), "quiet", user.Name, name, outcome == Outcome.Unclear ? "unclear" : "notover", finished.UserId));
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
        var tailored = library.Tailor(finished.UserId, user, story);
        if (tailored.IsEmpty)
        {
            Drop(finished);
            return;
        }

        var now = time.GetUtcNow();
        var key = $"{finished.UserId:N}:{story.AniListId}:";
        var choices = store.Read(s => s.ChoicesOf(finished.UserId));
        var usable = channels.Usable(store, finished.UserId);

        // The story waits as it is: where it goes, what it says and in which language is decided when it leaves.
        var told = new ToldStory(media.Title, media.Finished.Season, story);
        var messages = usable
            .Where(c => PartsFor(choices, tailored, c.Channel, usable) is not null)
            .Select(c => At(new OutgoingMessage(Guid.NewGuid(), finished.UserId, key + c.Channel, name, now, 0, now, c.Channel) { Story = told }, choices, now))
            .Select(m => m with { IsPlanned = m.NextTry > now })
            .ToList();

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

            // Once per person and season, whatever the channel: one added later does not hear about it again.
            var told = s.Notified.Keys.Where(k => k.StartsWith(key, StringComparison.Ordinal)).ToList();
            isNew = told.Count == 0;
            if (told.TrueForAll(k => k == key + Popup))
            {
                s.Outbox.AddRange(messages);
                messages.ForEach(m => s.Notified[m.Key] = now);
                foreach (var planned in messages.Where(m => m.IsPlanned))
                {
                    s.Add(new Happening(now, "planned", user.Name, name, null, finished.UserId, planned.Channel));
                }
            }

            if (messages.Count == 0)
            {
                s.Add(new Happening(now, "quiet", user.Name, name, usable.Count == 0 ? "nochannel" : HasBook(tailored) || tailored.Watch.Count > 0 ? "unwanted" : "nothing", finished.UserId));
            }
        });

        if (!isStillWanted || !isNew || !choices.IsOnScreen() || finished.SessionId is not { } session || now - finished.FinishedAt > _popupFor)
        {
            return;
        }

        // A line on the screen says only what the person wants to know somewhere.
        bool IsWanted(string happened) => choices.Where(happened) != Choices.Nowhere;
        var popup = writer.Write(
            LanguageFor(finished.UserId, null), media.Title, media.Finished.Season, tailored, new MessageWriter.Parts(IsWanted(Choices.Read), IsWanted(Choices.Watch), IsOver: IsWanted(Choices.Over)));
        if (popup.Brief.Length == 0)
        {
            return;
        }

        // Written before it is shown: whoever asks to be forgotten meanwhile leaves nothing behind.
        var shown = new Happening(now, "popup", user.Name, name, null, finished.UserId);
        store.Change(s =>
        {
            s.Notified[key + Popup] = now;
            s.Add(shown);
        });
        var isShown = false;
        try
        {
            isShown = await library.ShowAsync(finished.UserId, session, popup.Title, popup.Brief, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            // The popup is an extra: the message on the phone is already on its way.
            logger.LogWarning(e, "NeverFin could not show a message in Jellyfin");
        }

        if (!isShown)
        {
            store.Change(s =>
            {
                s.Notified.Remove(key + Popup);
                s.Activity.Remove(shown);
            });
        }
    }

    private static bool HasBook(AnimeStory story) => story.Books.Any(b => !b.IsAllCovered);

    /// <summary>
    /// Works out what a story says on a channel.
    /// </summary>
    /// <returns>What to write about; null when the person does not want to hear about it there.</returns>
    private static MessageWriter.Parts? PartsFor(Choices choices, AnimeStory story, string channel, IReadOnlyList<Connection> usable)
    {
        bool Wants(string happened) => choices.Wants(happened, channel, usable.Select(c => c.Channel));
        var (hasBook, hasMore) = (HasBook(story), story.Watch.Count > 0);
        if (!hasBook && !hasMore)
        {
            return Wants(Choices.Over) ? new MessageWriter.Parts(IsBrief: choices.IsBrief()) : null;
        }

        var (read, watch) = (Wants(Choices.Read), Wants(Choices.Watch));
        return (hasBook && read) || (hasMore && watch) ? new MessageWriter.Parts(read, watch, choices.IsBrief()) : null;
    }

    /// <summary>
    /// Writes a message as it has to be now.
    /// </summary>
    /// <returns>The message; null when there is nothing in it that this person wants or may see.</returns>
    private Message? Write(OutgoingMessage message, LibraryUser user, Connection connection, Choices choices, IReadOnlyList<Connection> usable)
    {
        if (message.Story is not { } told)
        {
            return message.Content;
        }

        var story = library.Tailor(message.UserId, user, told.Story);
        return story.IsEmpty || PartsFor(choices, story, message.Channel, usable) is not { } parts
            ? null
            : writer.Write(LanguageFor(message.UserId, connection.Language), told.Title, told.Season, story, parts) with { Id = message.Id };
    }

    /// <summary>
    /// Sends what is due to one person on one channel, in as few messages as possible.
    /// </summary>
    private async Task SendAsync(Guid userId, string channelId, CancellationToken cancellationToken)
    {
        var now = time.GetUtcNow();
        var tried = new HashSet<Guid>();

        // Read again before every message: meanwhile people change their mind, or ask to be forgotten.
        List<OutgoingMessage> Left() => [.. Due().Where(m => m.UserId == userId && m.Channel == channelId && !tried.Contains(m.Id))];
        var due = Left();
        if (due.Count == 0)
        {
            return;
        }

        if (library.GetUser(userId) is not { } user)
        {
            due.ForEach(m => Close(m, "failed", "internal"));
            return;
        }

        var usable = channels.Usable(store, userId);
        if (channels.Find(channelId) is not { } channel || store.Settings(channelId) is not { } settings || usable.FirstOrDefault(c => c.Channel == channelId) is not { } connection)
        {
            // The admin is changing the channel: the messages wait for the person to be connected again.
            foreach (var message in due)
            {
                Fail(message, "nochannel", now, now);
            }

            return;
        }

        var choices = store.Read(s => s.ChoicesOf(userId));
        var sent = store.Read(s => s.Deliveries.Where(d => d.UserId == userId && d.Channel == channelId).Select(d => d.Time).ToList());
        if (Schedule.Hold(choices, now, choices.ZoneOr(time.LocalTimeZone), sent, [.. due.Select(m => m.Due ?? m.CreatedAt)]) is not null)
        {
            Plan(due);
            return;
        }

        for (var isFirst = true; due.Count > 0; due = Left())
        {
            var pack = new List<(OutgoingMessage Message, Message Content)>();
            var room = channel.Capacity - DigestTitle;

            // What failed together is tried together, so that it is still the same message; what is new does not share its fate.
            foreach (var message in due.Where(m => m.FailingSince == due[0].FailingSince))
            {
                if (Write(message, user, connection, choices, usable) is not { } content)
                {
                    Drop(message, "unwanted");
                    tried.Add(message.Id);
                    continue;
                }

                room -= channel.Size(content);
                if (pack.Count > 0 && room < 0)
                {
                    break;
                }

                pack.Add((message, content));
            }

            if (pack.Count == 0)
            {
                continue;
            }

            tried.UnionWith(pack.Select(p => p.Message.Id));
            var isAnswering = await SendAsync(channel, settings, connection, pack, cancellationToken).ConfigureAwait(false);
            if (!isAnswering)
            {
                return;
            }

            // What had to be divided is still one delivery.
            if (isFirst)
            {
                store.Change(s =>
                {
                    s.Deliveries.RemoveAll(d => now - d.Time > _aDayAnywhere);
                    if (s.Connections.Exists(c => c.UserId == userId))
                    {
                        s.Deliveries.Add(new Storage.Delivery(userId, channelId, now));
                    }
                });
                isFirst = false;
            }
        }
    }

    /// <summary>
    /// Sends some stories as one message.
    /// </summary>
    /// <returns>Whether it is worth sending others now.</returns>
    private async Task<bool> SendAsync(IChannel channel, ChannelSettings settings, Connection connection, List<(OutgoingMessage Message, Message Content)> pack, CancellationToken cancellationToken)
    {
        try
        {
            var content = writer.Combine(LanguageFor(connection.UserId, connection.Language), [.. pack.Select(p => p.Content)]);
            await channel.SendAsync(settings, connection.Address, content, cancellationToken).ConfigureAwait(false);
            pack.ForEach(p => Close(p.Message, "sent"));
            return true;
        }
        catch (ChannelException e)
        {
            logger.LogWarning("NeverFin could not send a message: {Reason}", e.Message);
            var now = time.GetUtcNow();
            var isFinal = e.Problem is ChannelProblem.Blocked or ChannelProblem.Other or ChannelProblem.Shape
                || (e.Problem == ChannelProblem.Refused && pack[0].Message.Attempts + 1 >= MaxRefusals);
            if (!isFinal)
            {
                pack.ForEach(p => Fail(p.Message, e.Key, now, now + (e.RetryAfter ?? Pause(p.Message.Attempts))));
                return false;
            }

            if (pack.Count == 1 || e.Problem == ChannelProblem.Blocked)
            {
                pack.ForEach(p => Close(p.Message, "failed", e.Key));
                return e.Problem != ChannelProblem.Blocked;
            }
        }

        // One of them may be the reason: the others must not be lost with it.
        foreach (var one in pack)
        {
            if (!await SendAsync(channel, settings, connection, [one], cancellationToken).ConfigureAwait(false))
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>
    /// Takes a message out of the queue. One that was forgotten meanwhile must not come back in any form.
    /// </summary>
    private void Close(OutgoingMessage message, string kind, string? reason = null) => store.Change(s =>
    {
        if (s.Outbox.RemoveAll(m => m.Id == message.Id) == 0)
        {
            return;
        }

        if (kind == "failed")
        {
            // Never told: watching it again is another chance.
            s.Notified.Remove(message.Key);
        }

        s.Add(new Happening(time.GetUtcNow(), kind, library.GetUser(message.UserId)?.Name ?? string.Empty, message.Title, reason, message.UserId, message.Channel));
    });

    /// <summary>
    /// Takes note that a message could not leave. It is given up three days after the first time, not after it was written.
    /// </summary>
    private void Fail(OutgoingMessage message, string reason, DateTimeOffset now, DateTimeOffset next)
    {
        var since = message.FailingSince ?? now;
        if (next - since > GiveUpAfter)
        {
            Close(message, "failed", reason);
            return;
        }

        if (message.FailingSince is not null && next <= now)
        {
            return; // nothing new
        }

        store.Change(s =>
        {
            var index = s.Outbox.FindIndex(m => m.Id == message.Id);
            if (index >= 0)
            {
                s.Outbox[index] = message with { Attempts = next > now ? message.Attempts + 1 : message.Attempts, NextTry = next, FailingSince = since };
                if (message.FailingSince is null)
                {
                    s.Add(new Happening(now, "waiting", library.GetUser(message.UserId)?.Name ?? string.Empty, message.Title, reason, message.UserId, message.Channel));
                }
            }
        });
    }

    /// <summary>
    /// Says once that messages are ready and wait for the right moment.
    /// </summary>
    private void Plan(List<OutgoingMessage> messages)
    {
        if (messages.TrueForAll(m => m.IsPlanned))
        {
            return;
        }

        store.Change(s =>
        {
            foreach (var message in messages.Where(m => !m.IsPlanned))
            {
                var index = s.Outbox.FindIndex(m => m.Id == message.Id);
                if (index >= 0)
                {
                    s.Outbox[index] = message with { IsPlanned = true };
                    s.Add(new Happening(time.GetUtcNow(), "planned", library.GetUser(message.UserId)?.Name ?? string.Empty, message.Title, null, message.UserId, message.Channel));
                }
            }
        });
    }

    /// <summary>
    /// Chooses the language of a message: the person's choice, then the admin's, then what the channel says about the person.
    /// </summary>
    private string LanguageFor(Guid userId, string? person)
        => localizer.Choose(store.Read(s => s.People.GetValueOrDefault(userId)?.Language), language(), person, library.Language);

    private void Drop(FinishedMedia finished, Happening? happening = null) => store.Change(s =>
    {
        if (s.Finished.Remove(finished) && happening is not null)
        {
            s.Add(happening);
        }
    });

    private void Later(FinishedMedia finished, LibraryUser user, string name, TimeSpan pause, string reason)
    {
        var next = time.GetUtcNow() + pause;
        if (next - finished.FinishedAt > GiveUpAfter)
        {
            Drop(finished, new Happening(time.GetUtcNow(), reason == "notover" ? "quiet" : "failed", user.Name, name, reason, finished.UserId));
            return;
        }

        store.Change(s =>
        {
            var index = s.Finished.IndexOf(finished);
            if (index < 0)
            {
                return;
            }

            s.Finished[index] = finished with { Attempts = finished.Attempts + 1, NextTry = next };
            if (finished.Attempts == 0)
            {
                s.Add(new Happening(time.GetUtcNow(), "waiting", user.Name, name, reason, finished.UserId));
            }
        });
    }
}

using System.Text;
using System.Threading.Channels;
using Jellyfin.Plugin.NeverFin.Channels;
using Jellyfin.Plugin.NeverFin.Following;
using Jellyfin.Plugin.NeverFin.Library;
using Jellyfin.Plugin.NeverFin.Localization;
using Jellyfin.Plugin.NeverFin.Messages;
using Jellyfin.Plugin.NeverFin.Sources;
using Jellyfin.Plugin.NeverFin.Storage;
using Jellyfin.Plugin.NeverFin.Story;
using Jellyfin.Plugin.NeverFin.Web;
using Jellyfin.Plugin.NeverFin.Writing;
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
/// <param name="narrator">Has an AI write a few words above them, when the admin wants it.</param>
/// <param name="channels">The ways to reach a person.</param>
/// <param name="screens">Where a page of Jellyfin comes for a message.</param>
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
    Narrator narrator,
    ChannelList channels,
    WebScreens screens,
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

    /// <summary>The page asks as soon as the video is closed: one that has not asked by now does not know how.</summary>
    private static readonly TimeSpan _pageComes = TimeSpan.FromSeconds(4);

    private static readonly TimeSpan _keepNotified = TimeSpan.FromDays(60);

    /// <summary>Today, whatever the time zone.</summary>
    private static readonly TimeSpan _aDayAnywhere = TimeSpan.FromDays(2);

    private static readonly TimeSpan[] _pauses =
    [
        TimeSpan.FromMinutes(1), TimeSpan.FromMinutes(5), TimeSpan.FromMinutes(15), TimeSpan.FromHours(1), TimeSpan.FromHours(3), TimeSpan.FromHours(6),
    ];

    /// <summary>A message is worth more than nice words that come late.</summary>
    private static readonly TimeSpan _patience = TimeSpan.FromSeconds(45);

    /// <summary>While the last episode plays there is plenty of time, also for a model on a small computer.</summary>
    private static readonly TimeSpan _anEpisode = TimeSpan.FromMinutes(15);

    /// <summary>The requests to an AI are for everybody: who only starts one last episode after the other does not use them up.</summary>
    private const int MaxStarted = 5;

    private readonly Lock _lock = new();
    private readonly List<(Guid UserId, DateTimeOffset Time)> _startedLately = [];
    private readonly SemaphoreSlim _newStories = new(0, 1);
    private readonly SemaphoreSlim _newMessages = new(0, 1);
    private readonly Channel<(Guid UserId, Guid ItemId)> _started = Channel.CreateBounded<(Guid UserId, Guid ItemId)>(new BoundedChannelOptions(100) { FullMode = BoundedChannelFullMode.DropOldest, SingleReader = true });

    private TimeSpan _patienceLeft;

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
    /// Takes note that someone started the last episode of a season, or a film: there is time to have the text written.
    /// </summary>
    /// <param name="userId">The user.</param>
    /// <param name="itemId">The last episode or the film.</param>
    public void Started(Guid userId, Guid itemId)
    {
        if (!narrator.IsOn)
        {
            return;
        }

        lock (_lock)
        {
            var now = time.GetUtcNow();
            _startedLately.RemoveAll(s => now - s.Time > TimeSpan.FromDays(1));
            if (_startedLately.Count(s => s.UserId == userId) >= MaxStarted)
            {
                return; // the text is still written when the season ends
            }

            _startedLately.Add((userId, now));
        }

        _started.Writer.TryWrite((userId, itemId));
    }

    /// <summary>
    /// Has the texts written for someone who is about to finish a season. Nothing is saved but the texts.
    /// </summary>
    /// <param name="userId">The user.</param>
    /// <param name="itemId">The last episode or the film.</param>
    /// <param name="cancellationToken">Stops the work.</param>
    /// <returns>A task.</returns>
    public async Task PrepareTextsAsync(Guid userId, Guid itemId, CancellationToken cancellationToken)
    {
        if (library.GetUser(userId) is not { IsDisabled: false } user || !library.CanSee(userId, itemId) || library.Read(itemId) is not { } media)
        {
            return;
        }

        var (_, story) = await FindAsync(media, cancellationToken).ConfigureAwait(false);
        if (story is null or { IsIncomplete: true } || store.Read(s => s.Notified.Keys.Any(k => k.StartsWith(KeyOf(userId, story), StringComparison.Ordinal))))
        {
            return; // nothing to tell, or told already
        }

        var (choices, series) = store.Read(s => (s.ChoicesOf(userId), s.Recall(NewSeries(userId, media, story, story, time.GetUtcNow(), false))));
        var (tailored, usable, told) = (choices.Keep(library.Tailor(userId, user, News.LeaveOut(story, store.Read(s => s.FinishedBy(userId))))), channels.Usable(store, userId), new ToldStory(media.Title, media.Finished.Season, story, media.Id));
        var texts = usable
            .Select(c => PartsFor(choices, told, tailored, c.Channel, usable, series) is { IsBrief: false } parts ? FactsFor(LanguageFor(userId, c.Language), told, tailored, parts) : null)
            .Append(choices.IsOnScreen() && !series.IsSkipped ? FactsOnScreen(LanguageFor(userId, null), told, tailored, choices, series) : null)
            .OfType<Facts>()
            .DistinctBy(f => (f.Language, f.Content));
        foreach (var facts in texts)
        {
            await narrator.PrepareAsync(facts, _anEpisode, cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// Tells whether a person has a channel that works.
    /// </summary>
    /// <param name="userId">The user.</param>
    /// <returns>Whether they do.</returns>
    public bool CanReach(Guid userId) => channels.Usable(store, userId).Count > 0;

    /// <summary>
    /// Tells whether a season is finished, for a person, only when they have seen every episode.
    /// </summary>
    /// <param name="userId">The user.</param>
    /// <returns>Whether it is; otherwise its last episode is enough.</returns>
    public bool WaitsForAll(Guid userId) => store.Read(s => s.ChoicesOf(userId)).Ends == Choices.AllEpisodes;

    /// <summary>
    /// Writes what comes after a season or a film, for somebody who asks.
    /// </summary>
    /// <param name="series">The series, as the person has it.</param>
    /// <param name="language">The language to write in.</param>
    /// <param name="cancellationToken">Stops the request.</param>
    /// <returns>The message, with everything there is to say; null when there is nothing, or it cannot be told.</returns>
    /// <exception cref="SourceException">A source did not answer: try again later.</exception>
    public async Task<Message?> DescribeAsync(Series series, string language, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(series);
        if (library.GetUser(series.UserId) is not { } user || library.IsHidden(user, series))
        {
            return null;
        }

        var media = series.ItemId is { } item && library.CanSee(series.UserId, item) ? library.Read(item) : null;
        var story = media is null ? null : (await FindAsync(media, cancellationToken).ConfigureAwait(false)).Story;
        var correction = store.Read(s => media is null ? s.FindCorrection(series) : s.FindCorrection(media));
        if (correction is not null && media is null && series.ItemId is null && library.Search(series.Title).Count(e => e.Title == series.Title && e.Season == series.Season) > 1)
        {
            correction = null; // two have this name, and nobody can tell which of them it is about
        }

        if (story is null || (story.AniListId != series.Anime && correction?.Anime is null))
        {
            // The same season of the library may have grown since: now it ends with another part, which has its own line.
            story = (await resolver.ResolveAsync(new FinishedItem(null, 0, null, null, series.Anime, null), media is null ? correction : null, cancellationToken).ConfigureAwait(false)).Story;
        }

        var isOver = story is { IsIncomplete: false };
        story = isOver ? story : (await resolver.MeetAsync(series.Anime, cancellationToken).ConfigureAwait(false))?.Story;
        if (story is null)
        {
            return null;
        }

        var tailored = library.Tailor(series.UserId, user, News.LeaveOut(story, store.Read(s => s.FinishedBy(series.UserId))));
        return tailored.IsEmpty ? null : writer.Write(language, series.Title, series.Season, tailored, new MessageWriter.Parts(isOver && !series.IsRead)) with { Title = localizer.Get(language, "message.next", ("title", series.Title)) };
    }

    /// <summary>
    /// Tells a person what is new about a series they follow.
    /// </summary>
    /// <param name="series">The series, with everything they know from now on.</param>
    /// <param name="seasons">The seasons and the films of its story that were looked at, on AniList.</param>
    /// <param name="story">The works with something new.</param>
    /// <param name="news">What is new about each of them; empty when nothing is.</param>
    public void Tell(Series series, IReadOnlyCollection<int> seasons, AnimeStory story, IReadOnlyDictionary<string, string> news)
    {
        ArgumentNullException.ThrowIfNull(series);
        ArgumentNullException.ThrowIfNull(seasons);
        ArgumentNullException.ThrowIfNull(news);
        var now = time.GetUtcNow();
        var user = library.GetUser(series.UserId)?.Name ?? string.Empty;
        var choices = store.Read(s => s.ChoicesOf(series.UserId));
        var usable = channels.Usable(store, series.UserId);
        if (usable.Count == 0)
        {
            return; // the last channel went away right now: the news stays new
        }

        var told = new ToldStory(series.Title, null, story, null, news);
        List<OutgoingMessage> messages = news.Count == 0 ? [] : [.. usable
            .Where(c => PartsFor(choices, told, choices.Keep(story, news), c.Channel, usable, series) is not null)
            .Select(c => At(new OutgoingMessage(Guid.NewGuid(), series.UserId, $"{series.UserId:N}:news-{series.Anime}-{now.ToUnixTimeSeconds()}:{c.Channel}", series.Title, now, 0, now, c.Channel) { Story = told }, choices, now))
            .Select(m => m with { IsPlanned = m.NextTry > now })];

        // What is known and what is told are saved together: a restart can neither repeat a piece of news nor lose it.
        store.Change(s =>
        {
            if (!s.Series.Exists(x => x.UserId == series.UserId && x.Anime == series.Anime && x.IsFollowed))
            {
                return;
            }

            // What is known is known about the whole story, whichever season is followed from now on.
            s.Series = s.Series.ConvertAll(x => x.UserId == series.UserId && seasons.Contains(x.Anime) ? x with { Known = series.Known, NextCheck = series.NextCheck } : x);
            s.Outbox.AddRange(messages);
            messages.ForEach(m => s.Notified[m.Key] = now);
            foreach (var old in s.Notified.Where(k => k.Key.Contains(":news-", StringComparison.Ordinal) && now - k.Value > _keepNotified).Select(k => k.Key).ToList())
            {
                s.Notified.Remove(old);
            }

            foreach (var planned in messages.Where(m => m.IsPlanned))
            {
                s.Add(new Happening(now, "planned", user, series.Title, null, series.UserId, planned.Channel));
            }

            if (news.Count > 0 && messages.Count == 0)
            {
                s.Add(new Happening(now, "quiet", user, series.Title, "unwanted", series.UserId));
            }
        });
        if (messages.Count > 0)
        {
            Wake();
        }
    }

    /// <summary>
    /// Does everything that is due.
    /// </summary>
    /// <param name="cancellationToken">Stops the work.</param>
    /// <returns>A task.</returns>
    public async Task WorkAsync(CancellationToken cancellationToken)
    {
        await FindStoriesAsync(cancellationToken).ConfigureAwait(false);
        await SendDueAsync(cancellationToken).ConfigureAwait(false);
    }

    private async Task FindStoriesAsync(CancellationToken cancellationToken)
    {
        foreach (var finished in store.Read(s => s.Finished.Where(f => f.NextTry <= time.GetUtcNow()).ToList()))
        {
            await PrepareAsync(finished, cancellationToken).ConfigureAwait(false);
            Wake(_newMessages);
        }
    }

    /// <summary>
    /// Sends the messages whose time has come.
    /// </summary>
    /// <param name="cancellationToken">Stops the work.</param>
    /// <returns>A task.</returns>
    internal async Task SendDueAsync(CancellationToken cancellationToken)
    {
        // Whatever goes wrong with one message or one person must not stop the others.
        foreach (var message in Due())
        {
            try
            {
                Route(message);
            }
            catch (Exception e)
            {
                Broken([message], e);
            }
        }

        _patienceLeft = _patience;
        foreach (var (user, channel) in Due().Select(m => (m.UserId, m.Channel)).Distinct())
        {
            try
            {
                await SendAsync(user, channel, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception e) when (!cancellationToken.IsCancellationRequested)
            {
                Broken([.. Due().Where(m => m.UserId == user && m.Channel == channel)], e);
            }
        }
    }

    /// <summary>
    /// Finds which anime the seasons a correction may change are taken for, before it is saved.
    /// </summary>
    /// <param name="correction">The correction.</param>
    /// <param name="cancellationToken">Stops the request.</param>
    /// <returns>The anime on AniList, by season or film in the library.</returns>
    public async Task<IReadOnlyDictionary<Guid, int>> RecogniseAsync(Correction correction, CancellationToken cancellationToken)
    {
        var taken = new Dictionary<Guid, int>();
        await EachAsync(correction, s => s.Series.Select(x => x.ItemId), async (item, media) =>
        {
            if ((await TakeAsync(media, cancellationToken).ConfigureAwait(false)).Anime is { } anime)
            {
                taken[item] = anime;
            }
        }).ConfigureAwait(false);
        return taken;
    }

    /// <summary>
    /// Tells again the messages that are waiting, after the admin corrected a season or a film, and follows the right anime
    /// from now on. Saving the same correction again puts right what a source kept from being done.
    /// </summary>
    /// <param name="correction">The correction, also when it was taken away.</param>
    /// <param name="before">What the seasons were taken for, as <see cref="RecogniseAsync"/> gave it.</param>
    /// <param name="cancellationToken">Stops the request.</param>
    /// <returns>A task.</returns>
    public async Task CorrectAsync(Correction correction, IReadOnlyDictionary<Guid, int> before, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(before);

        // The other seasons of the series may be clear now.
        await EachAsync(correction, s => s.Unclear.Select(u => (Guid?)u.ItemId), async (_, media) =>
        {
            if (!correction.IsAbout(media))
            {
                NoteUnclear(media, (await FindAsync(media, cancellationToken).ConfigureAwait(false)).Outcome);
            }
        }).ConfigureAwait(false);

        await EachAsync(correction, s => s.Series.Select(x => x.ItemId), async (item, media) =>
        {
            var (outcome, anime) = await TakeAsync(media, cancellationToken).ConfigureAwait(false);
            if (anime is null && outcome is not (Outcome.Unclear or Outcome.NotAnime or Outcome.Adult))
            {
                return; // a season that has grown and is not over: what it was is still true
            }

            if (anime is not null && store.Read(s => s.Series.TrueForAll(x => x.ItemId != item || x.IsAdded || x.Anime == anime)))
            {
                return; // only the book or the numbers were corrected
            }

            if (anime is null && !before.ContainsKey(item) && !correction.IsAbout(media))
            {
                return; // another season, which nobody recognised before either: it has nothing to do with this
            }

            var known = anime is { } right ? await resolver.MeetAsync(right, cancellationToken).ConfigureAwait(false) : null;
            store.Change(s => s.Replace(item, before.TryGetValue(item, out var wrong) ? wrong : null, known is { } met ? (met.Anime.Id, met.Books, met.Story.Seasons) : null));
        }).ConfigureAwait(false);

        await EachAsync(correction, s => s.Outbox.Select(m => m.Story?.ItemId), async (item, media) =>
        {
            if ((await FindAsync(media, cancellationToken).ConfigureAwait(false)).Story is not { } story)
            {
                if (correction.IsAbout(media))
                {
                    store.Read(s => s.Outbox.Where(m => m.Story?.ItemId == item).ToList()).ForEach(m => Drop(m, "unclear"));
                }

                return;
            }

            store.Change(s =>
            {
                foreach (var message in s.Outbox.Where(m => m.Story?.ItemId == item).ToList())
                {
                    // What is told is the right season: watching it again must not tell it twice.
                    var key = KeyOf(message.UserId, story) + message.Channel;
                    var isTold = key != message.Key && s.Notified.ContainsKey(key);
                    var index = s.Outbox.IndexOf(message);
                    s.Notified.Remove(message.Key);
                    s.Notified.TryAdd(key, message.CreatedAt);
                    if (isTold)
                    {
                        s.Outbox.RemoveAt(index);
                    }
                    else
                    {
                        s.Outbox[index] = message with { Key = key, Story = message.Story! with { Story = story } };
                    }
                }
            });
        }).ConfigureAwait(false);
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
        _newStories.Dispose();
        _newMessages.Dispose();
        base.Dispose();
    }

    /// <inheritdoc />
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        Adopt();
        sources.CleanUp();

        // Apart: who has just finished watching is in front of the screen, and must not wait for the messages of the others.
        await Task.WhenAll(
            RepeatAsync(FindStoriesAsync, _newStories, stoppingToken),
            RepeatAsync(SendDueAsync, _newMessages, stoppingToken),
            PrepareAllTextsAsync(stoppingToken)).ConfigureAwait(false);
    }

    /// <summary>
    /// Goes through the seasons and films a correction may change. One that a source does not answer about does not keep the others as they were.
    /// </summary>
    private async Task EachAsync(Correction correction, Func<State, IEnumerable<Guid?>> items, Func<Guid, LibraryMedia, Task> change)
    {
        ArgumentNullException.ThrowIfNull(correction);
        foreach (var item in store.Read(s => items(s).OfType<Guid>().Distinct().ToList()))
        {
            try
            {
                if (library.Read(item) is { } media && (correction.IsAbout(media) || correction.IsSameSeries(media)))
                {
                    await change(item, media).ConfigureAwait(false);
                }
            }
            catch (SourceException e)
            {
                logger.LogWarning("NeverFin could not correct everything about {Title}, and saving it again will: {Reason}", correction.Title, e.Message);
            }
        }
    }

    /// <summary>
    /// Finds which anime a season is taken for: one that is still on air has no story yet, but the admin may have said which it is.
    /// </summary>
    private async Task<(Outcome Outcome, int? Anime)> TakeAsync(LibraryMedia media, CancellationToken cancellationToken)
    {
        var (outcome, story) = await FindAsync(media, cancellationToken).ConfigureAwait(false);
        return (outcome, story?.AniListId ?? store.Read(s => s.FindCorrection(media))?.Anime);
    }

    private async Task PrepareAllTextsAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                var (user, item) = await _started.Reader.ReadAsync(stoppingToken).ConfigureAwait(false);
                await PrepareTextsAsync(user, item, stoppingToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                return;
            }
            catch (SourceException)
            {
                // The story is looked for again when the episode ends.
            }
            catch (Exception e)
            {
                logger.LogError(e, "NeverFin could not prepare a text");
            }
        }
    }

    private async Task RepeatAsync(Func<CancellationToken, Task> work, SemaphoreSlim wake, CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await work(stoppingToken).ConfigureAwait(false);
                await wake.WaitAsync(_tick, stoppingToken).ConfigureAwait(false);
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
        return store.Read(s =>
        {
            // Whoever has other stories on the way gets them all together.
            var waiting = s.Finished.Where(f => f.NextTry <= now).Select(f => f.UserId).ToHashSet();
            return s.Outbox.Where(m => m.NextTry <= now && !waiting.Contains(m.UserId)).OrderBy(m => m.CreatedAt).ToList();
        });
    }

    /// <summary>
    /// Checks that a message can still go where it was meant to, now that its time has come. When the person has left that
    /// channel, or does not want it there any more, another one takes its place, unless it was told there already.
    /// </summary>
    private void Route(OutgoingMessage message)
    {
        if (library.GetUser(message.UserId) is not { IsDisabled: false } user)
        {
            return;
        }

        var usable = channels.Usable(store, message.UserId);
        var choices = store.Read(s => s.ChoicesOf(message.UserId));
        var (story, series) = message.Story is { } told ? AsItIsNow(message.UserId, user, told) : (null, null);
        bool IsWanted(string channel) => story is null || (!story.IsEmpty && PartsFor(choices, message.Story!, story, channel, usable, series) is not null);
        var isHere = usable.Any(c => c.Channel == message.Channel);
        if (isHere && IsWanted(message.Channel))
        {
            if (message is { Attempts: 0, FailingSince: not null })
            {
                // It was only waiting for the channel, which is back: the three days are for sending it.
                Update(message, m => m with { FailingSince = null });
            }

            return;
        }

        var key = message.Key[..(message.Key.LastIndexOf(':') + 1)];
        var other = usable.FirstOrDefault(c => IsWanted(c.Channel) && !store.Read(s => s.Notified.ContainsKey(key + c.Channel)))?.Channel;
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
                s.Outbox[index] = s.Outbox[index] with { Channel = other, Key = key + other, Attempts = 0, FailingSince = null, IsCounted = false, NextTry = message.Due ?? message.CreatedAt };
                s.Notified.Remove(message.Key);
                s.Notified[key + other] = message.CreatedAt;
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
            s.Add(new Happening(time.GetUtcNow(), "quiet", library.GetUser(message.UserId)?.Name ?? string.Empty, message.Title, reason, message.UserId, message.Channel) { About = message.Story?.ItemId });
        }
    });

    /// <summary>
    /// What the admin said before 0.11.0 did not say of which series: now it counts for the other seasons too.
    /// </summary>
    private void Adopt()
    {
        try
        {
            var found = store.Read(s => s.Corrections.Where(c => c is { SeriesId: null, Item.Season: not null }).Select(c => c.ItemId).ToList())
                .Select(id => (Id: id, library.Read(id)?.SeriesId)).Where(x => x.SeriesId is not null).ToDictionary(x => x.Id, x => x.SeriesId);
            if (found.Count > 0)
            {
                store.Change(s => s.Corrections = s.Corrections.ConvertAll(c => c.SeriesId is null && found.TryGetValue(c.ItemId, out var series) ? c with { SeriesId = series } : c));
            }
        }
        catch (Exception e)
        {
            logger.LogWarning(e, "NeverFin could not read of which series the corrections are"); // they still count for their own season
        }
    }

    /// <summary>
    /// Keeps the list of what the admin has to say as it is today.
    /// </summary>
    private void NoteUnclear(LibraryMedia media, Outcome outcome)
    {
        if (outcome == Outcome.Unclear || store.Read(s => s.Unclear.Exists(u => u.ItemId == media.Id)))
        {
            store.Change(s => s.SetUnclear(media, outcome == Outcome.Unclear));
        }
    }

    private static TimeSpan Pause(int attempts) => _pauses[Math.Min(attempts, _pauses.Length - 1)];

    private void Wake()
    {
        Wake(_newStories);
        Wake(_newMessages);
    }

    private static void Wake(SemaphoreSlim wake)
    {
        if (wake.CurrentCount == 0)
        {
            try
            {
                wake.Release();
            }
            catch (SemaphoreFullException)
            {
                // Someone else just did.
            }
        }
    }

    private async Task PrepareAsync(FinishedMedia finished, CancellationToken cancellationToken)
    {
        var (user, name) = (new LibraryUser(string.Empty, true), "?");
        try
        {
            if (library.GetUser(finished.UserId) is not { IsDisabled: false } found || !library.CanSee(finished.UserId, finished.ItemId) || library.Read(finished.ItemId) is not { } media)
            {
                Drop(finished);
                return;
            }

            (user, name) = (found, media.Finished.Season is { } season ? $"{media.Title} S{season}" : media.Title);
            var (outcome, story) = await FindAsync(media, cancellationToken).ConfigureAwait(false);
            NoteUnclear(media, outcome);
            switch (outcome)
            {
                case Outcome.Found or Outcome.Incomplete when story is not null:
                    await DeliverAsync(finished, user, media, name, story, cancellationToken).ConfigureAwait(false);
                    break;
                case Outcome.JustAired:
                    Later(finished, user.Name, name, TimeSpan.FromHours(6), "notover");
                    break;
                case Outcome.NotAnime or Outcome.Adult:
                    Drop(finished);
                    break;
                default:
                    Drop(finished, new Happening(time.GetUtcNow(), "quiet", user.Name, name, outcome == Outcome.Unclear ? "unclear" : "notover", finished.UserId) { ItemId = media.Id, About = media.Id });
                    break;
            }
        }
        catch (SourceException e)
        {
            logger.LogWarning("NeverFin will look for the story of {Title} again later: {Reason}", name, e.Message);
            Later(finished, user.Name, name, Pause(finished.Attempts), "sources", e.IsAboutTitle);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            logger.LogError(e, "NeverFin could not find the story of {Title}", name);
            Later(finished, user.Name, name, Pause(finished.Attempts), "internal");
        }
    }

    private async Task DeliverAsync(FinishedMedia finished, LibraryUser user, LibraryMedia media, string name, AnimeStory story, CancellationToken cancellationToken)
    {
        var tailored = library.Tailor(finished.UserId, user, News.LeaveOut(story, store.Read(s => s.FinishedBy(finished.UserId))));
        if (tailored.IsEmpty)
        {
            Drop(finished);
            return;
        }

        var now = time.GetUtcNow();

        // The last episodes are missing: this is not the end, which will be told when it comes.
        var isEnd = !story.IsIncomplete;
        var key = KeyOf(finished.UserId, story);
        var choices = store.Read(s => s.ChoicesOf(finished.UserId));
        var usable = channels.Usable(store, finished.UserId);
        var wanted = choices.Keep(tailored);

        // The story waits as it is: where it goes, what it says and in which language is decided when it leaves.
        var told = new ToldStory(media.Title, media.Finished.Season, story, media.Id);
        var whole = library.Tailor(finished.UserId, user, News.LeaveOut(story, store.Read(s => s.FinishedBy(finished.UserId))), true);
        var series = NewSeries(finished.UserId, media, story, whole, now, choices.FollowsAll());
        series = store.Read(s => s.Recall(series));
        var messages = usable
            .Where(c => PartsFor(choices, told, wanted, c.Channel, usable, series) is not null)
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

            if (isEnd)
            {
                s.Remember(s.Recall(series)); // again: a button may have been pressed meanwhile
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
                    s.Add(new Happening(now, "planned", user.Name, name, null, finished.UserId, planned.Channel) { About = media.Id });
                }
            }

            if (messages.Count == 0)
            {
                s.Add(new Happening(now, "quiet", user.Name, name, series.IsSkipped ? "skipped" : usable.Count == 0 ? "nochannel" : HasBook(tailored) || tailored.Watch.Count > 0 || !isEnd ? "unwanted" : "nothing", finished.UserId) { About = media.Id });
            }
        });

        if (!isStillWanted || !isNew || !isEnd || series.IsSkipped || !choices.IsOnScreen() || finished.SessionId is not { } session || now - finished.FinishedAt > _popupFor)
        {
            return;
        }

        var (spoken, parts) = (LanguageFor(finished.UserId, null), PartsOnScreen(choices, series));
        var popup = writer.Write(spoken, media.Title, media.Finished.Season, wanted, parts);
        if (popup.Brief.Length == 0)
        {
            return;
        }

        // Nobody waits for an AI in front of the television: its words are there already, or they are not used.
        var line = narrator.Find(FactsOnScreen(spoken, told, wanted, choices, series))?.Brief ?? popup.Brief;
        ScreenMessage WriteForPage(string? page)
        {
            var language = LanguageFor(finished.UserId, page);
            var message = writer.Write(language, media.Title, media.Finished.Season, wanted, parts with { IsBrief = choices.IsBrief() });
            message = !choices.IsBrief() && narrator.Find(FactsFor(language, told, wanted, parts)) is { } text ? writer.Narrate(language, message, text) : message;

            // The buttons are about the whole story, not only about this season.
            return new ScreenMessage(language, message with { Buttons = [writer.Buttons(language, series with { Season = null })] });
        }

        // Written before it is shown: whoever asks to be forgotten meanwhile leaves nothing behind.
        var shown = new Happening(now, "popup", user.Name, name, null, finished.UserId) { About = media.Id };
        store.Change(s =>
        {
            s.Notified[key + Popup] = now;
            s.Add(shown);
        });
        var isShown = false;
        try
        {
            // In the browser there is room for everything. Any other screen, or a browser without the script, gets the line.
            isShown = (library.FindScreen(finished.UserId, session) is { } screen
                    && await screens.ShowAsync(finished.UserId, screen.Device, WriteForPage, screen.IsBrowser && screens.IsOn ? _pageComes : TimeSpan.Zero, cancellationToken).ConfigureAwait(false))
                || await library.ShowAsync(finished.UserId, session, popup.Title, line, cancellationToken).ConfigureAwait(false);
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

    /// <summary>The first part of the names of what was told to a person about a season.</summary>
    private static string KeyOf(Guid userId, AnimeStory story) => $"{userId:N}:{(story.IsIncomplete ? "missing-" : story.Doubt is not null ? "maybe-" : string.Empty)}{story.AniListId}:";

    private static bool HasBook(AnimeStory story) => story.Books.Any(b => !b.IsAllCovered);

    private static Series NewSeries(Guid userId, LibraryMedia media, AnimeStory story, AnimeStory tailored, DateTimeOffset now, bool isFollowed) => new(
        userId, story.AniListId, media.Title, media.Finished.Season, now, [.. story.Books.Select(b => b.AniListId)], story.Seasons, News.Compare(tailored, [], now, _ => false).Known)
    {
        ItemId = media.ItemId,
        IsFollowed = isFollowed,
    };

    /// <summary>A line on the screen says only what the person wants to know somewhere.</summary>
    private static MessageWriter.Parts PartsOnScreen(Choices choices, Series series)
    {
        bool IsWanted(string happened) => choices.Where(happened) != Choices.Nowhere;
        return new MessageWriter.Parts(IsWanted(Choices.Read) && !series.IsRead, IsWanted(Choices.Watch), IsOver: IsWanted(Choices.Over));
    }

    private Facts? FactsFor(string language, ToldStory told, AnimeStory story, MessageWriter.Parts parts)
        => told is { News: null } && story is { IsIncomplete: false, Doubt: null } ? Facts.From(language, told.Title, told.Season, MessageWriter.Only(story, parts), localizer) : null;

    /// <summary>
    /// Gets what an AI is told for the line on the screen. There are no facts under that one: when the book is over, or where
    /// to continue is not certain, only the usual words say so.
    /// </summary>
    private Facts? FactsOnScreen(string language, ToldStory told, AnimeStory story, Choices choices, Series series)
    {
        var parts = PartsOnScreen(choices, series);
        return !choices.IsBrief() && FactsFor(language, told, story, parts) is { } facts && (facts.IsAboutBook || MessageWriter.Only(story, parts).Books.Count == 0) ? facts : null;
    }

    /// <summary>
    /// Works out what a story says on a channel.
    /// </summary>
    /// <returns>What to write about; null when the person does not want to hear about it there.</returns>
    private static MessageWriter.Parts? PartsFor(Choices choices, ToldStory told, AnimeStory story, string channel, IReadOnlyList<Connection> usable, Series? series)
    {
        bool Wants(string happened) => choices.Wants(happened, channel, usable.Select(c => c.Channel));
        if (series is { IsSkipped: true })
        {
            return null;
        }

        if (told.News is not null)
        {
            return series is { IsFollowed: true } && story.Books.Count + story.Watch.Count > 0 && Wants(Choices.News) ? new MessageWriter.Parts() : null;
        }

        if (story.IsIncomplete)
        {
            return Wants(Choices.Watch) ? new MessageWriter.Parts() : null;
        }

        var isRead = series is { IsRead: true };
        var (hasBook, hasMore) = (HasBook(story) && !isRead, story.Watch.Count + story.Missing.Count > 0);
        if (!hasBook && !hasMore)
        {
            // Nothing that this person wants to hear about is not nothing at all.
            return Wants(Choices.Over) && !(story.IsFiltered && (isRead || story.Books.Count == 0)) ? new MessageWriter.Parts(!isRead, IsBrief: choices.IsBrief()) : null;
        }

        var (read, watch) = (Wants(Choices.Read) && !isRead, Wants(Choices.Watch));
        return (hasBook && read) || (hasMore && watch) ? new MessageWriter.Parts(read, watch, choices.IsBrief()) : null;
    }

    /// <summary>
    /// Writes a message as it has to be now.
    /// </summary>
    /// <returns>The message, without and with the text of an AI; null when there is nothing in it that this person wants or may see.</returns>
    private (Message Plain, Message Told)? Write(OutgoingMessage message, LibraryUser user, Connection connection, Choices choices, IReadOnlyList<Connection> usable)
    {
        if (message.Story is not { } told)
        {
            return message.Content is { } ready ? (ready, ready) : null;
        }

        var (story, series) = AsItIsNow(message.UserId, user, told);
        if (story.IsEmpty || (series is not null && library.IsHidden(user, series)) || PartsFor(choices, told, story, message.Channel, usable, series) is not { } parts)
        {
            return null;
        }

        var spoken = LanguageFor(message.UserId, connection.Language);
        var content = told.News is { } news ? writer.WriteNews(spoken, told.Title, story, news)
            : story.IsIncomplete ? writer.WriteIncomplete(spoken, told.Title, told.Season, story)
            : writer.Write(spoken, told.Title, told.Season, story, parts);
        content = content with { Id = message.Id };
        var channel = channels.Find(message.Channel);
        content = series is null ? content
            : channel is not null && store.Settings(message.Channel) is { } settings && channel.HasButtons(settings) ? content with { Buttons = [writer.Buttons(spoken, series)] }
            : store.Read(s => s.Address) is { } address ? content with { Sections = [.. content.Sections, new MessageSection(string.Empty, [new MessageLine(localizer.Get(spoken, "message.series"), address) { IsAction = true }])] }
            : content;
        if (parts.IsBrief || narrator.Find(FactsFor(spoken, told, story, parts)) is not { } text)
        {
            return (content, content);
        }

        // Some services take little text: the facts must not make room for nice words.
        var narrated = writer.Narrate(spoken, content, text);
        return (content, channel?.Size(narrated) > channel?.Capacity ? content : narrated);
    }

    /// <summary>
    /// Gets what is left of a story for a person who may have pressed a button, or finished something else, while it was
    /// waiting; and what they say about it. News are about the season that is followed now.
    /// </summary>
    private (AnimeStory Story, Series? Series) AsItIsNow(Guid userId, LibraryUser user, ToldStory told)
    {
        var anime = told.Story.AniListId;
        var (choices, series, finished) = store.Read(s => (s.ChoicesOf(userId), told.News is null ? s.Series.Find(x => x.UserId == userId && x.Anime == anime) : s.Followed(userId, anime), s.FinishedBy(userId)));
        return (choices.Keep(library.Tailor(userId, user, News.LeaveOut(told.Story, finished, told.News is not null && series is { IsRead: true })), told.News), series);
    }

    /// <summary>
    /// Counts the episodes the library does not have. When there are as many as AniList says, none is missing: they are
    /// only numbered in another way, for example from 0.
    /// </summary>
    private static List<int> MissingFrom(LibraryMedia media, EpisodeRange? numbers)
    {
        if (numbers is null || media.Episodes.Count == 0)
        {
            return [];
        }

        var isHere = media.Episodes.Count(n => n >= numbers.First || (numbers.First == 1 && n == 0));
        var all = Enumerable.Range(numbers.First, numbers.Last - numbers.First + 1).ToList();
        return isHere >= all.Count ? [] : [.. all.Except(media.Episodes)];
    }

    /// <summary>
    /// Tells whether a season really does not end in the library. AniList also counts recaps and an episode 0 that other
    /// sites keep among the specials, and sees as one season what they may cut in two.
    /// </summary>
    private bool IsSurelyIncomplete(LibraryMedia media, AnimeStory story)
        => story is { IsIncomplete: true, Episodes: { } all } && all.Last - media.Finished.LastEpisode > SeasonMapping.MaxUncounted && !library.HasLaterSeason(media.Id);

    /// <summary>
    /// Finds the story of a season or a film, with the episodes that are missing from the library.
    /// </summary>
    /// <returns>What was found out; the story is null when there is nothing to tell.</returns>
    private async Task<(Outcome Outcome, AnimeStory? Story)> FindAsync(LibraryMedia media, CancellationToken cancellationToken)
    {
        var (outcome, story) = await resolver.ResolveAsync(store.Read(s => s.Complete(media)).Finished, store.Read(s => s.FindCorrection(media)), cancellationToken).ConfigureAwait(false);
        story = outcome is Outcome.Found or Outcome.Incomplete ? story! with { Missing = MissingFrom(media, story!.Episodes) } : null;
        return outcome == Outcome.Incomplete && !IsSurelyIncomplete(media, story!) ? (Outcome.NotOver, null) : (outcome, story);
    }

    /// <summary>
    /// Sends what is due to one person on one channel, in as few messages as possible.
    /// </summary>
    private async Task SendAsync(Guid userId, string channelId, CancellationToken cancellationToken)
    {
        // Everything is read again before every message: meanwhile people change their mind, leave, or ask to be forgotten.
        var (tried, asked) = (new HashSet<Guid>(), new HashSet<Guid>());
        while (Due().Where(m => m.UserId == userId && m.Channel == channelId && !tried.Contains(m.Id)).ToList() is { Count: > 0 } due)
        {
            if (!await SendNextAsync(userId, channelId, due, tried, asked, cancellationToken).ConfigureAwait(false))
            {
                return;
            }
        }
    }

    /// <summary>
    /// Sends as much of what is due as fits in one message.
    /// </summary>
    /// <returns>Whether it is worth sending the rest now.</returns>
    private async Task<bool> SendNextAsync(Guid userId, string channelId, List<OutgoingMessage> due, HashSet<Guid> tried, HashSet<Guid> asked, CancellationToken cancellationToken)
    {
        var now = time.GetUtcNow();
        if (library.GetUser(userId) is not { } user)
        {
            Close(due, "failed", "internal");
            return false;
        }

        if (user.IsDisabled)
        {
            Close(due, "failed", "disabled");
            return false;
        }

        var usable = channels.Usable(store, userId);
        if (channels.Find(channelId) is not { } channel || store.Settings(channelId) is not { } settings || usable.FirstOrDefault(c => c.Channel == channelId) is not { } connection)
        {
            // The admin is changing the channel: the messages wait for the person to be connected again.
            due.ForEach(m => Fail(m, "nochannel", now, now));
            return false;
        }

        var choices = store.Read(s => s.ChoicesOf(userId));
        var sent = store.Read(s => s.Deliveries.Where(d => d.UserId == userId && d.Channel == channelId).Select(d => d.Time).ToList());
        bool MustWait(Choices c) => Schedule.Hold(c, now, c.ZoneOr(time.LocalTimeZone), sent, due.Select(m => m.Due ?? m.CreatedAt)) is not null;
        if (MustWait(choices))
        {
            // The rest of what began to arrive today is not one more message; silence is silence for everything.
            var rest = MustWait(choices with { MaxPerDay = 0 }) ? [] : due.Where(m => m.IsCounted).ToList();
            Plan([.. due.Except(rest)]);
            if (rest.Count == 0)
            {
                return false;
            }

            due = rest;
        }

        if (await WaitForTextsAsync(due.Where(m => asked.Add(m.Id)), user, connection, choices, usable, cancellationToken).ConfigureAwait(false))
        {
            return true; // it took a moment: everything is read again
        }

        var ready = new List<(OutgoingMessage Message, Message Plain, Message Told)>();

        // What failed together is tried together, so that it is still the same message; what is new does not share its fate.
        foreach (var message in due.Where(m => m.FailingSince == due[0].FailingSince))
        {
            (Message Plain, Message Told)? content;
            try
            {
                content = Write(message, user, connection, choices, usable);
            }
            catch (Exception e)
            {
                tried.Add(message.Id);
                Broken([message], e);
                continue;
            }

            if (content is not { } written)
            {
                tried.Add(message.Id);
                Drop(message, "unwanted");
                continue;
            }

            ready.Add((message, written.Plain, written.Told));
        }

        // Nice words are not worth one more notification.
        var pack = Fit(channel, ready.Select(r => (r.Message, r.Told)));
        if (pack.Count < ready.Count && Fit(channel, ready.Select(r => (r.Message, r.Plain))) is var plain && plain.Count > pack.Count)
        {
            pack = plain;
        }

        tried.UnionWith(pack.Select(p => p.Message.Id));
        return pack.Count == 0 || await SendAsync(channel, settings, connection, pack, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Takes as many messages as fit in one. The first always does: alone, a channel shortens it by itself.
    /// </summary>
    private static List<(OutgoingMessage Message, Message Content)> Fit(IChannel channel, IEnumerable<(OutgoingMessage Message, Message Content)> messages)
    {
        var room = channel.Capacity - DigestTitle;
        return [.. messages.TakeWhile((m, i) => (room -= channel.Size(m.Content)) >= 0 || i == 0)];
    }

    /// <summary>
    /// Waits a little for the texts of an AI that are not ready, all together. The time is one for everything that leaves in
    /// a round: a service that does not answer must not make the last person wait for the sum.
    /// </summary>
    /// <returns>Whether there was something to wait for.</returns>
    private async Task<bool> WaitForTextsAsync(
        IEnumerable<OutgoingMessage> messages, LibraryUser user, Connection connection, Choices choices, IReadOnlyList<Connection> usable, CancellationToken cancellationToken)
    {
        var missing = new List<Facts>();
        if (_patienceLeft <= TimeSpan.Zero)
        {
            return false;
        }

        foreach (var message in messages.ToList())
        {
            if (!narrator.IsOn || message.Story is not { } told)
            {
                continue;
            }

            var (story, series) = AsItIsNow(message.UserId, user, told);
            if (!story.IsEmpty && PartsFor(choices, told, story, message.Channel, usable, series) is { IsBrief: false } parts
                && FactsFor(LanguageFor(message.UserId, connection.Language), told, story, parts) is { } facts && narrator.Find(facts) is null)
            {
                missing.Add(facts);
            }
        }

        var start = time.GetUtcNow();
        await Task.WhenAll(missing.Select(f => narrator.PrepareAsync(f, _patienceLeft, cancellationToken))).ConfigureAwait(false);
        _patienceLeft -= time.GetUtcNow() - start is { Ticks: > 0 } waited ? waited : TimeSpan.Zero;
        return missing.Count > 0;
    }

    /// <summary>
    /// Sends some stories as one message.
    /// </summary>
    /// <returns>Whether it is worth sending others now.</returns>
    private async Task<bool> SendAsync(IChannel channel, ChannelSettings settings, Connection connection, List<(OutgoingMessage Message, Message Content)> pack, CancellationToken cancellationToken)
    {
        List<OutgoingMessage> messages = [.. pack.Select(p => p.Message)];
        try
        {
            var content = writer.Combine(LanguageFor(connection.UserId, connection.Language), [.. pack.Select(p => p.Content)]);
            await channel.SendAsync(settings, connection.Address, content, cancellationToken).ConfigureAwait(false);
        }
        catch (ChannelException e)
        {
            logger.LogWarning("NeverFin could not send a message: {Reason}", e.Message);
            var now = time.GetUtcNow();
            var isFinal = e.Problem is ChannelProblem.Blocked or ChannelProblem.Other or ChannelProblem.Shape
                || (e.Problem == ChannelProblem.Refused && messages[0].Attempts + 1 >= MaxRefusals);
            if (!isFinal)
            {
                messages.ForEach(m => Fail(m, e.Key, now, now + (e.RetryAfter ?? Pause(m.Attempts))));
                return false;
            }

            if (pack.Count == 1 || e.Problem == ChannelProblem.Blocked)
            {
                Close(messages, "failed", e.Key);
                return e.Problem != ChannelProblem.Blocked;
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

        Close(messages, "sent");
        return true;
    }

    /// <summary>
    /// Takes messages out of the queue, all at once: they arrived together, and a restart must not repeat half of them.
    /// Those that were forgotten meanwhile must not come back in any form.
    /// </summary>
    private void Close(List<OutgoingMessage> messages, string kind, string? reason = null) => store.Change(s =>
    {
        var now = time.GetUtcNow();
        var closed = s.Outbox.Where(o => messages.Exists(m => m.Id == o.Id)).ToList();
        s.Outbox = [.. s.Outbox.Except(closed)];
        foreach (var message in closed)
        {
            if (kind == "failed")
            {
                // Never told: watching it again is another chance.
                s.Notified.Remove(message.Key);
            }

            s.Add(new Happening(now, kind, library.GetUser(message.UserId)?.Name ?? string.Empty, message.Title, reason, message.UserId, message.Channel) { About = message.Story?.ItemId });
        }

        if (kind == "sent" && closed.Find(m => !m.IsCounted) is { } first)
        {
            // Only what arrives counts for the daily limit, and what did not fit in one message is still part of it.
            s.Deliveries.RemoveAll(d => now - d.Time > _aDayAnywhere);
            s.Deliveries.Add(new Storage.Delivery(first.UserId, first.Channel, now));
            s.Outbox = [.. s.Outbox.Select(m => m.UserId == first.UserId && m.Channel == first.Channel && m.NextTry <= now ? m with { IsCounted = true } : m)];
        }
    });

    /// <summary>
    /// Takes note that a message could not leave. It is given up three days after the first time, not after it was written.
    /// </summary>
    private void Fail(OutgoingMessage message, string reason, DateTimeOffset now, DateTimeOffset next)
    {
        var since = message.FailingSince ?? now;
        if (next - since > GiveUpAfter)
        {
            Close([message], "failed", reason);
            return;
        }

        if (message.FailingSince is not null && next <= now)
        {
            return; // nothing new
        }

        // Somebody may have asked to try again while this attempt was failing.
        var happening = message.FailingSince is null ? new Happening(now, "waiting", library.GetUser(message.UserId)?.Name ?? string.Empty, message.Title, reason, message.UserId, message.Channel) { About = message.Story?.ItemId } : null;
        Update(message, m => m with { Attempts = next > now ? m.Attempts + 1 : m.Attempts, NextTry = m.NextTry > message.NextTry ? m.NextTry : next, FailingSince = since }, happening);
    }

    /// <summary>
    /// Takes note of a mistake of NeverFin or of Jellyfin. It is tried again like when a service does not answer.
    /// </summary>
    private void Broken(List<OutgoingMessage> messages, Exception e)
    {
        logger.LogError(e, "NeverFin could not deliver a message");
        var now = time.GetUtcNow();
        messages.ForEach(m => Fail(m, "internal", now, now + Pause(m.Attempts)));
    }

    /// <summary>
    /// Changes a message, if it is still in the queue.
    /// </summary>
    private void Update(OutgoingMessage message, Func<OutgoingMessage, OutgoingMessage> change, Happening? happening = null) => store.Change(s =>
    {
        var index = s.Outbox.FindIndex(m => m.Id == message.Id);
        if (index >= 0)
        {
            s.Outbox[index] = change(s.Outbox[index]);
            if (happening is not null)
            {
                s.Add(happening);
            }
        }
    });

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
                    s.Outbox[index] = s.Outbox[index] with { IsPlanned = true };
                    s.Add(new Happening(time.GetUtcNow(), "planned", library.GetUser(message.UserId)?.Name ?? string.Empty, message.Title, null, message.UserId, message.Channel) { About = message.Story?.ItemId });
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

    /// <summary>
    /// Looks for a story again after a while. Of what has only a title nobody knows yet whether it is an anime, so nothing is written: it may be a film of the family.
    /// </summary>
    private void Later(FinishedMedia finished, string user, string name, TimeSpan pause, string reason, bool isSilent = false)
    {
        var next = time.GetUtcNow() + pause;
        if (next - finished.FinishedAt > GiveUpAfter)
        {
            Drop(finished, isSilent ? null : new Happening(time.GetUtcNow(), reason == "notover" ? "quiet" : "failed", user, name, reason, finished.UserId) { About = finished.ItemId });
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
            if (finished.Attempts == 0 && !isSilent)
            {
                s.Add(new Happening(time.GetUtcNow(), "waiting", user, name, reason, finished.UserId) { About = finished.ItemId });
            }
        });
    }
}

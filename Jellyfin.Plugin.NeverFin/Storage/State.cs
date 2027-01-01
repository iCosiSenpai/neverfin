using System.Globalization;
using System.Net;
using System.Text.RegularExpressions;
using Jellyfin.Plugin.NeverFin.Library;
using Jellyfin.Plugin.NeverFin.Messages;
using Jellyfin.Plugin.NeverFin.Story;
using Jellyfin.Plugin.NeverFin.Telegram;

namespace Jellyfin.Plugin.NeverFin.Storage;

/// <summary>
/// What NeverFin remembers. The keys of the services are in another file.
/// </summary>
public sealed partial class State
{
    /// <summary>How many series a person said nothing about are kept.</summary>
    private const int MaxSeries = 100;

    /// <summary>Far more than anybody has: only so that the file cannot grow for ever.</summary>
    private const int MaxUnclear = 5000;

    /// <summary>Gets or sets where to write to each person, one address per channel.</summary>
    public List<Connection> Connections { get; set; } = [];

    /// <summary>Gets or sets what each person chose.</summary>
    public Dictionary<Guid, Preferences> People { get; set; } = [];

    /// <summary>Gets or sets what the admin chose for those who have not chosen yet.</summary>
    public Choices? Defaults { get; set; }

    /// <summary>Gets or sets the channels that only an administrator connects people to.</summary>
    public HashSet<string> Reserved { get; set; } = [];

    /// <summary>Gets or sets the latest messages that left, to respect the daily limits.</summary>
    public List<Delivery> Deliveries { get; set; } = [];

    /// <summary>Gets or sets what each person finished lately, and what they said about it.</summary>
    public List<Series> Series { get; set; } = [];

    /// <summary>Gets or sets the address where people reach this Jellyfin, for the links in the messages.</summary>
    public Uri? Address { get; set; }

    /// <summary>Gets or sets how the AI writes, for when there is one.</summary>
    public AiChoices Ai { get; set; } = new();

    /// <summary>Gets or sets how much the AI was asked today.</summary>
    public AiUse? AiUsed { get; set; }

    /// <summary>Gets or sets what the admin corrected by hand.</summary>
    public List<Correction> Corrections { get; set; } = [];

    /// <summary>Gets or sets the seasons that could be more than one, for the admin to say.</summary>
    public List<UnclearSeason> Unclear { get; set; } = [];

    /// <summary>Gets or sets the finished seasons whose story is still to be found.</summary>
    public List<FinishedMedia> Finished { get; set; } = [];

    /// <summary>Gets or sets the messages still to be sent.</summary>
    public List<OutgoingMessage> Outbox { get; set; } = [];

    /// <summary>Gets or sets when each notice was given, by user, anime and channel.</summary>
    public Dictionary<string, DateTimeOffset> Notified { get; set; } = [];

    /// <summary>Gets or sets the latest things that happened, newest first.</summary>
    public List<Happening> Activity { get; set; } = [];

    /// <summary>Gets or sets the Telegram chats as 0.2.0 kept them. Only read, by <see cref="Upgrade"/>.</summary>
    public List<OldLink>? Links { get; set; }

    /// <summary>
    /// Gets what a person chose, or what the admin chose for them.
    /// </summary>
    /// <param name="userId">The user.</param>
    /// <returns>The choices.</returns>
    public Choices ChoicesOf(Guid userId) => People.GetValueOrDefault(userId)?.Choices ?? Defaults ?? new Choices();

    /// <summary>
    /// Saves where to write to a person; it takes the place of an earlier address on the same channel.
    /// </summary>
    /// <param name="connection">The address.</param>
    public void Connect(Connection connection)
    {
        ArgumentNullException.ThrowIfNull(connection);
        Connections.RemoveAll(c => c.UserId == connection.UserId && c.Channel == connection.Channel);
        Connections.Add(connection);
    }

    /// <summary>
    /// Takes note that messages get to a person on a channel.
    /// </summary>
    /// <param name="userId">The user.</param>
    /// <param name="channel">The channel.</param>
    public void Confirm(Guid userId, string channel)
    {
        var index = Connections.FindIndex(c => c.UserId == userId && c.Channel == channel);
        if (index >= 0)
        {
            Connections[index] = Connections[index] with { Confirmed = true };
        }
    }

    /// <summary>
    /// Stops writing to a person on a channel. What was waiting there still waits, in case they connect again.
    /// </summary>
    /// <param name="userId">The user.</param>
    /// <param name="channel">The channel.</param>
    public void Disconnect(Guid userId, string channel)
    {
        Connections.RemoveAll(c => c.UserId == userId && c.Channel == channel);
    }

    /// <summary>
    /// Forgets everybody on a channel. What was waiting there takes another way, if there is one.
    /// A channel only the admin connects people to stays so, in case it comes back.
    /// </summary>
    /// <param name="channel">The channel.</param>
    public void Remove(string channel)
    {
        Connections.RemoveAll(c => c.Channel == channel);
        Deliveries.RemoveAll(d => d.Channel == channel);
    }

    /// <summary>
    /// Adds to a season or film that was just finished what the person said about the others of the same story.
    /// </summary>
    /// <param name="series">The season or the film.</param>
    /// <returns>The same, with what they said.</returns>
    public Series Recall(Series series)
    {
        ArgumentNullException.ThrowIfNull(series);
        var mine = SameStory(series).OrderByDescending(s => s.At).ToList();
        if (mine is not [var last, ..])
        {
            return series;
        }

        var (same, isFollowed) = (mine.Find(s => s.Anime == series.Anime), mine.Exists(s => s.IsFollowed));
        return series with
        {
            Known = [.. series.Known.Union(same?.Known ?? [])],
            NextCheck = same?.NextCheck,
            IsFollowed = isFollowed || (series.IsFollowed && !last.IsSkipped && !last.IsLeft),
            IsLeft = !isFollowed && last.IsLeft,
            IsSkipped = !isFollowed && last.IsSkipped,
            IsRead = mine.Find(s => s.Books.Intersect(series.Books).Any())?.IsRead == true,
        };
    }

    /// <summary>
    /// Takes note of a finished season or film. It takes the place of an earlier season that was followed: two would
    /// tell the same news twice.
    /// </summary>
    /// <param name="series">The season or the film.</param>
    public void Remember(Series series)
    {
        ArgumentNullException.ThrowIfNull(series);
        var others = SameStory(series);
        Series = [.. Series.Where(s => s.UserId != series.UserId || s.Anime != series.Anime).Select(s => s.IsFollowed && series.IsFollowed && others.Contains(s) ? s with { IsFollowed = false } : s), series];

        // Nothing was said about the oldest ones, and there are other places to see what was watched. Of a story that is
        // followed every season counts: its news are about all of them. What was added by hand and is not followed any more
        // was never watched: there is nothing to remember.
        var forgettable = Storage.Series.ByStory([.. Series.Where(s => s.UserId == series.UserId)])
            .SelectMany(story => story.Where(s => s.IsAdded ? !s.IsFollowed : !s.IsLeft && !s.Marks.Any() && !story.Any(x => x.IsFollowed)));
        foreach (var old in forgettable.OrderByDescending(s => s.At).Skip(MaxSeries).ToList())
        {
            Series.Remove(old);
        }
    }

    /// <summary>
    /// Takes note of what a person finished before NeverFin looked. Of every story the season that was seen last is
    /// followed, unless they had already said that they do not want to: these seasons may be what shows that two others
    /// are of the same story.
    /// </summary>
    /// <param name="userId">The user.</param>
    /// <param name="earlier">The seasons and the films, none of them among theirs already.</param>
    public void RememberEarlier(Guid userId, IReadOnlyList<Series> earlier)
    {
        var anime = earlier.Select(s => s.Anime).ToHashSet();
        var recalled = earlier.Select(Recall).ToList();
        Series = [.. Series.Where(s => s.UserId != userId || !anime.Contains(s.Anime)), .. recalled];
        foreach (var story in Storage.Series.ByStory([.. Series.Where(s => s.UserId == userId)]).Where(story => story.Any(s => anime.Contains(s.Anime))).ToList())
        {
            // Some are followed without asking: only a person says that they are not interested.
            var said = story.Where(s => s.IsSkipped).MaxBy(s => s.At) ?? (story.Any(s => s.IsFollowed) ? null : story.Where(s => s.IsLeft).MaxBy(s => s.At));
            if (said is not null)
            {
                Series = Series.ConvertAll(s => story.Contains(s) ? s with { IsFollowed = false, IsLeft = said.IsLeft, IsSkipped = said.IsSkipped } : s);
            }
            else
            {
                Press(userId, story.Where(s => !s.IsAdded).MaxBy(s => s.At)!.Anime, Storage.Series.Follow, true);
            }
        }
    }

    /// <summary>
    /// Puts the right anime in the place of the wrong one, for everybody who finished a season the admin corrected. What they
    /// said about it stays, unless they had already said something about the right one.
    /// </summary>
    /// <param name="item">The season or the film in the library.</param>
    /// <param name="wrong">What it was taken for until now, on AniList, when that is known.</param>
    /// <param name="right">What it is, with its books and what comes before and after it; null when NeverFin has nothing to say about it.</param>
    public void Replace(Guid item, int? wrong, (int Anime, IReadOnlyList<int> Books, IReadOnlyList<int> Linked)? right)
    {
        // The same season of the library may have been another part of the story before it grew: that one was finished too.
        bool IsWrong(int anime) => right is not { } known || (anime != known.Anime && (anime == wrong || !known.Linked.Contains(anime)));
        foreach (var old in Series.Where(s => s.ItemId == item && !s.IsAdded && IsWrong(s.Anime)).ToList())
        {
            var isFollowed = SameStory(old).Any(s => s.IsFollowed); // the one that says so may be another season
            Series.Remove(old);
            Outbox.RemoveAll(m => m.UserId == old.UserId && m.Story?.News is not null && m.Story.Story.AniListId == old.Anime);

            if (right is not var (anime, books, linked))
            {
                continue;
            }

            // Nobody looked for news about the right one yet: the first time only learns how things stand.
            var series = Recall(old with { Anime = anime, Books = books, Linked = linked, Known = [], NextCheck = null, IsFollowed = isFollowed });
            Remember(series with { IsRead = series.IsRead || old.IsRead, IsSkipped = series.IsSkipped || (old.IsSkipped && !series.IsFollowed) });
        }
    }

    /// <summary>
    /// Changes what a person says about a series. It is about the whole story, whatever season the button is under;
    /// only one of its seasons is followed, or the same news would be told twice.
    /// </summary>
    /// <param name="userId">The user.</param>
    /// <param name="anime">The anime on AniList.</param>
    /// <param name="mark">The button they pressed.</param>
    /// <param name="isOn">Whether it is pressed from now on.</param>
    /// <returns>The series as it is now; null when it is not among theirs.</returns>
    public Series? Press(Guid userId, int anime, string mark, bool isOn)
    {
        if (Series.Find(s => s.UserId == userId && s.Anime == anime) is not { } old)
        {
            return null;
        }

        var series = old.With(mark, isOn);
        var story = SameStory(series);
        if (mark == Storage.Series.Skip && !isOn && old.IsSkipped && !old.IsLeft && ChoicesOf(userId).FollowsAll() && !story.Any(s => s.IsFollowed))
        {
            // It was followed without asking, until a press that they have just taken back.
            series = series with { IsFollowed = true };
        }

        var others = story.Where(s => s.Anime != anime && (mark != Storage.Series.Read || s.Books.Intersect(series.Books).Any())).ToList();
        var isFollowing = mark == Storage.Series.Follow && isOn;
        var after = Series.ConvertAll(s => s == old ? series : !others.Contains(s) ? s : isFollowing ? s with { IsFollowed = false, IsLeft = false, IsSkipped = false } : s.With(mark, isOn));
        if (!after.SequenceEqual(Series))
        {
            Series = after;
        }

        if (series.IsSkipped)
        {
            Outbox.RemoveAll(m => m.UserId == userId && story.Any(s => s.Anime == m.Story?.Story.AniListId));
        }

        return series;
    }

    /// <summary>
    /// Finds the series a person follows, starting from any season of its story.
    /// </summary>
    /// <param name="userId">The user.</param>
    /// <param name="anime">The season, on AniList.</param>
    /// <returns>The series, or null.</returns>
    public Series? Followed(Guid userId, int anime)
        => Series.Find(s => s.UserId == userId && s.Anime == anime) is { } series ? SameStory(series).FirstOrDefault(s => s.IsFollowed) : null;

    /// <summary>
    /// Gets what a person finished.
    /// </summary>
    /// <param name="userId">The user.</param>
    /// <returns>The anime on AniList.</returns>
    public IReadOnlySet<int> FinishedBy(Guid userId) => Series.Where(s => s.UserId == userId && !s.IsAdded).Select(s => s.Anime).ToHashSet();

    /// <summary>
    /// Finds what a person finished of a story, one step at a time: the first season may lead to the third only through
    /// the second. The season itself is there too, if it is among theirs.
    /// </summary>
    /// <param name="series">Any season of the story.</param>
    /// <returns>The seasons and the films.</returns>
    public IReadOnlyList<Series> SameStory(Series series)
    {
        ArgumentNullException.ThrowIfNull(series);
        var left = Series.Where(s => s.UserId == series.UserId).ToList();
        var found = new List<Series>();
        var next = new Queue<Series>([series]);
        while (next.TryDequeue(out var one))
        {
            foreach (var same in left.Where(one.IsSameStory).ToList())
            {
                left.Remove(same);
                found.Add(same);
                next.Enqueue(same);
            }
        }

        return found;
    }

    /// <summary>
    /// Finds what the admin said about a season or film.
    /// </summary>
    /// <param name="media">The season or the film.</param>
    /// <returns>The correction, or null.</returns>
    public Correction? FindCorrection(LibraryMedia media)
    {
        ArgumentNullException.ThrowIfNull(media);
        return Corrections.Find(c => c.ItemId == media.Id) ?? Corrections.Find(c => c.IsAbout(media));
    }

    /// <summary>
    /// Takes note of whether a season could be told from the others.
    /// </summary>
    /// <param name="media">The season.</param>
    /// <param name="isUnclear">It could not.</param>
    public void SetUnclear(LibraryMedia media, bool isUnclear)
    {
        ArgumentNullException.ThrowIfNull(media);
        if (media.ItemId is not { } item)
        {
            return;
        }

        Unclear.RemoveAll(u => u.ItemId == item);
        if (isUnclear && Unclear.Count < MaxUnclear)
        {
            Unclear.Add(new UnclearSeason(item, media.Finished.Season is { } season ? $"{media.Title} S{season}" : media.Title));
        }
    }

    /// <summary>
    /// Adds to a season what the admin said about another one of the same series: whoever has no ID is told once, not for every season.
    /// </summary>
    /// <param name="media">The season or the film.</param>
    /// <returns>The same, with the anime of the other season when there is one.</returns>
    public LibraryMedia Complete(LibraryMedia media)
    {
        ArgumentNullException.ThrowIfNull(media);
        return media.Finished.Season is not null && Corrections.Where(c => c.Anime is not null && c.Item.Season is not null && c.IsSameSeries(media)).MinBy(c => c.Item.Season) is { } said
            ? media with { Finished = media.Finished with { Kin = said.Anime } }
            : media;
    }

    /// <summary>
    /// Finds what the admin said about a season or film that is not in the library any more, or that a version before
    /// 0.10.0 took note of.
    /// </summary>
    /// <param name="series">The season or the film.</param>
    /// <returns>The correction, or null.</returns>
    public Correction? FindCorrection(Series series)
    {
        ArgumentNullException.ThrowIfNull(series);
        return Corrections.Find(c => c.ItemId == series.ItemId) ?? Corrections.Find(c => series is { IsAdded: false, ItemId: null } && c.Title == series.Title && c.Item.Season == series.Season);
    }

    /// <summary>
    /// Forgets everything about a person.
    /// </summary>
    /// <param name="userId">The user.</param>
    /// <param name="name">The name, as written in the activity.</param>
    public void Forget(Guid userId, string? name)
    {
        Connections.RemoveAll(c => c.UserId == userId);
        People.Remove(userId);
        Series.RemoveAll(s => s.UserId == userId);
        Finished.RemoveAll(f => f.UserId == userId);
        Deliveries.RemoveAll(d => d.UserId == userId);
        Outbox.RemoveAll(m => m.UserId == userId);
        Activity.RemoveAll(a => a.UserId == userId || (a.UserId is null && a.User == name));
        foreach (var key in Notified.Keys.Where(k => k.StartsWith($"{userId:N}:", StringComparison.Ordinal)).ToList())
        {
            Notified.Remove(key);
        }
    }

    /// <summary>
    /// Adds a line to the activity and forgets the oldest ones.
    /// </summary>
    /// <param name="happening">What happened.</param>
    public void Add(Happening happening)
    {
        Activity.Insert(0, happening);
        if (Activity.Count > 200)
        {
            Activity.RemoveRange(200, Activity.Count - 200);
        }
    }

    /// <summary>
    /// Takes over what older versions saved: linked chats and messages already written for Telegram (0.2.0), and setups that
    /// were over only when Finish was pressed (until 0.11.4), so that they do not come back to who gets messages already.
    /// </summary>
    internal void Upgrade()
    {
        if (Links is not null)
        {
            // It only had one channel, so it did not write which.
            Activity = [.. Activity.Select(a => a is { Channel: null, Kind: "sent" or "waiting" or "failed", Reason: not ("sources" or "internal" or "notover") } ? a with { Channel = TelegramChannel.Key } : a)];
        }

        foreach (var link in Links ?? [])
        {
            Connect(new Connection(link.UserId, TelegramChannel.Key, link.ChatId.ToString(CultureInfo.InvariantCulture), link.Name, link.Language, link.LinkedAt, link.Confirmed));
        }

        Links = null;
        for (var i = 0; i < Outbox.Count; i++)
        {
            if (Outbox[i].Html is { } html)
            {
                Outbox[i] = Outbox[i] with { Html = null, Content = Message.Notice(WebUtility.HtmlDecode(Tag().Replace(html, string.Empty))) };
            }
        }

        Outbox.RemoveAll(m => m is { Content: null, Story: null });
        foreach (var user in Connections.Where(c => c.Confirmed).Select(c => c.UserId).Distinct())
        {
            if (People.GetValueOrDefault(user) is null or { IsSetUp: false, Step: null })
            {
                People[user] = (People.GetValueOrDefault(user) ?? new Preferences()) with { IsSetUp = true };
            }
        }
    }

    [GeneratedRegex("<[^>]*>")]
    private static partial Regex Tag();
}

/// <summary>Where to write to a person.</summary>
/// <param name="UserId">The Jellyfin user.</param>
/// <param name="Channel">The channel.</param>
/// <param name="Address">The address there. For some channels it is a secret.</param>
/// <param name="Name">The name to show.</param>
/// <param name="Language">The language of the person, when the channel tells it.</param>
/// <param name="ConnectedAt">When it was connected.</param>
/// <param name="Confirmed">Someone said that the test message arrived.</param>
public sealed record Connection(Guid UserId, string Channel, string Address, string Name, string? Language, DateTimeOffset ConnectedAt, bool Confirmed = false)
{
    /// <summary>Never shows the address, wherever this ends up.</summary>
    /// <returns>The channel and the name.</returns>
    public override string ToString() => $"{Channel} {Name}";
}

/// <summary>What a person chose.</summary>
/// <param name="Language">"auto" or a language code.</param>
/// <param name="Choices">What to be told, where and when; null to follow the admin.</param>
/// <param name="IsSetUp">The first setup was shown already: it does not open by itself any more.</param>
public sealed record Preferences(string Language = "auto", Choices? Choices = null, bool IsSetUp = false)
{
    /// <summary>Gets the step of the first setup they are at, so that it goes on from there on another device; null before it begins and once it is over.</summary>
    public string? Step { get; init; }
}

/// <summary>A message that left.</summary>
/// <param name="UserId">The user.</param>
/// <param name="Channel">The channel.</param>
/// <param name="Time">When.</param>
public sealed record Delivery(Guid UserId, string Channel, DateTimeOffset Time);

/// <summary>How the AI writes. Which one it is and its key are among the secrets.</summary>
/// <param name="IsOn">Its texts are used.</param>
/// <param name="Tone">The tone, as <see cref="Writing.Instructions.Tones"/> calls it.</param>
/// <param name="Extra">What the admin adds to the instructions.</param>
/// <param name="MaxPerDay">How many times a day it may be asked.</param>
public sealed record AiChoices(bool IsOn = true, string Tone = Writing.Instructions.Warm, string Extra = "", int MaxPerDay = AiChoices.UsualPerDay)
{
    /// <summary>More than a family finishes in a day.</summary>
    public const int UsualPerDay = 30;
}

/// <summary>How much the AI was asked.</summary>
/// <param name="Day">The day, where the server is.</param>
/// <param name="Count">How many times.</param>
public sealed record AiUse(DateOnly Day, int Count);

/// <summary>What the admin says about a season or film. It always wins over what NeverFin finds.</summary>
/// <param name="ItemId">The season or the film.</param>
/// <param name="Title">The title in the library.</param>
/// <param name="Item">Its IDs, to know it again after the library is built from nothing.</param>
/// <param name="Anime">The anime on AniList.</param>
/// <param name="Book">The book on AniList.</param>
/// <param name="Chapter">The last chapter the anime covers.</param>
/// <param name="Volume">The last volume the anime covers.</param>
/// <param name="About">The book the numbers are about, when there are two and the admin did not name one.</param>
public sealed record Correction(Guid ItemId, string Title, FinishedItem Item, int? Anime, int? Book, int? Chapter, int? Volume, int? About = null)
{
    /// <summary>Gets the series the season is of; null for a film, and for what was said before 0.11.0.</summary>
    public Guid? SeriesId { get; init; }

    /// <summary>
    /// Tells whether it is about a season or film.
    /// </summary>
    /// <param name="media">The season or the film.</param>
    /// <returns>Whether it is the same one, as far as the IDs that both have can tell.</returns>
    public bool IsAbout(LibraryMedia media)
    {
        ArgumentNullException.ThrowIfNull(media);
        if (ItemId == media.Id)
        {
            return true;
        }

        // The most precise ID decides: two series that are one on TheTVDB can be two on AniList.
        var (mine, other) = (Item, media.Finished);
        return mine.Season == other.Season
            && (Same(mine.SeasonAniList, other.SeasonAniList)
                ?? Same(mine.SeriesAniList, other.SeriesAniList)
                ?? Same(mine.Tvdb, other.Tvdb)
                ?? Same(mine.Tmdb, other.Tmdb)
                ?? (Title == media.Title && Same(mine.Name?.Year, other.Name?.Year) == true));
    }

    /// <summary>
    /// Tells whether it is about any season of a series.
    /// </summary>
    /// <param name="media">A season of the series.</param>
    /// <returns>Whether it is the same one in the library, or has the same title and year: two with one title may have nothing else in common.</returns>
    public bool IsSameSeries(LibraryMedia media)
    {
        ArgumentNullException.ThrowIfNull(media);
        var (mine, other) = (Item, media.Finished);
        return (SeriesId is not null && SeriesId == media.SeriesId)
            || (Title == media.Title && Same(mine.Name?.Year, other.Name?.Year) == true && Same(mine.SeriesAniList, other.SeriesAniList) != false
                && Same(mine.Tvdb, other.Tvdb) != false && Same(mine.Tmdb, other.Tmdb) != false);
    }

    private static bool? Same(int? a, int? b) => a is null || b is null ? null : a == b;
}

/// <summary>A season that could be more than one anime.</summary>
/// <param name="ItemId">The season in the library.</param>
/// <param name="Title">Its title and its number.</param>
public sealed record UnclearSeason(Guid ItemId, string Title);

/// <summary>A season or film someone finished.</summary>
/// <param name="UserId">The user.</param>
/// <param name="ItemId">The last episode, or the film.</param>
/// <param name="SessionId">The session that played it; null when it was marked by hand.</param>
/// <param name="FinishedAt">When.</param>
/// <param name="Attempts">How many times its story was looked for.</param>
/// <param name="NextTry">When to look for it again.</param>
public sealed record FinishedMedia(Guid UserId, Guid ItemId, string? SessionId, DateTimeOffset FinishedAt, int Attempts, DateTimeOffset NextTry);

/// <summary>A message to send.</summary>
/// <param name="Id">Its ID.</param>
/// <param name="UserId">The user.</param>
/// <param name="Key">Its line in <see cref="State.Notified"/>, taken back if it is never delivered.</param>
/// <param name="Title">What it is about, for the activity.</param>
/// <param name="CreatedAt">When it was written.</param>
/// <param name="Attempts">How many times it was tried.</param>
/// <param name="NextTry">When to try again.</param>
/// <param name="Channel">The channel.</param>
/// <param name="Content">The message, when it is written already, as 0.3.0 and 0.4.0 did.</param>
/// <param name="Html">The text as 0.2.0 kept it.</param>
/// <param name="Due">When it was meant to leave.</param>
public sealed record OutgoingMessage(
    Guid Id, Guid UserId, string Key, string Title, DateTimeOffset CreatedAt, int Attempts, DateTimeOffset NextTry, string Channel = TelegramChannel.Key, Message? Content = null, string? Html = null, DateTimeOffset? Due = null)
{
    /// <summary>Gets what it tells. The words are chosen when it leaves; a message with none has them in <paramref name="Content"/>.</summary>
    public ToldStory? Story { get; init; }

    /// <summary>Gets when it could not leave for the first time.</summary>
    public DateTimeOffset? FailingSince { get; init; }

    /// <summary>Gets a value indicating whether the activity says already that it is waiting for its moment.</summary>
    public bool IsPlanned { get; init; }

    /// <summary>Gets a value indicating whether it is the rest of something that already counts for the daily limit.</summary>
    public bool IsCounted { get; init; }
}

/// <summary>What a message tells.</summary>
/// <param name="Title">The title in the library.</param>
/// <param name="Season">The season; null for a film.</param>
/// <param name="Story">What was found out, before leaving out what the person should not see.</param>
/// <param name="ItemId">The season or the film in Jellyfin, in case the admin corrects it; null for news.</param>
/// <param name="News">What is new about each work, as <see cref="Following.News"/> writes them; null when it is the end of a season.</param>
public sealed record ToldStory(string Title, int? Season, AnimeStory Story, Guid? ItemId, IReadOnlyDictionary<string, string>? News = null);

/// <summary>Something that happened, for the page.</summary>
/// <param name="Time">When.</param>
/// <param name="Kind">The key of the text, such as "sent".</param>
/// <param name="User">The name of the user.</param>
/// <param name="Title">The season or film.</param>
/// <param name="Reason">The key of the reason, when something went wrong.</param>
/// <param name="UserId">The user.</param>
/// <param name="Channel">The channel, when it is about one.</param>
public sealed record Happening(DateTimeOffset Time, string Kind, string User, string Title, string? Reason = null, Guid? UserId = null, string? Channel = null)
{
    /// <summary>Gets the season or the film, when the admin may know better.</summary>
    public Guid? ItemId { get; init; }

    /// <summary>Gets what it is about in the library, to know who may read it; null for news, and for what happened before 0.11.4.</summary>
    public Guid? About { get; init; }
}

/// <summary>A Telegram chat as 0.2.0 kept it.</summary>
/// <param name="UserId">The user.</param>
/// <param name="ChatId">The chat.</param>
/// <param name="Name">The name shown on Telegram.</param>
/// <param name="Language">The language of the person's Telegram.</param>
/// <param name="LinkedAt">When it was linked.</param>
/// <param name="Confirmed">Someone said that the test message arrived.</param>
public sealed record OldLink(Guid UserId, long ChatId, string Name, string? Language, DateTimeOffset LinkedAt, bool Confirmed = false);

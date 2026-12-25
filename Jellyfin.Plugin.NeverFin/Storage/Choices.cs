using Jellyfin.Plugin.NeverFin.Story;
using Following = Jellyfin.Plugin.NeverFin.Following;

namespace Jellyfin.Plugin.NeverFin.Storage;

/// <summary>What a person wants to be told, where and when.</summary>
public sealed record Choices
{
    /// <summary>Only where the story goes on in a book, in a few lines.</summary>
    public const string Essential = "essential";

    /// <summary>What to read, what to watch, and a line on the screen.</summary>
    public const string Recommended = "recommended";

    /// <summary>All there is to know, even that there is nothing else.</summary>
    public const string Everything = "everything";

    /// <summary>Decided one by one.</summary>
    public const string Custom = "custom";

    /// <summary>The event of a story that goes on in a book.</summary>
    public const string Read = "read";

    /// <summary>The event of a story with something else to watch.</summary>
    public const string Watch = "watch";

    /// <summary>The event of a story with nothing after it.</summary>
    public const string Over = "over";

    /// <summary>The event of something new about a series the person follows.</summary>
    public const string News = "news";

    /// <summary>On every channel.</summary>
    public const string Everywhere = "all";

    /// <summary>On no channel.</summary>
    public const string Nowhere = "none";

    /// <summary>As soon as it happens.</summary>
    public const string Now = "now";

    /// <summary>All together, once a day.</summary>
    public const string Daily = "daily";

    /// <summary>All together, once a week.</summary>
    public const string Weekly = "weekly";

    /// <summary>The other seasons, and the films that go on with the story.</summary>
    public const string Seasons = "seasons";

    /// <summary>The spin-offs.</summary>
    public const string SpinOffs = "spinoffs";

    /// <summary>The side stories: mostly OVAs, specials and films.</summary>
    public const string Extras = "extras";

    /// <summary>Other versions, and whatever else is related.</summary>
    public const string Others = "others";

    /// <summary>A season is finished with its last episode.</summary>
    public const string LastEpisode = "last";

    /// <summary>A season is finished when every episode of it was seen.</summary>
    public const string AllEpisodes = "all";

    /// <summary>The most messages a day that can be asked for.</summary>
    public const int MaxPerDayLimit = 50;

    /// <summary>Gets the events there are.</summary>
    public static IReadOnlyList<string> AllEvents { get; } = [Read, Watch, News, Over];

    /// <summary>Gets the kinds of works to watch.</summary>
    public static IReadOnlyList<string> AllWorks { get; } = [Seasons, SpinOffs, Extras, Others];

    /// <summary>Gets the kinds of news.</summary>
    public static IReadOnlyList<string> AllNews { get; } = [Following.News.Announced, Following.News.Dated, Following.News.Out, Following.News.Here, Following.News.Volume];

    /// <summary>Gets the profiles there are.</summary>
    public static IReadOnlyList<string> Profiles { get; } = [Essential, Recommended, Everything, Custom];

    /// <summary>Gets the profile. It decides events, detail and screen, unless it is <see cref="Custom"/>.</summary>
    public string Profile { get; init; } = Recommended;

    /// <summary>Gets where each event goes: everywhere, nowhere or the ID of one channel. Only for <see cref="Custom"/>.</summary>
    public IReadOnlyDictionary<string, string> Events { get; init; } = new Dictionary<string, string>();

    /// <summary>Gets a value indicating whether a few lines are enough. Only for <see cref="Custom"/>.</summary>
    public bool Brief { get; init; }

    /// <summary>Gets a value indicating whether every series is followed from the day it is finished. Only for <see cref="Custom"/>.</summary>
    public bool Follow { get; init; }

    /// <summary>Gets a value indicating whether a line appears on the screen that played the last episode. Only for <see cref="Custom"/>.</summary>
    public bool OnScreen { get; init; } = true;

    /// <summary>Gets the kinds of works they do not want to hear about. Only for <see cref="Custom"/>.</summary>
    public IReadOnlyList<string> HiddenWorks { get; init; } = [];

    /// <summary>Gets the kinds of news they do not want. Only for <see cref="Custom"/>.</summary>
    public IReadOnlyList<string> HiddenNews { get; init; } = [];

    /// <summary>Gets when a season is finished: <see cref="LastEpisode"/> or <see cref="AllEpisodes"/>.</summary>
    public string Ends { get; init; } = LastEpisode;

    /// <summary>Gets when the messages leave: <see cref="Now"/>, <see cref="Daily"/> or <see cref="Weekly"/>.</summary>
    public string When { get; init; } = Now;

    /// <summary>Gets the day of the weekly messages; 0 is Sunday.</summary>
    public int Day { get; init; }

    /// <summary>Gets the hour of the daily and weekly messages.</summary>
    public int Hour { get; init; } = 19;

    /// <summary>Gets the hour when silence begins; null when there is no silence.</summary>
    public int? QuietFrom { get; init; }

    /// <summary>Gets the hour when silence ends.</summary>
    public int? QuietTo { get; init; }

    /// <summary>Gets the most messages a day on each channel; 0 when there is no limit.</summary>
    public int MaxPerDay { get; init; }

    /// <summary>Gets the time zone, such as "Europe/Rome"; null for the one of the server.</summary>
    public string? Zone { get; init; }

    /// <summary>
    /// Writes a profile as a person would by choosing one by one: they can start from it and change something.
    /// </summary>
    /// <param name="profile">The profile.</param>
    /// <returns>The same choices, as <see cref="Custom"/>.</returns>
    public static Choices SpellOut(string profile)
    {
        var choices = new Choices { Profile = profile };
        return new Choices
        {
            Profile = Custom,
            Events = AllEvents.ToDictionary(e => e, choices.Where),
            Brief = choices.IsBrief(),
            Follow = choices.FollowsAll(),
            OnScreen = choices.IsOnScreen(),
        };
    }

    /// <summary>
    /// Tells where an event goes.
    /// </summary>
    /// <param name="happened">The event.</param>
    /// <returns>Everywhere, nowhere or the ID of a channel.</returns>
    public string Where(string happened) => Profile switch
    {
        Essential => happened is Read or News ? Everywhere : Nowhere, // whoever follows a series asked for it
        Everything => Everywhere,
        Custom when happened == News && AllNews.All(HiddenNews.Contains) => Nowhere,
        Custom when Events.TryGetValue(happened, out var where) => where,
        _ => happened == Over ? Nowhere : Everywhere,
    };

    /// <summary>
    /// Tells whether an event goes to a channel. One that is not there any more gives its place to the others:
    /// better told elsewhere than not at all.
    /// </summary>
    /// <param name="happened">The event.</param>
    /// <param name="channel">The ID of the channel.</param>
    /// <param name="usable">The channels that reach the person.</param>
    /// <returns>True when it does.</returns>
    public bool Wants(string happened, string channel, IEnumerable<string> usable) => Where(happened) switch
    {
        Everywhere => true,
        Nowhere => false,
        var only => only == channel || !usable.Contains(only),
    };

    /// <summary>
    /// Tells whether messages are short.
    /// </summary>
    /// <returns>True when a few lines are enough.</returns>
    public bool IsBrief() => Profile == Essential || (Profile == Custom && Brief);

    /// <summary>
    /// Tells whether every series is followed from the day it is finished.
    /// </summary>
    /// <returns>True when nobody has to press a button.</returns>
    public bool FollowsAll() => Profile is Recommended or Everything || (Profile == Custom && Follow);

    /// <summary>
    /// Tells whether a line may appear on the screen.
    /// </summary>
    /// <returns>True when it may.</returns>
    public bool IsOnScreen() => Profile is Recommended or Everything || (Profile == Custom && OnScreen);

    /// <summary>
    /// Tells whether the person wants a kind of news.
    /// </summary>
    /// <param name="what">What is new, as <see cref="Following.News"/> calls it.</param>
    /// <returns>True when they do.</returns>
    public bool WantsNews(string what) => Profile != Custom || !HiddenNews.Contains(what);

    /// <summary>
    /// Leaves out of a story the kinds of works, and of news, that the person does not want.
    /// </summary>
    /// <param name="story">The story.</param>
    /// <param name="news">What is new about each work, when it is about that.</param>
    /// <returns>What is left. When something is missing it says so: "there is nothing" would not be true.</returns>
    public AnimeStory Keep(AnimeStory story, IReadOnlyDictionary<string, string>? news = null)
    {
        ArgumentNullException.ThrowIfNull(story);
        if (Profile != Custom)
        {
            return story;
        }

        bool IsNewsWanted(string work) => news is null || !news.TryGetValue(work, out var what) || WantsNews(what);
        var watch = story.Watch.Where(w => !HiddenWorks.Contains(KindOf(w.Relation)) && IsNewsWanted(Following.News.Anime(w.Anime.Id))).ToList();
        var books = story.Books.Where(b => IsNewsWanted(Following.News.Book(b.AniListId))).ToList();
        return watch.Count == story.Watch.Count && books.Count == story.Books.Count ? story : story with { Watch = watch, Books = books, IsFiltered = true };
    }

    /// <summary>
    /// Finds the time zone.
    /// </summary>
    /// <param name="server">The one of the server, when none was chosen or it is not known here.</param>
    /// <returns>The time zone.</returns>
    public TimeZoneInfo ZoneOr(TimeZoneInfo server) => Zone is not null && TimeZoneInfo.TryFindSystemTimeZoneById(Zone, out var zone) ? zone : server;

    /// <summary>
    /// Finds what a person can put right by themselves.
    /// </summary>
    /// <returns>The last part of the key of the text that explains it, or null.</returns>
    public string? FindProblem()
        => Zone is not null && !TimeZoneInfo.TryFindSystemTimeZoneById(Zone, out _) ? "zone" : QuietFrom is not null && QuietFrom == QuietTo ? "hours" : null;

    /// <summary>
    /// Tells whether every choice is one of those the page offers.
    /// </summary>
    /// <param name="channels">The IDs of the channels.</param>
    /// <returns>True when they all are.</returns>
    public bool IsValid(IEnumerable<string> channels)
    {
        static bool IsHour(int? hour) => hour is null or (>= 0 and <= 23);
        var places = channels.Append(Everywhere).Append(Nowhere).ToHashSet(StringComparer.Ordinal);
        return Profiles.Contains(Profile)
            && Events is not null && Events.All(e => AllEvents.Contains(e.Key) && places.Contains(e.Value))
            && HiddenWorks?.All(AllWorks.Contains) == true && HiddenNews?.All(AllNews.Contains) == true
            && Ends is LastEpisode or AllEpisodes && When is Now or Daily or Weekly
            && Day is >= 0 and <= 6 && IsHour(Hour) && IsHour(QuietFrom) && IsHour(QuietTo) && QuietFrom is null == QuietTo is null
            && MaxPerDay is >= 0 and <= MaxPerDayLimit;
    }

    private static string KindOf(string relation) => relation switch
    {
        "SEQUEL" or "PREQUEL" => Seasons,
        "SPIN_OFF" => SpinOffs,
        "SIDE_STORY" => Extras,
        WatchStory.Itself => string.Empty, // they asked for this very one
        _ => Others,
    };
}

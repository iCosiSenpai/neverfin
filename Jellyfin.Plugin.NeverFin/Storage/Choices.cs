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

    /// <summary>The most messages a day that can be asked for.</summary>
    public const int MaxPerDayLimit = 50;

    /// <summary>Gets the events there are.</summary>
    public static IReadOnlyList<string> AllEvents { get; } = [Read, Watch, News, Over];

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
    /// Tells where an event goes.
    /// </summary>
    /// <param name="happened">The event.</param>
    /// <returns>Everywhere, nowhere or the ID of a channel.</returns>
    public string Where(string happened) => Profile switch
    {
        Essential => happened is Read or News ? Everywhere : Nowhere, // whoever follows a series asked for it
        Everything => Everywhere,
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
            && When is Now or Daily or Weekly
            && Day is >= 0 and <= 6 && IsHour(Hour) && IsHour(QuietFrom) && IsHour(QuietTo) && QuietFrom is null == QuietTo is null
            && MaxPerDay is >= 0 and <= MaxPerDayLimit;
    }
}

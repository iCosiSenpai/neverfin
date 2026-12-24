namespace Jellyfin.Plugin.NeverFin.Storage;

/// <summary>A season or film someone finished, and what they want to hear about it from now on.</summary>
/// <param name="UserId">The user.</param>
/// <param name="Anime">The anime on AniList.</param>
/// <param name="Title">The title in the library.</param>
/// <param name="Season">The season; null for a film.</param>
/// <param name="At">When it was finished.</param>
/// <param name="Books">The books it comes from, on AniList.</param>
/// <param name="Linked">What comes before and after it, on AniList.</param>
/// <param name="Known">What the person knows already, as <see cref="Following.News"/> writes it.</param>
public sealed record Series(
    Guid UserId, int Anime, string Title, int? Season, DateTimeOffset At, IReadOnlyList<int> Books, IReadOnlyList<int> Linked, IReadOnlyList<string> Known)
{
    /// <summary>The button that follows a series.</summary>
    public const string Follow = "follow";

    /// <summary>The button of those who have already read the book.</summary>
    public const string Read = "read";

    /// <summary>The button of those who do not want to hear about it again.</summary>
    public const string Skip = "skip";

    /// <summary>Gets a value indicating whether the person wants to know what is new.</summary>
    public bool IsFollowed { get; init; }

    /// <summary>Gets a value indicating whether the person has already read the book.</summary>
    public bool IsRead { get; init; }

    /// <summary>Gets a value indicating whether the person does not want to hear about it.</summary>
    public bool IsSkipped { get; init; }

    /// <summary>Gets when to look for news again; null when nobody ever did.</summary>
    public DateTimeOffset? NextCheck { get; init; }

    /// <summary>Gets what the person chose, as the buttons call it.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public IEnumerable<string> Marks => new[] { IsFollowed ? Follow : null, IsRead ? Read : null, IsSkipped ? Skip : null }.OfType<string>();

    /// <summary>
    /// Tells whether two seasons are next to each other in the same story: the same book, or one the sequel of the other.
    /// </summary>
    /// <param name="other">The other one.</param>
    /// <returns>Whether they do.</returns>
    public bool IsSameStory(Series other)
    {
        ArgumentNullException.ThrowIfNull(other);
        return Anime == other.Anime || Books.Intersect(other.Books).Any() || Linked.Contains(other.Anime) || other.Linked.Contains(Anime);
    }

    /// <summary>
    /// Takes the place of a series that was followed until now, with everything that was already told about it.
    /// </summary>
    /// <param name="followed">The other one.</param>
    /// <returns>This one, with what the person knows.</returns>
    public Series After(Series followed)
    {
        ArgumentNullException.ThrowIfNull(followed);

        // Who followed something this one was never seen from is looking at its sequels for the first time.
        var isSeen = followed.Anime == Anime || followed.Known.Contains(Following.News.Anime(Anime));
        return this with { Known = [.. Known.Union(followed.Known)], NextCheck = isSeen ? followed.NextCheck : null };
    }

    /// <summary>
    /// Tells whether there is such a button.
    /// </summary>
    /// <param name="mark">Its name.</param>
    /// <returns>Whether there is.</returns>
    public static bool IsMark(string mark) => mark is Follow or Read or Skip;

    /// <summary>
    /// Presses a button or takes it back.
    /// </summary>
    /// <param name="mark">The button.</param>
    /// <param name="isOn">Whether it is pressed from now on.</param>
    /// <returns>The series with the new choice.</returns>
    public Series With(string mark, bool isOn) => mark switch
    {
        Follow => this with { IsFollowed = isOn, IsSkipped = IsSkipped && !isOn },
        Read => this with { IsRead = isOn },
        Skip => this with { IsSkipped = isOn, IsFollowed = IsFollowed && !isOn },
        _ => this,
    };
}

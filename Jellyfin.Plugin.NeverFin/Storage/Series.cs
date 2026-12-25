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

    /// <summary>Gets a value indicating whether the person stopped following it: the next season does not start again.</summary>
    public bool IsLeft { get; init; }

    /// <summary>Gets a value indicating whether the person named it without having finished it here: news about it are news.</summary>
    public bool IsAdded { get; init; }

    /// <summary>Gets the season or the film in the library; null when it is not there, or was finished before this was kept.</summary>
    public Guid? ItemId { get; init; }

    /// <summary>Gets when to look for news again; null when nobody ever did, starting from this one.</summary>
    public DateTimeOffset? NextCheck { get; init; }

    /// <summary>Gets what the person chose, as the buttons call it.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public IEnumerable<string> Marks => new[] { IsFollowed ? Follow : null, IsRead ? Read : null, IsSkipped ? Skip : null }.OfType<string>();

    /// <summary>
    /// Tells whether two seasons are next to each other in the same story: the same book, one the sequel of the other, or
    /// only one season between them, which may have been watched somewhere else.
    /// </summary>
    /// <param name="other">The other one.</param>
    /// <returns>Whether they do.</returns>
    public bool IsSameStory(Series other)
    {
        ArgumentNullException.ThrowIfNull(other);
        return Anime == other.Anime || Books.Intersect(other.Books).Any() || Linked.Contains(other.Anime) || other.Linked.Contains(Anime) || Linked.Intersect(other.Linked).Any();
    }

    /// <summary>
    /// Puts together the seasons and films of the same story, however far apart. In one pass: some people follow hundreds.
    /// </summary>
    /// <param name="all">The series of one person.</param>
    /// <returns>The stories in the order of their first series, which stays the first of its story.</returns>
    public static IReadOnlyList<IReadOnlyList<Series>> ByStory(IReadOnlyList<Series> all)
    {
        ArgumentNullException.ThrowIfNull(all);

        // Two series are of the same story when they share one of these: it says the same as IsSameStory.
        static IEnumerable<(bool IsBook, int Id)> Keys(Series s) => s.Linked.Append(s.Anime).Select(a => (false, a)).Concat(s.Books.Select(b => (true, b)));
        var with = all.SelectMany((s, i) => Keys(s).Select(k => (Key: k, Index: i))).ToLookup(x => x.Key, x => x.Index);
        var (isTaken, asked) = (new bool[all.Count], new HashSet<(bool, int)>());
        var stories = new List<IReadOnlyList<Series>>();
        for (var i = 0; i < all.Count; i++)
        {
            if (isTaken[i])
            {
                continue;
            }

            isTaken[i] = true;
            var story = new List<int> { i };
            for (var next = 0; next < story.Count; next++)
            {
                foreach (var other in Keys(all[story[next]]).Where(asked.Add).SelectMany(k => with[k]).Where(o => !isTaken[o]).ToList())
                {
                    if (!isTaken[other])
                    {
                        isTaken[other] = true;
                        story.Add(other);
                    }
                }
            }

            stories.Add([.. story.Order().Select(o => all[o])]);
        }

        return stories;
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
        Follow => this with { IsFollowed = isOn, IsLeft = !isOn, IsSkipped = IsSkipped && !isOn },
        Read => this with { IsRead = isOn },
        Skip => this with { IsSkipped = isOn, IsFollowed = IsFollowed && !isOn },
        _ => this,
    };
}

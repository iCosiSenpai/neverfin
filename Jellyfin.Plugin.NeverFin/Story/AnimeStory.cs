using Jellyfin.Plugin.NeverFin.Sources;

namespace Jellyfin.Plugin.NeverFin.Story;

/// <summary>
/// Everything NeverFin found out about a finished season or film. Only facts: what is missing stays empty.
/// </summary>
/// <param name="AniListId">The anime.</param>
/// <param name="IsOriginal">The anime does not come from a book.</param>
/// <param name="Books">The book it comes from, and for light novels the manga of the same story too.</param>
/// <param name="Watch">What to watch next, closest first.</param>
/// <param name="IsFiltered">Something may have been left out because of parental control, so "there is nothing" cannot be said.</param>
public record AnimeStory(int AniListId, bool IsOriginal, IReadOnlyList<BookStory> Books, IReadOnlyList<WatchStory> Watch, bool IsFiltered = false)
{
    /// <summary>Gets what AniList says it comes from: MANGA, LIGHT_NOVEL, VIDEO_GAME and so on.</summary>
    public string? Source { get; init; }

    /// <summary>Gets the numbers its episodes have in the library; null when they cannot be told for sure.</summary>
    public EpisodeRange? Episodes { get; init; }

    /// <summary>Gets the seasons that came before it, on AniList.</summary>
    public IReadOnlyList<int> Prequels { get; init; } = [];

    /// <summary>Gets the other seasons of the story, on AniList.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public IReadOnlyList<int> Seasons => [.. Watch.Where(w => w.Relation is "SEQUEL" or "PREQUEL").Select(w => w.Anime.Id), .. Prequels];

    /// <summary>Gets the numbers of the episodes that are not in the library.</summary>
    public IReadOnlyList<int> Missing { get; init; } = [];

    /// <summary>Gets a value indicating whether the library does not reach the end of the season.</summary>
    public bool IsIncomplete => Episodes is { } all && Missing.Contains(all.Last);

    /// <summary>
    /// Gets why this may not be the end: the library stops a little before AniList, and nobody can tell whether
    /// something is missing or only counted differently. Null when it surely is the end.
    /// </summary>
    public EpisodeDoubt? Doubt { get; init; }

    /// <summary>Gets a value indicating whether something was left out because the person has seen it already.</summary>
    public bool HasSeen { get; init; }

    /// <summary>Gets a value indicating whether parental control left nothing to say.</summary>
    public bool IsEmpty => IsFiltered && Books.Count == 0 && Watch.Count == 0 && Missing.Count == 0;
}

/// <summary>
/// The numbers of the episodes of an anime inside a season.
/// </summary>
/// <param name="First">The first one.</param>
/// <param name="Last">The last one.</param>
public sealed record EpisodeRange(int First, int Last);

/// <summary>
/// Two numbers for the last episode of a season.
/// </summary>
/// <param name="InLibrary">In the library.</param>
/// <param name="Expected">Where it should end, counting the episodes of AniList from where this part begins.</param>
public sealed record EpisodeDoubt(int InLibrary, int Expected);

/// <summary>
/// Where the story continues in a book.
/// </summary>
/// <param name="AniListId">The book on AniList.</param>
/// <param name="Book">The book.</param>
/// <param name="End">Where the anime stops.</param>
/// <param name="Length">How long the book is.</param>
public record BookStory(int AniListId, BookData Book, SeasonEnd End, BookLength Length)
{
    /// <summary>How far past the last chapter the anime may seem to go: extras are counted differently.</summary>
    private const int Tolerance = 5;

    /// <summary>More chapters than this do not fit in one volume.</summary>
    private const int OneVolume = 10;

    /// <summary>
    /// Gets the number of chapters left, when both ends are known and count the same way.
    /// </summary>
    public int? Left => End.NextChapter is { } next && Length.Chapters is { } total && total - next + 1 is >= -Tolerance and var left
        && !(IsInLastVolume && left > OneVolume) ? Math.Max(0, left) : null;

    /// <summary>
    /// Gets a value indicating whether the anime ends in the last volume of a complete work.
    /// </summary>
    public bool IsInLastVolume => Book.IsComplete && End.Point?.Volume is { } volume && volume == Length.Volumes;

    /// <summary>
    /// Gets a value indicating whether the last chapter is further than the work goes, which can only be a mistake.
    /// </summary>
    public bool IsChapterPastTheEnd => Book.IsComplete && End.NextChapter - 1 - Tolerance > Length.Chapters;

    /// <summary>
    /// Gets a value indicating whether the last volume is further than the work goes, which can only be a mistake.
    /// </summary>
    public bool IsVolumePastTheEnd => Book.IsComplete && End.Point?.Volume - Tolerance > Length.Volumes;

    /// <summary>
    /// Gets a value indicating whether there is nothing left to read, not even after something else has been seen. In the last volume of a complete work, the latest chapter is the
    /// last one: the volume proves that the number is not one of those left behind.
    /// </summary>
    public bool IsAllCovered => End.Together is null && CoversAll;

    /// <summary>
    /// Gets a value indicating whether nothing is left to read at the point where the anime stops, which may count something else too.
    /// </summary>
    public bool CoversAll => Left == 0 || (Book.IsComplete && End.Safe?.Chapter > Length.Chapters) || (IsInLastVolume && End.Point is { IsPartial: false } point && (point.Chapter is null || point.Chapter == Book.LatestChapter));
}

/// <summary>
/// Something to watch.
/// </summary>
/// <param name="Relation">What it is to the story, in the words of AniList: SEQUEL, SPIN_OFF and so on.</param>
/// <param name="Anime">The anime.</param>
/// <param name="Ids">How to look for it in a library; null when it cannot be found by ID.</param>
/// <param name="InLibrary">The person has it.</param>
public record WatchStory(string Relation, AniListMedia Anime, AnimeIds? Ids, bool InLibrary = false)
{
    /// <summary>The relation of an anime that is followed before it is watched.</summary>
    public const string Itself = "SELF";

    /// <summary>Gets a value indicating whether it is only learned, and not told: the person has seen all there is of it, or may not see it.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public bool IsUntold { get; init; }
}

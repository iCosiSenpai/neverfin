namespace Jellyfin.Plugin.NeverFin.Story;

/// <summary>How much a piece of information can be trusted.</summary>
public enum Certainty
{
    /// <summary>There is no information.</summary>
    Missing,

    /// <summary>There is a text, but it is not certain that it is about this season: show it as it is.</summary>
    Unconfirmed,

    /// <summary>It can be stated.</summary>
    Confirmed,
}

/// <summary>
/// Where a season sits inside its franchise, as far as chapter labels are concerned.
/// </summary>
/// <param name="Number">The season number; null for a film, or when the sources disagree on it.</param>
/// <param name="NumberFromTitle">The anime's own title states the number ("Season 2").</param>
/// <param name="Part">The part of the season, from 1.</param>
/// <param name="LastFinishedPart">The last part that finished airing.</param>
/// <param name="FinishedSeasons">The numbers of all the seasons that finished airing.</param>
/// <param name="FinishedEntries">How many anime of the franchise finished airing, seasons, parts and films included.</param>
public record SeasonPlace(int? Number, bool NumberFromTitle, int Part, int LastFinishedPart, IReadOnlySet<int> FinishedSeasons, int FinishedEntries)
{
    /// <summary>Gets how many parts the season has, those still to come included.</summary>
    public int Parts { get; init; } = LastFinishedPart;

    /// <summary>Gets how many episodes this part has.</summary>
    public int? Episodes { get; init; }

    /// <summary>Gets how many episodes the parts before it have.</summary>
    public int EpisodesBefore { get; init; }

    /// <summary>Gets the year it came out.</summary>
    public int? Year { get; init; }

    /// <summary>Gets which of the films of the franchise it is, from 1; null when it is not a film.</summary>
    public int? Film { get; init; }

    /// <summary>Gets how many films of the franchise came out.</summary>
    public int Films { get; init; }

    /// <summary>Gets its titles.</summary>
    public IReadOnlyList<string> Titles { get; init; } = [];

    /// <summary>Gets the titles of the rest of the franchise.</summary>
    public IReadOnlyList<string> OtherTitles { get; init; } = [];

    /// <summary>Gets which of <see cref="Line"/> it is; -1 when it is none of them.</summary>
    public int Index { get; init; } = -1;

    /// <summary>Gets the seasons and parts that finished airing, oldest first.</summary>
    public IReadOnlyList<ToldSeason> Line { get; init; } = [];
}

/// <summary>
/// A season, or a part of one, that finished airing.
/// </summary>
/// <param name="Number">The number of its season.</param>
/// <param name="IsRetold">It tells again what a film told first, so not everybody counts it.</param>
/// <param name="Books">The books AniList says it comes from.</param>
/// <param name="Year">The year it came out.</param>
public sealed record ToldSeason(int? Number, bool IsRetold, IReadOnlyList<int> Books, int? Year = null);

/// <summary>What else has to be seen before a point of the book is reached.</summary>
public enum After
{
    /// <summary>A later part of the same season.</summary>
    Part,

    /// <summary>A season.</summary>
    Season,

    /// <summary>The film.</summary>
    Film,

    /// <summary>All there is of the anime.</summary>
    Everything,

    /// <summary>All there is of the anime, for somebody who has just finished its last season.</summary>
    Whole,
}

/// <summary>
/// A point of the book that is reached later on.
/// </summary>
/// <param name="What">After what.</param>
/// <param name="Number">The number of the part or of the season.</param>
/// <param name="End">The point.</param>
public sealed record LaterEnd(After What, int? Number, SeasonEnd End);

/// <summary>
/// Where the anime stops in the book.
/// </summary>
/// <param name="Certainty">Whether <paramref name="Point"/> can be stated.</param>
/// <param name="Text">MangaUpdates' own text, whole. It is for whoever checks, never for a message.</param>
/// <param name="Point">The point where this season ends; only when confirmed.</param>
/// <param name="NextChapter">The chapter to continue from; only when confirmed.</param>
/// <param name="NextVolume">Its volume, when MangaUpdates says it; without a chapter, the volume to continue from.</param>
/// <param name="Diverges">The anime leaves the story of the book, so there is no exact point to continue from.</param>
public record SeasonEnd(Certainty Certainty, string Text, ChapterPoint? Point = null, int? NextChapter = null, int? NextVolume = null, bool Diverges = false)
{
    /// <summary>Gets what the point counts together with the season, such as a film; null when it is only about the season.</summary>
    public string? Together { get; init; }

    /// <summary>
    /// Gets a point that comes before the end of the season for sure, when the end itself is not known:
    /// who starts there finds something they have seen, and misses nothing of what comes next.
    /// </summary>
    public ReadingPoint? Safe { get; init; }

    /// <summary>Gets where the anime arrives once something else has been seen too, when the end of the season is not known.</summary>
    public LaterEnd? Later { get; init; }

    /// <summary>Gets a value indicating whether the point is about this season and nothing else.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public bool IsExact => Certainty == Certainty.Confirmed && !Diverges && Together is null;

    /// <summary>Gets a value indicating whether there is any point of the book to name.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public bool HasPoint => !Diverges && (Certainty == Certainty.Confirmed || Safe is not null || Later is not null);

    /// <summary>
    /// Finds where a season ends. A chapter is stated only when the label names this very season and
    /// the way of counting seasons is proven to be the same; see the tests for why "S3" is not
    /// always season 3. When the end is not known, it looks for what else can be said for sure.
    /// </summary>
    /// <param name="start">MangaUpdates' text about where the anime starts.</param>
    /// <param name="end">MangaUpdates' text about where the anime ends.</param>
    /// <param name="place">The season.</param>
    /// <param name="isNovel">In novels chapter numbers restart with every volume.</param>
    /// <param name="book">The book on AniList: the seasons of a sequel may have a book of their own.</param>
    /// <returns>The end of the season.</returns>
    public static SeasonEnd Find(string? start, string? end, SeasonPlace place, bool isNovel = false, int? book = null)
        => new SeasonEndFinder(ChapterText.Parse(start), ChapterText.Parse(end), end?.Trim() ?? string.Empty, place, isNovel, book).Find();

    /// <summary>
    /// Takes the point the admin gave.
    /// </summary>
    /// <param name="chapter">The last chapter the season covers.</param>
    /// <param name="volume">The last volume the season covers.</param>
    /// <param name="isNovel">In novels chapter numbers restart with every volume.</param>
    /// <returns>The end of the season.</returns>
    public static SeasonEnd Said(int? chapter, int? volume, bool isNovel)
        => new(
            Certainty.Confirmed,
            string.Empty,
            new ChapterPoint(volume, chapter, false, false, string.Empty, string.Empty),
            isNovel ? null : chapter + 1,
            chapter is null ? volume + 1 : null);
}

/// <summary>
/// A place in a book.
/// </summary>
/// <param name="Chapter">The chapter; null in novels.</param>
/// <param name="Volume">The volume, when it is known.</param>
public sealed record ReadingPoint(int? Chapter, int? Volume);

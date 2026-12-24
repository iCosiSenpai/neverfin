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
    /// <summary>Gets a value indicating whether parental control left nothing to say.</summary>
    public bool IsEmpty => IsFiltered && Books.Count == 0 && Watch.Count == 0;
}

/// <summary>
/// Where the story continues in a book.
/// </summary>
/// <param name="Book">The book.</param>
/// <param name="End">Where the anime stops.</param>
/// <param name="Length">How long the book is.</param>
public record BookStory(BookData Book, SeasonEnd End, BookLength Length)
{
    /// <summary>
    /// Gets the number of chapters left, when both ends are known.
    /// </summary>
    public int? Left => End.NextChapter is { } next && Length.Chapters is { } total ? Math.Max(0, total - next + 1) : null;
}

/// <summary>
/// Something to watch.
/// </summary>
/// <param name="Relation">AniList's name of the relation, such as SEQUEL.</param>
/// <param name="Anime">The anime.</param>
/// <param name="Ids">How to look for it in a library; null when it cannot be found by ID.</param>
/// <param name="InLibrary">The person has it.</param>
public record WatchStory(string Relation, AniListMedia Anime, AnimeIds? Ids, bool InLibrary = false);

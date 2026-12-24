namespace Jellyfin.Plugin.NeverFin.Sources;

/// <summary>
/// What a source knows about a book.
/// </summary>
/// <param name="Source">The source: MangaUpdates or MangaBaka.</param>
/// <param name="Url">The page people can open.</param>
/// <param name="Title">The title.</param>
/// <param name="Type">Manga, Manhwa, Manhua, Novel and so on.</param>
/// <param name="IsComplete">The work is complete in its country.</param>
/// <param name="Status">Free text such as "30 Volumes (Complete)".</param>
/// <param name="LatestChapter">The latest release that was tracked: not always the last chapter.</param>
/// <param name="AnimeStart">Free text about where the anime starts.</param>
/// <param name="AnimeEnd">Free text about where the anime ends.</param>
/// <param name="IsAdult">It is pornographic.</param>
/// <param name="IsForEveryone">Its content is rated safe.</param>
/// <param name="Related">Sequels, spin-offs and side stories of the book.</param>
public record BookData(
    string Source,
    Uri Url,
    string Title,
    string Type,
    bool IsComplete,
    string Status,
    int? LatestChapter,
    string? AnimeStart,
    string? AnimeEnd,
    bool IsAdult,
    bool IsForEveryone,
    IReadOnlyList<RelatedBook> Related)
{
    /// <summary>Gets a value indicating whether it is a novel, where chapter numbers restart with every volume.</summary>
    public bool IsNovel => Type.Contains("Novel", StringComparison.OrdinalIgnoreCase);
}

/// <summary>
/// A book of the same story.
/// </summary>
/// <param name="Relation">Sequel, Spin-Off or Side Story.</param>
/// <param name="Title">The title.</param>
public record RelatedBook(string Relation, string Title);

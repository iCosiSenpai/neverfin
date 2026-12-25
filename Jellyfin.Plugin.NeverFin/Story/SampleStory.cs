using Jellyfin.Plugin.NeverFin.Following;
using Jellyfin.Plugin.NeverFin.Sources;

namespace Jellyfin.Plugin.NeverFin.Story;

/// <summary>
/// A story that does not exist, to show how a message looks. Its titles are made up, so that nobody takes it for a piece
/// of information.
/// </summary>
public static class SampleStory
{
    private const int Film = 1;
    private const int SpinOff = 2;
    private const int Extra = 3;
    private const int Book = 1;

    /// <summary>Gets what is new about it: something of every kind.</summary>
    public static IReadOnlyDictionary<string, string> WhatIsNew { get; } = new Dictionary<string, string>
    {
        [News.Anime(Film)] = News.Dated,
        [News.Anime(SpinOff)] = News.Announced,
        [News.Anime(Extra)] = News.Here,
        [News.Book(Book)] = News.Volume,
    };

    /// <summary>
    /// Writes the story.
    /// </summary>
    /// <param name="text">Gives its titles: book, film, spinoff and extra.</param>
    /// <param name="today">Now: what is about to come out is always in the future.</param>
    /// <returns>The story.</returns>
    public static AnimeStory Create(Func<string, string> text, DateTimeOffset today)
    {
        ArgumentNullException.ThrowIfNull(text);
        var soon = today.AddMonths(3);
        WatchStory Watch(string relation, int id, string title, string format, string status, AniListDate? date)
            => new(relation, new AniListMedia { Id = id, Format = format, Status = status, StartDate = date, Title = new AniListTitle(text(title), null, null) }, null);
        var book = new BookData("MangaUpdates", new Uri("https://example.org"), text("book"), "Manga", false, "12 Volumes (Ongoing)", 96, null, null, false, true, []);
        var end = new SeasonEnd(Certainty.Confirmed, string.Empty, new ChapterPoint(5, 40, false, false, string.Empty, string.Empty), 41, 6);
        return new AnimeStory(
            0,
            false,
            [new BookStory(Book, book, end, new BookLength(96, 12))],
            [
                Watch("SEQUEL", Film, "film", "MOVIE", "NOT_YET_RELEASED", new AniListDate(soon.Year, soon.Month, 10)),
                Watch("SPIN_OFF", SpinOff, "spinoff", "TV", "NOT_YET_RELEASED", null),
                Watch("SIDE_STORY", Extra, "extra", "OVA", "FINISHED", new AniListDate(today.Year - 1, 5, 1)),
            ]);
    }
}

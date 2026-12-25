using System.Globalization;
using Jellyfin.Plugin.NeverFin.Sources;
using Jellyfin.Plugin.NeverFin.Storage;
using Jellyfin.Plugin.NeverFin.Story;

namespace Jellyfin.Plugin.NeverFin.Following;

/// <summary>
/// Compares how a series stands today with what a person knows already. What was known once stays known: a piece of data
/// that disappears and comes back, or an older answer, is never news.
/// </summary>
public static class News
{
    /// <summary>Something new was announced.</summary>
    public const string Announced = "announced";

    /// <summary>There is a date.</summary>
    public const string Dated = "dated";

    /// <summary>It came out.</summary>
    public const string Out = "out";

    /// <summary>It is in the library now.</summary>
    public const string Here = "here";

    /// <summary>A new volume came out.</summary>
    public const string Volume = "volume";

    /// <summary>Longer ago than this it did not just come out.</summary>
    private static readonly TimeSpan _recent = TimeSpan.FromDays(90);

    /// <summary>
    /// Gets the name of an anime among the things a person knows.
    /// </summary>
    /// <param name="aniListId">The anime on AniList.</param>
    /// <returns>The name.</returns>
    public static string Anime(int aniListId) => "a" + aniListId.ToString(CultureInfo.InvariantCulture);

    /// <summary>
    /// Gets the name of a book among the things a person knows.
    /// </summary>
    /// <param name="aniListId">The book on AniList.</param>
    /// <returns>The name.</returns>
    public static string Book(int aniListId) => "b" + aniListId.ToString(CultureInfo.InvariantCulture);

    /// <summary>
    /// Finds what is new.
    /// </summary>
    /// <param name="story">How things stand, for this person.</param>
    /// <param name="known">What they know; empty the first time.</param>
    /// <param name="now">Now.</param>
    /// <param name="isExpected">Tells whether an anime that was not known is really new, and not only looked at for the first time.</param>
    /// <returns>What is new about each work, by its name, and everything that is known now.</returns>
    public static (IReadOnlyDictionary<string, string> New, IReadOnlyList<string> Known) Compare(
        AnimeStory story, IEnumerable<string> known, DateTimeOffset now, Func<int, bool> isExpected)
    {
        ArgumentNullException.ThrowIfNull(story);
        ArgumentNullException.ThrowIfNull(isExpected);
        List<string> all = [.. known];
        var news = new Dictionary<string, string>();
        bool Learn(string fact)
        {
            if (all.Contains(fact))
            {
                return false;
            }

            all.Add(fact);
            return true;
        }

        foreach (var watch in story.Watch)
        {
            var (name, anime) = (Anime(watch.Anime.Id), watch.Anime);
            var isOut = anime.Status is not ("NOT_YET_RELEASED" or null);
            var isNew = Learn(name);

            // "January 2027" after "10 January 2027" says less than before.
            var date = isOut ? null : DateOf(anime.StartDate);
            var isDated = date is not null && !all.Exists(k => k.StartsWith($"{name}:{date}", StringComparison.Ordinal)) && Learn($"{name}:{date}");
            var isJustOut = isOut && Learn(name + ":out");
            var isHere = watch.InLibrary && Learn(name + ":here");
            if (isNew && (!isExpected(anime.Id) || (isOut && !IsRecent(anime.StartDate, now))))
            {
                continue; // something old: only the link between the two works is new
            }

            var what = isHere ? Here
                : isJustOut ? Out
                : isDated ? Dated
                : isNew && !isOut ? Announced
                : null;
            if (what is not null)
            {
                news[name] = what;
            }
        }

        // Only MangaUpdates counts the volumes as they come out: the copy used when it does not answer counts something else.
        foreach (var book in story.Books.Where(b => b.Book.Source == "MangaUpdates" && b.Length.Volumes is not null))
        {
            var name = Book(book.AniListId);
            var count = book.Length.Volumes!.Value;

            // Two seasons of the same story may each have left their number here.
            var before = all.Where(k => k.StartsWith(name + ":", StringComparison.Ordinal)).Max(k => (int?)int.Parse(k[(name.Length + 1)..], CultureInfo.InvariantCulture));
            if (before >= count)
            {
                continue;
            }

            all.RemoveAll(k => k.StartsWith(name + ":", StringComparison.Ordinal));
            all.Add($"{name}:{count.ToString(CultureInfo.InvariantCulture)}");
            if (before is not null)
            {
                news[name] = Volume;
            }
        }

        return (news, all);
    }

    /// <summary>
    /// Gets the anime a person knows about that they do not have yet.
    /// </summary>
    /// <param name="known">What they know.</param>
    /// <returns>Their IDs on AniList.</returns>
    public static IEnumerable<int> NotHere(IReadOnlyList<string> known)
        => known.Where(k => k[0] == 'a' && !k.Contains(':', StringComparison.Ordinal) && !known.Contains(k + ":here")).Select(k => int.Parse(k[1..], CultureInfo.InvariantCulture));

    /// <summary>
    /// Leaves out what is not news any more for a person: what they finished, and the book when they have read it.
    /// </summary>
    /// <param name="story">The works with something new.</param>
    /// <param name="series">The series they follow.</param>
    /// <param name="finished">What they finished, on AniList.</param>
    /// <returns>What is left.</returns>
    public static AnimeStory LeaveOut(AnimeStory story, Series series, IReadOnlySet<int> finished)
    {
        ArgumentNullException.ThrowIfNull(story);
        ArgumentNullException.ThrowIfNull(series);
        return story with { Watch = [.. story.Watch.Where(w => !finished.Contains(w.Anime.Id))], Books = series.IsRead ? [] : story.Books };
    }

    private static string? DateOf(AniListDate? date) => date is { Year: { } year, Month: { } month }
        ? string.Create(CultureInfo.InvariantCulture, $"{year:0000}-{month:00}{(date.Day is { } day ? $"-{day:00}" : string.Empty)}")
        : null;

    private static bool IsRecent(AniListDate? date, DateTimeOffset now) => date is { Year: { } year, Month: { } month }
        && now - new DateTimeOffset(year, month, 1, 0, 0, 0, TimeSpan.Zero) < _recent + TimeSpan.FromDays(31);
}

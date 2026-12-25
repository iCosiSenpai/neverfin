using System.Globalization;
using System.Text.RegularExpressions;

namespace Jellyfin.Plugin.NeverFin.Story;

/// <summary>
/// How long a book is.
/// </summary>
/// <param name="Chapters">The last chapter; only for complete works, and only when it is certain.</param>
/// <param name="Volumes">The volumes out so far.</param>
public partial record BookLength(int? Chapters, int? Volumes)
{
    /// <summary>
    /// Tells whether MangaUpdates' status text says that the publication is paused.
    /// </summary>
    /// <param name="status">The status text.</param>
    /// <returns>True when it does.</returns>
    public static bool IsOnHiatus(string status) => status.Contains("(Hiatus)", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Tells whether the work is complete in its country. MangaUpdates' own "completed" field is about the
    /// translation, so it counts only when the status text says nothing.
    /// </summary>
    /// <param name="status">The status text; its first line is about the main edition.</param>
    /// <param name="otherwise">What to answer when the text does not say.</param>
    /// <returns>True when it is.</returns>
    public static bool IsComplete(string? status, bool otherwise)
        => WorkState().Match(FirstLine(status)) is { Success: true } m ? m.Groups[1].Value.Equals("Complete", StringComparison.OrdinalIgnoreCase) : otherwise;

    /// <summary>
    /// How far apart two sources may be and still agree: extras are counted differently.
    /// </summary>
    private const int Tolerance = 5;

    /// <summary>
    /// Works out the length from sources that are each wrong in their own way. MangaUpdates'
    /// "latest chapter" is the latest release it tracked, which for The Promised Neverland is 1.
    /// </summary>
    /// <param name="status">MangaUpdates' status text, such as "30 Volumes (Complete)".</param>
    /// <param name="isComplete">Whether the work is complete.</param>
    /// <param name="latestChapter">MangaUpdates' latest chapter.</param>
    /// <param name="aniListChapters">AniList's number of chapters.</param>
    /// <returns>The length, with nulls for what is not known.</returns>
    public static BookLength Read(string? status, bool isComplete, int? latestChapter, int? aniListChapters)
    {
        int? volumes = VolumeCount().Match(status ?? string.Empty) is { Success: true } v ? int.Parse(v.Groups[1].Value, CultureInfo.InvariantCulture) : null;
        if (!isComplete)
        {
            return new BookLength(null, volumes);
        }

        if (ChapterCount().Match(FirstLine(status)) is { Success: true } c)
        {
            return new BookLength(int.Parse(c.Groups[1].Value, CultureInfo.InvariantCulture), volumes);
        }

        // One source alone is not enough: AniList counts 201 chapters of Mob Psycho 100 where MangaUpdates counts 101.
        return new BookLength(latestChapter is { } latest && aniListChapters is { } listed && Math.Abs(latest - listed) <= Tolerance ? latest : null, volumes);
    }

    private static string FirstLine(string? text) => (text ?? string.Empty).Split('\n').FirstOrDefault(l => l.Trim().Length > 0) ?? string.Empty;

    [GeneratedRegex(@"\([^()]*\b(Complete|Ongoing|Hiatus|Discontinued|Cancelled)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex WorkState();

    [GeneratedRegex(@"^\s*([0-9]{1,4}) Chapters?\b.*\(Complete\)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex ChapterCount();

    [GeneratedRegex(@"^\s*([0-9]{1,3}) Volumes?\b", RegexOptions.IgnoreCase | RegexOptions.Multiline | RegexOptions.CultureInvariant)]
    private static partial Regex VolumeCount();
}

using System.Globalization;
using System.Text.RegularExpressions;

namespace Jellyfin.Plugin.NeverFin.Story;

/// <summary>
/// How long a book is.
/// </summary>
/// <param name="Chapters">The last chapter; only for complete works.</param>
/// <param name="IsApproximate">The number may count extra chapters too.</param>
/// <param name="Volumes">The volumes out so far.</param>
public partial record BookLength(int? Chapters, bool IsApproximate, int? Volumes)
{
    /// <summary>
    /// Tells whether MangaUpdates' status text says that the publication is paused.
    /// </summary>
    /// <param name="status">The status text.</param>
    /// <returns>True when it does.</returns>
    public static bool IsOnHiatus(string status) => status.Contains("(Hiatus)", StringComparison.OrdinalIgnoreCase);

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
        var firstLine = (status ?? string.Empty).Split('\n').FirstOrDefault(l => l.Trim().Length > 0) ?? string.Empty;
        int? volumes = VolumeCount().Match(status ?? string.Empty) is { Success: true } v ? int.Parse(v.Groups[1].Value, CultureInfo.InvariantCulture) : null;
        if (!isComplete)
        {
            return new BookLength(null, false, volumes);
        }

        if (ChapterCount().Match(firstLine) is { Success: true } c)
        {
            return new BookLength(int.Parse(c.Groups[1].Value, CultureInfo.InvariantCulture), false, volumes);
        }

        return latestChapter is { } latest && aniListChapters is { } listed && Math.Abs(latest - listed) <= Tolerance
            ? new BookLength(latest, false, volumes)
            : new BookLength(aniListChapters, aniListChapters is not null, volumes);
    }

    [GeneratedRegex(@"^\s*(\d{1,4}) Chapters?\b.*\(Complete\)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex ChapterCount();

    [GeneratedRegex(@"^\s*(\d{1,3}) Volumes?\b", RegexOptions.IgnoreCase | RegexOptions.Multiline | RegexOptions.CultureInvariant)]
    private static partial Regex VolumeCount();
}

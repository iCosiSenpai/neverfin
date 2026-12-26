using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace Jellyfin.Plugin.NeverFin.Sources;

/// <summary>
/// What a library knows about a series or film that has no ID of an anime. It is recognised only when the title is the very
/// same, the year agrees and nothing else fits: a wrong chapter is worse than none. "Death Note" is also a series with actors.
/// </summary>
/// <param name="Name">The title in the library.</param>
/// <param name="Original">The original title, when there is one.</param>
/// <param name="Year">The year it came out.</param>
/// <param name="IsFilm">It is a film.</param>
public sealed partial record LibraryName(string Name, string? Original, int? Year, bool IsFilm)
{
    private static readonly string[] _series = ["TV", "TV_SHORT", "ONA", "OVA", "SPECIAL"];

    /// <summary>Gets a value indicating whether the library says it is animation: it takes the place of a year that is missing, or almost right.</summary>
    public bool IsAnimation { get; init; }

    /// <summary>Gets the titles to look for, without the year some folders have in their name.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public IEnumerable<string> Titles => new[] { Name, Original }.OfType<string>().Select(WithoutYear).Where(t => Plain(t).Length > 0).DistinctBy(Plain);

    /// <summary>
    /// Chooses the anime it is.
    /// </summary>
    /// <param name="found">What a search by title found.</param>
    /// <returns>Its ID; null when none is certain.</returns>
    public int? Choose(IEnumerable<AniListMedia> found)
    {
        var mine = Titles.Select(Plain).ToHashSet();
        var year = Year ?? (YearAtTheEnd().Match(Name) is { Success: true } m ? int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture) : null);
        var same = found
            .Where(m => (IsFilm ? m.Format == "MOVIE" : _series.Contains(m.Format)) && m.Titles.Concat(m.Synonyms ?? []).Any(IsMine))
            .ToList();

        // AniList calls a remake "Fruits Basket (2019)". Some libraries have the year it came out in their own country.
        bool IsMine(string title) => mine.Contains(Plain(WithoutYear(title)));
        List<AniListMedia> At(int distance) => [.. same.Where(m => m.StartDate?.Year is { } one && Math.Abs(one - year!.Value) <= distance)];
        var fits = year is not null && At(0) is { Count: > 0 } exact ? exact : !IsAnimation ? [] : year is null ? same : At(1);
        if (fits.Count > 1)
        {
            // A special may have the title of its series among its other names.
            var official = fits.Where(m => m.Titles.Any(IsMine)).ToList();
            fits = official.Count == 1 ? official : [.. fits.Where(m => m.Format == "TV")];
        }

        return fits is [var only] ? only.Id : null;
    }

    /// <summary>
    /// Writes a title without what people write in different ways: capitals, accents, punctuation, spaces, "wo" and "o".
    /// </summary>
    /// <param name="title">The title.</param>
    /// <returns>What is left.</returns>
    internal static string Plain(string title)
    {
        var letters = new StringBuilder();
        foreach (var c in title.Replace('×', 'x').Replace("&", " and ", StringComparison.Ordinal).Normalize(NormalizationForm.FormKD))
        {
            if (CharUnicodeInfo.GetUnicodeCategory(c) is not (UnicodeCategory.NonSpacingMark or UnicodeCategory.Format) && c is not ('\'' or '’'))
            {
                letters.Append(char.IsLetterOrDigit(c) ? char.ToLowerInvariant(c) : ' ');
            }
        }

        return string.Concat(letters.ToString().Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(w => w == "wo" ? "o" : w));
    }

    private static string WithoutYear(string title) => YearAtTheEnd().Replace(title, string.Empty).Trim();

    [GeneratedRegex(@"\s*\(([0-9]{4})\)\s*$", RegexOptions.CultureInvariant)]
    private static partial Regex YearAtTheEnd();
}

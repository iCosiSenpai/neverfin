using System.Globalization;
using System.Text.RegularExpressions;

namespace Jellyfin.Plugin.NeverFin.Story;

/// <summary>
/// One piece of MangaUpdates' free text about an anime, such as "Vol 22, Chap 90 (S3P2)".
/// </summary>
/// <param name="Volume">The volume, when written.</param>
/// <param name="Chapter">The chapter, when written as one plain number.</param>
/// <param name="IsPartial">The anime stops inside the chapter ("Page 14").</param>
/// <param name="Restarts">Chapter numbers restart with every season of the comic, so the number alone means nothing.</param>
/// <param name="Label">What the piece is about: "S3P2", "Reze Movie"; empty when it does not say.</param>
/// <param name="Note">Anything else, such as "Skips Chap 62.5".</param>
public record ChapterPoint(int? Volume, decimal? Chapter, bool IsPartial, bool Restarts, string Label, string Note);

/// <summary>
/// Reads MangaUpdates' "anime start" and "anime end" texts. People write them by hand: what does
/// not fit the known shapes stays in <see cref="ChapterPoint.Note"/> and is never guessed.
/// </summary>
public static partial class ChapterText
{
    /// <summary>Real texts are a line or two. The time to split one grows with the square of its length.</summary>
    private const int MaxLength = 2000;

    /// <summary>
    /// Splits a text into its pieces.
    /// </summary>
    /// <param name="text">The text, as MangaUpdates gives it.</param>
    /// <returns>The pieces, in order.</returns>
    public static IReadOnlyList<ChapterPoint> Parse(string? text)
        => string.IsNullOrWhiteSpace(text)
            ? []
            : [.. Separator().Split(text.Length > MaxLength ? text[..MaxLength] : text).Select(p => p.Trim()).Where(p => p.Length > 0).Select(ParsePoint)];

    /// <summary>
    /// Reads a season label: "S3", "S3P2", "S1 + OVA 1", "PV+S3".
    /// </summary>
    /// <param name="label">The label.</param>
    /// <returns>Season, part (null when not written) and whether something other than an OVA is mixed in; null when it is not a season label.</returns>
    public static (int Season, int? Part, bool Mixed)? ReadSeason(string label)
    {
        (int Season, int? Part)? season = null;
        var mixed = false;
        foreach (var piece in label.Split('+', StringSplitOptions.TrimEntries))
        {
            var m = SeasonLabel().Match(piece);
            if (m.Success && season is null)
            {
                season = (Number(m.Groups["season"].Value), m.Groups["part"].Success ? Number(m.Groups["part"].Value) : null);
            }
            else if (!ExtraLabel().IsMatch(piece))
            {
                mixed = true;
            }
        }

        return season is { } s ? (s.Season, s.Part, mixed) : null;
    }

    /// <summary>
    /// Tells whether a note says that the anime leaves the story of the book.
    /// </summary>
    /// <param name="note">The note.</param>
    /// <returns>True when it does.</returns>
    public static bool Diverges(string note) => DivergingNote().IsMatch(note);

    private static ChapterPoint ParsePoint(string piece)
    {
        var m = Point().Match(piece);

        // "Chap 37-38", "Vol 1-4", "Vol 7.5": a number is left over, so the ones before it were not understood.
        var isClear = !m.Groups["range"].Success && !Unread().IsMatch(piece[m.Length..]);
        var rest = piece[(isClear ? m.Length : 0)..].Trim(' ', ',', '-');
        var label = string.Empty;
        var brackets = LeadingBrackets().Match(rest);
        if (brackets.Success && !NoteStart().IsMatch(brackets.Groups[1].Value))
        {
            label = brackets.Groups[1].Value.Trim();
            rest = rest[brackets.Length..].Trim(' ', ',', '-');
        }

        var chapter = m.Groups["chapter"];
        return new ChapterPoint(
            isClear && m.Groups["volume"].Success ? Number(m.Groups["volume"].Value) : null,
            isClear && chapter.Success ? decimal.Parse(chapter.Value, CultureInfo.InvariantCulture) : null,
            m.Groups["page"].Success,
            m.Groups["restart"].Success,
            label,
            rest);
    }

    private static int Number(string digits) => int.Parse(digits, CultureInfo.InvariantCulture);

    [GeneratedRegex(@"^(?<restart>S[0-9]{1,2}\s*,\s*)?(?:Vol(?:ume)?\.?\s*(?<volume>[0-9]{1,3})\b)?[\s,]*(?:Ch(?:ap(?:ter)?)?\.?\s*(?<chapter>[0-9]{1,4}(?:\.[0-9]+)?)(?<range>-[0-9]+)?)?(?<page>\s+Page\s+[0-9]+)?", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Point();

    // Usually " / ", but one of the two spaces is sometimes missing.
    [GeneratedRegex(@"\s+/\s*|\s*/\s+")]
    private static partial Regex Separator();

    [GeneratedRegex(@"^[\s,]*(?:[-–~.]\s*)?(?:[0-9]|page\b|ch\b|chap|vol|ep\b)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Unread();

    [GeneratedRegex(@"^\(([^()]*)\)")]
    private static partial Regex LeadingBrackets();

    // Brackets that hold a remark instead of the name of a season.
    [GeneratedRegex(@"^\s*(skip|partly|abridged|heavily|out of order|chap|vol|most)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex NoteStart();

    [GeneratedRegex(@"^S(?<season>[0-9]{1,2})(?:\s?P(?<part>[0-9]))?$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex SeasonLabel();

    [GeneratedRegex(@"^(more\s+)?(OVA|OAD|PV|special)s?(\s*[0-9]+)?$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex ExtraLabel();

    [GeneratedRegex(@"diverge|original ending|mostly original|not canon|changed the story|different throughout|changed ending", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex DivergingNote();
}

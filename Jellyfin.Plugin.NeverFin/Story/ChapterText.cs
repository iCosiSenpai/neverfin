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
/// What a label says about a season.
/// </summary>
/// <param name="Season">Its number.</param>
/// <param name="Part">The part, when written.</param>
/// <param name="Episode">The episode the text is about, when it is not the whole season.</param>
/// <param name="Together">What is counted together with the season, such as a film; null when there is nothing else.</param>
/// <param name="IsImplied">The season is not written, as in "EP 9" or "Cour 2": it is the only one, if there is only one.</param>
public sealed record SeasonLabel(int Season, int? Part, int? Episode = null, string? Together = null, bool IsImplied = false);

/// <summary>
/// How an anime treats its book.
/// </summary>
/// <param name="Skipped">The chapters it leaves out; empty when it does not say which, null when it leaves out none.</param>
/// <param name="IsShortened">It tells the story in a shorter way.</param>
/// <param name="IsReordered">It changes the order of the chapters.</param>
/// <param name="IsChanged">Something is different.</param>
public sealed record BookChanges(string? Skipped, bool IsShortened, bool IsReordered, bool IsChanged);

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
    /// Reads a season label: "S3", "S3P2", "S1 + OVA 1", "S2 + Prelude Movie", "S1 EP18", "Cour 2".
    /// </summary>
    /// <param name="label">The label.</param>
    /// <returns>What it says; null when it is not about a season.</returns>
    public static SeasonLabel? ReadSeason(string label)
    {
        ArgumentNullException.ThrowIfNull(label);
        SeasonLabel? season = null;
        var others = new List<string>();
        foreach (var piece in Pieces().Split(label).Select(p => p.Trim()).Where(p => p.Length > 0))
        {
            var m = SeasonLabelText().Match(piece);
            if (m.Success && season is null)
            {
                int? Read(string name) => m.Groups[name].Success ? Number(m.Groups[name].Value) : null;
                season = new SeasonLabel(Read("season") ?? 1, Read("part") ?? Read("cour"), Read("episode"), null, !m.Groups["season"].Success);
            }
            else if (!ExtraLabel().IsMatch(piece))
            {
                others.Add(piece);
            }
        }

        return season is null || others.Count == 0 ? season : season with { Together = string.Join(", ", others) };
    }

    /// <summary>
    /// Reads the label of a film: "Movie", "Infinity Castle Movie 1".
    /// </summary>
    /// <param name="label">The label.</param>
    /// <returns>Its name, empty when there is none, and its number; null when it is not about a film.</returns>
    public static (string Name, int? Number)? ReadFilm(string label)
        => FilmLabel().Match(Pieces().Split(label)[0].Trim()) is { Success: true } m
            ? (m.Groups["name"].Value.Trim(), m.Groups["number"].Success ? Number(m.Groups["number"].Value) : null)
            : null;

    /// <summary>
    /// Reads a label that is only a year, for anime that were made twice: "2012", "2003 EP 34".
    /// </summary>
    /// <param name="label">The label.</param>
    /// <returns>The year, or null.</returns>
    public static int? ReadYear(string label) => YearLabel().Match(label) is { Success: true } m ? Number(m.Groups[1].Value) : null;

    /// <summary>
    /// Tells apart a remark from the name of something: "Skips Chap 32", "Stories thereafter aren't adapted".
    /// </summary>
    /// <param name="label">The words in brackets.</param>
    /// <returns>True when it names a film, an extra or an arc.</returns>
    public static bool IsName(string label) => NameLabel().IsMatch(label) && !Sentence().IsMatch(label);

    /// <summary>
    /// Reads what a note says about the way the book was turned into an anime. The note itself is in English, and is not shown.
    /// </summary>
    /// <param name="note">The note.</param>
    /// <returns>What it says; an empty list of chapters when it only says that some are left out.</returns>
    public static BookChanges ReadChanges(string note)
    {
        var skips = SkippedChapters().Match(note);
        return new BookChanges(
            skips.Success ? skips.Groups["list"].Value.Replace("&", ",", StringComparison.Ordinal).Replace(" ", string.Empty, StringComparison.Ordinal).Trim(',', '.', ')') : SomeSkipped().IsMatch(note) ? string.Empty : null,
            Shortened().IsMatch(note),
            Reordered().IsMatch(note),
            Changed().IsMatch(note));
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

    // "S1E12" and "S1 EP18" stop at an episode, "As of EP 9" too; without a season they are about the first one.
    [GeneratedRegex(@"^(?:(?:S(?<season>[0-9]{1,2})(?:\s?P(?<part>[0-9]))?)(?:\s?EP?\.?\s?(?<episode>[0-9]{1,4}))?|(?:As of )?EP?\.?\s?(?<episode>[0-9]{1,4})|Cour (?<cour>[0-9])|TV)$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex SeasonLabelText();

    // Two spaces are a "+" that the site has lost.
    [GeneratedRegex(@"\+|\s{2,}")]
    private static partial Regex Pieces();

    [GeneratedRegex(@"^(more\s+)?(OVA|OAD|PV|special)s?(\s*[0-9]+)?$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex ExtraLabel();

    [GeneratedRegex(@"^(?<name>.*?)\bMovie(?:\s+(?<number>[0-9]))?$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex FilmLabel();

    [GeneratedRegex(@"^([0-9]{4})(?:\s+EP?\.?\s?[0-9]+)?$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex YearLabel();

    [GeneratedRegex(@"\b(movie|film|OVA|OAD|special|part|cour|arc|EP|S[0-9]+|[a-z]+-hen)s?\b|^[0-9]{4}", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex NameLabel();

    [GeneratedRegex(@"\b(is|are|aren|adapts?|adapted|abridges?|covers?|skips?|omitted)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Sentence();

    [GeneratedRegex(@"\bskips?(?:ped)?:?\s+Chap(?:s|ters?)?\.?\s*(?<list>[0-9][0-9.,&\s-]*)(?=$|[).]|\s*(?:and|&)?\s*[a-z(])", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex SkippedChapters();

    [GeneratedRegex(@"\bskip|\bomitted\b|\bexcludes?\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex SomeSkipped();

    [GeneratedRegex(@"\babridged|\bsummari[sz]e|\bcondensed", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Shortened();

    [GeneratedRegex(@"\bout of order", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Reordered();

    [GeneratedRegex(@"\bdifferen|\bchanged?\b|\bchanges\b|\bloosely", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Changed();

    [GeneratedRegex(@"diverge|original ending|mostly original|not canon|changed the story|different throughout|changed ending", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex DivergingNote();
}

using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Jellyfin.Plugin.NeverFin.Localization;

namespace Jellyfin.Plugin.NeverFin.Writing;

/// <summary>
/// The answer of an AI, once it has been checked. A number, a link or a title that is not among the facts is enough to
/// throw it away: the usual words are always ready.
/// </summary>
/// <param name="Brief">One line for a TV screen, with the names of the facts still in it; null when only that one cannot be used.</param>
/// <param name="Full">A few lines for a phone.</param>
public sealed partial record Answer(string? Brief, string Full)
{
    /// <summary>Two short texts, also with a lot of thinking before them, are much shorter.</summary>
    private const int MaxText = 100_000;

    private const string EndOfThoughts = "</think>";

    /// <summary>Stands for a fact while the rest of the text is looked at. Nobody can write it: it would be refused.</summary>
    private const char Fact = '\u0001';

    /// <summary>Keeps the parts of an emoji together. The other invisible characters can turn a text around.</summary>
    private const char Joiner = '\u200D';

    /// <summary>An emoji that is a number, and the only one that does not contain a digit.</summary>
    private const int Ten = 0x1F51F;

    private static readonly TimeSpan _patience = TimeSpan.FromSeconds(1);

    /// <summary>What has a word to stand next to.</summary>
    private static readonly string[] _numbers = ["chapter", "volume", "count"];

    /// <summary>
    /// Reads and checks an answer.
    /// </summary>
    /// <param name="text">What the AI wrote.</param>
    /// <param name="facts">What it was told.</param>
    /// <param name="localizer">Knows the words for numbers.</param>
    /// <returns>The answer, as far as it can be used, and what is wrong with it, in words that the AI understands too.</returns>
    public static (Answer? Answer, string? Fault) Read(string text, Facts facts, Localizer localizer)
    {
        ArgumentNullException.ThrowIfNull(text);
        ArgumentNullException.ThrowIfNull(facts);
        ArgumentNullException.ThrowIfNull(localizer);

        // Some models think aloud first, or wrap the answer in a code block. Nothing is looked for in a text without end.
        text = text.Length > MaxText ? string.Empty : text[(text.LastIndexOf(EndOfThoughts, StringComparison.Ordinal) is >= 0 and var end ? end + EndOfThoughts.Length : 0)..];
        var (from, to) = (text.IndexOf('{', StringComparison.Ordinal), text.LastIndexOf('}'));
        string brief, full;
        try
        {
            using var json = JsonDocument.Parse(to > from && from >= 0 ? text[from..(to + 1)] : string.Empty);
            brief = Spaces().Replace(json.RootElement.GetProperty("short").GetString() ?? string.Empty, " ").Trim();
            full = Lines(json.RootElement.GetProperty("full").GetString() ?? string.Empty);
        }
        catch (Exception e) when (e is JsonException or KeyNotFoundException or InvalidOperationException)
        {
            return (null, "it was not JSON with \"short\" and \"full\"");
        }

        if (FindFault(full, facts, localizer, Instructions.MaxFull) is { } fault)
        {
            return (null, $"in \"full\", {fault}");
        }

        return FindFault(brief, facts, localizer, Instructions.MaxShort) is { } other ? (new Answer(null, full), $"in \"short\", {other}") : (new Answer(brief, full), null);
    }

    private static string? FindFault(string text, Facts facts, Localizer localizer, int max)
    {
        if (facts.Fill(text).Length > max)
        {
            return "the text is too long";
        }

        if (!text.Contains($"{{{facts.Key}}}", StringComparison.Ordinal))
        {
            return $"{{{facts.Key}}} is missing";
        }

        if (Facts.Name().Matches(text).FirstOrDefault(m => !facts.Values.ContainsKey(m.Groups[1].Value)) is { } unknown)
        {
            return $"{unknown.Value} is not one of the names";
        }

        // A number in the right place of the wrong sentence is as false as a wrong number: "the last episode is 41".
        foreach (var kind in _numbers)
        {
            if (new Regex(localizer.Get(facts.Language, "ai.misplaced." + kind), RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, _patience).Match(text) is { Success: true } misplaced)
            {
                return $"{misplaced.Value} is not next to its word (rule 3)";
            }
        }

        if (text.Any(c => char.GetUnicodeCategory(c) is UnicodeCategory.Control or UnicodeCategory.PrivateUse or UnicodeCategory.Format && c is not ('\n' or Joiner)))
        {
            return "there are strange characters";
        }

        // A whole title is as good as its name. The longest ones first: one may be a part of another.
        var rest = Facts.Name().Replace(text, Fact.ToString());
        foreach (var title in facts.Values.Where(v => v.Value.Any(char.IsLetter)).Select(v => v.Value).OrderByDescending(v => v.Length))
        {
            rest = Regex.Replace(rest, @"(?<![\p{L}\p{N}])" + Regex.Escape(title) + @"(?![\p{L}\p{N}])", Fact.ToString(), RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, _patience);
        }

        foreach (var rune in rest.EnumerateRunes())
        {
            if (Rune.IsNumber(rune) || rune.Value == Ten)
            {
                return $"there is a number ({rune}): write only the names in curly brackets";
            }

            // Mathematical and circled letters, flags, invisible marks: they can write a word that nobody recognizes here.
            if (rune.Value is (>= 0x2460 and <= 0x24FF) or (>= 0x1F100 and <= 0x1F1FF) || (!rune.IsBmp && (Rune.IsLetter(rune) || Rune.GetUnicodeCategory(rune) is UnicodeCategory.Format or UnicodeCategory.PrivateUse)))
            {
                return "there are strange characters";
            }
        }

        if (new Regex(localizer.Get(facts.Language, "ai.numbers"), RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, _patience).Match(rest) is { Success: true } number)
        {
            return $"\"{number.Value}\" is a number: write only the names in curly brackets";
        }

        if (Forbidden().Match(rest) is { Success: true } mark)
        {
            return $"\"{mark.Value}\" is not plain text";
        }

        var usual = new Regex(localizer.Get(facts.Language, "ai.capitals"), RegexOptions.CultureInvariant, _patience);
        foreach (Match word in Word().Matches(rest))
        {
            if (word.Value.Any(c => char.GetUnicodeCategory(c) == UnicodeCategory.OtherLetter))
            {
                return $"\"{word.Value}\" is not one of the names";
            }

            // Inside a sentence, a capital letter is the sign of a title or of a person.
            var isName = StartsSentence(rest, word.Index) ? word.Value.Skip(1).Any(char.IsUpper) : word.Value.Any(char.IsUpper);
            if (isName && !usual.IsMatch(word.Value))
            {
                return $"\"{word.Value}\" is not one of the names";
            }
        }

        return null;
    }

    private static bool StartsSentence(string text, int index)
    {
        for (var i = index - 1; i >= 0; i--)
        {
            if (text[i] is '.' or '!' or '?' or '…' or ':' or '\n')
            {
                return true;
            }

            // Spaces, opening quotes and emoji do not tell.
            if (text[i] == Fact || char.IsLetter(text[i]) || text[i] is ',' or ';' or ')' or '-' or '–' or '—' or '\'' or '’')
            {
                return false;
            }
        }

        return true;
    }

    private static string Lines(string text) => string.Join('\n', text.Split('\n').Select(l => Spaces().Replace(l, " ").Trim()).Where(l => l.Length > 0));

    [GeneratedRegex(@"\s+")]
    private static partial Regex Spaces();

    [GeneratedRegex(@"[{}\[\]<>*_`#@\\|~^=]|//|www\.|[^\s.][.．。｡․][\p{M}\u200D]*\p{L}|[\p{L}\p{M}]\u200D|\u200D\p{L}")]
    private static partial Regex Forbidden();

    [GeneratedRegex(@"\p{L}[\p{L}\p{M}]*")]
    private static partial Regex Word();
}

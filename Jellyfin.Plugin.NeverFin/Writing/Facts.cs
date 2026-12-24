using System.Globalization;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Jellyfin.Plugin.NeverFin.Localization;
using Jellyfin.Plugin.NeverFin.Story;

namespace Jellyfin.Plugin.NeverFin.Writing;

/// <summary>
/// Everything an AI is told about a story, and nothing else: no user, no server, no history. Numbers and titles have a
/// name in curly brackets, which the AI writes in their place. It is not even told the numbers, so it cannot get one wrong.
/// </summary>
/// <param name="Language">The language of the reader.</param>
/// <param name="Key">The name of the fact that matters most: a text without it is useless.</param>
/// <param name="Content">The facts, as JSON.</param>
/// <param name="Values">What stands behind each name.</param>
public sealed partial record Facts(string Language, string Key, string Content, IReadOnlyDictionary<string, string> Values)
{
    private const int MaxBooks = 2;
    private const int MaxToWatch = 3;
    private const int MaxTitle = 120;

    /// <summary>What matters most, best first.</summary>
    private static readonly string[] _keys = ["chapter", "volume", "next"];

    private static readonly JsonSerializerOptions _json = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping, WriteIndented = true };

    /// <summary>
    /// Collects what is certain about a story.
    /// </summary>
    /// <param name="language">The language of the reader.</param>
    /// <param name="title">The title in the reader's library.</param>
    /// <param name="season">The season; null for a film.</param>
    /// <param name="story">What the reader may and wants to know.</param>
    /// <param name="localizer">The texts.</param>
    /// <returns>The facts; null when nothing certain is worth telling, so that only the usual words fit.</returns>
    public static Facts? From(string language, string title, int? season, AnimeStory story, Localizer localizer)
    {
        ArgumentNullException.ThrowIfNull(story);
        ArgumentNullException.ThrowIfNull(localizer);
        var (values, meanings) = (new Dictionary<string, string>(), new JsonObject());
        string? Name(string name, object? value)
        {
            if (Convert.ToString(value, CultureInfo.InvariantCulture) is not { Length: > 0 } text)
            {
                return null;
            }

            values[name] = value is string ? Short(text) : text;

            // What an AI does not know, it cannot get wrong. It only needs to know whether to write "chapter" or "chapters".
            meanings[$"{{{name}}}"] = value is string ? values[name] : text == "1" ? "the number one" : "a number";
            return $"{{{name}}}";
        }

        var finished = Object(("title", Name("title", title)), ("season", Name("season", season)), ("kind", season is null ? "film" : "season of a series"));

        // What is not certain, or already over, is said by the usual words under the text: an AI would make it sound sure.
        var read = new JsonArray();
        foreach (var (story1, i) in story.Books.Where(b => b is { End: { Certainty: Certainty.Confirmed, Diverges: false } and ({ NextChapter: not null } or { NextVolume: not null }), IsAllCovered: false } && !(b.IsInLastVolume && b.Left is null)).Take(MaxBooks).Select((b, i) => (b, i)))
        {
            var (_, book, end, length) = story1;
            var n = i == 0 ? string.Empty : "2";
            var left = story1.Left is > 0 and var count ? count : (int?)null;
            read.Add(Object(
                ("title", Name("book" + n, book.Title)),
                ("kind", book.IsNovel ? "light novel" : book.Type is "Manhwa" or "Manhua" ? book.Type.ToLowerInvariant() : "manga"),
                ("continue_from_chapter", Name("chapter" + n, end.NextChapter)),
                (end.NextChapter is null ? "continue_from_volume" : "which_is_in_volume", Name("volume" + n, end.NextVolume)),
                ("chapters_left", Name("left" + n, left)),
                ("chapters_in_all", left is null ? null : Name("total" + n, length.Chapters)),
                ("state", book.IsComplete ? "complete" : BookLength.IsOnHiatus(book.Status) ? "on hiatus" : book.Status.Contains("(Ongoing)", StringComparison.OrdinalIgnoreCase) ? "still going on" : null)));
        }

        var watch = new JsonArray();
        foreach (var (next, i) in story.Watch.OrderByDescending(w => w.InLibrary).Take(MaxToWatch).Select((w, i) => (w, i)))
        {
            // What cannot be watched yet says so by itself, whatever is written around it.
            var state = next.Anime.Status switch { "NOT_YET_RELEASED" => localizer.Get(language, "message.watch.announced"), "RELEASING" => localizer.Get(language, "message.watch.airing"), _ => null };
            watch.Add(Object(
                ("title", Name("next" + (i == 0 ? string.Empty : (i + 1).ToString(CultureInfo.InvariantCulture)), Short(next.Anime.DisplayTitle) + (state is null ? string.Empty : $" ({state})"))),
                ("what_it_is", next.Relation switch { "SEQUEL" => "sequel", "SIDE_STORY" => "side story", "SPIN_OFF" => "spin-off", "ALTERNATIVE" => "another version", "PARENT" => "main story", _ => "related work" }),
                ("kind", next.Anime.Format switch { "MOVIE" => "film", "OVA" => "OVA", "SPECIAL" => "special", "TV" or "TV_SHORT" or "ONA" => "series", _ => null }),
                ("state", next.Anime.Status switch { "NOT_YET_RELEASED" => "announced, not out yet", "RELEASING" => "on air now", "FINISHED" => "out", _ => null }),
                ("can_be_watched_here_now", next.InLibrary ? "yes" : "no")));
        }

        if (_keys.FirstOrDefault(values.ContainsKey) is not { } key)
        {
            return null;
        }

        var content = new JsonObject
        {
            ["finished"] = finished,
            ["continue_reading"] = read,
            ["watch_next"] = watch,
            ["must_be_in_both_texts"] = $"{{{key}}}",
            ["what_the_names_stand_for"] = meanings,
        };
        return new Facts(language, key, content.ToJsonString(_json), values);
    }

    /// <summary>
    /// Puts the values in place of their names, all at once: a title that looks like a name stays a title.
    /// </summary>
    /// <param name="text">The text of the AI.</param>
    /// <returns>The text to show.</returns>
    public string Fill(string text) => Name().Replace(text, m => Values.GetValueOrDefault(m.Groups[1].Value, m.Value));

    /// <summary>Finds the names in a text.</summary>
    /// <returns>The expression; the name is its first group.</returns>
    [GeneratedRegex(@"\{([a-z0-9]+)\}")]
    internal static partial Regex Name();

    private static string Short(string title)
    {
        title = string.Concat(title.Select(c => char.IsControl(c) ? ' ' : c)).Trim();
        return title.Length > MaxTitle ? title[..MaxTitle].TrimEnd() + "…" : title;
    }

    private static JsonObject Object(params (string Name, string? Value)[] fields)
        => new(fields.Where(f => f.Value is not null).Select(f => KeyValuePair.Create(f.Name, (JsonNode?)f.Value)));
}

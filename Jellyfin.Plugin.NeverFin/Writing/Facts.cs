using System.Globalization;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Jellyfin.Plugin.NeverFin.Channels;
using Jellyfin.Plugin.NeverFin.Localization;
using Jellyfin.Plugin.NeverFin.Story;

namespace Jellyfin.Plugin.NeverFin.Writing;

/// <summary>
/// Everything an AI is told about a story, and nothing else: no user, no server, no history. Numbers and titles have a
/// name in curly brackets, which the AI writes in their place. It is not even told the numbers, so it cannot get one wrong;
/// and there is one book and one thing to watch at most, so it cannot give one the number of the other.
/// </summary>
/// <param name="Language">The language of the reader.</param>
/// <param name="Key">The name of the fact that matters most: a text without it is useless.</param>
/// <param name="Content">The facts, as JSON.</param>
/// <param name="Values">What stands behind each name.</param>
public sealed partial record Facts(string Language, string Key, string Content, IReadOnlyDictionary<string, string> Values)
{
    private const int MaxTitle = 120;

    /// <summary>What matters most, best first.</summary>
    private static readonly string[] _keys = ["chapter", "volume", "next"];

    private static readonly JsonSerializerOptions _json = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping, WriteIndented = true };

    /// <summary>Gets a value indicating whether the most important fact is where to continue reading.</summary>
    public bool IsAboutBook => Key != "next";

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
        string Word(string name) => localizer.Get(language, "ai.fact." + name);
        string? Name(string name, object? value)
        {
            if (Convert.ToString(value, CultureInfo.InvariantCulture) is not { Length: > 0 } text)
            {
                return null;
            }

            values[name] = value is string ? Short(text) : text;

            // What an AI does not know, it cannot get wrong. It only needs to know whether to write "chapter" or "chapters".
            meanings[$"{{{name}}}"] = value is string ? values[name] : Word(text == "1" ? "one" : "number");
            return $"{{{name}}}";
        }

        var finished = Object(("title", Name("title", title)), ("kind", Word(season is null ? "film" : "season")));

        // What is not certain, or already over, is said by the usual words under the text: an AI would make it sound sure.
        JsonObject? read = null;
        if (story.Books.FirstOrDefault(b => b is { End: { IsExact: true } and ({ NextChapter: not null } or { NextVolume: not null }), IsAllCovered: false } && !(b.IsInLastVolume && b.Left is null)) is { } first)
        {
            var (_, book, end, _) = first;
            read = Object(
                ("title", Name("book", book.Title)),
                ("kind", Word(book.IsNovel ? "novel" : book.Type is "Manhwa" or "Manhua" ? book.Type.ToLowerInvariant() : "manga")),
                ("continue_from_chapter", Name("chapter", end.NextChapter)),
                (end.NextChapter is null ? "continue_from_volume" : "which_is_in_volume", Name("volume", end.NextVolume)),
                ("chapters_left", Name("left", first.Left is > 0 and var left ? left : null)),
                ("state", book.IsComplete ? Word("complete") : BookLength.IsOnHiatus(book.Status) ? Word("hiatus") : book.Status.Contains("(Ongoing)", StringComparison.OrdinalIgnoreCase) ? Word("ongoing") : null));
        }

        JsonObject? watch = null;
        if (story.Watch.OrderByDescending(w => w.InLibrary).FirstOrDefault() is { } next)
        {
            // What cannot be watched yet says so by itself, whatever is written around it.
            var state = next.Anime.Status switch { "NOT_YET_RELEASED" => localizer.Get(language, "message.watch.announced"), "RELEASING" => localizer.Get(language, "message.watch.airing"), _ => null };
            watch = Object(
                ("title", Name("next", state is null ? next.Anime.DisplayTitle : $"{Short(next.Anime.DisplayTitle, MaxTitle - state.Length - 3)} ({state})")),
                ("what_it_is", Word(next.Relation switch { "SEQUEL" => "sequel", "PREQUEL" => "prequel", "SIDE_STORY" => "side", "SPIN_OFF" => "spinoff", "ALTERNATIVE" => "version", "PARENT" => "main", _ => "related" })),
                ("kind", next.Anime.Format switch { "MOVIE" => Word("film"), "OVA" => Word("ova"), "SPECIAL" => Word("special"), "TV" or "TV_SHORT" or "ONA" => Word("series"), _ => null }),
                ("state", next.Anime.Status switch { "NOT_YET_RELEASED" => Word("announced"), "RELEASING" => Word("airing"), _ => null }),

                // Only the good news: told that something is missing, an AI spends half of its text on that.
                ("can_be_watched_here_now", next.InLibrary ? Word("yes") : null));
        }

        if (_keys.FirstOrDefault(values.ContainsKey) is not { } key)
        {
            return null;
        }

        var content = new JsonObject { ["finished"] = finished };
        if (read is not null)
        {
            content["continue_reading"] = read;
        }

        if (watch is not null)
        {
            content["watch_next"] = watch;
        }

        content["must_be_in_both_texts"] = $"{{{key}}}";
        content["what_the_names_stand_for"] = meanings;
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
    [GeneratedRegex(@"\{([a-z0-9_]+)\}")]
    internal static partial Regex Name();

    private static string Short(string title, int max = MaxTitle)
    {
        // Strangers write the titles: what nobody can see has no reason to be there.
        title = string.Concat(title.EnumerateRunes().Where(r => Rune.GetUnicodeCategory(r) != UnicodeCategory.Format).Select(r => Rune.IsControl(r) ? " " : r.ToString()));
        return TextFormat.Cut(title.Trim(), max);
    }

    private static JsonObject Object(params (string Name, string? Value)[] fields)
        => new(fields.Where(f => f.Value is not null).Select(f => KeyValuePair.Create(f.Name, (JsonNode?)f.Value)));
}

using Jellyfin.Plugin.NeverFin.Localization;
using Jellyfin.Plugin.NeverFin.Story;

namespace Jellyfin.Plugin.NeverFin.Messages;

/// <summary>
/// Turns a story into words. Every number and title comes from the story; what is missing is called missing.
/// </summary>
/// <param name="localizer">The texts.</param>
public sealed class MessageWriter(Localizer localizer)
{
    private const int MaxRelatedBooks = 3;
    private const int MaxToWatch = 5;

    private static readonly string[] _bookRelations = ["Sequel", "Spin-Off", "Side Story"];
    private static readonly string[] _formats = ["MOVIE", "OVA", "ONA", "SPECIAL", "TV", "TV_SHORT"];

    /// <summary>
    /// Writes a message.
    /// </summary>
    /// <param name="language">The language of the reader.</param>
    /// <param name="title">The title in the reader's library.</param>
    /// <param name="season">The season; null for a film.</param>
    /// <param name="story">What was found out.</param>
    /// <returns>The message.</returns>
    public Message Write(string language, string title, int? season, AnimeStory story)
    {
        var text = new Texts(localizer, language);
        var reading = new List<MessageLine>();
        foreach (var book in story.Books)
        {
            reading.AddRange(Read(text, book));
        }

        if (reading.Count == 0 && !story.IsFiltered)
        {
            reading.Add(new MessageLine(text[story.IsOriginal ? "read.original" : "read.unknown"]));
        }

        var watching = story.Watch.Take(MaxToWatch).Select(w => Watch(text, w)).ToList();
        if (watching.Count == 0 && !story.IsFiltered)
        {
            watching.Add(new MessageLine(text["watch.none"]));
        }

        return new Message(
            season is null ? text.Fill("title.film", ("title", title)) : text.Fill("title.season", ("title", title), ("season", season)),
            Brief(text, story),
            [.. new[] { new MessageSection(text["read.heading"], reading), new MessageSection(text["watch.heading"], watching) }.Where(s => s.Lines.Count > 0)],
            text.Fill("sources", ("sources", string.Join(", ", story.Books.Select(b => b.Book.Source).Append("AniList").Distinct()))));
    }

    private static IEnumerable<MessageLine> Read(Texts text, BookStory story)
    {
        var (book, end, length) = story;
        yield return new MessageLine(book.Title, book.Url, $" ({Type(text, story)})");

        var left = story.Left;
        yield return new MessageLine(end switch
        {
            { Certainty: Certainty.Missing } => text["read.missing"],
            { Diverges: true } => text.Fill("read.diverges", ("source", book.Source), ("text", end.Text)),
            { Certainty: Certainty.Unconfirmed } => text.Fill("read.unconfirmed", ("source", book.Source), ("text", end.Text)),
            _ when IsAllCovered(story) => text["read.done"],
            { NextChapter: { } chapter, NextVolume: { } volume } => text.Fill("read.chapter.volume", ("chapter", chapter), ("volume", volume)),
            { NextChapter: { } chapter } => text.Fill("read.chapter", ("chapter", chapter)),
            { NextVolume: { } volume } => text.Fill("read.volume", ("volume", volume)),
            _ => text.Fill("read.after", ("volume", end.Point?.Volume), ("chapter", end.Point?.Chapter)),
        });

        if (end is { Certainty: Certainty.Confirmed, Point.Note.Length: > 0 })
        {
            yield return new MessageLine(text.Fill("read.note", ("source", book.Source), ("note", end.Point.Note)));
        }

        var facts = new[]
        {
            length.Chapters is not { } total ? null
                : left is > 0 ? text.Fill((length.IsApproximate ? "read.leftof.about" : "read.leftof") + (left == 1 ? ".one" : ".many"), ("count", left), ("total", total))
                : text.Fill(length.IsApproximate ? "read.chapters.about" : "read.chapters", ("count", total)),
            length.Volumes is { } volumes ? text.Count("read.volumes", volumes) : null,
            book.IsComplete ? text["read.complete"] : BookLength.IsOnHiatus(book.Status) ? text["read.hiatus"] : book.Status.Contains("(Ongoing)", StringComparison.OrdinalIgnoreCase) ? text["read.ongoing"] : null,
        }.OfType<string>().ToList();
        if (facts.Count > 0)
        {
            var line = string.Join(", ", facts);
            yield return new MessageLine(char.ToUpperInvariant(line[0]) + line[1..]);
        }

        var related = book.Related
            .OrderBy(r => Array.IndexOf(_bookRelations, r.Relation))
            .Take(MaxRelatedBooks)
            .Select(r => $"{r.Title} ({text["book." + r.Relation]})")
            .ToList();
        if (related.Count > 0)
        {
            yield return new MessageLine(text.Fill("read.related", ("list", string.Join(", ", related))));
        }
    }

    private static MessageLine Watch(Texts text, WatchStory story)
    {
        var anime = story.Anime;
        var facts = new[]
        {
            text["watch." + story.Relation],
            _formats.Contains(anime.Format) ? text["watch.format." + anime.Format] : null,
            anime.StartDate?.Year?.ToString(System.Globalization.CultureInfo.InvariantCulture),
            anime.Status switch { "NOT_YET_RELEASED" => text["watch.announced"], "RELEASING" => text["watch.airing"], _ => null },
            story.InLibrary ? text["watch.library"] : null,
        };
        return new MessageLine(
            anime.DisplayTitle,
            Uri.TryCreate(anime.SiteUrl, UriKind.Absolute, out var link) ? link : null,
            $" ({string.Join(", ", facts.OfType<string>())})");
    }

    private static string Brief(Texts text, AnimeStory story)
    {
        // With a novel and a manga, the one that says more is the one worth a line.
        var book = story.Books.FirstOrDefault(b => b.End is { NextChapter: not null } or { NextVolume: not null }) ?? (story.Books is [var first, ..] ? first : null);
        if (book is not null && !IsAllCovered(book))
        {
            var type = ("type", (object?)Type(text, book));
            var line = book.End switch
            {
                { NextChapter: { } chapter } => text.Fill("short.chapter", type, ("chapter", chapter)),
                { NextVolume: { } volume } => text.Fill("short.volume", type, ("volume", volume)),
                _ => text.Fill("short.book", type, ("title", book.Book.Title)),
            };
            return book.Left is { } left and > 0 && !book.Length.IsApproximate ? $"{line} {text.Count("read.left", left)}." : line;
        }

        return story.Watch.FirstOrDefault(w => w.InLibrary) is { } next
            ? text.Fill("short.watch", ("title", next.Anime.DisplayTitle))
            : book is null ? string.Empty : text.Fill("short.done", ("type", Type(text, book)));
    }

    private static bool IsAllCovered(BookStory story)
        => story.Left == 0 || (story.Book.IsComplete && story.End is { NextChapter: null, NextVolume: { } next } && next > story.Length.Volumes);

    private static string Type(Texts text, BookStory story)
        => text["type." + (story.Book.IsNovel ? "novel" : story.Book.Type is "Manhwa" or "Manhua" ? story.Book.Type.ToLowerInvariant() : "manga")];

    private sealed class Texts(Localizer localizer, string language)
    {
        public string this[string key] => localizer.Get(language, "message." + key);

        public string Fill(string key, params (string Name, object? Value)[] values) => localizer.Get(language, "message." + key, values);

        public string Count(string key, int count) => Fill(key + (count == 1 ? ".one" : ".many"), ("count", count));
    }
}

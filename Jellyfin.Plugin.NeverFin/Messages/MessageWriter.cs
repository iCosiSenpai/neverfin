using Jellyfin.Plugin.NeverFin.Channels;
using Jellyfin.Plugin.NeverFin.Following;
using Jellyfin.Plugin.NeverFin.Localization;
using Jellyfin.Plugin.NeverFin.Sources;
using Jellyfin.Plugin.NeverFin.Storage;
using Jellyfin.Plugin.NeverFin.Story;
using Jellyfin.Plugin.NeverFin.Writing;

namespace Jellyfin.Plugin.NeverFin.Messages;

/// <summary>
/// Turns a story into words. Every number and title comes from the story; what is not known is left out, for something true that helps.
/// </summary>
/// <param name="localizer">The texts.</param>
public sealed class MessageWriter(Localizer localizer)
{
    private const int MaxToWatch = 6;
    private const int MaxSeasons = 3;
    private const int MaxToWatchInBrief = 2;
    private const int MaxButton = 40;

    private static readonly string[] _formats = ["MOVIE", "OVA", "ONA", "SPECIAL", "TV", "TV_SHORT"];

    /// <summary>
    /// Writes a message.
    /// </summary>
    /// <param name="language">The language of the reader.</param>
    /// <param name="title">The title in the reader's library.</param>
    /// <param name="season">The season; null for a film.</param>
    /// <param name="story">What was found out.</param>
    /// <param name="parts">What to write about; everything when it is left out.</param>
    /// <returns>The message.</returns>
    public Message Write(string language, string title, int? season, AnimeStory story, Parts? parts = null)
    {
        parts ??= new Parts();
        var text = new Texts(localizer, language);
        var reading = new List<MessageLine>();
        foreach (var book in parts.Read ? story.Books : [])
        {
            reading.AddRange(Read(text, book, parts.IsBrief, story.Books.Any(b => b.End.HasPoint)));
        }

        // Where it comes from, when that is not something to read. A message about books only cannot stay empty.
        var origin = story.IsOriginal ? "read.original"
            : story.Source is "VIDEO_GAME" or "GAME" ? "read.from.game"
            : story.Source is "VISUAL_NOVEL" ? "read.from.visual"
            : parts.Watch ? null : "read.none";
        if (parts.Read && reading.Count == 0 && !story.IsFiltered && origin is not null)
        {
            reading.Add(new MessageLine(text[origin]));
        }

        var watching = parts.Watch && story.Missing.Count > 0 ? new List<MessageLine> { Missing(text, story) } : [];
        if (parts.Watch)
        {
            watching.AddRange(Watch(text, story, parts.IsBrief));
        }

        if (parts.Watch && watching.Count == 0 && !story.IsFiltered)
        {
            watching.Add(new MessageLine(text[story.HasSeen ? "watch.seen" : "watch.none"]));
        }

        var doubt = story.Doubt is { } numbers ? new List<MessageLine> { new(text.Fill("doubt", ("last", numbers.InLibrary), ("count", numbers.Expected))) } : [];
        return new Message(
            season is null ? text.Fill("title.film", ("title", title)) : text.Fill(story.Doubt is null ? "title.season" : "title.maybe", ("title", title), ("season", season)),
            BriefWithDoubt(text, story, parts),
            [.. new[] { new MessageSection(string.Empty, doubt), new MessageSection(text["read.heading"], reading), new MessageSection(text["watch.heading"], watching) }.Where(s => s.Lines.Count > 0)],
            text.Fill("sources", ("sources", string.Join(", ", story.Books.Select(b => b.Book.Source).Append("AniList").Distinct()))));
    }

    /// <summary>
    /// Writes where to continue reading after a season, for people who may not have finished it.
    /// </summary>
    /// <param name="language">The language of the reader.</param>
    /// <param name="story">What was found out.</param>
    /// <returns>One line; null when there is no exact point.</returns>
    public string? WhereToContinue(string language, AnimeStory story)
    {
        ArgumentNullException.ThrowIfNull(story);
        var text = new Texts(localizer, language);
        return story.Doubt is not null ? null : story.Books.FirstOrDefault(b => !IsEnd(b) && b.End.IsExact && b.End is { NextChapter: not null } or { NextVolume: not null }) switch
        {
            null => null,
            { End.NextChapter: { } chapter } book => text.Fill("season.chapter", ("type", Type(text, book)), ("chapter", chapter)),
            var book => text.Fill("season.volume", ("type", Type(text, book)), ("volume", book.End.NextVolume)),
        };
    }

    /// <summary>
    /// Limits a story to what a message is about.
    /// </summary>
    /// <param name="story">What was found out.</param>
    /// <param name="parts">What to write about.</param>
    /// <returns>The story.</returns>
    public static AnimeStory Only(AnimeStory story, Parts parts)
    {
        ArgumentNullException.ThrowIfNull(story);
        ArgumentNullException.ThrowIfNull(parts);
        return story with { Books = parts.Read ? story.Books : [], Watch = parts.Watch ? story.Watch : [] };
    }

    /// <summary>
    /// Puts the text of an AI above the facts, which stay as they are, and says who wrote it.
    /// </summary>
    /// <param name="language">The language of the reader.</param>
    /// <param name="message">The message.</param>
    /// <param name="text">The text.</param>
    /// <returns>The message with the text.</returns>
    public Message Narrate(string language, Message message, Narration text)
    {
        ArgumentNullException.ThrowIfNull(message);
        ArgumentNullException.ThrowIfNull(text);
        return message with
        {
            Sections = [new MessageSection(string.Empty, [.. text.Full.Split('\n').Select(l => new MessageLine(l))]), .. message.Sections],
            Footer = $"{message.Footer}. {localizer.Get(language, "message.ai")}",
        };
    }

    /// <summary>
    /// Writes that the season goes on, but not in the library.
    /// </summary>
    /// <param name="language">The language of the reader.</param>
    /// <param name="title">The title in the reader's library.</param>
    /// <param name="season">The season.</param>
    /// <param name="story">What was found out.</param>
    /// <returns>The message.</returns>
    public Message WriteIncomplete(string language, string title, int? season, AnimeStory story)
    {
        ArgumentNullException.ThrowIfNull(story);
        var text = new Texts(localizer, language);
        var line = Missing(text, story);
        return new Message(
            text.Fill("title.incomplete", ("title", title), ("season", season)),
            line.Text,
            [new MessageSection(string.Empty, [new MessageLine(text["missing.intro"]), line])],
            text.Fill("sources", ("sources", "AniList")));
    }

    /// <summary>
    /// Writes what is new about a series.
    /// </summary>
    /// <param name="language">The language of the reader.</param>
    /// <param name="title">The title in the reader's library.</param>
    /// <param name="story">The works with something new.</param>
    /// <param name="news">What is new about each of them.</param>
    /// <returns>The message.</returns>
    public Message WriteNews(string language, string title, AnimeStory story, IReadOnlyDictionary<string, string> news)
    {
        ArgumentNullException.ThrowIfNull(story);
        ArgumentNullException.ThrowIfNull(news);
        var text = new Texts(localizer, language);
        var watching = story.Watch
            .Where(w => news.ContainsKey(News.Anime(w.Anime.Id)))
            .Select(w => WhatIsNew(text, language, Watch(text, w, false), news[News.Anime(w.Anime.Id)], w.Anime.StartDate, null))
            .ToList();
        var reading = story.Books
            .Where(b => news.ContainsKey(News.Book(b.AniListId)))
            .Select(b => WhatIsNew(text, language, new MessageLine(b.Book.Title, b.Book.Url, $" ({Type(text, b)})"), news[News.Book(b.AniListId)], null, b.Length.Volumes))
            .ToList();
        return new Message(
            text.Fill("title.news", ("title", title)),
            string.Empty,
            [.. new[] { new MessageSection(text["watch.heading"], watching), new MessageSection(text["read.heading"], reading) }.Where(s => s.Lines.Count > 0)],
            text.Fill("sources", ("sources", string.Join(", ", (reading.Count > 0 ? ["MangaUpdates"] : Array.Empty<string>()).Concat(watching.Count > 0 ? ["AniList"] : [])))));
    }

    /// <summary>
    /// Writes the buttons of a series.
    /// </summary>
    /// <param name="language">The language of the reader.</param>
    /// <param name="series">The series, with what the person chose.</param>
    /// <returns>One row of buttons.</returns>
    public IReadOnlyList<MessageButton> Buttons(string language, Series series)
    {
        ArgumentNullException.ThrowIfNull(series);
        return [.. new[] { Series.Follow, series.Books.Count > 0 ? Series.Read : null, Series.Skip }.OfType<string>()
            .Select(mark => new MessageButton(mark, series.UserId, series.Anime, localizer.Get(language, "page.series." + mark), series.Marks.Contains(mark), series.Season is { } season ? $"{series.Title} S{season}" : series.Title))];
    }

    /// <summary>
    /// Puts several messages together.
    /// </summary>
    /// <param name="language">The language of the reader.</param>
    /// <param name="messages">The messages, oldest first.</param>
    /// <returns>One message with all of them; the only one as it is.</returns>
    public Message Combine(string language, IReadOnlyList<Message> messages) => messages is [var only] ? only : new Message(
        new Texts(localizer, language).Fill("digest.title", ("count", messages.Count)),
        string.Join('\n', messages.Select(m => m.Brief.Length > 0 ? $"{m.Title}: {m.Brief}" : m.Title)),
        [
            .. messages.Select(m => new MessageSection(m.Title, [.. m.Sections.SelectMany(s => s.Lines).Where(l => !l.IsAction)])),

            // The page is the same for all of them.
            .. messages.SelectMany(m => m.Sections).Where(s => s.Lines.Any(l => l.IsAction)).Take(1),
        ],
        string.Join('\n', messages.Select(m => m.Footer).Where(f => f.Length > 0).Distinct()))
    {
        // The same messages together are the same message, also when it is tried again.
        Id = new Guid(System.Security.Cryptography.SHA256.HashData([.. messages.SelectMany(m => m.Id.ToByteArray())]).AsSpan(0, 16)),

        // One button for each story: more would be a wall of them.
        Buttons = [.. messages.Where(m => m.Buttons.Count > 0).Select(m => (IReadOnlyList<MessageButton>)[m.Buttons[0][0] with { Label = $"{m.Buttons[0][0].Label}: {TextFormat.Cut(m.Buttons[0][0].About, MaxButton)}" }])],
    };

    private static IEnumerable<MessageLine> Read(Texts text, BookStory story, bool isBrief, bool isPointKnown)
    {
        var (_, book, end, length) = story;
        yield return new MessageLine(book.Title, book.Url, $" ({Type(text, story)})");

        var left = story.Left;
        foreach (var line in Start(text, story, isPointKnown))
        {
            yield return new MessageLine(Capital(line));
        }

        if (!isBrief && end is { Certainty: Certainty.Confirmed, Point.Note.Length: > 0 } && Changes(text, ChapterText.ReadChanges(end.Point.Note)) is { Length: > 0 } changes)
        {
            yield return new MessageLine(changes);
        }

        var facts = new[]
        {
            length.Chapters is not { } total ? null
                : left is > 0 ? text.Fill("read.leftof" + (left == 1 ? ".one" : ".many"), ("count", left), ("total", total))
                : end.NextChapter is null ? text.Fill("read.chapters", ("count", total))
                : null, // the two numbers count different things
            length.Volumes is { } volumes ? text.Count("read.volumes", volumes) : null,
            book.IsComplete ? text["read.complete"] : BookLength.IsOnHiatus(book.Status) ? text["read.hiatus"] : book.Status.Contains("(Ongoing)", StringComparison.OrdinalIgnoreCase) ? text["read.ongoing"] : null,
        }.OfType<string>().Take(isBrief ? 1 : int.MaxValue).ToList();
        if (facts.Count > 0)
        {
            yield return new MessageLine(Capital(string.Join(", ", facts)));
        }

        var related = book.Related
            .Select(r => $"{r.Title} ({text["book." + r.Relation]})")
            .ToList();
        if (!isBrief && related.Count > 0)
        {
            yield return new MessageLine(text.Fill("read.related", ("list", string.Join(", ", related))));
        }
    }

    /// <summary>
    /// Says where to start reading. When the exact point is not known it says what is known instead, and never that something is missing.
    /// </summary>
    private static IEnumerable<string> Start(Texts text, BookStory story, bool isPointKnown)
    {
        var end = story.End;
        if (end.Diverges)
        {
            yield return text["read.diverges"];
        }
        else if (end.Certainty == Certainty.Confirmed || story.IsAllCovered)
        {
            if (IsEndWithMore(story))
            {
                yield return With(text, story);
                yield break;
            }

            yield return IsEnd(story) ? text[story.IsAllCovered ? "read.done" : "read.lastvolume"] : Point(text, end);
            if (end.Together is { } together)
            {
                yield return text.Fill("read.together", ("with", together));
            }
        }
        else if (!end.HasPoint)
        {
            // With a novel and its manga, only one of them may have a known point: the other is not a place to start again.
            if (!isPointKnown)
            {
                yield return text["read.start"];
            }
        }
        else
        {
            if (end.Safe is { } safe)
            {
                yield return text.Fill("read.safe", ("point", Point(text, safe.Chapter, safe.Volume)));
            }

            if (end.Later is { } later)
            {
                yield return Later(text, story, later);
            }
        }
    }

    private static string Later(Texts text, BookStory story, LaterEnd later)
    {
        var then = story with { End = later.End };
        return text.Fill(
            "read.later." + later.What.ToString().ToLowerInvariant(),
            ("number", later.Number),
            ("point", IsEnd(then) ? text[then.IsAllCovered ? "read.over" : "read.almostover"] : Point(text, later.End)));
    }

    /// <summary>What is left once the other half of a point that counts two things has been seen too.</summary>
    private static string With(Texts text, BookStory story)
        => text.Fill("read.later.with", ("with", story.End.Together), ("point", text[story.CoversAll ? "read.over" : "read.almostover"]));

    private static string Point(Texts text, SeasonEnd end) => end is { NextChapter: null, NextVolume: null }
        ? text.Fill("read.after", ("volume", end.Point?.Volume), ("chapter", end.Point?.Chapter))
        : Point(text, end.NextChapter, end.NextVolume);

    private static string Point(Texts text, int? chapter, int? volume)
        => text.Fill(chapter is null ? "read.volume" : volume is null ? "read.chapter" : "read.chapter.volume", ("chapter", chapter), ("volume", volume));

    /// <summary>Says how the anime treats its book, in the language of the reader: the source only says it in English.</summary>
    private static string Changes(Texts text, BookChanges changes)
    {
        var skipped = changes.Skipped?.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries) ?? [];
        return string.Join(". ", new[]
        {
            changes.Skipped is null ? null
                : skipped.Length == 0 ? text["read.skips"]
                : text.Fill(skipped is [var one] && !one.Contains('-', StringComparison.Ordinal) ? "read.skips.one" : "read.skips.many", ("list", string.Join(", ", skipped))),
            changes.IsShortened ? text["read.shortened"] : null,
            changes.IsReordered ? text["read.reordered"] : null,
            changes.IsChanged ? text["read.changed"] : null,
        }.OfType<string>());
    }

    private static string Capital(string line) => line.Length == 0 ? line : char.ToUpperInvariant(line[0]) + line[1..];

    /// <summary>
    /// Says which episodes the library does not have. AniList is named, because other sites may count in another way.
    /// </summary>
    private static MessageLine Missing(Texts text, AnimeStory story)
    {
        var numbers = new List<string>();
        for (var i = 0; i < story.Missing.Count; i++)
        {
            var first = story.Missing[i];
            while (i + 1 < story.Missing.Count && story.Missing[i + 1] == story.Missing[i] + 1)
            {
                i++;
            }

            numbers.Add(story.Missing[i] == first ? Number(first) : $"{Number(first)}-{Number(story.Missing[i])}");
        }

        return new MessageLine(text.Fill(
            story.Missing.Count == 1 ? "missing.one" : "missing.many",
            ("count", story.Episodes is { } all ? all.Last - all.First + 1 : null),
            ("list", string.Join(", ", numbers))));

        static string Number(int number) => number.ToString(System.Globalization.CultureInfo.InvariantCulture);
    }

    private static MessageLine WhatIsNew(Texts text, string language, MessageLine work, string what, AniListDate? date, int? volume)
        => work with { Rest = $"{work.Rest}: {(what == News.Dated && date is not null ? text.Fill("news.dated", ("date", Day(language, date))) : text.Fill("news." + what, ("volume", volume)))}" };

    /// <summary>
    /// Writes a date the way it is written in a language, without the day when it is not known.
    /// </summary>
    private static string Day(string language, AniListDate date)
        => new DateTime(date.Year ?? 1, date.Month ?? 1, date.Day ?? 1).ToString(date.Day is null ? "MMMM yyyy" : "d MMMM yyyy", System.Globalization.CultureInfo.GetCultureInfo(language));

    /// <summary>
    /// Says whether an anime is a film, a series or something else.
    /// </summary>
    /// <param name="anime">The anime.</param>
    /// <param name="text">Gives a text of the messages.</param>
    /// <returns>The words, or null when AniList does not say.</returns>
    internal static string? FormatOf(AniListMedia anime, Func<string, string> text) => _formats.Contains(anime.Format) ? text("watch.format." + anime.Format) : null;

    /// <summary>
    /// Writes what to watch. A long row of seasons must not hide the spin-offs, and what does not fit is counted.
    /// </summary>
    private static IEnumerable<MessageLine> Watch(Texts text, AnimeStory story, bool isBrief)
    {
        var max = isBrief ? MaxToWatchInBrief : MaxToWatch;
        var late = story.Watch.Where(w => w.Relation == "SEQUEL").Skip(MaxSeasons).ToHashSet();
        var chosen = story.Watch.OrderBy(late.Contains).Take(max).ToHashSet();
        foreach (var one in story.Watch.Where(chosen.Contains))
        {
            yield return Watch(text, one);
        }

        if (!isBrief && story.Watch.Count - chosen.Count is > 0 and var more)
        {
            yield return new MessageLine(text.Count("watch.more", more), AniList(story.AniListId), string.Empty);
        }
    }

    private static Uri AniList(int anime) => new("https://anilist.co/anime/" + anime.ToString(System.Globalization.CultureInfo.InvariantCulture));

    private static MessageLine Watch(Texts text, WatchStory story, bool isWhole = true)
    {
        var anime = story.Anime;
        var facts = string.Join(", ", new[]
        {
            story.Relation == WatchStory.Itself ? null : text["watch." + story.Relation],
            FormatOf(anime, k => text[k]),
            isWhole ? anime.StartDate?.Year?.ToString(System.Globalization.CultureInfo.InvariantCulture) : null,
            !isWhole ? null : anime.Status switch { "NOT_YET_RELEASED" => text["watch.announced"], "RELEASING" => text["watch.airing"], _ => null },
            isWhole && story.InLibrary ? text["watch.library"] : null,
        }.OfType<string>());
        return new MessageLine(
            anime.DisplayTitle,
            AniList(anime.Id),
            facts.Length > 0 ? $" ({facts})" : string.Empty);
    }

    /// <summary>The line often travels without its title, so the doubt has to be in it.</summary>
    private static string BriefWithDoubt(Texts text, AnimeStory story, Parts parts)
    {
        var line = Brief(text, Only(story, parts), parts.IsOver);
        return line.Length > 0 && story.Doubt is not null ? text.Fill("short.maybe", ("line", line)) : line;
    }

    private static string Brief(Texts text, AnimeStory story, bool isOver)
    {
        // With a novel and a manga, the one that says more is the one worth a line.
        var book = story.Books.FirstOrDefault(b => b.End.IsExact && b.End is { NextChapter: not null } or { NextVolume: not null })
            ?? story.Books.FirstOrDefault(b => b.End.Certainty == Certainty.Confirmed || b.End.Safe is not null)
            ?? (story.Books is [var first, ..] ? first : null);
        var isEnd = book is not null && IsEnd(book);
        if (book is not null && !isEnd)
        {
            var type = ("type", (object?)Type(text, book));
            var line = book.End switch
            {
                { IsExact: true, NextChapter: { } chapter } => text.Fill("short.chapter", type, ("chapter", chapter)),
                { IsExact: true, NextVolume: { } volume } => text.Fill("short.volume", type, ("volume", volume)),
                { Safe: { } safe } => text.Fill("short.safe", type, ("point", Point(text, safe.Chapter, safe.Volume))),
                { Together: not null } when IsEndWithMore(book) => With(text, book) + ".",
                { Later: { } later } when IsEnd(book with { End = later.End }) => Later(text, book, later) + ".",
                _ => text.Fill("short.book", type, ("title", book.Book.Title)),
            };
            return book.End.IsExact && book.Left is { } left and > 0 ? $"{line} {text.Count("read.left", left)}." : line;
        }

        return story.Watch.FirstOrDefault(w => w.InLibrary) is { } next
            ? text.Fill("short.watch", ("title", next.Anime.DisplayTitle))
            : book is null || !isOver ? string.Empty : text.Fill(book.IsAllCovered ? "short.done" : "short.lastvolume", ("type", Type(text, book)));
    }

    /// <summary>The anime tells the book to the end, as far as anybody can tell.</summary>
    private static bool IsEnd(BookStory book) => book.IsAllCovered || (book.End.Together is null && book.IsInLastVolume && book.Left is null);

    /// <summary>The book ends where the anime does, but only for whoever has also seen what is counted together with the season.</summary>
    private static bool IsEndWithMore(BookStory book) => book.End.Together is not null && (book.CoversAll || (book.IsInLastVolume && book.Left is null));

    private static string Type(Texts text, BookStory story)
        => text["type." + (story.Book.IsNovel ? "novel" : story.Book.Type is "Manhwa" or "Manhua" ? story.Book.Type.ToLowerInvariant() : "manga")];

    /// <summary>What a message is about.</summary>
    /// <param name="Read">What to read.</param>
    /// <param name="Watch">What to watch.</param>
    /// <param name="IsBrief">Only what matters most.</param>
    /// <param name="IsOver">A line for the screen may also say that nothing is left.</param>
    public sealed record Parts(bool Read = true, bool Watch = true, bool IsBrief = false, bool IsOver = true);

    private sealed class Texts(Localizer localizer, string language)
    {
        public string this[string key] => localizer.Get(language, "message." + key);

        public string Fill(string key, params (string Name, object? Value)[] values) => localizer.Get(language, "message." + key, values);

        public string Count(string key, int count) => Fill(key + (count == 1 ? ".one" : ".many"), ("count", count));
    }
}

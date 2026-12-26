namespace Jellyfin.Plugin.NeverFin.Story;

/// <summary>
/// Reads where a season ends from the texts of MangaUpdates, which people write by hand and count in their own way.
/// </summary>
/// <param name="starts">Where the seasons start.</param>
/// <param name="ends">Where they end.</param>
/// <param name="text">The second text, whole.</param>
/// <param name="place">The season.</param>
/// <param name="isNovel">In novels chapter numbers restart with every volume.</param>
/// <param name="book">The book on AniList.</param>
internal sealed class SeasonEndFinder(IReadOnlyList<ChapterPoint> starts, IReadOnlyList<ChapterPoint> ends, string text, SeasonPlace place, bool isNovel, int? book)
{
    private readonly List<Numbered> _starts = Labelled(starts, place);
    private readonly List<Numbered> _ends = Labelled(ends, place);

    /// <summary>
    /// Finds the end.
    /// </summary>
    /// <returns>The end of the season, or what else can be said for sure.</returns>
    public SeasonEnd Find()
    {
        var isEmpty = ends.All(p => p.Volume is null && p.Chapter is null && p.Note.Length < 4);
        var count = Count();
        if (!isEmpty && Alone() is { } alone)
        {
            if (ChapterText.Diverges(alone.Note))
            {
                return new SeasonEnd(Certainty.Unconfirmed, text, Diverges: true);
            }

            if (alone.Label.Length == 0)
            {
                // One text without a label speaks of the whole anime.
                return place.FinishedEntries == 1
                    ? State(alone) ?? Unknown(count)
                    : Unknown(count) with { Later = Whole(alone) };
            }
        }

        var match = ByName(ends) ?? (count is { } known ? Exact(known) : null);
        if (match is { Point: var point, Together: var together })
        {
            // Whoever has just seen the other half of the label has seen all of it.
            together = together is not null && IsAbout(together) ? null : together;
            return ChapterText.Diverges(point.Note)
                ? new SeasonEnd(Certainty.Unconfirmed, text, Diverges: true)
                : State(point) is { } stated ? stated with { Together = together } : Unknown(count);
        }

        return isEmpty && _starts.Count == 0 ? new SeasonEnd(Certainty.Missing, string.Empty)
            : (count is { } c ? BeforeNext(c) : null) ?? (Remake() is { } remake ? Unknown(count) with { Later = Whole(remake) } : Unknown(count));
    }

    /// <summary>Where the whole anime arrives. Whoever has just finished its last season has seen all of it, or almost.</summary>
    private LaterEnd? Whole(ChapterPoint point)
    {
        var isLast = place.Film is { } film ? film == place.Films : place.Index >= 0 && place.Index == place.Line.Count - 1;
        return State(point) is { } end ? new LaterEnd(isLast ? After.Whole : After.Everything, null, end) : null;
    }

    /// <summary>The point of a version of the story called by the year it began: the text follows it to where it has arrived.</summary>
    private ChapterPoint? Remake() => ends.Where(p => ChapterText.ReadYear(p.Label) is { } year && place.Line.Any(s => s.Year == year)).ToList() is [var one]
        && place.Line.Take(place.Index + 1).Any(s => s.Year == ChapterText.ReadYear(one.Label)) && !ChapterText.Diverges(one.Note) ? one : null;

    /// <summary>The only point, with what is a remark and not the name of something put among the notes.</summary>
    private ChapterPoint? Alone()
    {
        if (ends is not [var only])
        {
            return null;
        }

        if (only.Label.StartsWith("Including ", StringComparison.OrdinalIgnoreCase))
        {
            return only with { Label = string.Empty };
        }

        var isRemark = only.Label.Length > 0 && ChapterText.ReadSeason(only.Label) is null && (!ChapterText.IsName(only.Label) || ChapterText.Diverges(only.Label));
        return isRemark ? only with { Label = string.Empty, Note = $"{only.Label}. {only.Note}".TrimEnd(' ', '.') } : only;
    }

    /// <summary>
    /// Finds which number MangaUpdates gives to the season. The number of TheTVDB is the same only when that is proven:
    /// the title says it, or both count as many seasons, or the seasons in order of release are as many as the labels.
    /// </summary>
    private Counted? Count()
    {
        var known = _ends.Where(p => !p.Label.IsImplied).Select(p => p.Label.Season).ToHashSet();
        if (known.Count == 0)
        {
            known = [.. _ends.Concat(_starts).Select(p => p.Label.Season)];
        }

        // One that is not written does not change the numbers of the others, as long as both arrive at the same one.
        bool IsSame(HashSet<int> seasons) => seasons.Count > 0 && seasons.IsSubsetOf(place.FinishedSeasons) && seasons.Max() == place.FinishedSeasons.Max();
        var isSame = IsSame(known) || IsSame([.. known, .. _starts.Select(p => p.Label.Season)]);
        if (place.Number is { } number)
        {
            // MangaUpdates counting more seasons than exist means it counts differently.
            var countsMore = known.Count > 0 && known.Max() > place.FinishedSeasons.DefaultIfEmpty(0).Max();
            if (place.NumberFromTitle || isSame || (number == 1 && !(countsMore && place.LastFinishedPart > 1)))
            {
                return new Counted(number, place.Part, place.LastFinishedPart, place.Parts, isSame || place.NumberFromTitle, isSame);
            }
        }

        return InOrder(known) ?? Earliest(known);
    }

    /// <summary>
    /// Counts the seasons of this book in order of release. TheTVDB has the Mugen Train arc of Demon Slayer as a season of its own,
    /// and the numbers of Tokyo Ghoul:re go on from the series before it: MangaUpdates does neither.
    /// </summary>
    private Counted? InOrder(HashSet<int> known)
    {
        if (place.Index < 0 || known.Count == 0 || !known.SetEquals(Enumerable.Range(1, known.Count)) || _ends.Exists(p => p.Label.Part is not null || p.Label.IsImplied))
        {
            return null;
        }

        var isOfThisBook = book is { } id && place.Line.Any(s => s.Books.Contains(id));
        if (isOfThisBook && place.Line.Any(s => !s.IsRetold && s.Books.Count == 0))
        {
            return null; // AniList does not say what one of them comes from: it may be one of those to count
        }

        var line = place.Line.Select((s, i) => (Season: s, Index: i)).Where(s => !s.Season.IsRetold && (!isOfThisBook || s.Season.Books.Contains(book!.Value))).ToList();
        var mine = line.FindIndex(s => s.Index == place.Index);
        if (mine < 0)
        {
            return null;
        }

        var seasons = line.Select(s => s.Season.Number).Distinct().ToList();
        if (seasons.Count == known.Count)
        {
            var parts = line.Where(s => s.Season.Number == line[mine].Season.Number).ToList();
            return new Counted(seasons.IndexOf(line[mine].Season.Number) + 1, parts.FindIndex(s => s.Index == place.Index) + 1, parts.Count, parts.Count, true, true);
        }

        return line.Count == known.Count ? new Counted(mine + 1, 1, 1, 1, true, true) : null;
    }

    /// <summary>
    /// The lowest number the season can have there, when TheTVDB counts more seasons of the same book: enough to know where it
    /// does not begin yet.
    /// </summary>
    private Counted? Earliest(HashSet<int> known)
        => place.Number is { } number && known.Count > 0 && place.FinishedSeasons.Count > known.Count
            && (book is null || place.Line is [{ Books: var first }, ..] && (first.Count == 0 || first.Contains(book.Value)))
            && number - (place.FinishedSeasons.Count - known.Count) is > 0 and var lowest
            ? new Counted(lowest, 1, 1, 1, false, false)
            : null;

    private (ChapterPoint Point, string? Together)? Exact(Counted count)
    {
        if (!count.IsCertain && !(count.Number == 1 && place.Number == 1))
        {
            return null;
        }

        var matches = _ends.Where(p => p.Label.Season == count.Number && IsWhole(p.Label, count)).ToList();
        var exact = matches.Where(p => p.Label.Part == count.Part).ToList();
        if (exact.Count == 1)
        {
            return (exact[0].Point, exact[0].Label.Together);
        }

        // "S3" alone covers what has aired of season 3, so it fits its last finished part only. The other way round,
        // "S3P2" is the end of a season that AniList does not divide, when everything else is counted in the same way.
        return matches switch
        {
            [{ Label.Part: null } whole] when count.Part == count.LastPart => (whole.Point, whole.Label.Together),
            [{ Label.Part: > 1 } last] when count is { IsSame: true, Parts: 1 } => (last.Point, last.Label.Together),
            _ => null,
        };
    }

    /// <summary>Whether the label is about the whole season and not only about its first episodes.</summary>
    private bool IsWhole(SeasonLabel label, Counted count) => label.Episode is null || (label.Episode == place.Episodes && count.Part == 1);

    /// <summary>
    /// Looks for a label that names this very anime: "Movie", "Brotherhood", "Infinity Castle Movie 1", "2003 EP 34".
    /// </summary>
    private (ChapterPoint Point, string? Together)? ByName(IReadOnlyList<ChapterPoint> points)
    {
        var named = points.Where(p => p.Label.Length > 0 && IsAbout(p.Label)).ToList();
        return named is [var one] ? (one, null) : null;
    }

    private bool IsAbout(string label)
    {
        if (ChapterText.ReadYear(label) is { } year)
        {
            // A remake is called by its year also when it has gone on since then, unless what came later has a year of its own there.
            return year == place.Year && (place.Index < 0 || place.Index == place.Line.Count - 1
                || ends.Any(p => ChapterText.ReadYear(p.Label) is { } later && later > year && place.Line.Any(s => s.Year == later)));
        }

        var name = label;
        if (ChapterText.ReadFilm(label) is { } film)
        {
            if (film.Name.Length == 0)
            {
                return place.Film is { } mine && (film.Number is { } number ? number == mine : place.Films == 1);
            }

            if (place.Film is null)
            {
                return false;
            }

            name = film.Name;
        }

        return place.Titles.Contains(name, StringComparer.OrdinalIgnoreCase)
            || (name.Length > 3 && ChapterText.ReadSeason(name) is null && place.Titles.Any(t => Has(t, name)) && !place.OtherTitles.Any(t => Has(t, name)));

        static bool Has(string title, string name) => $" {Plain(title)} ".Contains($" {Plain(name)} ", StringComparison.Ordinal);
        static string Plain(string title) => string.Join(' ', string.Concat(title.Select(c => char.IsLetterOrDigit(c) ? char.ToLowerInvariant(c) : ' ')).Split(' ', StringSplitOptions.RemoveEmptyEntries));
    }

    /// <summary>
    /// Where the next season starts, when nothing says where this one ends: the story goes on from there.
    /// </summary>
    private SeasonEnd? BeforeNext(Counted count)
    {
        if (!(count.IsCertain || (count.Number == 1 && place.Number == 1)) || count.Part != count.LastPart || count.LastPart != count.Parts)
        {
            return null;
        }

        var mine = _starts.FindIndex(p => p.Label.Season == count.Number);
        var from = mine < 0 ? -1 : _starts[mine].Index;
        if (from < 0 || from + 1 >= starts.Count || Position(starts[from]) is not { } here || Position(starts[from + 1]) is not { } next || !IsFurther(next, here))
        {
            return null;
        }

        var label = starts[from + 1].Label;
        return ChapterText.ReadSeason(label)?.Season == count.Number + 1 || ChapterText.ReadFilm(label) is not null
            ? new SeasonEnd(Certainty.Confirmed, text, null, next.Chapter, next.Volume)
            : null;
    }

    /// <summary>What can be said when the end is not known.</summary>
    private SeasonEnd Unknown(Counted? count) => new(text.Length == 0 ? Certainty.Missing : Certainty.Unconfirmed, text) { Safe = Safe(count), Later = Later(count) };

    /// <summary>The furthest point that comes before the end of the season for sure.</summary>
    private ReadingPoint? Safe(Counted? count)
    {
        var points = new List<ReadingPoint?>();
        if (ByName(starts) is { Point: var named })
        {
            points.Add(Position(named));
        }

        if (count is { } mine)
        {
            points.AddRange(_starts.Where(p => p.Label.Season == mine.Number && (p.Label.Part ?? 1) <= mine.Part && p.Label.Episode is null).Select(p => Position(p.Point)));
            points.AddRange(_ends.Where(p => p.Label.Together is null && !ChapterText.Diverges(p.Point.Note) && (p.Label.Season < mine.Number
                    || (p.Label.Season == mine.Number && (p.Label.Part < mine.Part || (p.Label.Episode < place.Episodes && mine.Part == 1) || (p.Label.Part is null && p.Label.Episode <= place.EpisodesBefore)))))
                .Select(p => Next(p.Point)));
        }

        // The beginning of the book is not worth a line of its own.
        return points.OfType<ReadingPoint>().Where(p => p.Chapter > 1 || p.Volume > 1).Aggregate((ReadingPoint?)null, (best, p) => best is null || IsFurther(p, best) ? p : best);
    }

    private LaterEnd? Later(Counted? count)
    {
        LaterEnd? At(After what, int? number, ChapterPoint point) => !ChapterText.Diverges(point.Note) && State(point) is { } end ? new LaterEnd(what, number, end) : null;
        if (count is { IsCertain: true } mine
            && _ends.Where(p => p.Label.Season == mine.Number && p.Label is { Episode: null, Together: null } && (p.Label.Part ?? mine.LastPart) > mine.Part).MinBy(p => p.Label.Part ?? mine.LastPart) is { } after)
        {
            return At(After.Part, after.Label.Part ?? mine.LastPart, after.Point);
        }

        if (place.Film is null && ends is [var only] && place.Films == 1 && ChapterText.ReadFilm(only.Label) is { Name.Length: 0 })
        {
            return At(After.Film, null, only);
        }

        // A later season is a point too, when both count up to the same number: some that come before may just not be written.
        var seasons = _ends.Select(p => p.Label.Season).ToHashSet();
        var isLast = seasons.Count > 0 && (place.FinishedSeasons.Count == 0 ? place.Film is not null : seasons.IsSubsetOf(place.FinishedSeasons) && seasons.Max() == place.FinishedSeasons.Max());
        var next = !isLast ? null
            : place.Film is not null ? _ends.MaxBy(p => (p.Label.Season, p.Label.Part ?? 0))
            : place.Number is { } number ? _ends.Where(p => p.Label.Season > number).MinBy(p => (p.Label.Season, -(p.Label.Part ?? 0))) : null;
        return next is { Label: { Episode: null, Together: null, IsImplied: false } } ? At(After.Season, next.Label.Season, next.Point) : null;
    }

    /// <summary>States a point as the end of something; null when the numbers mean nothing.</summary>
    private SeasonEnd? State(ChapterPoint point)
    {
        // A chapter alone means nothing where numbers restart with every volume.
        if (point.Restarts || (point.Chapter is null && point.Volume is null) || (isNovel && point.Volume is null))
        {
            return null;
        }

        if (point.Chapter is null || isNovel)
        {
            return new SeasonEnd(Certainty.Confirmed, text, point, NextVolume: point.Chapter is null ? point.Volume + (point.IsPartial ? 0 : 1) : null);
        }

        var next = Next(point)!;
        return new SeasonEnd(Certainty.Confirmed, text, point, next.Chapter, next.Volume);
    }

    /// <summary>The place where a season starts, as it is written.</summary>
    private ReadingPoint? Position(ChapterPoint point)
        => point.Restarts || (isNovel ? point.Volume is null : point.Chapter is null) ? null : new ReadingPoint(isNovel ? null : (int)decimal.Floor(point.Chapter!.Value), point.Volume);

    /// <summary>The place that comes after the end of a season.</summary>
    private ReadingPoint? Next(ChapterPoint point)
    {
        if (Position(point) is null)
        {
            return null;
        }

        if (isNovel)
        {
            return new ReadingPoint(null, point.Volume + (point.Chapter is null && !point.IsPartial ? 1 : 0));
        }

        // Inside a chapter, or half a chapter: it goes on from there.
        var next = (int)decimal.Floor(point.Chapter!.Value) + (point.IsPartial ? 0 : 1);
        return new ReadingPoint(next, starts.FirstOrDefault(p => p.Chapter == next)?.Volume ?? (point.IsPartial ? point.Volume : null));
    }

    private static bool IsFurther(ReadingPoint a, ReadingPoint b) => a.Chapter is { } x && b.Chapter is { } y ? x > y : a.Volume > b.Volume;

    private static List<Numbered> Labelled(IReadOnlyList<ChapterPoint> points, SeasonPlace place)
        => [.. points
            .Select((p, i) => (Point: p, Index: i, Label: ChapterText.ReadSeason(p.Label)))
            .Where(p => p.Label is not null && !(p.Label.IsImplied && place.FinishedSeasons.Count > 1))
            .Select(p => new Numbered(p.Point, p.Label!, p.Index))];

    private sealed record Numbered(ChapterPoint Point, SeasonLabel Label, int Index);

    /// <summary>
    /// The season as MangaUpdates counts it.
    /// </summary>
    /// <param name="Number">Its number.</param>
    /// <param name="Part">The part.</param>
    /// <param name="LastPart">The last part that finished airing.</param>
    /// <param name="Parts">How many there are, those still to come included.</param>
    /// <param name="IsCertain">The number is proven; otherwise it is only the lowest one possible.</param>
    /// <param name="IsSame">All the seasons are counted in the same way.</param>
    private sealed record Counted(int Number, int Part, int LastPart, int Parts, bool IsCertain, bool IsSame);
}

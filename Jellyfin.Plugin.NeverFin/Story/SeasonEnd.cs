namespace Jellyfin.Plugin.NeverFin.Story;

/// <summary>How much a piece of information can be trusted.</summary>
public enum Certainty
{
    /// <summary>There is no information.</summary>
    Missing,

    /// <summary>There is a text, but it is not certain that it is about this season: show it as it is.</summary>
    Unconfirmed,

    /// <summary>It can be stated.</summary>
    Confirmed,
}

/// <summary>
/// Where a season sits inside its franchise, as far as chapter labels are concerned.
/// </summary>
/// <param name="Number">The season number; null for a film, or when the sources disagree on it.</param>
/// <param name="NumberFromTitle">The anime's own title states the number ("Season 2").</param>
/// <param name="Part">The part of the season, from 1.</param>
/// <param name="LastFinishedPart">The last part that finished airing.</param>
/// <param name="FinishedSeasons">The numbers of all the seasons that finished airing.</param>
/// <param name="FinishedEntries">How many anime of the franchise finished airing, seasons, parts and films included.</param>
public record SeasonPlace(int? Number, bool NumberFromTitle, int Part, int LastFinishedPart, IReadOnlySet<int> FinishedSeasons, int FinishedEntries);

/// <summary>
/// Where the anime stops in the book.
/// </summary>
/// <param name="Certainty">Whether <paramref name="Point"/> can be stated.</param>
/// <param name="Text">MangaUpdates' own text, whole.</param>
/// <param name="Point">The point where this season ends; only when confirmed.</param>
/// <param name="NextChapter">The chapter to continue from; only when confirmed.</param>
/// <param name="NextVolume">Its volume, when MangaUpdates says it; without a chapter, the volume to continue from.</param>
/// <param name="Diverges">The anime leaves the story of the book, so there is no exact point to continue from.</param>
public record SeasonEnd(Certainty Certainty, string Text, ChapterPoint? Point = null, int? NextChapter = null, int? NextVolume = null, bool Diverges = false)
{
    /// <summary>
    /// Finds where a season ends. A chapter is stated only when the label names this very season and
    /// the way of counting seasons is proven to be the same; see the tests for why "S3" is not
    /// always season 3.
    /// </summary>
    /// <param name="start">MangaUpdates' text about where the anime starts.</param>
    /// <param name="end">MangaUpdates' text about where the anime ends.</param>
    /// <param name="place">The season.</param>
    /// <param name="isNovel">In novels chapter numbers restart with every volume.</param>
    /// <returns>The end of the season.</returns>
    public static SeasonEnd Find(string? start, string? end, SeasonPlace place, bool isNovel = false)
    {
        var points = ChapterText.Parse(end);
        if (points.Count == 0 || points.All(p => p.Volume is null && p.Chapter is null && p.Note.Length < 4))
        {
            return new SeasonEnd(Certainty.Missing, string.Empty);
        }

        var text = end!.Trim();
        var point = Choose(points, place);
        if (point is null)
        {
            // Without a match, "the anime diverges" can only be said when the text is about one thing.
            return new SeasonEnd(Certainty.Unconfirmed, text, Diverges: points.Count == 1 && ChapterText.Diverges(points[0].Note));
        }

        if (ChapterText.Diverges(point.Note))
        {
            return new SeasonEnd(Certainty.Unconfirmed, text, Diverges: true);
        }

        if (point.Restarts || (point.Chapter is null && point.Volume is null))
        {
            return new SeasonEnd(Certainty.Unconfirmed, text);
        }

        if (isNovel && point.Volume is null)
        {
            // A chapter alone means nothing where numbers restart with every volume.
            return new SeasonEnd(Certainty.Unconfirmed, text);
        }

        if (point.Chapter is null || isNovel)
        {
            return new SeasonEnd(Certainty.Confirmed, text, point, NextVolume: point.Chapter is null && !point.IsPartial ? point.Volume + 1 : null);
        }

        int? next = point.Chapter is { } chapter ? (int)decimal.Floor(chapter) + (point.IsPartial ? 0 : 1) : null;
        var volume = ChapterText.Parse(start).FirstOrDefault(p => next is not null && p.Chapter == next)?.Volume;
        return new SeasonEnd(Certainty.Confirmed, text, point, next, volume ?? (point.IsPartial ? point.Volume : null));
    }

    /// <summary>
    /// Takes the end of a season from the admin, who read it.
    /// </summary>
    /// <param name="chapter">The last chapter the anime covers.</param>
    /// <param name="volume">The last volume the anime covers.</param>
    /// <param name="isNovel">In novels chapter numbers restart with every volume.</param>
    /// <returns>The end of the season.</returns>
    public static SeasonEnd Said(int? chapter, int? volume, bool isNovel)
        => new(
            Certainty.Confirmed,
            string.Empty,
            new ChapterPoint(volume, chapter, false, false, string.Empty, string.Empty),
            isNovel ? null : chapter + 1,
            chapter is null ? volume + 1 : null);

    private static ChapterPoint? Choose(IReadOnlyList<ChapterPoint> points, SeasonPlace place)
    {
        if (points is [{ Label.Length: 0 } only])
        {
            // One text without a label speaks of the whole anime: fine when there is only one.
            return place.FinishedEntries == 1 ? only : null;
        }

        if (place.Number is not { } number)
        {
            return null;
        }

        var labelled = points
            .Select(p => (Point: p, Label: ChapterText.ReadSeason(p.Label)))
            .Where(p => p.Label is not null)
            .Select(p => (p.Point, Label: p.Label!.Value))
            .ToList();
        var known = labelled.Select(p => p.Label.Season).ToHashSet();

        // MangaUpdates counting more seasons than exist means it counts differently.
        var sameCount = known.SetEquals(place.FinishedSeasons);
        var countsMore = known.Count > 0 && known.Max() > place.FinishedSeasons.DefaultIfEmpty(0).Max();
        var proven = place.NumberFromTitle || sameCount || (number == 1 && !(countsMore && place.LastFinishedPart > 1));
        if (!proven)
        {
            return null;
        }

        var matches = labelled.Where(p => p.Label.Season == number && !p.Label.Mixed).ToList();
        var exact = matches.Where(p => p.Label.Part == place.Part).ToList();
        if (exact.Count == 1)
        {
            return exact[0].Point;
        }

        // "S3" alone covers what has aired of season 3, so it fits its last finished part only.
        return matches is [{ Label.Part: null } whole] && place.Part == place.LastFinishedPart ? whole.Point : null;
    }
}

using Jellyfin.Plugin.NeverFin.Sources;
using Jellyfin.Plugin.NeverFin.Storage;

namespace Jellyfin.Plugin.NeverFin.Story;

/// <summary>What came out of looking for a story.</summary>
public enum Outcome
{
    /// <summary>It is not in the anime lists.</summary>
    NotAnime,

    /// <summary>It is an anime, but not clear which season.</summary>
    Unclear,

    /// <summary>The season is not over: the person is only up to date.</summary>
    NotOver,

    /// <summary>The last episode is there, but AniList does not say yet that the season is over.</summary>
    JustAired,

    /// <summary>It is for adults only.</summary>
    Adult,

    /// <summary>There is something to say.</summary>
    Found,
}

/// <summary>
/// Follows the IDs from a finished season to the book it comes from. It never searches by title.
/// </summary>
/// <param name="sources">The data sources.</param>
public sealed class StoryResolver(AnimeSources sources)
{
    private static readonly string[] _worthWatching = ["SEQUEL", "SIDE_STORY", "SPIN_OFF", "ALTERNATIVE", "PARENT", "OTHER"];

    /// <summary>
    /// Finds out how the story continues.
    /// </summary>
    /// <param name="item">What was finished.</param>
    /// <param name="correction">What the admin says about it.</param>
    /// <param name="cancellationToken">Stops the search.</param>
    /// <returns>The outcome, and the story when there is one.</returns>
    /// <exception cref="SourceException">A source did not answer: try again later.</exception>
    public async Task<(Outcome Outcome, AnimeStory? Story)> ResolveAsync(FinishedItem item, Correction? correction, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(item);
        if (correction?.Anime is { } anime)
        {
            item = item with { SeasonAniList = item.Season is null ? null : anime, SeriesAniList = item.Season is null ? anime : item.SeriesAniList };
        }

        var ids = await sources.GetIdsAsync(cancellationToken).ConfigureAwait(false);
        var franchise = SeasonMapping.Franchise(ids, item);
        if (franchise.Count == 0)
        {
            return (Outcome.NotAnime, null);
        }

        // The main seasons come first, in case the franchise is larger than one request.
        var media = await sources.GetAnimeAsync(franchise.OrderBy(e => e.AniList != correction?.Anime).ThenBy(e => e.TvdbSeason is 0).Select(e => e.AniList), cancellationToken).ConfigureAwait(false);
        var season = correction?.Anime is { } said ? SeasonMapping.Take(franchise, media, said) : SeasonMapping.Find(franchise, media, item);
        if (season is null)
        {
            return (Outcome.Unclear, null);
        }

        if (season.Anime.IsAdult)
        {
            return (Outcome.Adult, null);
        }

        if (!season.IsOver)
        {
            return (season.HasLastEpisode && season.Anime is { Status: "RELEASING", Episodes: not null } ? Outcome.JustAired : Outcome.NotOver, null);
        }

        var books = new List<BookStory>();
        var chosen = correction?.Book is { } corrected
            ? [(corrected, null)]
            : ChooseBooks(season.Anime, franchise.Select(e => media.GetValueOrDefault(e.AniList)).OfType<AniListMedia>()).Select(b => (b.Id, b.Chapters)).ToList();

        // The admin's numbers are about one book: a novel and its manga do not count the same way.
        var about = correction?.Book ?? correction?.About ?? chosen.FirstOrDefault().Id;
        foreach (var (id, chapters) in chosen)
        {
            if (await sources.GetBookAsync(id, cancellationToken).ConfigureAwait(false) is { IsAdult: false } data)
            {
                var length = BookLength.Read(data.Status, data.IsComplete, data.LatestChapter, chapters);

                // In a novel a chapter alone means nothing: numbers restart with every volume.
                var isSaid = correction is not null && id == about && (data.IsNovel ? correction.Volume : correction.Chapter ?? correction.Volume) is not null;
                var end = isSaid
                    ? SeasonEnd.Said(correction!.Chapter, correction.Volume, data.IsNovel)
                    : SeasonEnd.Find(data.AnimeStart, data.AnimeEnd, season.Place, data.IsNovel);
                books.Add(new BookStory(id, data, end, data.IsNovel ? length with { Chapters = null } : length));
            }
        }

        var watch = (season.Anime.Relations?.Edges ?? [])
            .Where(e => e.Node is { Type: "ANIME", IsAdult: false, Format: not "MUSIC", Status: not "CANCELLED" } && _worthWatching.Contains(e.RelationType))
            .OrderBy(e => Array.IndexOf(_worthWatching, e.RelationType))
            .ThenBy(e => e.Node.StartDate?.SortKey ?? int.MaxValue)
            .Select(e => new WatchStory(e.RelationType, e.Node, ids.FirstOrDefault(i => i.AniList == e.Node.Id)))
            .ToList();
        var isOriginal = books.Count == 0 && season.Anime.Source == "ORIGINAL";
        return (Outcome.Found, new AnimeStory(season.Anime.Id, isOriginal, books, watch));
    }

    /// <summary>
    /// Chooses the book an anime comes from, and the manga of the same story when that book is a novel.
    /// </summary>
    /// <param name="anime">The anime.</param>
    /// <param name="franchise">The other anime of the franchise: a later season does not always name its source.</param>
    /// <returns>The books, the original first.</returns>
    public static IReadOnlyList<AniListMedia> ChooseBooks(AniListMedia anime, IEnumerable<AniListMedia> franchise)
    {
        ArgumentNullException.ThrowIfNull(anime);
        foreach (var candidate in franchise.Where(m => m.Id != anime.Id).OrderBy(m => m.StartDate?.SortKey ?? int.MaxValue).Prepend(anime))
        {
            var related = candidate.Relations?.Edges.Where(e => e.Node is { Type: "MANGA", IsAdult: false }).ToList() ?? [];
            var isNovel = candidate.Source is "LIGHT_NOVEL" or "NOVEL" or "WEB_NOVEL";
            var original = related
                .Where(e => e.RelationType == "SOURCE")
                .Select(e => e.Node)
                .OrderByDescending(b => (b.Format == "NOVEL") == isNovel)
                .ThenByDescending(b => SharesTitle(b, candidate))
                .ThenBy(b => b.StartDate?.SortKey ?? int.MaxValue)
                .FirstOrDefault();
            if (original is null)
            {
                continue;
            }

            var manga = original.Format != "NOVEL" ? null : related
                .Where(e => e.RelationType == "ALTERNATIVE" && e.Node.Format == "MANGA" && SharesTitle(e.Node, original))
                .Select(e => e.Node)
                .MinBy(b => b.StartDate?.SortKey ?? int.MaxValue);
            return manga is null ? [original] : [original, manga];
        }

        return [];
    }

    private static bool SharesTitle(AniListMedia a, AniListMedia b) => a.Titles.Intersect(b.Titles, StringComparer.OrdinalIgnoreCase).Any();
}

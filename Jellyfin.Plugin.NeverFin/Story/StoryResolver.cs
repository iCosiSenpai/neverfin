using Jellyfin.Plugin.NeverFin.Sources;
using Jellyfin.Plugin.NeverFin.Storage;
using Microsoft.Extensions.Logging;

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

    /// <summary>The season is over, but the library does not have its last episodes.</summary>
    Incomplete,

    /// <summary>It is for adults only.</summary>
    Adult,

    /// <summary>There is something to say.</summary>
    Found,
}

/// <summary>
/// Follows the IDs from a finished season to the book it comes from. It never searches by title.
/// </summary>
/// <param name="sources">The data sources.</param>
/// <param name="time">The clock.</param>
/// <param name="logger">The log.</param>
public sealed class StoryResolver(AnimeSources sources, TimeProvider time, ILogger<StoryResolver> logger)
{
    /// <summary>How many sequels of sequels are looked at.</summary>
    private const int MaxSequels = 6;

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

        // An episode or two behind a season that has just aired are on their way; years later they are counted differently.
        var isOld = season.Anime.StartDate is { Year: { } year, Month: { } month } && new DateTime(year, month, 1) < time.GetUtcNow().UtcDateTime.AddYears(-1);
        var doubt = season is { AlmostAt: { } end, Anime.Status: "FINISHED" } && isOld ? new EpisodeDoubt(item.LastEpisode, end) : null;
        if (!season.IsOver && doubt is null)
        {
            if (season is { HasLastEpisode: false, Anime.Status: "FINISHED", Episodes: { } numbers } && item.LastEpisode < numbers.Last)
            {
                return (Outcome.Incomplete, new AnimeStory(season.Anime.Id, false, [], []) { Episodes = numbers });
            }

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
                var stop = isSaid
                    ? SeasonEnd.Said(correction!.Chapter, correction.Volume, data.IsNovel)
                    : SeasonEnd.Find(data.AnimeStart, data.AnimeEnd, season.Place, data.IsNovel);
                books.Add(new BookStory(id, data, stop, data.IsNovel ? length with { Chapters = null } : length));
            }
        }

        var isOriginal = books.Count == 0 && season.Anime.Source == "ORIGINAL";
        return (Outcome.Found, new AnimeStory(season.Anime.Id, isOriginal, books, ToWatch(Related(season.Anime), ids))
        {
            Episodes = doubt is null ? season.Episodes : null,
            Doubt = doubt,
            Prequels = [.. (season.Anime.Relations?.Edges ?? []).Where(e => e is { RelationType: "PREQUEL", Node.Type: "ANIME" }).Select(e => e.Node.Id)],
        });
    }

    /// <summary>
    /// Gets how things stand today for series that were finished some time ago, sequels of the sequels included.
    /// </summary>
    /// <param name="series">The anime on AniList, each with its books.</param>
    /// <param name="cancellationToken">Stops the search.</param>
    /// <returns>The stories by anime, without where to continue reading. Those that a source did not answer about are missing.</returns>
    /// <exception cref="SourceException">AniList did not answer: try again later.</exception>
    public async Task<IReadOnlyDictionary<int, AnimeStory>> RefreshAsync(IReadOnlyDictionary<int, IReadOnlyList<int>> series, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(series);
        var ids = await sources.GetIdsAsync(cancellationToken).ConfigureAwait(false);
        var media = new Dictionary<int, AniListMedia>();
        var asked = new HashSet<int>();
        List<int> next = [.. series.Keys];
        for (var step = 0; step <= MaxSequels && next.Count > 0; step++)
        {
            asked.UnionWith(next);
            foreach (var some in next.Order().Chunk(AnimeSources.PageSize))
            {
                foreach (var (id, one) in await sources.GetAnimeAsync(some, cancellationToken).ConfigureAwait(false))
                {
                    media[id] = one;
                }
            }

            next = [.. next.Where(media.ContainsKey).SelectMany(id => Sequels(media[id])).Distinct().Where(id => !asked.Contains(id))];
        }

        var stories = new Dictionary<int, AnimeStory>();
        foreach (var (anime, bookIds) in series.Where(s => media.ContainsKey(s.Key)))
        {
            try
            {
                var books = new List<BookStory>();
                foreach (var id in bookIds)
                {
                    if (await sources.GetBookAsync(id, cancellationToken).ConfigureAwait(false) is { IsAdult: false } data)
                    {
                        books.Add(new BookStory(id, data, new SeasonEnd(Certainty.Missing, string.Empty), BookLength.Read(data.Status, data.IsComplete, data.LatestChapter, null)));
                    }
                }

                var direct = Related(media[anime]).Select(e => e.Node.Id).ToHashSet();
                stories[anime] = new AnimeStory(anime, false, books, [.. ToWatch(WithSequels(media, anime), ids).Select(w => w with { IsDirect = direct.Contains(w.Anime.Id) })]);
            }
            catch (SourceException)
            {
                // The others can go on: this one is looked at next time.
            }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                logger.LogError(e, "NeverFin could not read what the sources say about the anime {Anime}", anime);
            }
        }

        return stories;
    }

    /// <summary>
    /// Gets the sequels of an anime.
    /// </summary>
    /// <param name="anime">The anime.</param>
    /// <returns>Their IDs.</returns>
    private static IEnumerable<int> Sequels(AniListMedia anime) => Related(anime).Where(e => e.RelationType == "SEQUEL").Select(e => e.Node.Id);

    private static IEnumerable<AniListEdge> Related(AniListMedia anime) => (anime.Relations?.Edges ?? [])
        .Where(e => e.Node is { Type: "ANIME", IsAdult: false, Format: not "MUSIC", Status: not "CANCELLED" } && _worthWatching.Contains(e.RelationType));

    /// <summary>
    /// Gets what is related to an anime and, further on, only what continues it.
    /// </summary>
    private static IEnumerable<AniListEdge> WithSequels(Dictionary<int, AniListMedia> media, int anime)
    {
        var seen = new HashSet<int> { anime };
        var left = new Queue<int>([anime]);
        while (left.TryDequeue(out var id))
        {
            foreach (var edge in media.TryGetValue(id, out var one) ? Related(one).Where(e => id == anime || e.RelationType is "SEQUEL" or "SIDE_STORY") : [])
            {
                if (seen.Add(edge.Node.Id))
                {
                    yield return edge;
                    if (edge.RelationType == "SEQUEL")
                    {
                        left.Enqueue(edge.Node.Id);
                    }
                }
            }
        }
    }

    private static List<WatchStory> ToWatch(IEnumerable<AniListEdge> related, IReadOnlyList<AnimeIds> ids) => [.. related
        .OrderBy(e => Array.IndexOf(_worthWatching, e.RelationType))
        .ThenBy(e => e.Node.StartDate?.SortKey ?? int.MaxValue)
        .Select(e => new WatchStory(e.RelationType, e.Node, ids.FirstOrDefault(i => i.AniList == e.Node.Id)))];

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

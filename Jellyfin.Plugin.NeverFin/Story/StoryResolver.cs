using Jellyfin.Plugin.NeverFin.Library;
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
/// Follows the IDs from a finished season to the book it comes from. It looks for a title only when there is no ID to follow.
/// </summary>
/// <param name="sources">The data sources.</param>
/// <param name="time">The clock.</param>
/// <param name="logger">The log.</param>
public sealed class StoryResolver(AnimeSources sources, TimeProvider time, ILogger<StoryResolver> logger)
{
    /// <summary>How many seasons away the story is looked at, before and after.</summary>
    private const int MaxSteps = 6;

    private static readonly string[] _worthWatching = ["SEQUEL", "PREQUEL", "SPIN_OFF", "SIDE_STORY", "ALTERNATIVE", "PARENT", "OTHER"];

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
        item = Correct(item, correction);
        var ids = await sources.GetIdsAsync(cancellationToken).ConfigureAwait(false);
        (item, var franchise) = await FranchiseAsync(ids, item, cancellationToken).ConfigureAwait(false);
        if (franchise.Count == 0)
        {
            return (Outcome.NotAnime, null);
        }

        // The main seasons come first, in case the franchise is larger than one request.
        var media = await sources.GetAnimeAsync(franchise.OrderBy(e => e.AniList != correction?.Anime).ThenBy(e => e.TvdbSeason is 0).Select(e => e.AniList), cancellationToken).ConfigureAwait(false);
        var season = correction?.Anime is { } said ? SeasonMapping.Take(franchise, media, said) : SeasonMapping.Find(franchise, media, item);
        if (season is null && correction?.Anime is null && SeasonMapping.Next(franchise, media, item) is { } next)
        {
            franchise = SeasonMapping.With(franchise, next);
            media = media.Concat(await sources.GetAnimeAsync([next.AniList], cancellationToken).ConfigureAwait(false)).DistinctBy(m => m.Key).ToDictionary();
            season = SeasonMapping.Find(franchise, media, item);
        }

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
        List<(int Id, AniListMedia? Book)> chosen = correction?.Book is { } corrected
            ? [(corrected, (await sources.GetAnimeAsync([corrected], cancellationToken).ConfigureAwait(false)).Values.FirstOrDefault(b => b.Type == "MANGA"))]
            : [.. ChooseBooks(season.Anime, franchise.Select(e => media.GetValueOrDefault(e.AniList)).OfType<AniListMedia>()).Select(b => (b.Id, (AniListMedia?)b))];

        // The admin's numbers are about one book: a novel and its manga do not count the same way.
        var about = correction?.Book ?? correction?.About ?? chosen.FirstOrDefault().Id;
        foreach (var (id, book) in chosen)
        {
            if (await sources.GetBookAsync(id, book, cancellationToken).ConfigureAwait(false) is { IsAdult: false } data)
            {
                var length = BookLength.Read(data.Status, data.IsComplete, data.LatestChapter, book?.Chapters);

                // In a novel a chapter alone means nothing: numbers restart with every volume.
                var isSaid = correction is not null && id == about && (data.IsNovel ? correction.Volume : correction.Chapter ?? correction.Volume) is not null;
                var stop = isSaid
                    ? SeasonEnd.Said(correction!.Chapter, correction.Volume, data.IsNovel)
                    : SeasonEnd.Find(data.AnimeStart, data.AnimeEnd, season.Place, data.IsNovel, id);
                books.Add(new BookStory(id, data, stop, data.IsNovel ? length with { Chapters = null } : length));
            }
        }

        var isOriginal = books.Count == 0 && season.Anime.Source == "ORIGINAL";
        var (watch, before) = ToWatch(await WalkAsync([season.Anime.Id], media, cancellationToken).ConfigureAwait(false), season.Anime.Id, ids);
        return (Outcome.Found, new AnimeStory(season.Anime.Id, isOriginal, books, watch)
        {
            Source = season.Anime.Source,
            Episodes = doubt is null ? season.Episodes : null,
            Doubt = doubt,
            Prequels = before,
        });
    }

    /// <summary>
    /// Gets how things stand today for series that were finished some time ago, with every season of theirs.
    /// </summary>
    /// <param name="series">The anime on AniList, each with its books.</param>
    /// <param name="cancellationToken">Stops the search.</param>
    /// <returns>The stories by anime, without where to continue reading. Those that a source did not answer about are missing.</returns>
    /// <exception cref="SourceException">AniList did not answer: try again later.</exception>
    public async Task<IReadOnlyDictionary<int, AnimeStory>> RefreshAsync(IReadOnlyDictionary<int, IReadOnlyList<int>> series, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(series);
        var ids = await sources.GetIdsAsync(cancellationToken).ConfigureAwait(false);
        var media = await WalkAsync(series.Keys, null, cancellationToken).ConfigureAwait(false);
        var stories = new Dictionary<int, AnimeStory>();
        foreach (var (anime, bookIds) in series.Where(s => media.ContainsKey(s.Key)))
        {
            try
            {
                var books = new List<BookStory>();
                foreach (var id in bookIds)
                {
                    if (await sources.GetBookAsync(id, null, cancellationToken).ConfigureAwait(false) is { IsAdult: false } data)
                    {
                        books.Add(new BookStory(id, data, new SeasonEnd(Certainty.Missing, string.Empty), BookLength.Read(data.Status, data.IsComplete, data.LatestChapter, null)));
                    }
                }

                stories[anime] = AsItIs(media, anime, books, ids);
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
    /// Finds which anime some seasons and films are, many at a time and without asking about their books.
    /// </summary>
    /// <param name="items">What was finished, with what the admin says about it.</param>
    /// <param name="cancellationToken">Stops the search.</param>
    /// <returns>The anime that are over, with the books they come from, on AniList; null for those that cannot be told apart. The others are missing.</returns>
    /// <exception cref="SourceException">AniList did not answer: try again later.</exception>
    public async Task<IReadOnlyDictionary<LibraryMedia, (AniListMedia Anime, IReadOnlyList<int> Books)?>> IdentifyAsync(
        IReadOnlyDictionary<LibraryMedia, Correction?> items, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(items);
        var ids = await sources.GetIdsAsync(cancellationToken).ConfigureAwait(false);
        var franchises = new Dictionary<LibraryMedia, IReadOnlyList<AnimeIds>>();
        var known = new Dictionary<LibraryMedia, FinishedItem>();
        foreach (var (item, correction) in items)
        {
            (known[item], franchises[item]) = await FranchiseAsync(ids, Correct(item.Finished, correction), cancellationToken).ConfigureAwait(false);
        }

        var media = new Dictionary<int, AniListMedia>();
        foreach (var some in franchises.Values.SelectMany(f => f.Take(AnimeSources.PageSize)).Select(e => e.AniList).Distinct().Order().Chunk(AnimeSources.PageSize))
        {
            foreach (var (id, one) in await sources.GetAnimeAsync(some, cancellationToken).ConfigureAwait(false))
            {
                media[id] = one;
            }
        }

        // Those too new for the lists are found through the one before, as at the end of a season.
        foreach (var (item, correction) in items.Where(i => i.Value?.Anime is null && SeasonMapping.Find(franchises[i.Key], media, known[i.Key]) is null))
        {
            if (SeasonMapping.Next(franchises[item], media, known[item]) is { } next)
            {
                franchises[item] = SeasonMapping.With(franchises[item], next);
            }
        }

        foreach (var some in franchises.Values.SelectMany(f => f.TakeLast(1)).Select(e => e.AniList).Where(id => !media.ContainsKey(id)).Distinct().Order().Chunk(AnimeSources.PageSize))
        {
            foreach (var (id, one) in await sources.GetAnimeAsync(some, cancellationToken).ConfigureAwait(false))
            {
                media[id] = one;
            }
        }

        var found = new Dictionary<LibraryMedia, (AniListMedia Anime, IReadOnlyList<int> Books)?>();
        foreach (var (item, correction) in items)
        {
            var franchise = franchises[item];
            var season = correction?.Anime is { } said ? SeasonMapping.Take(franchise, media, said) : SeasonMapping.Find(franchise, media, known[item]);
            if (season is null)
            {
                if (franchise.Count > 0)
                {
                    found[item] = null;
                }
            }
            else if (season is { IsOver: true, Anime.IsAdult: false })
            {
                var books = ChooseBooks(season.Anime, franchise.Select(e => media.GetValueOrDefault(e.AniList)).OfType<AniListMedia>());
                found[item] = (season.Anime, correction?.Book is { } book ? [book] : [.. books.Select(b => b.Id)]);
            }
        }

        return found;
    }

    /// <summary>
    /// Gets an anime that somebody names, whether it is over or not even out.
    /// </summary>
    /// <param name="anime">The anime on AniList.</param>
    /// <param name="cancellationToken">Stops the search.</param>
    /// <returns>The anime, and how things stand today without anything about the books but which they are; null when there is no such anime.</returns>
    /// <exception cref="SourceException">AniList did not answer: try again later.</exception>
    public async Task<(AniListMedia Anime, AnimeStory Story, IReadOnlyList<int> Books)?> MeetAsync(int anime, CancellationToken cancellationToken)
    {
        var ids = await sources.GetIdsAsync(cancellationToken).ConfigureAwait(false);
        var media = await WalkAsync([anime], null, cancellationToken).ConfigureAwait(false);
        return media.GetValueOrDefault(anime) is { Type: "ANIME", IsAdult: false } found
            ? (found, AsItIs(media, anime, [], ids), [.. ChooseBooks(found, media.Values).Select(b => b.Id)])
            : null;
    }

    /// <summary>
    /// Gets the anime of the same franchise, recognising the title when there is no ID that anybody knows.
    /// </summary>
    private async Task<(FinishedItem Item, IReadOnlyList<AnimeIds> Franchise)> FranchiseAsync(IReadOnlyList<AnimeIds> ids, FinishedItem item, CancellationToken cancellationToken)
    {
        item = SeasonMapping.Translate(ids, item);
        var franchise = SeasonMapping.Franchise(ids, item);
        if (franchise.Count == 0 && item.Kin is { } kin && Find(ids, kin) is { } known && (known.Tvdb ?? known.Tmdb) is not null)
        {
            // Who said what the first season is has said what the whole series is.
            item = item with { Tvdb = known.Tvdb, Tmdb = known.Tmdb };
            franchise = SeasonMapping.Franchise(ids, item);
        }

        if (franchise.Count > 0 || item.Name is not { } name || await sources.RecogniseAsync(name, cancellationToken).ConfigureAwait(false) is not { } anime)
        {
            return (item, franchise);
        }

        // Other IDs are not in the lists, or there are none: only this one leads somewhere.
        item = item with { SeriesAniList = anime, Tvdb = null, Tmdb = null };
        return (item, SeasonMapping.Franchise(ids, item));
    }

    private static AnimeStory AsItIs(Dictionary<int, AniListMedia> media, int anime, IReadOnlyList<BookStory> books, IReadOnlyList<AnimeIds> ids)
    {
        var (watch, before) = ToWatch(media, anime, ids);
        return new AnimeStory(anime, false, books, [new WatchStory(WatchStory.Itself, media[anime], Find(ids, anime)), .. watch]) { Prequels = before };
    }

    private static AnimeIds? Find(IReadOnlyList<AnimeIds> ids, int anime) => ids.FirstOrDefault(i => i.AniList == anime);

    private static FinishedItem Correct(FinishedItem item, Correction? correction) => correction?.Anime is { } anime
        ? item with { SeasonAniList = item.Season is null ? null : anime, SeriesAniList = item.Season is null ? anime : item.SeriesAniList }
        : item;

    /// <summary>
    /// Gets the seasons before and after some anime, and what AniList relates to each of them.
    /// </summary>
    /// <param name="anime">Where to start from.</param>
    /// <param name="media">The anime that are known already, if any.</param>
    /// <param name="cancellationToken">Stops the search.</param>
    /// <returns>Those that are known and those that were found.</returns>
    private async Task<Dictionary<int, AniListMedia>> WalkAsync(IEnumerable<int> anime, IReadOnlyDictionary<int, AniListMedia>? media, CancellationToken cancellationToken)
    {
        var found = new Dictionary<int, AniListMedia>(media ?? new Dictionary<int, AniListMedia>());
        var walked = new HashSet<int>();
        List<int> next = [.. anime.Distinct()];
        for (var step = 0; step <= MaxSteps && next.Count > 0; step++)
        {
            walked.UnionWith(next);
            foreach (var some in next.Where(id => !found.ContainsKey(id)).Order().Chunk(AnimeSources.PageSize))
            {
                foreach (var (id, one) in await sources.GetAnimeAsync(some, cancellationToken).ConfigureAwait(false))
                {
                    found[id] = one;
                }
            }

            next = [.. next.Where(found.ContainsKey).SelectMany(id => Related(found[id])).Where(IsSeason).Select(e => e.Node.Id).Distinct().Where(id => !walked.Contains(id))];
        }

        return found;
    }

    private static bool IsSeason(AniListEdge edge) => edge.RelationType is "SEQUEL" or "PREQUEL";

    private static IEnumerable<AniListEdge> Related(AniListMedia? anime) => (anime?.Relations?.Edges ?? [])
        .Where(e => e.Node is { Type: "ANIME", IsAdult: false, Format: not "MUSIC", Status: not "CANCELLED" } && _worthWatching.Contains(e.RelationType));

    /// <summary>
    /// Gets what there is to watch around an anime: the seasons after it, the spin-offs and side stories of every season,
    /// and what else is related to the anime itself. Other versions of other seasons would only be noise.
    /// </summary>
    /// <param name="media">The anime, from <see cref="WalkAsync"/>.</param>
    /// <param name="anime">The one that was finished.</param>
    /// <param name="ids">How to look for them in a library.</param>
    /// <returns>What to watch, closest first, and the seasons that came before.</returns>
    private static (List<WatchStory> Watch, List<int> Before) ToWatch(Dictionary<int, AniListMedia> media, int anime, IReadOnlyList<AnimeIds> ids)
    {
        var start = media[anime].StartDate?.SortKey ?? int.MaxValue;
        var (watch, before, seen) = (new List<(WatchStory Story, bool IsDirect)>(), new List<int>(), new HashSet<int> { anime });
        List<(int Id, bool IsBefore)> seasons = [(anime, false)];
        var walked = new HashSet<int> { anime };

        // What the page of the anime itself says about another one is more exact than the way there through the others.
        var said = Related(media[anime]).Where(e => !IsSeason(e)).Select(e => e.Node.Id).ToHashSet();

        // A film that tells a season again: for a later season it may be the one before, but there is nothing new in it.
        // A series on television that does so is a new version.
        var recaps = media.Values.SelectMany(m => m.Relations?.Edges ?? []).Where(e => e.RelationType is "SUMMARY" or "COMPILATION" && e.Node.Format != "TV").Select(e => e.Node.Id).ToHashSet();
        void Add((int Id, bool IsBefore) from, bool toWalk)
        {
            foreach (var (relation, node) in Related(media.GetValueOrDefault(from.Id)).Where(e => IsSeason(e) == toWalk))
            {
                var isDirect = from.Id == anime;
                var isLater = (node.StartDate?.SortKey ?? int.MaxValue) > start;
                if (toWalk && walked.Add(node.Id))
                {
                    seasons.Add((node.Id, from.IsBefore || relation == "PREQUEL"));
                }

                if (!(isDirect || toWalk || relation is "SPIN_OFF" or "SIDE_STORY") || (toWalk && said.Contains(node.Id)) || !seen.Add(node.Id))
                {
                    continue;
                }

                if (recaps.Contains(node.Id) && !(isDirect && relation == "SEQUEL"))
                {
                    continue;
                }

                if (relation == "PREQUEL" && !isLater)
                {
                    before.Add(node.Id); // where the story comes from, not where it goes
                    continue;
                }

                // A film between two earlier seasons continues one of them, but it is not what comes next.
                var name = relation == "SEQUEL" && from.IsBefore && !isLater ? "OTHER" : relation;
                watch.Add((new WatchStory(name, node, Find(ids, node.Id)), isDirect));
            }
        }

        // All the seasons first: also another version of the one that was finished leads on.
        for (var i = 0; i < seasons.Count; i++)
        {
            Add(seasons[i], true);
        }

        foreach (var season in seasons)
        {
            Add(season, false);
        }

        return ([.. watch
            .OrderBy(w => Array.IndexOf(_worthWatching, w.Story.Relation))
            .ThenByDescending(w => w.IsDirect)
            .ThenBy(w => w.Story.Anime.StartDate?.SortKey ?? int.MaxValue)
            .Select(w => w.Story)], before);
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

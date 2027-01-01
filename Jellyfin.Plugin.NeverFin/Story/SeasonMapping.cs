using System.Globalization;
using System.Text.RegularExpressions;
using Jellyfin.Plugin.NeverFin.Sources;

namespace Jellyfin.Plugin.NeverFin.Story;

/// <summary>
/// What Jellyfin knows about something that was just finished.
/// </summary>
/// <param name="Season">The season number; null for a film.</param>
/// <param name="LastEpisode">The number of the last episode of the season in the library.</param>
/// <param name="Tvdb">The ID of the series on TheTVDB.</param>
/// <param name="Tmdb">The ID of the series or of the film on TMDB.</param>
/// <param name="SeriesAniList">The AniList ID set on the series or on the film.</param>
/// <param name="SeasonAniList">The AniList ID set on the season.</param>
public record FinishedItem(int? Season, int LastEpisode, int? Tvdb, int? Tmdb, int? SeriesAniList, int? SeasonAniList)
{
    /// <summary>Gets the ID of the series or of the film on AniDB.</summary>
    public int? AniDb { get; init; }

    /// <summary>Gets what to recognise it by when no ID says what it is; null when its title must not be looked for.</summary>
    public LibraryName? Name { get; init; }

    /// <summary>Gets the anime that the admin said another season of the same series is.</summary>
    public int? Kin { get; init; }
}

/// <summary>
/// The anime a season corresponds to.
/// </summary>
/// <param name="Anime">The anime on AniList.</param>
/// <param name="Place">Its place in the franchise.</param>
/// <param name="HasLastEpisode">The last episode is in the library.</param>
/// <param name="Episodes">The numbers of its episodes in the library; null when they cannot be told for sure.</param>
public record MappedSeason(AniListMedia Anime, SeasonPlace Place, bool HasLastEpisode, EpisodeRange? Episodes = null)
{
    /// <summary>Gets the number AniList gives to the last episode, when the library stops just before: some recaps are only counted there.</summary>
    public int? AlmostAt { get; init; }

    /// <summary>
    /// Gets a value indicating whether the person has really reached the end, not only the latest episode.
    /// </summary>
    public bool IsOver => HasLastEpisode && Anime.Status == "FINISHED";
}

/// <summary>
/// Finds which anime a Jellyfin season is. Jellyfin, TheTVDB, TMDB and AniList cut the same show in
/// different ways, so the number of episodes is used to tell which one fits.
/// </summary>
public static partial class SeasonMapping
{
    /// <summary>
    /// How many episodes more than announced a season may have: recaps and "episode 0" are counted differently.
    /// </summary>
    private const int ExtraEpisodes = 2;

    /// <summary>How many episodes AniList may count that others keep among the specials, or not at all.</summary>
    internal const int MaxUncounted = 3;

    /// <summary>
    /// Turns an ID of AniDB into the one of AniList, when there is no better one.
    /// </summary>
    /// <param name="ids">The ID lists.</param>
    /// <param name="item">What was finished.</param>
    /// <returns>The same, with the ID.</returns>
    public static FinishedItem Translate(IReadOnlyList<AnimeIds> ids, FinishedItem item)
        => item is { SeasonAniList: null, SeriesAniList: null, AniDb: { } aniDb } && ids.FirstOrDefault(e => e.AniDb == aniDb) is { } known
            ? item with { SeriesAniList = known.AniList }
            : item;

    /// <summary>
    /// Gets every anime of the same franchise, films included.
    /// </summary>
    /// <param name="ids">The ID lists.</param>
    /// <param name="item">What was finished.</param>
    /// <returns>The entries; empty when it is not a known anime.</returns>
    public static IReadOnlyList<AnimeIds> Franchise(IReadOnlyList<AnimeIds> ids, FinishedItem item)
    {
        List<AnimeIds> Same(Func<AnimeIds, bool> match) => [.. ids.Where(match)];

        var found = (item.SeasonAniList ?? item.SeriesAniList) is { } aniList ? Same(e => e.AniList == aniList) : [];
        if (found.Count == 0 && OwnId(item) is { } own)
        {
            // Too new for the lists, but whoever keeps the library already said what it is.
            var added = new AnimeIds(own, item.Season is null ? "MOVIE" : "TV", item.Season is null ? null : item.Tvdb, item.Season);
            return [.. item.Season is not null && item.Tvdb is { } id ? Same(e => e.Tvdb == id) : [], added];
        }

        if (found.Count == 0 && item.Season is null && item.Tmdb is { } film)
        {
            found = Same(e => e.TmdbMovies?.Contains(film) == true);
        }

        if (found.Count == 0 && item.Season is not null)
        {
            found = item.Tvdb is { } series ? Same(e => e.Tvdb == series) : [];
            if (found.Count == 0 && item.Tmdb is { } show)
            {
                found = Same(e => e.Tmdb == show);
            }
        }

        var tvdb = found.Select(e => e.Tvdb).FirstOrDefault(t => t is not null);
        var tmdb = found.Select(e => e.Tmdb).FirstOrDefault(t => t is not null);
        return tvdb is null && tmdb is null ? found : Same(e => (tvdb is not null && e.Tvdb == tvdb) || (tmdb is not null && e.Tmdb == tmdb));
    }

    /// <summary>
    /// Finds the season that comes after the ones the lists know: they need some weeks to learn a new one, and keep
    /// among the specials what was in cinemas before it was on television, as the fourth season of Kaguya-sama.
    /// </summary>
    /// <param name="franchise">The anime of the franchise, from <see cref="Franchise"/>.</param>
    /// <param name="media">The same anime on AniList.</param>
    /// <param name="item">What was finished, in a season the lists do not have.</param>
    /// <returns>The anime, as the lists will have it; null when it is not certain.</returns>
    public static AnimeIds? Next(IReadOnlyList<AnimeIds> franchise, IReadOnlyDictionary<int, AniListMedia> media, FinishedItem item)
    {
        ArgumentNullException.ThrowIfNull(item);
        var seasons = franchise.Where(e => IsSeason(e) && media.ContainsKey(e.AniList)).ToList();
        if (item.Season is not { } number || seasons.Exists(e => e.TvdbSeason >= number || e.TmdbSeason >= number)
            || seasons.Where(e => (e.TvdbSeason ?? e.TmdbSeason) == number - 1).MaxBy(e => SortKey(media[e.AniList])) is not { } before)
        {
            return null;
        }

        var after = (media[before.AniList].Relations?.Edges ?? [])
            .Where(e => e is { RelationType: "SEQUEL", Node: { Type: "ANIME", Format: "TV" or "ONA" } } && !seasons.Exists(s => s.AniList == e.Node.Id) && e.Node.Episodes == item.LastEpisode)
            .ToList();

        // One that the lists have, but not as a season, is taken only when nothing else could be: a new season may begin with as many episodes.
        bool IsListed(AniListEdge e) => franchise.Any(f => f.AniList == e.Node.Id);
        bool GoesOn(AniListMedia anime, int? except) => (anime.Relations?.Edges ?? []).Any(e => e is { RelationType: "SEQUEL", Node: { Type: "ANIME", Format: "TV" or "ONA", Status: not "NOT_YET_RELEASED" } } && e.Node.Id != except && !seasons.Exists(s => s.AniList == e.Node.Id));
        if (after is [var special] && IsListed(special)
            && (special.Node.Status != "FINISHED" || GoesOn(media[before.AniList], special.Node.Id) || (media.GetValueOrDefault(special.Node.Id) is { } known && GoesOn(known, null))))
        {
            return null;
        }

        return after is [var only]
            ? new AnimeIds(only.Node.Id, "TV", before.Tvdb, before.Tvdb is null ? null : number, 0, before.Tmdb, before.Tmdb is null ? null : number)
            {
                WasFilm = franchise.Any(e => e.AniList == only.Node.Id && e.Type == "MOVIE"),
            }
            : null;
    }

    /// <summary>
    /// Adds what <see cref="Next"/> found, in place of what the lists say about the same anime.
    /// </summary>
    /// <param name="franchise">The anime of the franchise.</param>
    /// <param name="next">The season that was found.</param>
    /// <returns>The franchise, with the season at the end.</returns>
    public static IReadOnlyList<AnimeIds> With(IReadOnlyList<AnimeIds> franchise, AnimeIds next) => [.. franchise.Where(e => e.AniList != next.AniList), next];

    /// <summary>
    /// Finds the anime a season or film corresponds to.
    /// </summary>
    /// <param name="franchise">The anime of the franchise, from <see cref="Franchise"/>.</param>
    /// <param name="media">The same anime on AniList.</param>
    /// <param name="item">What was finished.</param>
    /// <returns>The anime, or null when nothing fits.</returns>
    public static MappedSeason? Find(IReadOnlyList<AnimeIds> franchise, IReadOnlyDictionary<int, AniListMedia> media, FinishedItem item)
    {
        if (item.Season is null)
        {
            var film = franchise.FirstOrDefault(e => e.AniList == item.SeriesAniList)
                ?? franchise.FirstOrDefault(e => item.Tmdb is { } id && e.TmdbMovies?.Contains(id) == true);
            return film is not null && media.TryGetValue(film.AniList, out var anime)
                ? new MappedSeason(anime, Place(franchise, media, film), true)
                : null;
        }

        var seasons = franchise.Where(e => IsSeason(e) && media.ContainsKey(e.AniList)).ToList();
        var fits = Candidates(franchise, seasons, media, item).ToList();

        // An exact end wins; otherwise the first way of counting that knows the season.
        var best = fits.FirstOrDefault(f => f.EndsAt == item.LastEpisode) ?? fits.FirstOrDefault();
        if (best is null)
        {
            return null;
        }

        var match = media[best.Entry.AniList];

        // One episode too many may be a recap, or the first of the next season when the library numbers them all in a row.
        var extra = item.LastEpisode - best.EndsAt;
        var maybeNext = fits.Any(f => f.Entry != best.Entry && !(f.EndsAt < item.LastEpisode))
            || (item.Season == 1 && seasons.Any(e => (e.TvdbSeason ?? e.TmdbSeason) > 1 && media[e.AniList].Status != "NOT_YET_RELEASED"));
        var complete = extra is null or 0 || (extra > 0 && extra <= ExtraEpisodes && best.IsLastPart && !maybeNext);
        return new MappedSeason(match, Place(franchise, media, best.Entry), complete, Numbers(best, fits, item))
        {
            AlmostAt = -extra is > 0 and <= MaxUncounted && fits.TrueForAll(f => f.Entry == best.Entry) ? best.EndsAt : null,
        };
    }

    /// <summary>
    /// Tells which numbers the episodes have. TheTVDB and TMDB cut seasons in their own way: when the end does not
    /// prove which one the library follows, both must say the same.
    /// </summary>
    private static EpisodeRange? Numbers(Fit best, List<Fit> fits, FinishedItem item)
        => best.EndsAt is { } end && end > best.StartsAt
            && (end == item.LastEpisode || (fits.Count > 1 && fits.TrueForAll(f => f.Entry == best.Entry && f.StartsAt == best.StartsAt && f.EndsAt == end)))
            ? new EpisodeRange(Math.Max(1, best.StartsAt + 1), end)
            : null;

    /// <summary>
    /// Takes the anime the admin named. Whoever corrects by hand has already counted the episodes.
    /// </summary>
    /// <param name="franchise">The anime of the franchise, from <see cref="Franchise"/>.</param>
    /// <param name="media">The same anime on AniList.</param>
    /// <param name="aniList">The ID the admin gave.</param>
    /// <returns>The anime, or null when AniList does not have it.</returns>
    public static MappedSeason? Take(IReadOnlyList<AnimeIds> franchise, IReadOnlyDictionary<int, AniListMedia> media, int aniList)
        => media.TryGetValue(aniList, out var anime) && franchise.FirstOrDefault(e => e.AniList == aniList) is { } entry
            ? new MappedSeason(anime, Place(franchise, media, entry), true)
            : null;

    /// <summary>
    /// Reads the season number a title states: "Season 2", "2nd Season", "Overlord IV".
    /// </summary>
    /// <param name="media">The anime.</param>
    /// <returns>The number, or null.</returns>
    public static int? TitleSeason(AniListMedia media)
    {
        ArgumentNullException.ThrowIfNull(media);
        foreach (var title in media.Titles)
        {
            if (TitleNumber().Match(title) is { Success: true } m)
            {
                return int.Parse(m.Groups[1].Success ? m.Groups[1].Value : m.Groups[2].Value, CultureInfo.InvariantCulture);
            }

            if (RomanEnding().Match(title) is { Success: true } r)
            {
                return Array.IndexOf(["I", "II", "III", "IV", "V", "VI"], r.Groups[1].Value) + 1;
            }
        }

        return null;
    }

    private static IEnumerable<Fit> Candidates(IReadOnlyList<AnimeIds> franchise, List<AnimeIds> seasons, IReadOnlyDictionary<int, AniListMedia> media, FinishedItem item)
    {
        // Also an OVA, which is no season for the others, may be a series of its own in a library.
        if (OwnId(item) is { } own && media.ContainsKey(own) && franchise.FirstOrDefault(e => e.AniList == own) is { } direct)
        {
            // The ID may be on a folder that holds only this part, numbered from 1, or on the whole season.
            var episodes = media[own].Episodes;
            yield return new Fit(direct, 0, episodes, true);
            if (direct.TvdbSeason == item.Season && direct.TvdbOffset > 0)
            {
                yield return new Fit(direct, direct.TvdbOffset, direct.TvdbOffset + episodes, true);
            }
        }

        (Func<AnimeIds, int?> Season, Func<AnimeIds, int> Offset) tvdb = (e => e.TvdbSeason, e => e.TvdbOffset);
        (Func<AnimeIds, int?> Season, Func<AnimeIds, int> Offset) tmdb = (e => e.TmdbSeason, e => e.TmdbOffset);
        foreach (var ((season, start), other) in new[] { (tvdb, tmdb), (tmdb, tvdb) })
        {
            var parts = seasons.Where(e => season(e) == item.Season).OrderBy(start).ToList();
            var index = parts.FindLastIndex(e => start(e) < item.LastEpisode);
            if (index >= 0)
            {
                var part = parts[index];
                var end = start(part) + media[part.AniList].Episodes;

                // AniList may count an episode 0 that has no number there: then the next part begins one episode early.
                // Both lists must say so, because one alone may be wrong, and then the real ending is missing.
                if (parts.Skip(index + 1).FirstOrDefault(e => start(e) > start(part)) is { } next && start(next) == end - 1
                    && other.Season(next) == other.Season(part) && other.Offset(next) - other.Offset(part) == start(next) - start(part))
                {
                    end--;
                }

                yield return new Fit(part, start(part), end, index == parts.Count - 1);
            }
        }

        // One long "season 1" that holds the whole show: only a perfect end proves it.
        if (item.Season == 1)
        {
            var total = 0;
            foreach (var entry in seasons.Where(e => e.TvdbSeason > 0).OrderBy(e => e.TvdbSeason).ThenBy(e => e.TvdbOffset))
            {
                if (media[entry.AniList].Episodes is not { } episodes)
                {
                    yield break;
                }

                total += episodes;
                if (total == item.LastEpisode)
                {
                    yield return new Fit(entry, total - episodes, total, true);
                }
            }
        }
    }

    private static SeasonPlace Place(IReadOnlyList<AnimeIds> franchise, IReadOnlyDictionary<int, AniListMedia> media, AnimeIds entry)
    {
        var known = franchise
            .Where(e => media.ContainsKey(e.AniList))
            .Select(e => (Entry: e, Anime: media[e.AniList]))
            .ToList();
        var seasons = known.Where(e => IsSeason(e.Entry)).ToList();
        int? Listed(AnimeIds e) => e.TvdbSeason ?? e.TmdbSeason;

        // "Alicization 2nd Season" is the second season of Alicization, not of Sword Art Online: when the season with
        // that number is already another one, the title proves nothing.
        bool IsDisputed(AnimeIds e) => TitleSeason(media[e.AniList]) is { } stated && Listed(e) is { } listed && stated != listed
            && seasons.Any(o => o.Entry != e && Listed(o.Entry) != listed && (TitleSeason(o.Anime) ?? Listed(o.Entry)) == stated);
        int? Number(AnimeIds e) => IsDisputed(e) ? Listed(e) : TitleSeason(media[e.AniList]) ?? Listed(e);

        var finished = seasons.Where(e => IsFinished(e.Anime)).Select(e => Number(e.Entry)).OfType<int>().ToHashSet();
        var finishedEntries = known.Count(e => IsFinished(e.Anime) && (IsSeason(e.Entry) || IsFilm(e.Entry, e.Anime)));
        var films = known.Where(e => IsFinished(e.Anime) && IsFilm(e.Entry, e.Anime)).OrderBy(e => SortKey(e.Anime)).Select(e => e.Entry.AniList).ToList();
        var line = seasons.Where(e => IsFinished(e.Anime)).OrderBy(e => SortKey(e.Anime)).ThenBy(e => e.Entry.TvdbSeason).ThenBy(e => e.Entry.TvdbOffset).ToList();
        var mine = media[entry.AniList];
        var place = new SeasonPlace(null, false, 1, 1, finished, finishedEntries)
        {
            Episodes = mine.Episodes,
            Year = mine.StartDate?.Year,
            Film = films.IndexOf(entry.AniList) is >= 0 and var film ? film + 1 : null,
            Films = films.Count,
            Titles = [.. mine.Titles],
            OtherTitles = [.. known.Where(e => e.Entry.AniList != entry.AniList).SelectMany(e => e.Anime.Titles)],
            Index = line.FindIndex(e => e.Entry.AniList == entry.AniList),
            Line = [.. line.Select(e => new ToldSeason(Number(e.Entry), IsRetold(e.Anime), [.. BooksOf(e.Anime)], e.Anime.StartDate?.Year))],
        };
        if (!IsSeason(entry) || IsDisputed(entry))
        {
            return place;
        }

        var number = Number(entry);
        var parts = seasons
            .Where(e => Number(e.Entry) == number && !IsDisputed(e.Entry))
            .OrderBy(e => SortKey(e.Anime))
            .ThenBy(e => e.Entry.TvdbOffset)
            .ToList();
        return place with
        {
            Number = number,
            NumberFromTitle = TitleSeason(mine) is not null,
            Part = parts.FindIndex(e => e.Entry.AniList == entry.AniList) + 1,
            LastFinishedPart = parts.FindLastIndex(e => IsFinished(e.Anime)) + 1,
            EpisodesBefore = parts.TakeWhile(e => e.Entry.AniList != entry.AniList).Sum(e => e.Anime.Episodes ?? 0),

            // A sequel too new for the lists may be the second half of this season.
            Parts = parts.Count + (HasUnlisted(mine, media) ? 1 : 0),
        };
    }

    private static int SortKey(AniListMedia media) => media.StartDate?.SortKey ?? int.MaxValue;

    private static bool IsFilm(AnimeIds entry, AniListMedia media) => entry.WasFilm || entry.Type == "MOVIE" || (!IsSeason(entry) && media.Format == "MOVIE");

    /// <summary>Whether it tells on television what a film told before, as the Mugen Train arc of Demon Slayer does.</summary>
    private static bool IsRetold(AniListMedia media)
        => (media.Relations?.Edges ?? []).Any(e => e is { RelationType: "ALTERNATIVE", Node: { Type: "ANIME", Format: "MOVIE" } } && SortKey(e.Node) < SortKey(media));

    private static bool HasUnlisted(AniListMedia media, IReadOnlyDictionary<int, AniListMedia> known)
        => (media.Relations?.Edges ?? []).Any(e => e is { RelationType: "SEQUEL", Node: { Type: "ANIME", Format: "TV" or "ONA" } } && !known.ContainsKey(e.Node.Id));

    private static IEnumerable<int> BooksOf(AniListMedia media)
        => (media.Relations?.Edges ?? []).Where(e => e is { RelationType: "SOURCE", Node.Type: "MANGA" }).Select(e => e.Node.Id);

    /// <summary>
    /// The AniList ID that is about this very item. The one on a series is about its first season, or about
    /// the only one when every season is a series of its own.
    /// </summary>
    private static int? OwnId(FinishedItem item) => item.SeasonAniList ?? (item.Season is null or 1 ? item.SeriesAniList : null);

    private static bool IsSeason(AnimeIds e) => e.Type != "MOVIE" && (e.TvdbSeason > 0 || (e.TvdbSeason is null && e.TmdbSeason > 0));

    private static bool IsFinished(AniListMedia media) => media.Status == "FINISHED";

    [GeneratedRegex(@"\bSeason ([0-9]{1,2})\b|\b([0-9]{1,2})(?:st|nd|rd|th) Season\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex TitleNumber();

    [GeneratedRegex(@"\s(II|III|IV|V|VI)$", RegexOptions.CultureInvariant)]
    private static partial Regex RomanEnding();

    private sealed record Fit(AnimeIds Entry, int StartsAt, int? EndsAt, bool IsLastPart);
}

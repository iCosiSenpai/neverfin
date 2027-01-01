using System.Text.Json;
using System.Text.Json.Serialization;

namespace Jellyfin.Plugin.NeverFin.Sources;

/// <summary>
/// One anime in the ID lists of https://github.com/Fribb/anime-lists (ODbL 1.0).
/// </summary>
/// <param name="AniList">Its AniList ID.</param>
/// <param name="Type">TV, MOVIE, OVA, ONA or SPECIAL.</param>
/// <param name="Tvdb">The ID of the series on TheTVDB.</param>
/// <param name="TvdbSeason">The season on TheTVDB; 0 for specials.</param>
/// <param name="TvdbOffset">How many episodes of that season come before it.</param>
/// <param name="Tmdb">The ID of the series on TMDB.</param>
/// <param name="TmdbSeason">The season on TMDB.</param>
/// <param name="TmdbOffset">How many episodes of that season come before it.</param>
/// <param name="TmdbMovies">The IDs of the film on TMDB.</param>
/// <param name="AniDb">Its ID on AniDB.</param>
public record AnimeIds(
    int AniList,
    string Type,
    int? Tvdb = null,
    int? TvdbSeason = null,
    int TvdbOffset = 0,
    int? Tmdb = null,
    int? TmdbSeason = null,
    int TmdbOffset = 0,
    IReadOnlyList<int>? TmdbMovies = null,
    int? AniDb = null)
{
    /// <summary>Gets a value indicating whether it was in cinemas first: a library may have it as a season, and the notes about chapters as a film.</summary>
    public bool WasFilm { get; init; }

    /// <summary>
    /// Reads the list one entry at a time, keeping only the anime that can be linked to a library.
    /// </summary>
    /// <param name="json">The content of anime-list-mini.json.</param>
    /// <param name="cancellationToken">Stops the reading.</param>
    /// <returns>The entries.</returns>
    public static async Task<List<AnimeIds>> ReadAsync(Stream json, CancellationToken cancellationToken)
    {
        var result = new List<AnimeIds>();
        await foreach (var e in JsonSerializer.DeserializeAsyncEnumerable<Entry>(json, cancellationToken: cancellationToken).ConfigureAwait(false))
        {
            if (e?.AniList is not { } id || (e.Tvdb is null && e.Tmdb is null))
            {
                continue;
            }

            result.Add(new AnimeIds(
                id,
                e.Type ?? string.Empty,
                e.Tvdb,
                e.Season?.Tvdb,
                e.Offset?.Tvdb ?? 0,
                e.Tmdb?.Tv,
                e.Season?.Tmdb,
                e.Offset?.Tmdb ?? 0,
                e.Tmdb?.Movie,
                e.AniDb));
        }

        return result;
    }

    private sealed record Entry(
        [property: JsonPropertyName("type")] string? Type,
        [property: JsonPropertyName("anilist_id")] int? AniList,
        [property: JsonPropertyName("anidb_id")] int? AniDb,
        [property: JsonPropertyName("tvdb_id")] int? Tvdb,
        [property: JsonPropertyName("themoviedb_id")] TmdbIds? Tmdb,
        [property: JsonPropertyName("season")] Pair? Season,
        [property: JsonPropertyName("episode_offset")] Pair? Offset);

    private sealed record TmdbIds([property: JsonPropertyName("tv")] int? Tv, [property: JsonPropertyName("movie")] int[]? Movie);

    private sealed record Pair([property: JsonPropertyName("tvdb")] int? Tvdb, [property: JsonPropertyName("tmdb")] int? Tmdb);
}

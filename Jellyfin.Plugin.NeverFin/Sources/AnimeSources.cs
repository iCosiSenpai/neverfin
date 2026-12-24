using System.Globalization;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Jellyfin.Plugin.NeverFin.Sources;

/// <summary>
/// The questions NeverFin asks to its data sources.
/// </summary>
/// <param name="client">Makes the requests.</param>
public sealed class AnimeSources(SourceClient client)
{
    private const string Query = """
        query($ids:[Int]){Page(perPage:50){media(id_in:$ids){
          id type format status episodes chapters source isAdult siteUrl title{romaji english native} startDate{year month day}
          relations{edges{relationType(version:2) node{
            id type format status episodes chapters isAdult siteUrl title{romaji english native} startDate{year month day}}}}}}}
        """;

    private const int PageSize = 50;

    private static readonly JsonSerializerOptions _json = new(JsonSerializerDefaults.Web) { NumberHandling = JsonNumberHandling.AllowReadingFromString };
    private static readonly string[] _adultRatings = ["erotica", "pornographic"];
    private static readonly string[] _adultGenres = ["Hentai", "Adult"];

    /// <summary>
    /// Gets the lists that link the IDs of AniList, TheTVDB and TMDB.
    /// </summary>
    /// <param name="cancellationToken">Stops the request.</param>
    /// <returns>The lists.</returns>
    public async Task<List<AnimeIds>> GetIdsAsync(CancellationToken cancellationToken)
    {
        var content = await client.GetAsync(
            "anime-ids.json",
            TimeSpan.FromDays(2),
            TimeSpan.Zero,
            () => new HttpRequestMessage(HttpMethod.Get, "https://raw.githubusercontent.com/Fribb/anime-lists/master/anime-list-mini.json"),
            cancellationToken).ConfigureAwait(false);
        return await ParseAsync("Fribb/anime-lists", content, async s => (List<AnimeIds>?)await AnimeIds.ReadAsync(s, cancellationToken).ConfigureAwait(false)).ConfigureAwait(false) ?? [];
    }

    /// <summary>
    /// Gets anime from AniList, with one request.
    /// </summary>
    /// <param name="ids">Their IDs; the first 50 are asked for.</param>
    /// <param name="cancellationToken">Stops the request.</param>
    /// <returns>The anime by ID.</returns>
    public async Task<IReadOnlyDictionary<int, AniListMedia>> GetAnimeAsync(IEnumerable<int> ids, CancellationToken cancellationToken)
    {
        var asked = ids.Distinct().Take(PageSize).Order().ToArray();
        var name = Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(asked)))[..16];
        var content = await client.GetAsync(
            $"anilist-{name}.json",
            TimeSpan.FromHours(3),
            TimeSpan.FromSeconds(2.1),
            () => new HttpRequestMessage(HttpMethod.Post, "https://graphql.anilist.co") { Content = JsonContent.Create(new { query = Query, variables = new { ids = asked } }) },
            cancellationToken).ConfigureAwait(false);
        var answer = await ParseAsync("AniList", content, s => JsonSerializer.DeserializeAsync<GraphQl>(s, _json, cancellationToken).AsTask()).ConfigureAwait(false);
        return (answer?.Data?.Page?.Media ?? throw new SourceException("AniList", "the answer has no data")).ToDictionary(m => m.Id);
    }

    /// <summary>
    /// Gets what is known about a book: MangaUpdates when it answers, otherwise MangaBaka's copy.
    /// </summary>
    /// <param name="aniListId">The ID of the book on AniList.</param>
    /// <param name="cancellationToken">Stops the request.</param>
    /// <returns>The book, or null when nobody knows it.</returns>
    public async Task<BookData?> GetBookAsync(int aniListId, CancellationToken cancellationToken)
    {
        var id = aniListId.ToString(CultureInfo.InvariantCulture);
        var content = await client.GetAsync(
            $"mangabaka-{id}.json",
            TimeSpan.FromDays(1),
            TimeSpan.FromSeconds(1),
            () => new HttpRequestMessage(HttpMethod.Get, "https://api.mangabaka.org/v1/source/anilist/" + id),
            cancellationToken).ConfigureAwait(false);
        var found = (await ParseAsync("MangaBaka", content, s => JsonSerializer.DeserializeAsync<Baka>(s, _json, cancellationToken).AsTask()).ConfigureAwait(false))
            ?.Data?.Series?.FirstOrDefault();
        if (found is null)
        {
            return null;
        }

        var isAdult = _adultRatings.Contains(found.ContentRating);
        var isForEveryone = found.ContentRating == "safe";
        var copy = new BookData(
            "MangaBaka",
            new Uri("https://mangabaka.org/" + found.Id.ToString(CultureInfo.InvariantCulture)),
            found.Title ?? string.Empty,
            found.Type is { Length: > 0 } type ? char.ToUpperInvariant(type[0]) + type[1..] : string.Empty,
            found.Status == "completed",
            found.FinalVolume is { } volumes ? $"{volumes} Volumes" : string.Empty,
            null,
            found.Anime?.Start,
            found.Anime?.End,
            isAdult,
            isForEveryone,
            []);
        if (FromBase36(found.Source?.MangaUpdates?.Id) is not { } series)
        {
            return copy;
        }

        try
        {
            var book = await GetFromMangaUpdatesAsync(series, cancellationToken).ConfigureAwait(false);
            return book is null ? copy : book with { IsAdult = book.IsAdult || isAdult, IsForEveryone = isForEveryone };
        }
        catch (SourceException)
        {
            return copy;
        }
    }

    /// <summary>
    /// Turns the ID in the address of a MangaUpdates page into the one its API wants.
    /// </summary>
    /// <param name="id">The ID in base 36, such as "6z1uqw7".</param>
    /// <returns>The number, or null when it is not an ID.</returns>
    internal static long? FromBase36(string? id)
    {
        if (id is not { Length: > 0 and <= 12 } || !id.All(c => c is (>= '0' and <= '9') or (>= 'a' and <= 'z')))
        {
            return null;
        }

        return id.Aggregate(0L, (sum, c) => (sum * 36) + (c <= '9' ? c - '0' : c - 'a' + 10));
    }

    private static async Task<T?> ParseAsync<T>(string source, byte[]? content, Func<Stream, Task<T?>> read)
        where T : class
    {
        if (content is null)
        {
            return null;
        }

        try
        {
            using var stream = new MemoryStream(content);
            return await read(stream).ConfigureAwait(false);
        }
        catch (JsonException e)
        {
            throw new SourceException(source, "the answer cannot be read", e);
        }
    }

    private async Task<BookData?> GetFromMangaUpdatesAsync(long id, CancellationToken cancellationToken)
    {
        var content = await client.GetAsync(
            $"mangaupdates-{id}.json",
            TimeSpan.FromDays(1),
            TimeSpan.FromSeconds(3),
            () => new HttpRequestMessage(HttpMethod.Get, $"https://api.mangaupdates.com/v1/series/{id}"),
            cancellationToken).ConfigureAwait(false);
        var s = await ParseAsync("MangaUpdates", content, c => JsonSerializer.DeserializeAsync<Updates>(c, _json, cancellationToken).AsTask()).ConfigureAwait(false);
        return s?.Url is null ? null : new BookData(
            "MangaUpdates",
            s.Url,
            WebUtilityDecode(s.Title),
            s.Type ?? string.Empty,
            s.Completed == true,
            s.Status ?? string.Empty,
            s.LatestChapter,
            s.Anime?.Start,
            s.Anime?.End,
            s.Genres?.Any(g => _adultGenres.Contains(g.Genre)) == true,
            false,
            [.. (s.RelatedSeries ?? [])
                .Where(r => r is { RelatedSeriesName: not null, RelationType: "Sequel" or "Spin-Off" or "Side Story" })
                .Select(r => new RelatedBook(r.RelationType!, WebUtilityDecode(r.RelatedSeriesName)))]);
    }

    // MangaUpdates writes some titles with HTML entities.
    private static string WebUtilityDecode(string? text) => System.Net.WebUtility.HtmlDecode(text ?? string.Empty);

    private sealed record GraphQl(GraphQlData? Data);

    private sealed record GraphQlData(GraphQlPage? Page);

    private sealed record GraphQlPage(AniListMedia[]? Media);

    private sealed record Baka(BakaData? Data);

    private sealed record BakaData(BakaSeries[]? Series);

    private sealed record BakaSeries(
        int Id,
        string? Title,
        string? Type,
        string? Status,
        [property: JsonPropertyName("content_rating")] string? ContentRating,
        [property: JsonPropertyName("final_volume")] string? FinalVolume,
        AnimeText? Anime,
        BakaSource? Source);

    private sealed record BakaSource([property: JsonPropertyName("manga_updates")] BakaId? MangaUpdates);

    private sealed record BakaId(string? Id);

    private sealed record AnimeText(string? Start, string? End);

    private sealed record Updates(
        string? Title,
        Uri? Url,
        string? Type,
        string? Status,
        bool? Completed,
        [property: JsonPropertyName("latest_chapter")] int? LatestChapter,
        AnimeText? Anime,
        GenreName[]? Genres,
        [property: JsonPropertyName("related_series")] UpdatesRelated[]? RelatedSeries);

    private sealed record GenreName(string? Genre);

    private sealed record UpdatesRelated(
        [property: JsonPropertyName("relation_type")] string? RelationType,
        [property: JsonPropertyName("related_series_name")] string? RelatedSeriesName);
}

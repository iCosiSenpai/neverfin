using System.Globalization;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using Jellyfin.Plugin.NeverFin.Story;

namespace Jellyfin.Plugin.NeverFin.Sources;

/// <summary>
/// The questions NeverFin asks to its data sources.
/// </summary>
/// <param name="client">Makes the requests.</param>
/// <param name="time">The clock.</param>
public sealed class AnimeSources(SourceClient client, TimeProvider time)
{
    private const string Query = """
        query($ids:[Int]){Page(perPage:50){media(id_in:$ids){
          id type format status episodes chapters volumes countryOfOrigin source isAdult title{romaji english native} startDate{year month day}
          relations{edges{relationType(version:2) node{
            id type format status episodes chapters volumes countryOfOrigin isAdult title{romaji english native} startDate{year month day}}}}}}}
        """;

    private const string Search = """
        query($title:String){Page(perPage:12){media(search:$title,type:ANIME,isAdult:false,format_not:MUSIC){
          id type format status isAdult title{romaji english native} startDate{year month day}}}}
        """;

    private const string Names = """
        query($title:String){Page(perPage:12){media(search:$title,type:ANIME,format_not:MUSIC){
          id type format status isAdult title{romaji english native} synonyms startDate{year month day}}}}
        """;

    /// <summary>How many anime fit in one request.</summary>
    internal const int PageSize = 50;

    private const int MaxRelated = 3;

    private static readonly JsonSerializerOptions _json = new(JsonSerializerDefaults.Web) { NumberHandling = JsonNumberHandling.AllowReadingFromString };
    private static readonly string[] _adultGenres = ["Hentai", "Adult"];
    private static readonly string[] _relations = ["Sequel", "Spin-Off", "Side Story"];

    private Lists? _lists;

    /// <summary>
    /// Gets the lists that link the IDs of AniList, TheTVDB and TMDB.
    /// </summary>
    /// <param name="cancellationToken">Stops the request.</param>
    /// <returns>The lists.</returns>
    public async Task<IReadOnlyList<AnimeIds>> GetIdsAsync(CancellationToken cancellationToken)
    {
        // Every season asks for them: 6 MB to read again each time, about 1 to keep.
        if (_lists is { } lists && time.GetUtcNow() < lists.Until)
        {
            return lists.Ids;
        }

        var ids = await client.GetAsync(
            "anime-ids.json",
            TimeSpan.FromDays(2),
            TimeSpan.Zero,
            () => new HttpRequestMessage(HttpMethod.Get, "https://raw.githubusercontent.com/Fribb/anime-lists/master/anime-list-mini.json"),
            async s => await AnimeIds.ReadAsync(s, cancellationToken).ConfigureAwait(false) is { Count: > 0 } list ? list : throw new JsonException("no anime"),
            false,
            cancellationToken).ConfigureAwait(false);
        _lists = new Lists(ids!, time.GetUtcNow() + TimeSpan.FromHours(1));
        return ids!;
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
        return (await AskAniListAsync(Query, new { ids = asked }, cancellationToken).ConfigureAwait(false)).ToDictionary(m => m.Id);
    }

    /// <summary>
    /// Looks for anime by title, for somebody who then says which one they mean.
    /// </summary>
    /// <param name="title">What they wrote.</param>
    /// <param name="cancellationToken">Stops the request.</param>
    /// <returns>The anime, the closest first.</returns>
    /// <exception cref="SourceException">AniList did not answer.</exception>
    public async Task<IReadOnlyList<AniListMedia>> SearchAsync(string title, CancellationToken cancellationToken)
        => [.. (await AskAniListAsync(Search, new { title }, cancellationToken).ConfigureAwait(false)).Where(m => !m.IsAdult)];

    /// <summary>
    /// Finds which anime something in a library is, when it has no ID that says so.
    /// </summary>
    /// <param name="name">What the library knows about it.</param>
    /// <param name="cancellationToken">Stops the request.</param>
    /// <returns>Its ID on AniList; null when it is not certain.</returns>
    /// <exception cref="SourceException">AniList did not answer.</exception>
    public async Task<int?> RecogniseAsync(LibraryName name, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(name);
        try
        {
            foreach (var title in name.Titles)
            {
                if (name.Choose(await AskAniListAsync(Names, new { title }, cancellationToken).ConfigureAwait(false)) is { } found)
                {
                    return found;
                }
            }
        }
        catch (SourceException e)
        {
            e.IsAboutTitle = true;
            throw;
        }

        return null;
    }

    private async Task<AniListMedia[]> AskAniListAsync(string query, object variables, CancellationToken cancellationToken)
    {
        var name = Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(variables)))[..16];
        return (await client.GetAsync(
            (query == Search ? SourceClient.SearchPrefix : query == Names ? "names-" : "anilist-") + name + ".json",
            query == Names ? TimeSpan.FromDays(3) : TimeSpan.FromHours(3),
            TimeSpan.FromSeconds(2.1),
            () => new HttpRequestMessage(HttpMethod.Post, "https://graphql.anilist.co") { Content = JsonContent.Create(new { query, variables }) },
            async s => (await ReadAsync<GraphQl>(s, cancellationToken).ConfigureAwait(false)).Data?.Page?.Media ?? throw new JsonException("no data"),
            false,
            cancellationToken).ConfigureAwait(false))!;
    }

    /// <summary>
    /// Deletes the answers that nobody will need again.
    /// </summary>
    public void CleanUp() => client.CleanUp();

    /// <summary>
    /// Gets what is known about a book: MangaUpdates when it answers, otherwise MangaBaka's copy, otherwise the little AniList says.
    /// </summary>
    /// <param name="aniListId">The ID of the book on AniList.</param>
    /// <param name="listed">The book on AniList, when it is known.</param>
    /// <param name="cancellationToken">Stops the request.</param>
    /// <returns>The book, or null when nobody knows it.</returns>
    public async Task<BookData?> GetBookAsync(int aniListId, AniListMedia? listed, CancellationToken cancellationToken)
    {
        var id = aniListId.ToString(CultureInfo.InvariantCulture);
        var found = (await client.GetAsync(
            $"mangabaka-{id}.json",
            TimeSpan.FromDays(1),
            TimeSpan.FromSeconds(1),
            () => new HttpRequestMessage(HttpMethod.Get, "https://api.mangabaka.org/v1/source/anilist/" + id),
            async s => (await ReadAsync<Baka>(s, cancellationToken).ConfigureAwait(false)).Data?.Series ?? throw new JsonException("no data"),
            true,
            cancellationToken).ConfigureAwait(false))?.FirstOrDefault();
        if (found is null)
        {
            return listed is null ? null : FromAniList(listed);
        }

        // "Erotica" there is also Berserk and Goblin Slayer. AniList, which has only pornography for adults, has the last word;
        // whoever has a parental control sees only what is safe.
        var isAdult = found.ContentRating == "pornographic";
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
        if (found.Source?.MangaUpdates?.Id is not { } code || FromBase36(code) is not { } series)
        {
            return copy;
        }

        try
        {
            if (await GetPageAsync(series, cancellationToken).ConfigureAwait(false) is not { Title: not null } page)
            {
                return copy;
            }

            return new BookData(
                "MangaUpdates",
                page.Url is { IsAbsoluteUri: true, Scheme: "https", Host: "www.mangaupdates.com" } url ? url : new Uri("https://www.mangaupdates.com/series/" + code),
                Decode(page.Title),
                page.Type ?? string.Empty,
                BookLength.IsComplete(page.Status, page.Completed == true),
                page.Status ?? string.Empty,
                page.LatestChapter,
                page.Anime?.Start,
                page.Anime?.End,
                isAdult || IsPornographic(page),
                isForEveryone && !IsAdult(page),
                isAdult || IsPornographic(page) ? [] : await GetRelatedAsync(page, cancellationToken).ConfigureAwait(false));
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

    private static async Task<T> ReadAsync<T>(Stream content, CancellationToken cancellationToken)
        where T : class
        => await JsonSerializer.DeserializeAsync<T>(content, _json, cancellationToken).ConfigureAwait(false) ?? throw new JsonException("nothing");

    // MangaUpdates writes some titles with HTML entities.
    private static string Decode(string title) => System.Net.WebUtility.HtmlDecode(title);

    private static BookData FromAniList(AniListMedia book) => new(
        "AniList",
        new Uri("https://anilist.co/manga/" + book.Id.ToString(CultureInfo.InvariantCulture)),
        book.DisplayTitle,
        book.Format == "NOVEL" ? "Novel" : book.CountryOfOrigin switch { "KR" => "Manhwa", "CN" or "TW" => "Manhua", _ => "Manga" },
        book.Status == "FINISHED",
        book.Volumes is { } volumes ? $"{volumes} Volumes" : string.Empty,
        null,
        null,
        null,
        book.IsAdult,
        false,
        []);

    private static bool IsPornographic(Updates page) => page.Genres?.Any(g => g.Genre == "Hentai") == true;

    private static bool IsAdult(Updates page) => page.Genres?.Any(g => _adultGenres.Contains(g.Genre)) == true;

    private Task<Updates?> GetPageAsync(long id, CancellationToken cancellationToken) => client.GetAsync(
        $"mangaupdates-{id}.json",
        TimeSpan.FromDays(1),
        TimeSpan.FromSeconds(1),
        () => new HttpRequestMessage(HttpMethod.Get, $"https://api.mangaupdates.com/v1/series/{id}"),
        s => ReadAsync<Updates>(s, cancellationToken),
        true,
        cancellationToken);

    /// <summary>
    /// Gets the closest books of the same story. Their own pages are read too, because only there it says whether they are for adults.
    /// </summary>
    private async Task<IReadOnlyList<RelatedBook>> GetRelatedAsync(Updates page, CancellationToken cancellationToken)
    {
        var related = new List<RelatedBook>();
        foreach (var one in (page.RelatedSeries ?? []).Where(r => _relations.Contains(r.RelationType)).OrderBy(r => Array.IndexOf(_relations, r.RelationType)).Take(MaxRelated))
        {
            try
            {
                if (one.RelatedSeriesId is { } id && await GetPageAsync(id, cancellationToken).ConfigureAwait(false) is { Title: { } title } other && !IsAdult(other))
                {
                    related.Add(new RelatedBook(one.RelationType!, Decode(title)));
                }
            }
            catch (SourceException)
            {
                // It is an extra: without knowing what it is, it is not named.
            }
        }

        return related;
    }

    private sealed record Lists(IReadOnlyList<AnimeIds> Ids, DateTimeOffset Until);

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
        [property: JsonPropertyName("related_series_id")] long? RelatedSeriesId);
}

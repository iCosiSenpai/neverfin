using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Jellyfin.Plugin.NeverFin.Sources;
using Microsoft.Extensions.Logging.Abstractions;

namespace Jellyfin.Plugin.NeverFin.Tests;

/// <summary>
/// Answers like the data sources do, with answers they really gave on 2026-12-23.
/// </summary>
internal sealed class FakeSources : HttpMessageHandler, IHttpClientFactory
{
    private static readonly JsonArray _anime = JsonNode.Parse(Fixture("anilist.json"))!.AsArray();
    private static readonly JsonNode _books = JsonNode.Parse(Fixture("books.json"))!;

    /// <summary>Gets the addresses asked for.</summary>
    public List<string> Asked { get; } = [];

    /// <summary>Gets what to answer instead, by host.</summary>
    public Dictionary<string, Func<HttpResponseMessage>> Instead { get; } = [];

    /// <summary>Gets or sets a change to the AniList answer, for cases no real anime is in today.</summary>
    public Action<JsonNode>? ChangeAnime { get; set; }

    /// <summary>Gets anime that are not among the real answers.</summary>
    public List<JsonNode> Extra { get; } = [];

    /// <summary>Gets or sets a change to a MangaUpdates page, by its ID.</summary>
    public Action<string, JsonNode>? ChangeBook { get; set; }

    public static string Fixture(string name) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", name));

    public HttpClient CreateClient(string name) => new(this, false);

    /// <summary>Creates the sources with an empty folder and a clock that never makes the tests wait.</summary>
    public AnimeSources Create(string? folder = null, TimeProvider? time = null)
    {
        time ??= new FastClock();
        return new(new SourceClient(this, folder ?? Directory.CreateTempSubdirectory("neverfin").FullName, time, NullLogger.Instance), time);
    }

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var uri = request.RequestUri!;
        lock (Asked)
        {
            Asked.Add(uri.ToString());
        }

        if (Instead.TryGetValue(uri.Host, out var other))
        {
            return other();
        }

        var id = uri.Segments[^1];
        return uri.Host switch
        {
            "raw.githubusercontent.com" => Json(Fixture("anime-ids.json")),
            "graphql.anilist.co" => Json(Anime(await request.Content!.ReadAsStringAsync(cancellationToken))),
            "api.mangabaka.org" => Json(_books["mangabaka"]![id]?.ToJsonString()),
            "api.mangaupdates.com" => Json(Book(id)),
            _ => throw new HttpRequestException("unexpected host " + uri.Host),
        };
    }

    private static HttpResponseMessage Json(string? content)
        => content is null
            ? new HttpResponseMessage(HttpStatusCode.NotFound)
            : new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(content, Encoding.UTF8, "application/json") };

    private string? Book(string id)
    {
        var book = _books["mangaupdates"]![id]?.DeepClone();
        if (book is not null)
        {
            ChangeBook?.Invoke(id, book);
        }

        return book?.ToJsonString();
    }

    private string Anime(string request)
    {
        var variables = JsonNode.Parse(request)!["variables"]!;
        var ids = variables["ids"].Deserialize<int[]>();
        var title = (string?)variables["title"];
        bool IsAsked(JsonNode one) => ids?.Contains((int)one["id"]!) ?? one["title"]!.ToJsonString().Contains(title!, StringComparison.OrdinalIgnoreCase);
        var media = _anime.Concat(Extra).Where(m => IsAsked(m!)).Select(m => m!.DeepClone()).ToArray();
        foreach (var one in media)
        {
            ChangeAnime?.Invoke(one);
        }

        return new JsonObject { ["data"] = new JsonObject { ["Page"] = new JsonObject { ["media"] = new JsonArray(media) } } }.ToJsonString();
    }

    /// <summary>Time that runs a thousand times faster, so that polite pauses cost nothing.</summary>
    private sealed class FastClock : TimeProvider
    {
        private readonly DateTimeOffset _start = DateTimeOffset.UtcNow;

        public override DateTimeOffset GetUtcNow() => _start + ((DateTimeOffset.UtcNow - _start) * 1000);

        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
            => base.CreateTimer(callback, state, dueTime > TimeSpan.Zero ? dueTime / 1000 : dueTime, period);
    }
}

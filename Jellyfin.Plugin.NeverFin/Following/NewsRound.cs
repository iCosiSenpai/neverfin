using Jellyfin.Plugin.NeverFin.Delivery;
using Jellyfin.Plugin.NeverFin.Library;
using Jellyfin.Plugin.NeverFin.Sources;
using Jellyfin.Plugin.NeverFin.Storage;
using Jellyfin.Plugin.NeverFin.Story;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.NeverFin.Following;

/// <summary>
/// Looks for what is new about the series people follow. Each series has its own time: often when something is about to
/// happen, rarely when everything is over.
/// </summary>
/// <param name="store">Keeps the series.</param>
/// <param name="library">Knows what is in the library.</param>
/// <param name="sources">Gives the lists of IDs.</param>
/// <param name="resolver">Finds how things stand today.</param>
/// <param name="courier">Tells people.</param>
/// <param name="time">The clock.</param>
/// <param name="logger">The log.</param>
public sealed class NewsRound(Store store, ILibrary library, AnimeSources sources, StoryResolver resolver, Courier courier, TimeProvider time, ILogger<NewsRound> logger)
{
    /// <summary>Something is announced or on air.</summary>
    private static readonly TimeSpan _soon = TimeSpan.FromDays(1);

    /// <summary>Only the book goes on.</summary>
    private static readonly TimeSpan _sometimes = TimeSpan.FromDays(4);

    /// <summary>Everything is over, as far as anybody knows.</summary>
    private static readonly TimeSpan _rarely = TimeSpan.FromDays(14);

    /// <summary>
    /// Looks at the series whose time has come.
    /// </summary>
    /// <param name="progress">How far it has come, from 0 to 100.</param>
    /// <param name="cancellationToken">Stops the round.</param>
    /// <returns>A task.</returns>
    public async Task RunAsync(IProgress<double> progress, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(progress);
        sources.CleanUp();
        var followed = store.Read(s => s.Series.Where(x => x.IsFollowed).ToList());
        if (followed.Count == 0)
        {
            return;
        }

        var now = time.GetUtcNow();
        try
        {
            // What arrives in the library is seen here, without asking anybody, and does not have to wait.
            var ids = (await sources.GetIdsAsync(cancellationToken).ConfigureAwait(false)).GroupBy(i => i.AniList).ToDictionary(g => g.Key, g => g.First());
            bool IsHere(Guid user, int anime) => ids.TryGetValue(anime, out var id) && library.Find(user, id, null) is Presence.Visible or Presence.Seen;
            bool IsDue(Series series)
            {
                try
                {
                    // Without a channel nobody would hear the news: it waits until there is one.
                    return library.GetUser(series.UserId) is { IsDisabled: false } user
                        && !library.IsHidden(user, series)
                        && courier.CanReach(series.UserId)
                        && (series.NextCheck is null || series.NextCheck <= now || News.NotHere(series.Known).Any(a => IsHere(series.UserId, a)));
                }
                catch (Exception e)
                {
                    logger.LogError(e, "NeverFin could not look for {Title} in the library", series.Title);
                    return false;
                }
            }

            var due = followed
                .Where(IsDue)
                .GroupBy(x => x.Anime)
                .ToList();
            var done = 0;
            foreach (var some in due.Chunk(AnimeSources.PageSize))
            {
                // From a film, or from an earlier season, what comes next may be out of sight: every season of the story is looked at.
                var seasons = store.Read(s => some.SelectMany(g => g).ToDictionary(x => x, s.SameStory));
                var books = seasons.Values.SelectMany(x => x).Select(x => x.Anime).Distinct().ToDictionary(a => a, _ => (IReadOnlyList<int>)[]);
                foreach (var group in some)
                {
                    books[group.Key] = [.. group.SelectMany(x => BooksOf(seasons[x])).Distinct()];
                }

                var stories = await resolver.RefreshAsync(books, cancellationToken).ConfigureAwait(false);
                foreach (var series in some.SelectMany(g => g).Where(x => stories.ContainsKey(x.Anime)))
                {
                    try
                    {
                        Look(series, [.. seasons[series].Where(x => stories.ContainsKey(x.Anime))], stories, now, IsHere);
                    }
                    catch (Exception e)
                    {
                        // The others must not miss their news because of this one.
                        logger.LogError(e, "NeverFin could not look for news about {Title}", series.Title);
                    }
                }

                done += some.Length;
                progress.Report(100.0 * done / due.Count);
            }
        }
        catch (SourceException e)
        {
            logger.LogWarning("NeverFin will look for news again later: {Reason}", e.Message);
        }
    }

    private static IEnumerable<int> BooksOf(IReadOnlyList<Series> seasons) => seasons.Where(s => !s.IsRead).SelectMany(s => s.Books);

    private void Look(Series series, IReadOnlyList<Series> seasons, IReadOnlyDictionary<int, AnimeStory> stories, DateTimeOffset now, Func<Guid, int, bool> isHere)
    {
        if (library.GetUser(series.UserId) is not { } user)
        {
            return;
        }

        var books = BooksOf(seasons).ToHashSet();
        var today = stories[series.Anime] with
        {
            Watch = [.. stories[series.Anime].Watch.Concat(seasons.SelectMany(s => stories[s.Anime].Watch)).DistinctBy(w => w.Anime.Id)],
            Books = [.. stories[series.Anime].Books.Where(b => books.Contains(b.AniListId))],
        };

        // What they finished already is not news, whatever happens to it.
        var story = library.Tailor(series.UserId, user, News.LeaveOut(today, store.Read(s => s.FinishedBy(series.UserId)), series.IsRead), true);

        // A season that was finished before NeverFin came knows nothing: the first time, whatever there is counts as known.
        var expected = seasons.Where(s => s.NextCheck is not null || s.Known.Count > 0).SelectMany(s => stories[s.Anime].Watch).Select(w => w.Anime.Id).ToHashSet();
        var (news, known) = News.Compare(story, seasons.SelectMany(s => s.Known).Distinct(), now, expected.Contains, store.Read(s => s.ChoicesOf(series.UserId)).WantsNews);

        var pause = today.Watch.Any(w => w.Anime.Status is "NOT_YET_RELEASED" or "RELEASING") ? _soon : today.Books.Any(b => !b.Book.IsComplete) ? _sometimes : _rarely;
        var next = now + (pause * (0.85 + (Random.Shared.NextDouble() * 0.3))); // so that not everything comes on the same day
        courier.Tell(
            series with
            {
                // Whatever arrived is known now, also when there was nothing to say about it: it must not bring us back at every round.
                Known = [.. known, .. News.NotHere(known).Where(a => isHere(series.UserId, a)).Select(a => News.Anime(a) + ":here")],
                NextCheck = next,
            },
            [.. seasons.Select(s => s.Anime)],
            story with
            {
                Watch = [.. story.Watch.Where(w => news.ContainsKey(News.Anime(w.Anime.Id)))],
                Books = [.. story.Books.Where(b => news.ContainsKey(News.Book(b.AniListId)))],
            },
            news);
    }
}

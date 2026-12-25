using Jellyfin.Plugin.NeverFin.Library;
using Jellyfin.Plugin.NeverFin.Sources;
using Jellyfin.Plugin.NeverFin.Storage;
using Jellyfin.Plugin.NeverFin.Story;

namespace Jellyfin.Plugin.NeverFin.Following;

/// <summary>
/// Puts among the series of a person those that NeverFin did not see them finish.
/// </summary>
/// <param name="store">Keeps the series.</param>
/// <param name="library">Knows what they have seen.</param>
/// <param name="sources">Gives the lists of IDs.</param>
/// <param name="resolver">Finds which anime they are.</param>
/// <param name="time">The clock.</param>
public sealed class Shelf(Store store, ILibrary library, AnimeSources sources, StoryResolver resolver, TimeProvider time)
{
    /// <summary>The seasons and films that are looked at in one go, the latest ones.</summary>
    private const int MaxEarlier = 100;

    /// <summary>The anime one person may add by hand: each of them is looked at from time to time, for as long as it is there.</summary>
    internal const int MaxAdded = 200;

    /// <summary>How adding an anime went.</summary>
    public enum Outcome
    {
        /// <summary>There is no such anime.</summary>
        Unknown,

        /// <summary>It is followed.</summary>
        Added,

        /// <summary>This person added too many already.</summary>
        Full,
    }

    /// <summary>How adding what was finished earlier went.</summary>
    /// <param name="Added">The seasons and films that were added.</param>
    /// <param name="Left">Those that were not looked at yet.</param>
    /// <param name="Unclear">The titles of those that nobody can tell which season they are.</param>
    public sealed record Earlier(int Added, int Left, IReadOnlyList<string> Unclear);

    /// <summary>
    /// Follows an anime that somebody names: watched somewhere else, or not even out.
    /// </summary>
    /// <param name="userId">The user.</param>
    /// <param name="anime">The anime on AniList.</param>
    /// <param name="cancellationToken">Stops the request.</param>
    /// <returns>How it went.</returns>
    /// <exception cref="SourceException">AniList did not answer: try again later.</exception>
    public async Task<Outcome> AddAsync(Guid userId, int anime, CancellationToken cancellationToken)
    {
        if (store.Press(userId, anime, Series.Follow, true) is not null)
        {
            return Outcome.Added;
        }

        var (erasures, added) = store.Read(s => (store.Erasures, s.Series.Count(x => x.UserId == userId && x.IsAdded && x.IsFollowed)));
        if (added >= MaxAdded)
        {
            return Outcome.Full;
        }

        if (library.GetUser(userId) is not { } user || await resolver.MeetAsync(anime, cancellationToken).ConfigureAwait(false) is not { } met)
        {
            return Outcome.Unknown;
        }

        // The page says at once how things stand: only what happens from now on is news.
        var now = time.GetUtcNow();
        var known = News.Compare(library.Tailor(userId, user, met.Story, true), [], now, _ => false).Known;
        var series = new Series(userId, anime, met.Anime.DisplayTitle, null, now, met.Books, met.Story.Seasons, known) { IsFollowed = true, IsAdded = true };
        store.Change(s =>
        {
            if (store.Erasures != erasures)
            {
                return;
            }

            s.Remember(s.Recall(series));
            s.Press(userId, anime, Series.Follow, true); // also when they had left another season of it
        });
        return Outcome.Added;
    }

    /// <summary>
    /// Follows the anime a person had finished in this library before NeverFin came. Nothing is told about them now: the
    /// next look at each of them only learns how things stand.
    /// </summary>
    /// <param name="userId">The user.</param>
    /// <param name="cancellationToken">Stops the request.</param>
    /// <returns>How it went.</returns>
    /// <exception cref="SourceException">AniList did not answer: try again later.</exception>
    public async Task<Earlier> AddEarlierAsync(Guid userId, CancellationToken cancellationToken)
    {
        var erasures = store.Read(_ => store.Erasures);
        var ids = await sources.GetIdsAsync(cancellationToken).ConfigureAwait(false);
        var there = store.Read(s => s.Series.Where(x => x.UserId == userId && !x.IsAdded).Select(x => x.ItemId).ToHashSet());
        var all = library.Seen(userId)
            .Where(s => !there.Contains(s.Media.Id) && library.CanSee(userId, s.Media.Id) && SeasonMapping.Franchise(ids, s.Media.Finished).Count > 0)
            .DistinctBy(s => s.Media.Finished)
            .ToList();
        var seen = all.Take(MaxEarlier).ToList();
        var corrections = store.Read(s => seen.ToDictionary(x => x.Media.Finished, x => s.FindCorrection(x.Media)));
        var found = await resolver.IdentifyAsync(corrections, cancellationToken).ConfigureAwait(false);
        var added = 0;
        store.Change(s =>
        {
            if (store.Erasures != erasures)
            {
                return;
            }

            // The oldest first: of every story, the season that was seen last is the one that is followed.
            foreach (var (media, at) in seen.AsEnumerable().Reverse())
            {
                if (found.GetValueOrDefault(media.Finished) is not var (anime, books))
                {
                    continue;
                }

                if (s.Series.Find(x => x.UserId == userId && x.Anime == anime.Id && !x.IsAdded) is { } old)
                {
                    // The versions before 0.10.0 did not write which season of the library it was.
                    s.Series = s.Series.ConvertAll(x => x == old ? x with { ItemId = x.ItemId ?? media.Id } : x);
                    continue;
                }

                var linked = (anime.Relations?.Edges ?? []).Where(e => e is { RelationType: "SEQUEL" or "PREQUEL", Node.Type: "ANIME" }).Select(e => e.Node.Id);
                var series = s.Recall(new Series(userId, anime.Id, media.Title, media.Finished.Season, at, books, [.. linked], []) { IsFollowed = true, ItemId = media.Id });
                var last = s.SameStory(series).Where(x => !x.IsAdded && x.At > at).MaxBy(x => x.At);
                s.Remember(last is null ? series : series with { IsFollowed = false });
                if (last is not null && series.IsFollowed)
                {
                    s.Press(userId, last.Anime, Series.Follow, true);
                }

                added++;
            }
        });
        return new Earlier(added, all.Count - seen.Count, [.. seen.Where(x => found.TryGetValue(x.Media.Finished, out var one) && one is null).Select(x => x.Media.Title).Distinct()]);
    }
}

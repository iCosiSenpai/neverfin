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
public sealed class Shelf(Store store, ILibrary library, AnimeSources sources, StoryResolver resolver, Recognition recognition, TimeProvider time)
{
    /// <summary>The seasons and films that are looked at in one go, the latest ones.</summary>
    private const int MaxEarlier = 100;

    /// <summary>How long to wait for the titles that are being looked for.</summary>
    private static readonly TimeSpan _patience = TimeSpan.FromSeconds(20);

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

        var (erasures, added) = store.Read(s => (store.ErasuresOf(userId), s.Series.Count(x => x.UserId == userId && x.IsAdded && x.IsFollowed)));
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
            if (store.ErasuresOf(userId) != erasures)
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
        var erasures = store.ErasuresOf(userId);
        var ids = await sources.GetIdsAsync(cancellationToken).ConfigureAwait(false);
        var there = store.Read(s => s.Series.Where(x => x.UserId == userId && !x.IsAdded).Select(x => x.ItemId).ToHashSet());
        var seen = library.Seen(userId).Where(s => !there.Contains(s.Media.ItemId ?? Guid.Empty) && !library.IsHidden(userId, s.Media.Id)).ToList();
        var all = store.Read(s => seen.ConvertAll(x => (Media: s.Complete(x.Media), x.At, Correction: s.FindCorrection(x.Media))))
            .Where(x => x.Correction?.Anime is not null || x.Media.Finished is { Name: not null } or { AniDb: not null } or { Kin: not null } || SeasonMapping.Franchise(ids, x.Media.Finished).Count > 0)
            .DistinctBy(x => (x.Media.Finished, x.Correction))
            .ToList();

        // Looking for titles takes seconds each: here only those already recognised count, and the others next time.
        LibraryName? OnlyTitle((LibraryMedia Media, DateTimeOffset At, Correction? Correction) x)
            => x.Correction?.Anime is null && x.Media.Finished is { AniDb: null, Kin: null } && SeasonMapping.Franchise(ids, x.Media.Finished).Count == 0 ? x.Media.Finished.Name : null;
        var titles = all.Select(OnlyTitle).OfType<LibraryName>().Distinct().ToList();
        recognition.Look(titles);
        await recognition.WaitAsync(_patience, cancellationToken).ConfigureAwait(false);
        var known = recognition.Look(titles);
        var waiting = recognition.IsWorking || recognition.IsPaused ? titles.Count(n => !known.ContainsKey(n)) : 0;
        all.RemoveAll(x => OnlyTitle(x) is { } name && known.GetValueOrDefault(name) is null);
        if (all.Count == 0 && waiting > 0 && recognition.IsPaused)
        {
            throw new SourceException("AniList", "the titles have to wait");
        }

        // Those the admin still has to say something about wait at the end: they must not take the place of the others every time.
        var stuck = store.Read(s => s.Unclear.Select(u => u.ItemId).ToHashSet());
        var isStuck = all.ToLookup(x => x.Correction?.Anime is null && x.Media.ItemId is { } id && stuck.Contains(id));
        var some = isStuck[false].Concat(isStuck[true]).Take(MaxEarlier).ToList();
        var found = await resolver.IdentifyAsync(some.ToDictionary(x => x.Media, x => x.Correction), cancellationToken).ConfigureAwait(false);
        var added = new Dictionary<int, Series>();
        var unclear = some.Where(x => found.TryGetValue(x.Media, out var one) && one is null).Select(x => x.Media).ToList();
        store.Change(s =>
        {
            if (store.ErasuresOf(userId) != erasures)
            {
                return;
            }

            foreach (var (media, at, _) in some)
            {
                if (found.GetValueOrDefault(media) is not var (anime, books))
                {
                    continue;
                }

                if (s.Series.Find(x => x.UserId == userId && x.Anime == anime.Id && !x.IsAdded) is { } old)
                {
                    // The versions before 0.10.0 did not write which season of the library it was, and a library made again has other IDs.
                    s.Series = s.Series.ConvertAll(x => x == old ? x with { ItemId = media.ItemId ?? x.ItemId } : x);
                    continue;
                }

                var linked = (anime.Relations?.Edges ?? []).Where(e => e is { RelationType: "SEQUEL" or "PREQUEL", Node.Type: "ANIME" }).Select(e => e.Node.Id);
                added.TryAdd(anime.Id, new Series(userId, anime.Id, media.Title, media.Finished.Season, at, books, [.. linked], []) { ItemId = media.ItemId });
            }

            s.RememberEarlier(userId, [.. added.Values]);

            // The admin finds them where the others that need a word are.
            foreach (var (media, _, _) in some.Where(m => found.ContainsKey(m.Media)))
            {
                s.SetUnclear(media, found[media] is null);
            }
        });
        return new Earlier(added.Count, Math.Max(0, isStuck[false].Count() - some.Count) + waiting, [.. unclear.Select(m => m.Title).Distinct()]);
    }
}

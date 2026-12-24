namespace Jellyfin.Plugin.NeverFin.Watching;

/// <summary>
/// Holds what a person marks as watched by hand until they stop. One season is news; many at once are
/// someone tidying up, and get no message.
/// </summary>
/// <param name="quiet">How long without new marks means that the person has stopped.</param>
public sealed class MarkCollector(TimeSpan quiet)
{
    private readonly Dictionary<Guid, (DateTimeOffset Latest, Dictionary<Guid, Guid> Seasons)> _marks = [];

    /// <summary>Gets a value indicating whether something is waiting.</summary>
    public bool IsEmpty => _marks.Count == 0;

    /// <summary>
    /// Adds a mark.
    /// </summary>
    /// <param name="userId">The user.</param>
    /// <param name="mediaId">The season or film.</param>
    /// <param name="lastItemId">The item, when it is the last of its season; otherwise null.</param>
    /// <param name="now">The time.</param>
    public void Add(Guid userId, Guid mediaId, Guid? lastItemId, DateTimeOffset now)
    {
        var seasons = _marks.TryGetValue(userId, out var marks) ? marks.Seasons : [];
        if (lastItemId is { } last)
        {
            seasons[mediaId] = last;
        }
        else
        {
            seasons.TryAdd(mediaId, Guid.Empty);
        }

        _marks[userId] = (now, seasons);
    }

    /// <summary>
    /// Takes the seasons of the people who have stopped marking.
    /// </summary>
    /// <param name="now">The time.</param>
    /// <returns>The user and the last item of the one season they marked to its end.</returns>
    public IReadOnlyList<(Guid UserId, Guid ItemId)> Take(DateTimeOffset now)
    {
        var done = _marks.Where(m => now - m.Value.Latest >= quiet).ToList();
        foreach (var (user, _) in done)
        {
            _marks.Remove(user);
        }

        return [.. done
            .Where(m => m.Value.Seasons.Count == 1)
            .Select(m => (m.Key, m.Value.Seasons.Values.Single()))
            .Where(m => m.Item2 != Guid.Empty)];
    }
}

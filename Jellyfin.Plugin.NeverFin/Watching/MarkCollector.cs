namespace Jellyfin.Plugin.NeverFin.Watching;

/// <summary>
/// Holds what a person marks as watched by hand until they stop. One season is news; many at once are
/// someone tidying up, and get no message.
/// </summary>
/// <param name="quiet">How long without new marks means that the person has stopped.</param>
public sealed class MarkCollector(TimeSpan quiet)
{
    private readonly Dictionary<Guid, (DateTimeOffset Latest, Dictionary<Season, Mark> Seasons)> _marks = [];

    /// <summary>Gets a value indicating whether something is waiting.</summary>
    public bool IsEmpty => _marks.Count == 0;

    /// <summary>
    /// Adds a mark. Only the furthest episode of each season is kept: Jellyfin tells them one by one, and there can be a thousand.
    /// </summary>
    /// <param name="userId">The user.</param>
    /// <param name="season">The season.</param>
    /// <param name="mark">What was marked.</param>
    /// <param name="now">The time.</param>
    public void Add(Guid userId, Season season, Mark mark, DateTimeOffset now)
    {
        var seasons = _marks.TryGetValue(userId, out var marks) ? marks.Seasons : [];
        if (!seasons.TryGetValue(season, out var furthest) || mark.Number > furthest.Number)
        {
            seasons[season] = mark;
        }

        _marks[userId] = (now, seasons);
    }

    /// <summary>
    /// Forgets a season when its furthest mark is taken back: it was a mistake.
    /// </summary>
    /// <param name="userId">The user.</param>
    /// <param name="season">The season.</param>
    /// <param name="itemId">What is not watched any more.</param>
    public void Remove(Guid userId, Season season, Guid itemId)
    {
        if (_marks.TryGetValue(userId, out var marks) && marks.Seasons.TryGetValue(season, out var furthest) && furthest.ItemId == itemId)
        {
            marks.Seasons.Remove(season);
        }
    }

    /// <summary>
    /// Takes what was marked by the people who have stopped marking.
    /// </summary>
    /// <param name="now">The time.</param>
    /// <returns>The user and the furthest item of the one season they marked.</returns>
    public IReadOnlyList<(Guid UserId, Guid ItemId)> Take(DateTimeOffset now)
    {
        var done = _marks.Where(m => now - m.Value.Latest >= quiet).ToList();
        foreach (var (user, _) in done)
        {
            _marks.Remove(user);
        }

        return [.. done.Where(m => m.Value.Seasons.Count == 1).Select(m => (m.Key, m.Value.Seasons.Values.Single().ItemId))];
    }

    /// <summary>A season, or a film.</summary>
    /// <param name="Id">The series, or the film.</param>
    /// <param name="Number">The number of the season; null for a film.</param>
    public readonly record struct Season(Guid Id, int? Number);

    /// <summary>An item that was marked.</summary>
    /// <param name="ItemId">The episode, or the film.</param>
    /// <param name="Number">The number of the episode; 0 for a film.</param>
    public readonly record struct Mark(Guid ItemId, int Number);
}

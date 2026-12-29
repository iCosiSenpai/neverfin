using System.Collections.Concurrent;

namespace Jellyfin.Plugin.NeverFin.Api;

/// <summary>
/// Limits how many things one person may ask the data sources, at once and in an hour. The line in front of them is the
/// same for everybody, the message of who has just finished a season included.
/// </summary>
/// <param name="time">The clock.</param>
public sealed class Crowd(TimeProvider time)
{
    private const int MaxTogether = 4;

    /// <summary>More than anybody looks for by hand.</summary>
    internal const int MaxPerHour = 100;

    private readonly ConcurrentDictionary<Guid, Taken> _people = new();

    /// <summary>
    /// Takes a place in the line.
    /// </summary>
    /// <param name="userId">The user.</param>
    /// <returns>The place, to be given back; null when this person has them all already.</returns>
    public IDisposable? Enter(Guid userId)
    {
        var taken = _people.GetOrAdd(userId, _ => new Taken());
        if (Interlocked.Increment(ref taken.Count) <= MaxTogether)
        {
            return new Place(taken);
        }

        Interlocked.Decrement(ref taken.Count);
        return null;
    }

    /// <summary>
    /// Counts a question about something nobody may have asked before, such as a title.
    /// </summary>
    /// <param name="userId">The user.</param>
    /// <returns>Whether they may still ask in this hour.</returns>
    public bool MayAsk(Guid userId)
    {
        var asked = _people.GetOrAdd(userId, _ => new Taken()).Asked;
        lock (asked)
        {
            var now = time.GetUtcNow();
            while (asked.TryPeek(out var first) && now - first >= TimeSpan.FromHours(1))
            {
                asked.Dequeue();
            }

            if (asked.Count >= MaxPerHour)
            {
                return false;
            }

            asked.Enqueue(now);
            return true;
        }
    }

    private sealed class Taken
    {
        public int Count;

        public Queue<DateTimeOffset> Asked { get; } = [];
    }

    private sealed class Place(Taken taken) : IDisposable
    {
        public void Dispose() => Interlocked.Decrement(ref taken.Count);
    }
}

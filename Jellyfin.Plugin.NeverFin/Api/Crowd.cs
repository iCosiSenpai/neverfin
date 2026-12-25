using System.Collections.Concurrent;

namespace Jellyfin.Plugin.NeverFin.Api;

/// <summary>
/// Limits how many things one person may ask the data sources at once. The line in front of them is the same for
/// everybody, the message of who has just finished a season included.
/// </summary>
public sealed class Crowd
{
    private const int MaxTogether = 4;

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

    private sealed class Taken
    {
        public int Count;
    }

    private sealed class Place(Taken taken) : IDisposable
    {
        public void Dispose() => Interlocked.Decrement(ref taken.Count);
    }
}

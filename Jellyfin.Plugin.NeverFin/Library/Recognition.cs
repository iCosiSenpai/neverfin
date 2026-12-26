using System.Collections.Concurrent;
using Jellyfin.Plugin.NeverFin.Sources;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.NeverFin.Library;

/// <summary>
/// Recognises by title the series of a library that have no ID, a few seconds each and without anybody waiting for it.
/// The answers stay on disk, so the season that is finished one day finds its own ready.
/// </summary>
/// <param name="sources">The data sources.</param>
/// <param name="time">The clock.</param>
/// <param name="logger">The log.</param>
public sealed class Recognition(AnimeSources sources, TimeProvider time, ILogger<Recognition> logger) : IDisposable
{
    /// <summary>A library where nothing has an ID is not a library of anime.</summary>
    private const int MaxAtOnce = 200;

    /// <summary>What AniList does not know today, it may know tomorrow.</summary>
    private static readonly TimeSpan _again = TimeSpan.FromDays(1);

    private readonly ConcurrentDictionary<LibraryName, (int? Anime, DateTimeOffset At)> _known = new();
    private readonly CancellationTokenSource _stop = new();
    private readonly Lock _gate = new();
    private Task _work = Task.CompletedTask;

    /// <summary>
    /// Tells what is known about some names, and looks for the others in the meantime.
    /// </summary>
    /// <param name="names">The names.</param>
    /// <returns>For each its ID on AniList, null when it was not recognised; those still to be looked for are missing.</returns>
    public IReadOnlyDictionary<LibraryName, int?> Look(IReadOnlyCollection<LibraryName> names)
    {
        ArgumentNullException.ThrowIfNull(names);
        var missing = names.Where(n => !_known.TryGetValue(n, out var known) || (known.Anime is null && time.GetUtcNow() - known.At > _again)).Distinct().Take(MaxAtOnce).ToList();
        lock (_gate)
        {
            if (missing.Count > 0 && _work.IsCompleted && !_stop.IsCancellationRequested)
            {
                _work = Task.Run(() => WorkAsync(missing));
            }
        }

        return names.Where(_known.ContainsKey).Distinct().ToDictionary(n => n, n => _known[n].Anime);
    }

    /// <summary>Gets a value indicating whether some names are being looked for right now.</summary>
    public bool IsWorking => !_work.IsCompleted;

    /// <inheritdoc />
    public void Dispose()
    {
        _stop.Cancel();
        _stop.Dispose();
    }

    private async Task WorkAsync(List<LibraryName> names)
    {
        try
        {
            foreach (var name in names)
            {
                _known[name] = (await sources.RecogniseAsync(name, _stop.Token).ConfigureAwait(false), time.GetUtcNow());
            }
        }
        catch (SourceException e)
        {
            logger.LogInformation("NeverFin will look for the other titles later: {Reason}", e.Message);
        }
        catch (Exception e) when (e is OperationCanceledException or ObjectDisposedException)
        {
            // The server is stopping.
        }
    }
}

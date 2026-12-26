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

    /// <summary>Titles change and libraries too: what is not kept here is still on disk.</summary>
    private const int MaxKnown = 5000;

    /// <summary>What AniList does not know today, it may know tomorrow.</summary>
    private static readonly TimeSpan _again = TimeSpan.FromDays(1);

    /// <summary>When AniList does not answer, asking again at once does not help.</summary>
    private static readonly TimeSpan _pause = TimeSpan.FromMinutes(15);

    private readonly ConcurrentDictionary<LibraryName, (int? Anime, DateTimeOffset At)> _known = new();
    private readonly Lock _gate = new();
    private CancellationTokenSource _stop = new();
    private Task _work = Task.CompletedTask;
    private DateTimeOffset _until;

    /// <summary>Gets a value indicating whether some names are being looked for right now.</summary>
    public bool IsWorking => !_work.IsCompleted;

    /// <summary>Gets a value indicating whether AniList did not answer a moment ago, and the names wait.</summary>
    public bool IsPaused => time.GetUtcNow() < _until;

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
            if (missing.Count > 0 && _work.IsCompleted && !IsPaused && !_stop.IsCancellationRequested)
            {
                var token = _stop.Token;
                _work = Task.Run(() => WorkAsync(missing, token), CancellationToken.None);
            }
        }

        return names.Where(_known.ContainsKey).Distinct().ToDictionary(n => n, n => _known[n].Anime);
    }

    /// <summary>
    /// Waits for the names that are being looked for, but not for long.
    /// </summary>
    /// <param name="atMost">How long.</param>
    /// <param name="cancellationToken">Stops the wait, not the work.</param>
    /// <returns>A task.</returns>
    public Task WaitAsync(TimeSpan atMost, CancellationToken cancellationToken) => Task.WhenAny(_work, Task.Delay(atMost, cancellationToken));

    /// <summary>
    /// Stops looking, for whoever does not want their titles to go out any more, and forgets what it knew.
    /// </summary>
    /// <returns>A task that ends when nothing else will be asked.</returns>
    public async Task ForgetAsync()
    {
        Task work;
        lock (_gate)
        {
            _stop.Cancel();
            _stop.Dispose();
            _stop = new CancellationTokenSource();
            work = _work;
        }

        await work.ConfigureAwait(false);
        _known.Clear();
        _until = default;
    }

    /// <inheritdoc />
    public void Dispose()
    {
        _stop.Cancel();
        _stop.Dispose();
    }

    private async Task WorkAsync(List<LibraryName> names, CancellationToken stop)
    {
        try
        {
            foreach (var name in names)
            {
                stop.ThrowIfCancellationRequested();
                if (_known.Count >= MaxKnown)
                {
                    _known.Clear();
                }

                _known[name] = (await sources.RecogniseAsync(name, stop).ConfigureAwait(false), time.GetUtcNow());
            }
        }
        catch (Exception e) when (e is OperationCanceledException or ObjectDisposedException)
        {
            // The server is stopping, or they do not want it any more.
        }
        catch (Exception e)
        {
            // Nobody waits for this: also a disk that is full must not reach who asks to stop.
            _until = time.GetUtcNow() + _pause;
            logger.LogInformation("NeverFin will look for the other titles later: {Reason}", e.Message);
        }
    }
}

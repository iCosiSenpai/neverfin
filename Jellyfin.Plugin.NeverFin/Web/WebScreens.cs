using Jellyfin.Plugin.NeverFin.Messages;

namespace Jellyfin.Plugin.NeverFin.Web;

/// <summary>
/// Where a page of Jellyfin that has just closed a video, and the message about what was watched, meet. Whoever comes
/// first waits for the other. Nothing is saved: a message nobody comes for goes back to who brought it.
/// </summary>
public sealed class WebScreens
{
    /// <summary>More browsers than anyone closes a video in at the same time.</summary>
    private const int MaxPages = 10;

    private readonly Lock _lock = new();
    private readonly Dictionary<(Guid UserId, string Device), (string? Language, TaskCompletionSource<ScreenMessage?> Answer)> _pages = [];
    private readonly Dictionary<(Guid UserId, string Device), (Func<string?, ScreenMessage> Write, TaskCompletionSource Taken)> _messages = [];

    /// <summary>Gets or sets a value indicating whether Jellyfin's page has the script that comes for the messages.</summary>
    public bool IsInstalled { get; set; }

    /// <summary>Gets a value indicating whether pages come for the messages: the script is there and the admin wants it.</summary>
    public bool IsOn => IsInstalled && WebClient.IsWanted;

    /// <summary>
    /// Waits for a message, on behalf of a page.
    /// </summary>
    /// <param name="userId">Who is signed in.</param>
    /// <param name="device">Their browser.</param>
    /// <param name="language">The language of the page.</param>
    /// <param name="patience">How long to wait.</param>
    /// <param name="cancellationToken">The page is gone.</param>
    /// <returns>The message; null when none came, or when too many pages are waiting.</returns>
    public async Task<ScreenMessage?> WaitAsync(Guid userId, string device, string? language, TimeSpan patience, CancellationToken cancellationToken)
    {
        var key = (userId, device);
        TaskCompletionSource<ScreenMessage?> page;
        lock (_lock)
        {
            if (_messages.Remove(key, out var ready))
            {
                ready.Taken.SetResult();
                return ready.Write(language);
            }

            // One page for each browser: the one that asked before has been left.
            if (_pages.Remove(key, out var before))
            {
                before.Answer.SetResult(null);
            }

            // The device is what the page says it is: a script could make up as many as it likes.
            if (_pages.Keys.Count(k => k.UserId == userId) >= MaxPages)
            {
                return null;
            }

            page = new(TaskCreationOptions.RunContinuationsAsynchronously);
            _pages[key] = (language, page);
        }

        await Task.WhenAny(page.Task, Task.Delay(patience, cancellationToken)).ConfigureAwait(false);
        lock (_lock)
        {
            if (!page.Task.IsCompleted)
            {
                _pages.Remove(key);
                return null;
            }
        }

        return await page.Task.ConfigureAwait(false);
    }

    /// <summary>
    /// Gives a message to the page of a person.
    /// </summary>
    /// <param name="userId">The person.</param>
    /// <param name="device">The browser that played the video.</param>
    /// <param name="write">Writes the message, given the language of the page.</param>
    /// <param name="patience">How long to wait for the page; nothing when it may not be one that comes.</param>
    /// <param name="cancellationToken">Stops the wait.</param>
    /// <returns>Whether a page took it.</returns>
    public async Task<bool> ShowAsync(Guid userId, string device, Func<string?, ScreenMessage> write, TimeSpan patience, CancellationToken cancellationToken)
    {
        var key = (userId, device);
        var taken = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        lock (_lock)
        {
            if (_pages.Remove(key, out var page))
            {
                page.Answer.SetResult(write(page.Language));
                return true;
            }

            if (patience <= TimeSpan.Zero)
            {
                return false;
            }

            _messages[key] = (write, taken);
        }

        await Task.WhenAny(taken.Task, Task.Delay(patience, cancellationToken)).ConfigureAwait(false);
        lock (_lock)
        {
            if (!taken.Task.IsCompleted)
            {
                _messages.Remove(key);
                return false;
            }
        }

        return true;
    }
}

/// <summary>A message for a page of Jellyfin.</summary>
/// <param name="Language">Its language.</param>
/// <param name="Message">The message.</param>
/// <param name="IsReached">They have a channel, so what they follow has somewhere to be told.</param>
public sealed record ScreenMessage(string Language, Message Message, bool IsReached);

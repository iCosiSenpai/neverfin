using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Jellyfin.Plugin.NeverFin.Channels;
using Jellyfin.Plugin.NeverFin.Localization;
using Jellyfin.Plugin.NeverFin.Messages;
using Jellyfin.Plugin.NeverFin.Storage;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.NeverFin.Telegram;

/// <summary>Where the linking of a chat stands.</summary>
public enum LinkState
{
    /// <summary>Waiting for the person to press Start.</summary>
    Waiting,

    /// <summary>Done.</summary>
    Linked,

    /// <summary>Nobody pressed Start in time.</summary>
    Expired,

    /// <summary>Telegram refused.</summary>
    Failed,
}

/// <summary>
/// An attempt to link a chat.
/// </summary>
/// <param name="UserId">The Jellyfin user.</param>
/// <param name="Url">The address that opens the bot with the code.</param>
/// <param name="ExpiresAt">When the code stops working.</param>
/// <param name="State">Where it stands.</param>
/// <param name="Problem">Why it failed.</param>
public sealed record LinkAttempt(Guid UserId, Uri Url, DateTimeOffset ExpiresAt, LinkState State, ChannelProblem? Problem = null);

/// <summary>
/// Links Telegram chats to Jellyfin users, also several at once. A code is random, works once and for a few
/// minutes, and lives only in memory. The bot listens to messages only while a code is waiting.
/// </summary>
/// <param name="telegram">Telegram.</param>
/// <param name="store">Keeps the links.</param>
/// <param name="localizer">The texts.</param>
/// <param name="time">The clock.</param>
/// <param name="logger">The log.</param>
public sealed class TelegramLinker(TelegramClient telegram, Store store, Localizer localizer, TimeProvider time, ILogger<TelegramLinker> logger) : IDisposable
{
    /// <summary>How long a code works.</summary>
    public static readonly TimeSpan CodeLife = TimeSpan.FromMinutes(10);

    private const string StartCommand = "/start ";

    private readonly Lock _lock = new();
    private readonly Dictionary<Guid, (LinkAttempt Attempt, byte[] Code)> _attempts = [];
    private CancellationTokenSource _stop = new();
    private Task _listening = Task.CompletedTask;
    private bool _isListening;
    private long _offset;

    /// <summary>
    /// Gets the latest attempt of a user.
    /// </summary>
    /// <param name="userId">The user.</param>
    /// <returns>The attempt, or null.</returns>
    public LinkAttempt? Find(Guid userId)
    {
        lock (_lock)
        {
            return _attempts.TryGetValue(userId, out var found) ? found.Attempt : null;
        }
    }

    /// <summary>
    /// Starts a new attempt; an earlier one of the same user stops working at once.
    /// </summary>
    /// <param name="userId">The Jellyfin user to link.</param>
    /// <param name="bot">The name of the bot, without the @.</param>
    /// <returns>The attempt.</returns>
    public LinkAttempt Start(Guid userId, string bot)
    {
        lock (_lock)
        {
            var code = RandomNumberGenerator.GetHexString(32, true);
            var attempt = new LinkAttempt(userId, new Uri($"https://t.me/{bot}?start={code}"), time.GetUtcNow() + CodeLife, LinkState.Waiting);
            _attempts[userId] = (attempt, Encoding.UTF8.GetBytes(code));
            if (!_isListening)
            {
                _isListening = true;
                _listening = ListenAsync(_stop.Token);
            }

            return attempt;
        }
    }

    /// <summary>
    /// Stops waiting for everybody, for example because the bot changes.
    /// </summary>
    /// <returns>A task.</returns>
    public async Task CancelAsync()
    {
        Task listening;
        lock (_lock)
        {
            _attempts.Clear();
            _stop.Cancel();
            listening = _listening;
        }

        await listening.ConfigureAwait(false);
        lock (_lock)
        {
            if (_stop.IsCancellationRequested && !_isListening)
            {
                _stop.Dispose();
                _stop = new CancellationTokenSource();
                _offset = 0;
            }
        }
    }

    /// <summary>
    /// Stops waiting for a user: the code they have is worth nothing from now on.
    /// </summary>
    /// <param name="userId">The user.</param>
    public void Cancel(Guid userId)
    {
        lock (_lock)
        {
            _attempts.Remove(userId);
        }
    }

    /// <inheritdoc />
    public void Dispose()
    {
        _stop.Cancel();
        _stop.Dispose();
    }

    private async Task ListenAsync(CancellationToken cancellationToken)
    {
        await Task.Yield();
        try
        {
            while (Next() is { } left)
            {
                if (TelegramChannel.Bot(store.Settings(TelegramChannel.Key)) is not { } bot)
                {
                    Finish(LinkState.Expired, null);
                    continue;
                }

                try
                {
                    await ReadAllAsync(bot, (int)Math.Clamp(left.TotalSeconds, 1, 20), cancellationToken).ConfigureAwait(false);
                    if (!IsWaiting())
                    {
                        await AcknowledgeAsync(bot, cancellationToken).ConfigureAwait(false);
                    }
                }
                catch (ChannelException e) when (e.Problem is ChannelProblem.Unreachable or ChannelProblem.Wait)
                {
                    logger.LogWarning("NeverFin cannot hear from Telegram: {Reason}", e.Message);
                    await Task.Delay(e.RetryAfter ?? TimeSpan.FromSeconds(3), time, cancellationToken).ConfigureAwait(false);
                }
                catch (ChannelException e)
                {
                    logger.LogWarning("NeverFin stopped waiting for Telegram: {Reason}", e.Message);
                    Finish(LinkState.Failed, e.Problem);
                }
            }
        }
        catch (OperationCanceledException)
        {
            // Someone cancelled, or the server is stopping.
            Stopped();
        }
        catch (Exception e)
        {
            logger.LogError(e, "NeverFin stopped waiting for Telegram");
            Finish(LinkState.Failed, ChannelProblem.Other);
            Stopped();
        }
    }

    /// <summary>
    /// Gets how long to listen: until the last code expires. Null when nobody is waiting; then the listener is over.
    /// </summary>
    private TimeSpan? Next()
    {
        lock (_lock)
        {
            var now = time.GetUtcNow();
            foreach (var (user, (attempt, _)) in _attempts.Where(a => a.Value.Attempt.State == LinkState.Waiting && a.Value.Attempt.ExpiresAt <= now).ToList())
            {
                _attempts[user] = (attempt with { State = LinkState.Expired }, []);
            }

            var waiting = _attempts.Values.Where(a => a.Attempt.State == LinkState.Waiting).ToList();
            _isListening = waiting.Count > 0;
            return _isListening ? waiting.Max(a => a.Attempt.ExpiresAt) - now : null;
        }
    }

    private bool IsWaiting()
    {
        lock (_lock)
        {
            return _attempts.Values.Any(a => a.Attempt.State == LinkState.Waiting);
        }
    }

    private void Stopped()
    {
        lock (_lock)
        {
            _isListening = false;
        }
    }

    private async Task ReadAllAsync(TelegramBot bot, int seconds, CancellationToken cancellationToken)
    {
        foreach (var update in await telegram.GetUpdatesAsync(bot, _offset, seconds, cancellationToken).ConfigureAwait(false))
        {
            _offset = update.UpdateId + 1;
            await ReadAsync(bot, update.Message, cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// Tells Telegram that the last messages were read, so they do not come back next time.
    /// </summary>
    private async Task AcknowledgeAsync(TelegramBot bot, CancellationToken cancellationToken)
    {
        try
        {
            await ReadAllAsync(bot, 0, cancellationToken).ConfigureAwait(false);
        }
        catch (ChannelException e)
        {
            // The chat is linked all the same: an old "/start" will only be answered twice.
            logger.LogInformation("Telegram may repeat the last message: {Reason}", e.Message);
        }
    }

    private async Task ReadAsync(TelegramBot bot, TelegramMessage? message, CancellationToken cancellationToken)
    {
        if (message is not { Chat.Type: "private", Text: { } text, From: { } from } || !text.StartsWith("/start", StringComparison.Ordinal))
        {
            return;
        }

        var linked = TakeCode(text.StartsWith(StartCommand, StringComparison.Ordinal) ? text[StartCommand.Length..].Trim() : string.Empty);
        if (linked is { } user)
        {
            var name = from.Username is { Length: > 0 } username ? "@" + username : from.FirstName ?? string.Empty;
            store.Change(s => s.Connect(new Connection(user, TelegramChannel.Key, message.Chat.Id.ToString(CultureInfo.InvariantCulture), name, from.LanguageCode, time.GetUtcNow())));
            Finish(LinkState.Linked, null, user);
        }

        try
        {
            var answer = Message.Notice(localizer.Get(localizer.Choose(from.LanguageCode), linked is null ? "telegram.expired" : "notice.linked"));
            await telegram.SendAsync(bot, message.Chat.Id, TelegramFormat.Format(answer), cancellationToken).ConfigureAwait(false);
        }
        catch (ChannelException e)
        {
            logger.LogWarning("NeverFin could not answer on Telegram: {Reason}", e.Message);
        }
    }

    /// <summary>
    /// Uses up a code, when it is a right one and still works. The page hears about it once the chat is saved.
    /// </summary>
    private Guid? TakeCode(string code)
    {
        var given = Encoding.UTF8.GetBytes(code);
        lock (_lock)
        {
            var now = time.GetUtcNow();
            foreach (var (user, (attempt, right)) in _attempts)
            {
                if (attempt.State == LinkState.Waiting && attempt.ExpiresAt > now && right.Length > 0 && CryptographicOperations.FixedTimeEquals(right, given))
                {
                    _attempts[user] = (attempt, []);
                    return user;
                }
            }

            return null;
        }
    }

    private void Finish(LinkState state, ChannelProblem? problem, Guid? only = null)
    {
        lock (_lock)
        {
            foreach (var (user, (attempt, _)) in _attempts.Where(a => a.Value.Attempt.State == LinkState.Waiting && (only is null || a.Key == only)).ToList())
            {
                _attempts[user] = (attempt with { State = state, Problem = problem }, []);
            }
        }
    }
}

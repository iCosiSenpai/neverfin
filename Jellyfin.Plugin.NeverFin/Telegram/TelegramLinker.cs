using System.Security.Cryptography;
using System.Text;
using Jellyfin.Plugin.NeverFin.Localization;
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
public sealed record LinkAttempt(Guid UserId, Uri Url, DateTimeOffset ExpiresAt, LinkState State, TelegramProblem? Problem = null);

/// <summary>
/// Links a Telegram chat to a Jellyfin user. The code is random, works once and for a few minutes, and
/// lives only in memory. The bot listens to messages only while a code is waiting.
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
    private LinkAttempt? _attempt;
    private byte[]? _code;
    private CancellationTokenSource? _stop;
    private Task _listening = Task.CompletedTask;

    /// <summary>Gets the latest attempt.</summary>
    public LinkAttempt? Current
    {
        get
        {
            lock (_lock)
            {
                return _attempt;
            }
        }
    }

    /// <summary>
    /// Starts a new attempt; an earlier one stops working at once.
    /// </summary>
    /// <param name="userId">The Jellyfin user to link.</param>
    /// <param name="bot">The name of the bot, without the @.</param>
    /// <returns>The attempt.</returns>
    public async Task<LinkAttempt> StartAsync(Guid userId, string bot)
    {
        await CancelAsync().ConfigureAwait(false);
        lock (_lock)
        {
            var code = RandomNumberGenerator.GetHexString(32, true);
            _code = Encoding.UTF8.GetBytes(code);
            _attempt = new LinkAttempt(userId, new Uri($"https://t.me/{bot}?start={code}"), time.GetUtcNow() + CodeLife, LinkState.Waiting);
            _stop = new CancellationTokenSource();
            _listening = ListenAsync(_stop.Token);
            return _attempt;
        }
    }

    /// <summary>
    /// Stops waiting.
    /// </summary>
    /// <returns>A task.</returns>
    public async Task CancelAsync()
    {
        Task listening;
        lock (_lock)
        {
            _stop?.Cancel();
            _attempt = null;
            _code = null;
            listening = _listening;
        }

        await listening.ConfigureAwait(false);
    }

    /// <summary>
    /// Stops waiting, if it is for this user.
    /// </summary>
    /// <param name="userId">The user.</param>
    /// <returns>A task.</returns>
    public Task CancelAsync(Guid userId) => Current?.UserId == userId ? CancelAsync() : Task.CompletedTask;

    /// <inheritdoc />
    public void Dispose()
    {
        _stop?.Cancel();
        _stop?.Dispose();
        telegram.Dispose();
    }

    private async Task ListenAsync(CancellationToken cancellationToken)
    {
        await Task.Yield();
        long offset = 0;
        try
        {
            while (Current is { State: LinkState.Waiting } attempt)
            {
                var left = attempt.ExpiresAt - time.GetUtcNow();
                if (left <= TimeSpan.Zero || store.Bot is not { } bot)
                {
                    Finish(LinkState.Expired);
                    return;
                }

                try
                {
                    foreach (var update in await telegram.GetUpdatesAsync(bot, offset, (int)Math.Clamp(left.TotalSeconds, 1, 20), cancellationToken).ConfigureAwait(false))
                    {
                        offset = update.UpdateId + 1;
                        await ReadAsync(bot, update.Message, cancellationToken).ConfigureAwait(false);
                    }
                }
                catch (TelegramException e) when (e.Problem is TelegramProblem.Unreachable or TelegramProblem.Wait)
                {
                    logger.LogWarning("NeverFin cannot hear from Telegram: {Reason}", e.Message);
                    await Task.Delay(e.RetryAfter ?? TimeSpan.FromSeconds(3), time, cancellationToken).ConfigureAwait(false);
                }
            }

            // Tells Telegram that the last messages were read, so they do not come back next time.
            if (offset > 0 && store.Bot is { } last)
            {
                try
                {
                    await telegram.GetUpdatesAsync(last, offset, 0, cancellationToken).ConfigureAwait(false);
                }
                catch (TelegramException e)
                {
                    // The chat is linked all the same: an old "/start" will only be answered twice.
                    logger.LogInformation("Telegram may repeat the last message: {Reason}", e.Message);
                }
            }
        }
        catch (OperationCanceledException)
        {
            // Someone cancelled, or the server is stopping.
        }
        catch (TelegramException e)
        {
            logger.LogWarning("NeverFin stopped waiting for Telegram: {Reason}", e.Message);
            Finish(LinkState.Failed, e.Problem);
        }
        catch (Exception e)
        {
            logger.LogError(e, "NeverFin stopped waiting for Telegram");
            Finish(LinkState.Failed, TelegramProblem.Other);
        }
    }

    private async Task ReadAsync(TelegramBot bot, TelegramMessage? message, CancellationToken cancellationToken)
    {
        if (message is not { Chat.Type: "private", Text: { } text, From: { } from } || !text.StartsWith("/start", StringComparison.Ordinal))
        {
            return;
        }

        var linked = TakeCode(text.StartsWith(StartCommand, StringComparison.Ordinal) ? text[StartCommand.Length..].Trim() : string.Empty);
        var language = localizer.Choose(from.LanguageCode);
        if (linked is { } user)
        {
            var name = from.Username is { Length: > 0 } username ? "@" + username : from.FirstName ?? string.Empty;
            store.Change(s =>
            {
                s.Links.RemoveAll(l => l.UserId == user);
                s.Links.Add(new TelegramLink(user, message.Chat.Id, name, from.LanguageCode, time.GetUtcNow()));
            });
            Finish(LinkState.Linked);
        }

        try
        {
            await telegram.SendAsync(bot, message.Chat.Id, TelegramFormat.Escape(localizer.Get(language, linked is null ? "telegram.expired" : "telegram.linked")), cancellationToken).ConfigureAwait(false);
        }
        catch (TelegramException e)
        {
            logger.LogWarning("NeverFin could not answer on Telegram: {Reason}", e.Message);
        }
    }

    /// <summary>
    /// Uses up the code, when it is the right one and still works.
    /// </summary>
    private Guid? TakeCode(string code)
    {
        lock (_lock)
        {
            if (_code is null || _attempt is not { State: LinkState.Waiting } attempt || attempt.ExpiresAt <= time.GetUtcNow()
                || !CryptographicOperations.FixedTimeEquals(_code, Encoding.UTF8.GetBytes(code)))
            {
                return null;
            }

            _code = null;
            return attempt.UserId;
        }
    }

    private void Finish(LinkState state, TelegramProblem? problem = null)
    {
        lock (_lock)
        {
            _code = null;
            _attempt = _attempt is null ? null : _attempt with { State = state, Problem = problem };
        }
    }
}

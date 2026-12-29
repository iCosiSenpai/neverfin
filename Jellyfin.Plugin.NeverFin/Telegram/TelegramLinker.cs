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
/// Links Telegram chats to Jellyfin users, also several at once, and hears the buttons they press. A code is random,
/// works once and for a few minutes, and lives only in memory. The bot listens only while a code is waiting or
/// somebody may press a button.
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

    /// <summary>How long to leave Telegram alone when it does not answer and nobody is waiting for it.</summary>
    private static readonly TimeSpan _longestPause = TimeSpan.FromMinutes(5);

    private static readonly TimeSpan _betweenRefusals = TimeSpan.FromMinutes(1);

    private const string StartCommand = "/start ";

    private readonly Lock _lock = new();
    /// <summary>One for each person who is looking at a code: an administrator may be doing it for somebody else.</summary>
    private readonly Dictionary<Guid, (LinkAttempt Attempt, byte[] Code, Func<bool>? IsAllowed)> _attempts = [];
    private readonly Dictionary<long, DateTimeOffset> _refused = [];
    private CancellationTokenSource _stop = new();
    private Task _listening = Task.CompletedTask;
    private bool _isListening;
    private TaskCompletionSource _called = new();
    private string? _heard;
    private long _offset;

    /// <summary>
    /// Gets the latest attempt to link a user.
    /// </summary>
    /// <param name="userId">The user.</param>
    /// <param name="asker">Who asked for the code; the user themselves when it is empty.</param>
    /// <returns>The attempt, or null.</returns>
    public LinkAttempt? Find(Guid userId, Guid asker = default)
    {
        lock (_lock)
        {
            // While Telegram asks to wait nobody looks at the clock but this.
            return !_attempts.TryGetValue(asker == default ? userId : asker, out var found) || found.Attempt.UserId != userId ? null
                : found.Attempt is { State: LinkState.Waiting } waiting && waiting.ExpiresAt <= time.GetUtcNow() ? waiting with { State = LinkState.Expired }
                : found.Attempt;
        }
    }

    /// <summary>
    /// Starts a new attempt. The code that whoever asks was looking at stops working at once, also when it was for
    /// somebody else: only the one on the screen may link a chat.
    /// </summary>
    /// <param name="userId">The Jellyfin user to link.</param>
    /// <param name="bot">The name of the bot, without the @.</param>
    /// <param name="asker">Who asked for the code; the user themselves when it is empty.</param>
    /// <param name="isAllowed">Whether they may still link it, asked again when the code comes back.</param>
    /// <returns>The attempt.</returns>
    public LinkAttempt Start(Guid userId, string bot, Guid asker = default, Func<bool>? isAllowed = null)
    {
        lock (_lock)
        {
            var code = RandomNumberGenerator.GetHexString(32, true);
            var attempt = new LinkAttempt(userId, new Uri($"https://t.me/{bot}?start={code}"), time.GetUtcNow() + CodeLife, LinkState.Waiting);
            _attempts[asker == default ? userId : asker] = (attempt, Encoding.UTF8.GetBytes(code), isAllowed);
            _called.TrySetResult();
            Listen();
            return attempt;
        }
    }

    /// <summary>
    /// Starts listening, when there is a reason to and it is not listening already.
    /// </summary>
    public void Listen()
    {
        lock (_lock)
        {
            if (!_isListening && !_stop.IsCancellationRequested && Next() is not null)
            {
                _listening = ListenAsync(_stop.Token);
            }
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
            foreach (var asker in _attempts.Where(a => a.Value.Attempt.UserId == userId).Select(a => a.Key).ToList())
            {
                _attempts.Remove(asker);
            }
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
        var pause = TimeSpan.Zero;
        ChannelProblem? last = null;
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
                    await ReadAllAsync(bot, (int)Math.Clamp(left.TotalSeconds, 1, 50), cancellationToken).ConfigureAwait(false);
                    if (!IsWaiting())
                    {
                        await AcknowledgeAsync(bot, cancellationToken).ConfigureAwait(false);
                    }

                    if (last is not null)
                    {
                        logger.LogInformation("NeverFin hears from Telegram again");
                    }

                    (pause, last) = (TimeSpan.Zero, null);
                }
                catch (ChannelException e)
                {
                    // This may go on for days: once is enough.
                    if (last != e.Problem)
                    {
                        logger.LogWarning("NeverFin cannot hear from Telegram, so nobody can connect and the buttons do nothing: {Reason}", e.Message);
                    }

                    last = e.Problem;
                    if (e.Problem is not (ChannelProblem.Unreachable or ChannelProblem.Wait))
                    {
                        Finish(LinkState.Failed, e.Problem);
                    }

                    pause = e.RetryAfter ?? (IsWaiting() || pause == TimeSpan.Zero ? TimeSpan.FromSeconds(3) : TimeSpan.FromTicks(Math.Min(pause.Ticks * 2, _longestPause.Ticks)));
                    await PauseAsync(pause, e.Problem != ChannelProblem.Wait, cancellationToken).ConfigureAwait(false);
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
            logger.LogError(e, "NeverFin stopped listening to Telegram");
            Finish(LinkState.Failed, ChannelProblem.Other);
            Stopped();
        }
    }

    /// <summary>
    /// Waits, but not longer than until somebody wants to connect; when Telegram itself asked to wait, for all of it.
    /// </summary>
    private async Task PauseAsync(TimeSpan pause, bool isShort, CancellationToken cancellationToken)
    {
        Task called;
        lock (_lock)
        {
            _called = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            called = _called.Task;
        }

        using var over = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var whole = Task.Delay(pause, time, over.Token);
        await (isShort ? Task.WhenAny(called, whole) : whole).ConfigureAwait(false);
        await over.CancelAsync().ConfigureAwait(false);
        cancellationToken.ThrowIfCancellationRequested();
    }

    /// <summary>
    /// Gets how long to listen: until the last code expires, or for as long as somebody may press a button. Null when
    /// there is nobody; then the listener is over.
    /// </summary>
    private TimeSpan? Next()
    {
        lock (_lock)
        {
            var now = time.GetUtcNow();
            foreach (var (asker, found) in _attempts.Where(a => a.Value.Attempt.State == LinkState.Waiting && a.Value.Attempt.ExpiresAt <= now).ToList())
            {
                _attempts[asker] = (found.Attempt with { State = LinkState.Expired }, [], null);
            }

            var waiting = _attempts.Values.Where(a => a.Attempt.State == LinkState.Waiting).ToList();
            var hasButtons = store.Settings(TelegramChannel.Key) is { } settings && settings["buttons"] != "off" && store.Read(s => s.Connections.Exists(c => c.Channel == TelegramChannel.Key));
            _isListening = waiting.Count > 0 || hasButtons;
            return waiting.Count > 0 ? waiting.Max(a => a.Attempt.ExpiresAt) - now : hasButtons ? CodeLife : null;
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
        if (_heard != bot.Token)
        {
            // Every bot counts on its own.
            (_heard, _offset) = (bot.Token, 0);
        }

        foreach (var update in await telegram.GetUpdatesAsync(bot, _offset, seconds, cancellationToken).ConfigureAwait(false))
        {
            _offset = update.UpdateId + 1;
            await ReadAsync(bot, update.Message, cancellationToken).ConfigureAwait(false);
            if (update.CallbackQuery is { } press)
            {
                await PressAsync(bot, press, cancellationToken).ConfigureAwait(false);
            }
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
        }
        else if (!MayRefuse(message.Chat.Id))
        {
            return;
        }

        try
        {
            // The answer of BotFather has a link to the bot: whoever opens it from there has no code.
            var language = localizer.Choose(from.LanguageCode);
            var address = message.Chat.Id.ToString(CultureInfo.InvariantCulture);
            var isKnown = linked is null && store.Read(s => s.Connections.Exists(c => c.Channel == TelegramChannel.Key && c.Address == address));
            var answer = localizer.Get(language, linked is not null ? "notice.linked" : text.Trim() != "/start" ? "telegram.expired" : isKnown ? "telegram.known" : "telegram.hello");
            if (linked is { } person && store.Read(s => s.ChoicesOf(person)) is var choices && choices.FollowsAll() && choices.Where(Choices.News) != Choices.Nowhere)
            {
                answer += " " + localizer.Get(language, "notice.follows");
            }

            await telegram.SendAsync(bot, message.Chat.Id, TelegramFormat.Format(Message.Notice(answer)), null, cancellationToken).ConfigureAwait(false);
            if (linked is not null)
            {
                // They have just pressed Start in this chat, and the answer got there: there is nothing left to try.
                store.Change(s => s.Confirm(linked.Value, TelegramChannel.Key));
            }
        }
        catch (ChannelException e)
        {
            logger.LogWarning("NeverFin could not answer on Telegram: {Reason}", e.Message);
        }
        finally
        {
            if (linked is not null)
            {
                Finish(LinkState.Linked, null, linked);
            }
        }
    }

    /// <summary>
    /// Whoever insists with a code that does not work gets one answer in a while: answering takes time from everybody else.
    /// </summary>
    private bool MayRefuse(long chat)
    {
        var now = time.GetUtcNow();
        foreach (var old in _refused.Where(r => now - r.Value >= _betweenRefusals).Select(r => r.Key).ToList())
        {
            _refused.Remove(old);
        }

        return _refused.TryAdd(chat, now);
    }

    /// <summary>
    /// Does what a button says, if it comes from the chat of the person it belongs to.
    /// </summary>
    private async Task PressAsync(TelegramBot bot, TelegramPress query, CancellationToken cancellationToken)
    {
        var chat = query.Message?.Chat;
        var press = Press.Read(query.Data);
        Series? series = null;
        string? spoken = null;
        if (press is not null && chat is { Type: "private" } && chat.Id == query.From.Id)
        {
            // Anybody can press a button they made up: only what changes something is written.
            var address = chat.Id.ToString(CultureInfo.InvariantCulture);
            if (store.Read(s => s.Connections.Exists(c => c.UserId == press.UserId && c.Channel == TelegramChannel.Key && c.Address == address)))
            {
                series = store.Press(press.UserId, press.Anime, press.Mark, press.IsOn);
                spoken = store.Read(s => s.People.GetValueOrDefault(press.UserId)?.Language);
            }
        }

        var key = series is null ? "page.series.gone" : $"page.series.{press!.Mark}.{(press.IsOn ? "on" : "off")}";
        await ShowAsync(telegram.AnswerAsync(bot, query.Id, localizer.Get(localizer.Choose(spoken, query.From.LanguageCode), key, ("title", TextFormat.Cut(series?.Title ?? string.Empty, 60))), cancellationToken)).ConfigureAwait(false);
        if (series is not null && query.Message?.ReplyMarkup is { } buttons)
        {
            await ShowAsync(telegram.EditAsync(bot, chat!.Id, query.Message.MessageId, TelegramFormat.Refresh(buttons, (user, anime) => user != press!.UserId ? null : store.Read(s => s.Series.Find(x => x.UserId == user && x.Anime == anime))), cancellationToken)).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// Shows that a button was pressed. What they chose is saved already: only the sign of it may be missing, for example
    /// the line of a press that waited too long for an answer.
    /// </summary>
    private async Task ShowAsync(Task sign)
    {
        try
        {
            await sign.ConfigureAwait(false);
        }
        catch (ChannelException e)
        {
            logger.LogInformation("Telegram did not show that a button was pressed: {Reason}", e.Message);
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
            foreach (var (asker, found) in _attempts)
            {
                if (found.Attempt.State == LinkState.Waiting && found.Attempt.ExpiresAt > now && found.Code.Length > 0 && CryptographicOperations.FixedTimeEquals(found.Code, given))
                {
                    // Meanwhile the channel may have become only for the admin, or who asked may not be one any more.
                    var isAllowed = found.IsAllowed?.Invoke() != false;
                    _attempts[asker] = (isAllowed ? found.Attempt : found.Attempt with { State = LinkState.Expired }, [], null);
                    return isAllowed ? found.Attempt.UserId : null;
                }
            }

            return null;
        }
    }

    private void Finish(LinkState state, ChannelProblem? problem, Guid? only = null)
    {
        lock (_lock)
        {
            foreach (var (asker, found) in _attempts.Where(a => a.Value.Attempt.State == LinkState.Waiting && (only is null || a.Value.Attempt.UserId == only)).ToList())
            {
                _attempts[asker] = (found.Attempt with { State = state, Problem = problem }, [], null);
            }
        }
    }
}

using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using Jellyfin.Plugin.NeverFin.Channels;

namespace Jellyfin.Plugin.NeverFin.Telegram;

/// <summary>
/// The few calls of Telegram's Bot API that NeverFin needs. The token is part of the address, so this
/// class has its own <see cref="HttpClient"/>: the server's shared one can write addresses to the log.
/// </summary>
public sealed partial class TelegramClient : IDisposable
{
    private static readonly JsonSerializerOptions _json = new(JsonSerializerDefaults.Web)
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    /// <summary>
    /// How many updates to read at once. A hundred long messages are more than <see cref="HttpClient"/> accepts here: the
    /// same answer would come back for a day, and nobody would be heard.
    /// </summary>
    private const int MaxUpdates = 20;

    private static readonly string[] _wanted = ["message", "callback_query"];

    private readonly HttpClient _http = new(new SocketsHttpHandler { PooledConnectionLifetime = TimeSpan.FromMinutes(5), AllowAutoRedirect = false })
    {
        Timeout = Timeout.InfiniteTimeSpan,
        MaxResponseContentBufferSize = 4 * 1024 * 1024,
    };

    /// <summary>
    /// Tells whether a text has the shape of a token.
    /// </summary>
    /// <param name="token">The text.</param>
    /// <returns>True when it does.</returns>
    public static bool LooksLikeToken(string token) => TokenShape().IsMatch(token);

    /// <summary>Gets what Telegram knows about a bot. It fails when the token is wrong.</summary>
    /// <param name="bot">The bot to check.</param>
    /// <param name="cancellationToken">Stops the request.</param>
    /// <returns>The bot.</returns>
    public Task<TelegramUser> GetMeAsync(TelegramBot bot, CancellationToken cancellationToken)
        => CallAsync<TelegramUser>(bot, "getMe", new { }, TimeSpan.FromSeconds(15), cancellationToken);

    /// <summary>Waits for messages sent to the bot and for its buttons.</summary>
    /// <param name="bot">The bot.</param>
    /// <param name="offset">The first update wanted; earlier ones are forgotten by Telegram.</param>
    /// <param name="seconds">How long to wait for one.</param>
    /// <param name="cancellationToken">Stops the request.</param>
    /// <returns>The updates.</returns>
    public Task<TelegramUpdate[]> GetUpdatesAsync(TelegramBot bot, long offset, int seconds, CancellationToken cancellationToken)
        => CallAsync<TelegramUpdate[]>(bot, "getUpdates", new { offset, limit = MaxUpdates, timeout = seconds, allowed_updates = _wanted }, TimeSpan.FromSeconds(seconds + 15), cancellationToken);

    /// <summary>Sends a message.</summary>
    /// <param name="bot">The bot.</param>
    /// <param name="chat">The chat.</param>
    /// <param name="html">The text, with Telegram's HTML.</param>
    /// <param name="buttons">The buttons under it, or null.</param>
    /// <param name="cancellationToken">Stops the request.</param>
    /// <returns>A task.</returns>
    public Task SendAsync(TelegramBot bot, long chat, string html, TelegramButtons? buttons, CancellationToken cancellationToken)
        => CallAsync<JsonElement>(
            bot,
            "sendMessage",
            new { chat_id = chat, text = html, parse_mode = "HTML", link_preview_options = new { is_disabled = true }, reply_markup = buttons },
            TimeSpan.FromSeconds(30),
            cancellationToken);

    /// <summary>Answers someone who pressed a button: a line appears for a moment over the chat.</summary>
    /// <param name="bot">The bot.</param>
    /// <param name="press">What was pressed.</param>
    /// <param name="text">The line.</param>
    /// <param name="cancellationToken">Stops the request.</param>
    /// <returns>A task.</returns>
    public Task AnswerAsync(TelegramBot bot, string press, string text, CancellationToken cancellationToken)
        => CallAsync<JsonElement>(bot, "answerCallbackQuery", new { callback_query_id = press, text }, TimeSpan.FromSeconds(15), cancellationToken);

    /// <summary>Changes the buttons under a message.</summary>
    /// <param name="bot">The bot.</param>
    /// <param name="chat">The chat.</param>
    /// <param name="message">The message.</param>
    /// <param name="buttons">The new buttons.</param>
    /// <param name="cancellationToken">Stops the request.</param>
    /// <returns>A task.</returns>
    public Task EditAsync(TelegramBot bot, long chat, long message, TelegramButtons buttons, CancellationToken cancellationToken)
        => CallAsync<JsonElement>(bot, "editMessageReplyMarkup", new { chat_id = chat, message_id = message, reply_markup = buttons }, TimeSpan.FromSeconds(15), cancellationToken);

    /// <inheritdoc />
    public void Dispose() => _http.Dispose();

    private static ChannelException Refusal(HttpStatusCode status, string description, int? retryAfter) => new(
        TelegramChannel.Key,
        status switch
        {
            HttpStatusCode.Unauthorized or HttpStatusCode.NotFound => ChannelProblem.Token,
            HttpStatusCode.Forbidden => ChannelProblem.Blocked,
            HttpStatusCode.BadRequest when description.Contains("chat not found", StringComparison.OrdinalIgnoreCase) => ChannelProblem.Blocked,
            HttpStatusCode.Conflict => ChannelProblem.Busy,
            HttpStatusCode.TooManyRequests => ChannelProblem.Wait,
            >= HttpStatusCode.InternalServerError => ChannelProblem.Unreachable,
            _ => ChannelProblem.Other,
        },
        description,
        retryAfter is { } seconds ? TimeSpan.FromSeconds(seconds) : null);

    private async Task<T> CallAsync<T>(TelegramBot bot, string method, object body, TimeSpan timeout, CancellationToken cancellationToken)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        limit.CancelAfter(timeout);
        try
        {
            using var response = await _http.PostAsJsonAsync($"{bot.Server.TrimEnd('/')}/bot{bot.Token}/{method}", body, _json, limit.Token).ConfigureAwait(false);
            var answer = await response.Content.ReadFromJsonAsync<Answer<T>>(_json, limit.Token).ConfigureAwait(false);
            return answer is { Ok: true, Result: { } result }
                ? result
                : throw Refusal(response.StatusCode, ChannelException.Clean(answer?.Description ?? "no reason given", bot.Token), answer?.Parameters?.RetryAfter);
        }
        catch (Exception e) when (e is HttpRequestException or JsonException or NotSupportedException or UriFormatException or InvalidOperationException
            || (e is OperationCanceledException && !cancellationToken.IsCancellationRequested))
        {
            // The original exception is not passed on: it may contain the address, and the address contains the token.
            throw new ChannelException(TelegramChannel.Key, ChannelProblem.Unreachable, e is OperationCanceledException ? "it took too long" : e.GetType().Name);
        }
    }

    [GeneratedRegex(@"^[0-9]{5,16}:[A-Za-z0-9_-]{30,64}$")]
    private static partial Regex TokenShape();

    private sealed record Answer<T>(bool Ok, T? Result, string? Description, AnswerParameters? Parameters);

    private sealed record AnswerParameters(int? RetryAfter);
}

/// <summary>A person or a bot.</summary>
/// <param name="Id">The ID.</param>
/// <param name="FirstName">The first name.</param>
/// <param name="Username">The name after the @.</param>
/// <param name="LanguageCode">The language of their Telegram.</param>
public sealed record TelegramUser(long Id, string? FirstName, string? Username, string? LanguageCode);

/// <summary>Something the bot received.</summary>
/// <param name="UpdateId">The ID.</param>
/// <param name="Message">The message.</param>
/// <param name="CallbackQuery">The button someone pressed.</param>
public sealed record TelegramUpdate(long UpdateId, TelegramMessage? Message, TelegramPress? CallbackQuery);

/// <summary>A button someone pressed.</summary>
/// <param name="Id">The ID, to answer.</param>
/// <param name="From">Who pressed it.</param>
/// <param name="Message">The message it is under; an old one comes without its buttons.</param>
/// <param name="Data">What the button says to the bot.</param>
public sealed record TelegramPress(string Id, TelegramUser From, TelegramMessage? Message, string? Data);

/// <summary>The buttons under a message.</summary>
/// <param name="InlineKeyboard">Row by row.</param>
public sealed record TelegramButtons(IReadOnlyList<IReadOnlyList<TelegramButton>> InlineKeyboard);

/// <summary>A button under a message.</summary>
/// <param name="Text">What is written on it.</param>
/// <param name="CallbackData">What it says to the bot, at most 64 bytes.</param>
public sealed record TelegramButton(string Text, string? CallbackData);

/// <summary>A message to the bot.</summary>
/// <param name="From">Who wrote it.</param>
/// <param name="Chat">Where.</param>
/// <param name="Text">The text.</param>
/// <param name="MessageId">The ID in the chat.</param>
/// <param name="ReplyMarkup">The buttons under it.</param>
public sealed record TelegramMessage(TelegramUser? From, TelegramChat Chat, string? Text, long MessageId = 0, TelegramButtons? ReplyMarkup = null);

/// <summary>A chat.</summary>
/// <param name="Id">The ID.</param>
/// <param name="Type">"private" for a chat with one person.</param>
public sealed record TelegramChat(long Id, string? Type);

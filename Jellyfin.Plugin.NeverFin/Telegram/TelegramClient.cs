using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace Jellyfin.Plugin.NeverFin.Telegram;

/// <summary>Why Telegram refused, in terms of what the admin can do about it.</summary>
public enum TelegramProblem
{
    /// <summary>The token is wrong or was revoked.</summary>
    Token,

    /// <summary>The person blocked the bot or deleted the chat.</summary>
    Blocked,

    /// <summary>Another program is using the same bot.</summary>
    Busy,

    /// <summary>Too many messages: wait.</summary>
    Wait,

    /// <summary>The server cannot reach Telegram.</summary>
    Unreachable,

    /// <summary>Anything else.</summary>
    Other,
}

/// <summary>
/// Telegram refused something. The message never contains the token.
/// </summary>
/// <param name="problem">What went wrong.</param>
/// <param name="description">Telegram's own words.</param>
/// <param name="retryAfter">How long Telegram asks to wait.</param>
public sealed class TelegramException(TelegramProblem problem, string description, TimeSpan? retryAfter = null) : Exception($"Telegram: {problem} ({description})")
{
    /// <summary>Gets what went wrong.</summary>
    public TelegramProblem Problem { get; } = problem;

    /// <summary>Gets how long Telegram asks to wait.</summary>
    public TimeSpan? RetryAfter { get; } = retryAfter;
}

/// <summary>
/// The four calls of Telegram's Bot API that NeverFin needs. The token is part of the address, so this
/// class has its own <see cref="HttpClient"/>: the server's shared one can write addresses to the log.
/// </summary>
public sealed partial class TelegramClient : IDisposable
{
    private const int MaxDescription = 200;

    private static readonly JsonSerializerOptions _json = new(JsonSerializerDefaults.Web)
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    private static readonly string[] _wanted = ["message"];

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

    /// <summary>Waits for messages sent to the bot.</summary>
    /// <param name="bot">The bot.</param>
    /// <param name="offset">The first update wanted; earlier ones are forgotten by Telegram.</param>
    /// <param name="seconds">How long to wait for one.</param>
    /// <param name="cancellationToken">Stops the request.</param>
    /// <returns>The updates.</returns>
    public Task<TelegramUpdate[]> GetUpdatesAsync(TelegramBot bot, long offset, int seconds, CancellationToken cancellationToken)
        => CallAsync<TelegramUpdate[]>(bot, "getUpdates", new { offset, timeout = seconds, allowed_updates = _wanted }, TimeSpan.FromSeconds(seconds + 15), cancellationToken);

    /// <summary>Sends a message.</summary>
    /// <param name="bot">The bot.</param>
    /// <param name="chat">The chat.</param>
    /// <param name="html">The text, with Telegram's HTML.</param>
    /// <param name="cancellationToken">Stops the request.</param>
    /// <returns>A task.</returns>
    public Task SendAsync(TelegramBot bot, long chat, string html, CancellationToken cancellationToken)
        => CallAsync<JsonElement>(
            bot,
            "sendMessage",
            new { chat_id = chat, text = html, parse_mode = "HTML", link_preview_options = new { is_disabled = true } },
            TimeSpan.FromSeconds(30),
            cancellationToken);

    /// <inheritdoc />
    public void Dispose() => _http.Dispose();

    private static TelegramException Refusal(HttpStatusCode status, string description, int? retryAfter) => new(
        status switch
        {
            HttpStatusCode.Unauthorized or HttpStatusCode.NotFound => TelegramProblem.Token,
            HttpStatusCode.Forbidden => TelegramProblem.Blocked,
            HttpStatusCode.BadRequest when description.Contains("chat not found", StringComparison.OrdinalIgnoreCase) => TelegramProblem.Blocked,
            HttpStatusCode.Conflict => TelegramProblem.Busy,
            HttpStatusCode.TooManyRequests => TelegramProblem.Wait,
            >= HttpStatusCode.InternalServerError => TelegramProblem.Unreachable,
            _ => TelegramProblem.Other,
        },
        description,
        retryAfter is { } seconds ? TimeSpan.FromSeconds(Math.Clamp(seconds, 1, 3600)) : null);

    /// <summary>
    /// Makes the server's words safe for the log: a proxy may repeat the address, and the address contains the token.
    /// </summary>
    private static string Clean(string description, string token)
    {
        var line = string.Concat(description.Replace(token, "(token)", StringComparison.Ordinal).Select(c => char.IsControl(c) ? ' ' : c));
        return line.Length > MaxDescription ? line[..MaxDescription] : line;
    }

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
                : throw Refusal(response.StatusCode, Clean(answer?.Description ?? "no reason given", bot.Token), answer?.Parameters?.RetryAfter);
        }
        catch (Exception e) when (e is HttpRequestException or JsonException or NotSupportedException or UriFormatException or InvalidOperationException
            || (e is OperationCanceledException && !cancellationToken.IsCancellationRequested))
        {
            // The original exception is not passed on: it may contain the address, and the address contains the token.
            throw new TelegramException(TelegramProblem.Unreachable, e is OperationCanceledException ? "it took too long" : e.GetType().Name);
        }
    }

    [GeneratedRegex(@"^\d{5,16}:[A-Za-z0-9_-]{30,64}$")]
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
public sealed record TelegramUpdate(long UpdateId, TelegramMessage? Message);

/// <summary>A message to the bot.</summary>
/// <param name="From">Who wrote it.</param>
/// <param name="Chat">Where.</param>
/// <param name="Text">The text.</param>
public sealed record TelegramMessage(TelegramUser? From, TelegramChat Chat, string? Text);

/// <summary>A chat.</summary>
/// <param name="Id">The ID.</param>
/// <param name="Type">"private" for a chat with one person.</param>
public sealed record TelegramChat(long Id, string? Type);

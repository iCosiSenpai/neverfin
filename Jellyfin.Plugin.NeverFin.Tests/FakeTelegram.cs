using System.Collections.Concurrent;
using System.Text.Json;
using Jellyfin.Plugin.NeverFin.Channels;
using Jellyfin.Plugin.NeverFin.Telegram;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.NeverFin.Tests;

/// <summary>
/// A small Bot API that answers with the same shapes and error codes as Telegram's.
/// </summary>
internal sealed class FakeTelegram : IAsyncDisposable
{
    public const string Token = "123456789:TEST-ONLY_not-a-real-token_0123456789";

    private readonly WebApplication _app;
    private readonly ConcurrentQueue<(int Id, object Update)> _updates = new();
    private int _lastUpdate = 100;

    public FakeTelegram()
    {
        var builder = WebApplication.CreateSlimBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        _app = builder.Build();
        _app.MapPost("/bot{token}/{method}", AnswerAsync);
        _app.Start();
        Bot = new TelegramBot(Token, _app.Urls.First(), "neverfin_test_bot");
    }

    public TelegramClient Client { get; } = new();

    /// <summary>Gets the bot that lives here.</summary>
    public TelegramBot Bot { get; }

    /// <summary>Gets the settings that lead here.</summary>
    public ChannelSettings Settings => new() { Name = Bot.Name, Values = { ["token"] = Token, ["server"] = Bot.Server } };

    /// <summary>Gets every token that arrived, right or wrong.</summary>
    public ConcurrentQueue<string> Tokens { get; } = new();

    /// <summary>Gets the messages that arrived.</summary>
    public ConcurrentQueue<(long Chat, string Text)> Sent { get; } = new();

    /// <summary>Gets the buttons that arrived, with a message or to take the place of others.</summary>
    public ConcurrentQueue<(string Method, List<(string Text, string Data)> Buttons)> Keyboards { get; } = new();

    /// <summary>Gets what was answered to those who pressed a button.</summary>
    public ConcurrentQueue<string> Answers { get; } = new();

    /// <summary>Gets or sets the error to answer: code, description, seconds to wait.</summary>
    public (int Code, string Description, int? RetryAfter)? Error { get; set; }

    /// <summary>Gets or sets what happens after an update was handed over.</summary>
    public Action? AfterReceiving { get; set; }

    /// <summary>Gets how many calls got <see cref="Error"/>.</summary>
    public int Refused { get; private set; }

    /// <summary>Gets or sets the only method that fails; null for all of them.</summary>
    public string? FailingMethod { get; set; }

    public void Receive(string text, long chat = 42, string type = "private", string language = "it") => Add(id => new
    {
        update_id = id,
        message = new { message_id = 1, from = new { id = chat, is_bot = false, first_name = "Anna", username = "anna_tg", language_code = language }, chat = new { id = chat, type }, date = 1, text },
    });

    /// <summary>Somebody presses a button of the latest message.</summary>
    public void Press(string data, long chat = 42, long? from = null, string type = "private") => Add(id => new
    {
        update_id = id,
        callback_query = new
        {
            id = "press-1",
            from = new { id = from ?? chat, is_bot = false, first_name = "Anna", language_code = "it" },
            message = new { message_id = 7, chat = new { id = chat, type }, date = 1, text = "x", reply_markup = new { inline_keyboard = new[] { (Keyboards.LastOrDefault().Buttons ?? []).Select(b => new { text = b.Text, callback_data = b.Data }) } } },
            data,
        },
    });

    private void Add(Func<int, object> update)
    {
        lock (_updates)
        {
            var id = ++_lastUpdate;
            _updates.Enqueue((id, update(id)));
        }
    }

    public async ValueTask DisposeAsync()
    {
        Client.Dispose();
        await _app.DisposeAsync();
    }

    private async Task<IResult> AnswerAsync(string token, string method, HttpRequest request)
    {
        var body = await JsonSerializer.DeserializeAsync<JsonElement>(request.Body);
        Tokens.Enqueue(token);
        if (token != Token)
        {
            return Refuse(401, "Unauthorized", null);
        }

        if (Error is { } error && (FailingMethod is null || FailingMethod == method))
        {
            Refused++;
            return Refuse(error.Code, error.Description, error.RetryAfter);
        }

        switch (method)
        {
            case "getMe":
                return Results.Json(new { ok = true, result = new { id = 123456789, is_bot = true, first_name = "NeverFin test", username = "neverfin_test_bot" } });
            case "getUpdates":
                // As the real one: an update comes back until a later one is asked for.
                var offset = body.GetProperty("offset").GetInt64();
                while (_updates.TryPeek(out var first) && first.Id < offset)
                {
                    _updates.TryDequeue(out _);
                }

                for (var i = 0; i < 20 && _updates.IsEmpty && body.GetProperty("timeout").GetInt32() > 0; i++)
                {
                    await Task.Delay(10, request.HttpContext.RequestAborted);
                }

                var updates = _updates.Take(body.TryGetProperty("limit", out var limit) ? limit.GetInt32() : 100).Select(u => u.Update).ToList();
                if (updates.Count > 0)
                {
                    AfterReceiving?.Invoke();
                }

                return Results.Json(new { ok = true, result = updates });
            case "sendMessage":
                Sent.Enqueue((body.GetProperty("chat_id").GetInt64(), body.GetProperty("text").GetString()!));
                Keep(method, body);
                return Results.Json(new { ok = true, result = new { message_id = 1 } });
            case "editMessageReplyMarkup":
                Keep(method, body);
                return Results.Json(new { ok = true, result = new { message_id = 7 } });
            case "answerCallbackQuery":
                Answers.Enqueue(body.GetProperty("text").GetString()!);
                return Results.Json(new { ok = true, result = true });
            default:
                return Refuse(404, "Not Found", null);
        }
    }

    private void Keep(string method, JsonElement body)
    {
        if (body.TryGetProperty("reply_markup", out var markup))
        {
            Keyboards.Enqueue((method, [.. markup.GetProperty("inline_keyboard").EnumerateArray().SelectMany(r => r.EnumerateArray()).Select(b => (b.GetProperty("text").GetString()!, b.GetProperty("callback_data").GetString()!))]));
        }
    }

    private static IResult Refuse(int code, string description, int? retryAfter)
        => Results.Json(new { ok = false, error_code = code, description, parameters = retryAfter is null ? null : new { retry_after = retryAfter } }, statusCode: code);
}

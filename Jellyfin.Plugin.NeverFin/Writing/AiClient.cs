using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Jellyfin.Plugin.NeverFin.Channels;

namespace Jellyfin.Plugin.NeverFin.Writing;

/// <summary>
/// Asks a language model. It only carries questions and answers: what may be said is decided elsewhere.
/// </summary>
/// <param name="http">Makes the requests. A model on a small computer can take minutes.</param>
public sealed partial class AiClient(ChannelHttp http) : IDisposable
{
    /// <summary>The longest answer, in bytes: some services have a list of hundreds of models, with everything about each.</summary>
    internal const int MaxAnswer = 4 * 1024 * 1024;

    /// <summary>The ways of asking, from the strictest to the one that every service understands.</summary>
    private const int Ways = 3;

    /// <summary>Room for the models that think before they write; the answer itself is a few lines.</summary>
    private const int MaxTokens = 8000;

    private const string ModeField = "mode";

    /// <summary>For the list of the models: someone is looking at the page.</summary>
    private static readonly TimeSpan _patience = TimeSpan.FromSeconds(20);

    private static readonly JsonNode _schema = JsonNode.Parse(
        """{"type":"object","properties":{"short":{"type":"string"},"full":{"type":"string"}},"required":["short","full"],"additionalProperties":false}""")!;

    /// <summary>
    /// Asks which models there are.
    /// </summary>
    /// <param name="settings">The settings of the service.</param>
    /// <param name="cancellationToken">Stops the request.</param>
    /// <returns>The names, newest first; none when the service has no list.</returns>
    /// <exception cref="ChannelException">The service refused.</exception>
    public async Task<IReadOnlyList<string>> GetModelsAsync(ChannelSettings settings, CancellationToken cancellationToken)
    {
        var provider = Provider(settings);
        using var request = Request(HttpMethod.Get, provider, settings, provider.Id == "claude" ? "models?limit=1000" : "models");
        var answer = await http.SendAsync(provider.Id, request, [settings["key"]], cancellationToken, _patience).ConfigureAwait(false);
        if (answer.Status is HttpStatusCode.NotFound or HttpStatusCode.MethodNotAllowed)
        {
            // Not every compatible service has a list: the name is written by hand. The others do, so something else lives there.
            return provider.IsCompatible ? [] : throw new ChannelException(provider.Id, ChannelProblem.Address, "there is no list of models");
        }

        Require(answer);
        if (answer.Json() is not { ValueKind: JsonValueKind.Object } json || !json.TryGetProperty("data", out var data) || data.ValueKind != JsonValueKind.Array)
        {
            return provider.IsCompatible ? [] : throw new ChannelException(provider.Id, ChannelProblem.Address, "this is not a list of models");
        }

        return [.. data.EnumerateArray()
            .Select(m => (Id: Text(m, "id"), Created: m.ValueKind == JsonValueKind.Object && m.TryGetProperty("created", out var c) && c.ValueKind == JsonValueKind.Number && c.TryGetInt64(out var at) ? at : 0))
            .Where(m => m.Id is { Length: > 0 and < 200 })
            .OrderByDescending(m => m.Created)
            .Select(m => m.Id!)
            .Distinct()];
    }

    /// <summary>
    /// Asks for a text. When the service does not understand the strictest way of asking, a simpler one is tried.
    /// </summary>
    /// <param name="settings">The settings of the service, model included. The way that worked is written in them.</param>
    /// <param name="instructions">What to do.</param>
    /// <param name="content">What to do it with.</param>
    /// <param name="cancellationToken">Stops the request.</param>
    /// <returns>The answer, as it is.</returns>
    /// <exception cref="ChannelException">There is no answer that can be used.</exception>
    public async Task<string> AskAsync(ChannelSettings settings, string instructions, string content, CancellationToken cancellationToken)
    {
        var provider = Provider(settings);
        for (var way = settings[ModeField] is [var mode and >= '0' and < (char)('0' + Ways)] ? mode - '0' : 0; ; way++)
        {
            using var request = Request(HttpMethod.Post, provider, settings, provider.Format == AiFormat.Anthropic ? "messages" : "chat/completions");

            // As a text, so that its length is written: some small servers do not understand a request without it.
            var body = provider.Format == AiFormat.Anthropic ? ToAnthropic(settings["model"], instructions, content, way) : ToOpenAi(settings["model"], instructions, content, way);
            request.Content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json");
            var answer = await http.SendAsync(provider.Id, request, [settings["key"]], cancellationToken).ConfigureAwait(false);
            if (answer.Status is HttpStatusCode.BadRequest or HttpStatusCode.UnprocessableEntity && way < Ways - 1 && !Credit().IsMatch(answer.Body))
            {
                continue;
            }

            Require(answer);
            settings.Values[ModeField] = ((char)('0' + way)).ToString();
            return (provider.Format == AiFormat.Anthropic ? FromAnthropic(answer.Json()) : FromOpenAi(answer.Json()))
                ?? throw new ChannelException(provider.Id, ChannelProblem.Answer, "it gave no text");
        }
    }

    /// <inheritdoc />
    public void Dispose() => http.Dispose();

    private static AiProvider Provider(ChannelSettings settings)
        => AiProvider.Find(settings["provider"]) ?? throw new ChannelException(AiProvider.Settings, ChannelProblem.Shape, "no such service");

    private static HttpRequestMessage Request(HttpMethod method, AiProvider provider, ChannelSettings settings, string path)
    {
        var request = new HttpRequestMessage(method, provider.Address(settings, path));
        var key = settings["key"];
        if (!key.All(c => c is > ' ' and <= '~'))
        {
            throw new ChannelException(provider.Id, ChannelProblem.Shape, "there are strange characters in the key");
        }

        if (provider.Format == AiFormat.Anthropic)
        {
            // Those who only imitate it may not know the newest version.
            request.Headers.Add("anthropic-version", provider.Server is null ? "2023-06-01" : "2026-10-21");
            if (key.Length > 0)
            {
                request.Headers.TryAddWithoutValidation("x-api-key", key);
            }
        }

        if (key.Length > 0 && (provider.Format == AiFormat.OpenAi || provider.Server is null))
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", key);
        }

        return request;
    }

    private static JsonObject ToAnthropic(string model, string instructions, string content, int way)
    {
        var body = new JsonObject
        {
            ["model"] = model,
            ["max_tokens"] = MaxTokens,
            ["system"] = instructions,
            ["messages"] = new JsonArray(new JsonObject { ["role"] = "user", ["content"] = content }),
        };
        if (way < Ways - 1)
        {
            var format = new JsonObject { ["format"] = new JsonObject { ["type"] = "json_schema", ["schema"] = _schema.DeepClone() } };
            if (way == 0)
            {
                format["effort"] = "low"; // a few lines need little thought; the smallest models do not know this word
            }

            body["output_config"] = format;
        }

        return body;
    }

    private static JsonObject ToOpenAi(string model, string instructions, string content, int way)
    {
        var body = new JsonObject
        {
            ["model"] = model,
            ["messages"] = new JsonArray(
                new JsonObject { ["role"] = "system", ["content"] = instructions },
                new JsonObject { ["role"] = "user", ["content"] = content }),
            [way == 0 ? "max_completion_tokens" : "max_tokens"] = MaxTokens,
        };
        if (way == 0)
        {
            body["response_format"] = new JsonObject
            {
                ["type"] = "json_schema",
                ["json_schema"] = new JsonObject { ["name"] = "texts", ["strict"] = true, ["schema"] = _schema.DeepClone() },
            };
        }
        else if (way == 1)
        {
            body["response_format"] = new JsonObject { ["type"] = "json_object" };
        }

        return body;
    }

    /// <summary>Reads an answer that is whole: a refusal, or a text that was cut, is not an answer.</summary>
    private static string? FromAnthropic(JsonElement answer)
        => answer.ValueKind != JsonValueKind.Object || Text(answer, "stop_reason") is "refusal" or "max_tokens" or "schema_enforcement_failed" || !answer.TryGetProperty("content", out var content) || content.ValueKind != JsonValueKind.Array
            ? null
            : string.Concat(content.EnumerateArray().Where(b => Text(b, "type") == "text").Select(b => Text(b, "text"))) is { Length: > 0 } text ? text : null;

    private static string? FromOpenAi(JsonElement answer)
        => answer.ValueKind == JsonValueKind.Object && answer.TryGetProperty("choices", out var choices) && choices.ValueKind == JsonValueKind.Array && choices.GetArrayLength() > 0
            && choices[0] is { ValueKind: JsonValueKind.Object } choice && Text(choice, "finish_reason") is not ("length" or "content_filter")
            && choice.TryGetProperty("message", out var message) && Text(message, "refusal") is null or "" && Text(message, "content") is { Length: > 0 } text
            ? text : null;

    private static string? Text(JsonElement json, string name)
        => json.ValueKind == JsonValueKind.Object && json.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    private static void Require(ChannelAnswer answer)
    {
        // Services say "you ran out of money" with different numbers, but always with one of these words.
        if (answer.Status == HttpStatusCode.PaymentRequired || (answer.Status is HttpStatusCode.TooManyRequests or HttpStatusCode.BadRequest or HttpStatusCode.Forbidden && Credit().IsMatch(answer.Body)))
        {
            throw new ChannelException(answer.Channel, ChannelProblem.Credit, $"{(int)answer.Status} {ChannelException.Clean(answer.Body, answer.Secrets ?? [])}");
        }

        answer.Require(answer.Status == HttpStatusCode.NotFound || (answer.Status == HttpStatusCode.BadRequest && NoModel().IsMatch(answer.Body)) ? ChannelProblem.Model : null);
    }

    [GeneratedRegex("insufficient[_ ](quota|balance)|credit[_ ]balance|spend(ing)?[_ ]limit|usage limits|billing", RegexOptions.IgnoreCase)]
    private static partial Regex Credit();

    [GeneratedRegex("(unknown|invalid|unsupported|no such) model|model[^.]{0,60} (does not exist|not found|not supported|names are)", RegexOptions.IgnoreCase)]
    private static partial Regex NoModel();
}

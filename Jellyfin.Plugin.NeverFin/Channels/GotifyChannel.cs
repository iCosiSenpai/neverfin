using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.RegularExpressions;
using Jellyfin.Plugin.NeverFin.Messages;

namespace Jellyfin.Plugin.NeverFin.Channels;

/// <summary>
/// Gotify, on the admin's own server. Each person creates an application there and gives its token.
/// </summary>
/// <param name="http">Makes the requests.</param>
public sealed partial class GotifyChannel(ChannelHttp http) : IChannel
{
    private const int MaxText = 8000;

    /// <summary>Gotify's own default: a sound and a notification.</summary>
    private const int Priority = 5;

    /// <inheritdoc />
    public string Id => "gotify";

    /// <inheritdoc />
    public ConnectBy ConnectBy => ConnectBy.Address;

    /// <inheritdoc />
    public IReadOnlyList<ChannelField> Fields { get; } = [new ChannelField("server", "url") { MovesPeople = true }];

    /// <inheritdoc />
    public ChannelField? PersonField { get; } = new("token", "password");

    /// <inheritdoc />
    public async Task<ChannelSettings> CheckAsync(ChannelSettings settings, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(settings);
        using var request = new HttpRequestMessage(HttpMethod.Get, settings["server"].TrimEnd('/') + "/version");
        var answer = await http.SendAsync(Id, request, [], cancellationToken).ConfigureAwait(false);
        answer.Require(ChannelProblem.Other);
        if (!(answer.Json() is { ValueKind: JsonValueKind.Object } json && json.TryGetProperty("version", out _)))
        {
            throw new ChannelException(Id, ChannelProblem.Other, "this is not a Gotify server");
        }

        return settings.Named(new Uri(settings["server"]).Authority);
    }

    /// <inheritdoc />
    public async Task<(string Address, string Name)> ResolveAsync(ChannelSettings settings, Applicant person, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(person);

        if (!Token().IsMatch(person.Given))
        {
            throw new ChannelException(Id, ChannelProblem.Shape, "not a token");
        }

        // An empty message is refused with 400 when the token is right, with 401 when it is not: nothing is ever shown.
        var answer = await PostAsync(settings, person.Given, new { }, cancellationToken).ConfigureAwait(false);
        if (answer.Status != HttpStatusCode.BadRequest)
        {
            answer.Require(ChannelProblem.Token);
        }

        return (person.Given, settings.Name);
    }

    /// <inheritdoc />
    public async Task SendAsync(ChannelSettings settings, string address, Message message, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(message);
        var extras = new Dictionary<string, object> { ["client::display"] = new { contentType = "text/markdown" } };
        if (message.Sections.SelectMany(s => s.Lines).FirstOrDefault(l => l.Link is not null)?.Link is { } link)
        {
            extras["client::notification"] = new { click = new { url = link.AbsoluteUri } };
        }

        var body = MarkdownFormat.Body(message, MaxText, "  \n") + (message.Footer.Length > 0 ? $"\n\n*{MarkdownFormat.Escape(message.Footer)}*" : string.Empty);
        var answer = await PostAsync(settings, address, new { title = message.Title.Length > 0 ? message.Title : "NeverFin", message = body, priority = Priority, extras }, cancellationToken).ConfigureAwait(false);

        // Only Gotify itself knows that the application is gone. A proxy in front of it answers something else, and only for a while.
        var isGotify = answer.Json() is { ValueKind: JsonValueKind.Object } json && json.TryGetProperty("errorCode", out _);
        answer.Require(answer.Status switch
        {
            HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden when isGotify => ChannelProblem.Blocked,
            HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden or HttpStatusCode.NotFound => ChannelProblem.Unreachable,
            _ => null,
        });
    }

    private async Task<ChannelAnswer> PostAsync(ChannelSettings settings, string token, object body, CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, settings["server"].TrimEnd('/') + "/message") { Content = JsonContent.Create(body) };
        request.Headers.TryAddWithoutValidation("X-Gotify-Key", token);
        return await http.SendAsync(Id, request, [token], cancellationToken).ConfigureAwait(false);
    }

    [GeneratedRegex("^[A-Za-z0-9._-]{8,200}$")]
    private static partial Regex Token();
}

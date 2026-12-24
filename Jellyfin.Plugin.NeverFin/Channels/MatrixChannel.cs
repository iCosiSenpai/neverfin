using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.RegularExpressions;
using Jellyfin.Plugin.NeverFin.Messages;

namespace Jellyfin.Plugin.NeverFin.Channels;

/// <summary>
/// Matrix, through an account of the admin made for NeverFin. It opens a room with each person, who proves
/// to be there by reading the code in it. The room is not end-to-end encrypted.
/// </summary>
/// <param name="http">Makes the requests.</param>
public sealed partial class MatrixChannel(ChannelHttp http) : IChannel
{
    private const string Api = "/_matrix/client/v3/";
    private const int MaxText = 20_000;

    /// <inheritdoc />
    public string Id => "matrix";

    /// <inheritdoc />
    public ConnectBy ConnectBy => ConnectBy.Code;

    /// <inheritdoc />
    public IReadOnlyList<ChannelField> Fields { get; } =
    [
        new ChannelField("server", "url", Default: "https://matrix.org") { MovesPeople = true },
        new ChannelField("user", "text") { MovesPeople = true },
        new ChannelField("password", "password"),
    ];

    /// <inheritdoc />
    public ChannelField? PersonField { get; } = new("address", "text");

    /// <summary>
    /// Signs in once and keeps the access token in place of the password, which is never saved.
    /// </summary>
    /// <param name="settings">What the admin wrote, or the token of the last time.</param>
    /// <param name="cancellationToken">Stops the request.</param>
    /// <returns>The settings, with the token.</returns>
    public async Task<ChannelSettings> CheckAsync(ChannelSettings settings, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(settings);
        if (Token().IsMatch(settings["password"]))
        {
            var known = await CallAsync(settings, HttpMethod.Get, "account/whoami", null, cancellationToken).ConfigureAwait(false);
            if (known.Status != HttpStatusCode.Unauthorized)
            {
                known.Require(ChannelProblem.Other);
                return settings.Named(Text(known, "user_id") ?? throw new ChannelException(Id, ChannelProblem.Other, "this is not a Matrix server"));
            }
        }

        var login = new { type = "m.login.password", identifier = new { type = "m.id.user", user = settings["user"] }, password = settings["password"], initial_device_display_name = "NeverFin" };
        var answer = await CallAsync(settings, HttpMethod.Post, "login", login, cancellationToken, false).ConfigureAwait(false);
        answer.Require(answer.Status is HttpStatusCode.Forbidden or HttpStatusCode.Unauthorized ? ChannelProblem.Token : ChannelProblem.Other);
        if (Text(answer, "user_id") is not { } name || Text(answer, "access_token") is not { } token)
        {
            throw new ChannelException(Id, ChannelProblem.Other, "this is not a Matrix server");
        }

        return new ChannelSettings { Name = name, Values = new Dictionary<string, string>(settings.Values) { ["password"] = token } };
    }

    /// <inheritdoc />
    public async Task<(string Address, string Name)> ResolveAsync(ChannelSettings settings, Applicant person, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(person);
        if (!User().IsMatch(person.Given) || person.Given == settings.Name)
        {
            throw new ChannelException(Id, ChannelProblem.Shape, "not a user ID");
        }

        var room = new { name = "NeverFin", is_direct = true, preset = "private_chat", invite = new[] { person.Given } };
        var answer = await CallAsync(settings, HttpMethod.Post, "createRoom", room, cancellationToken).ConfigureAwait(false);
        answer.Require(answer.Status == HttpStatusCode.Unauthorized ? ChannelProblem.Token : ChannelProblem.Blocked);
        return ((Text(answer, "room_id") ?? throw new ChannelException(Id, ChannelProblem.Other, "no room")) + " " + person.Given, person.Given);
    }

    /// <inheritdoc />
    public async Task SendAsync(ChannelSettings settings, string address, Message message, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(address);
        ArgumentNullException.ThrowIfNull(message);
        var parts = address.Split(' ');
        var room = "rooms/" + Uri.EscapeDataString(parts[0]);

        // A room takes messages even when the person has left it: they would be lost without anybody knowing.
        var member = await CallAsync(settings, HttpMethod.Get, $"{room}/state/m.room.member/{Uri.EscapeDataString(parts[^1])}", null, cancellationToken).ConfigureAwait(false);
        member.Require(member.Status == HttpStatusCode.Forbidden ? ChannelProblem.Blocked : null);
        if (Text(member, "membership") is not ("join" or "invite"))
        {
            throw new ChannelException(Id, ChannelProblem.Blocked, "the person left the room");
        }

        var content = new
        {
            msgtype = "m.text",
            body = (message.Title + "\n\n" + TextFormat.Body(message, MaxText, true)).Trim('\n'),
            format = "org.matrix.custom.html",
            formatted_body = Format(message),
        };
        var answer = await CallAsync(settings, HttpMethod.Put, $"{room}/send/m.room.message/{Guid.NewGuid():N}", content, cancellationToken).ConfigureAwait(false);
        answer.Require(answer.Status == HttpStatusCode.Forbidden ? ChannelProblem.Blocked : null);
    }

    /// <summary>
    /// Writes a message with the HTML Matrix allows.
    /// </summary>
    /// <param name="message">The message.</param>
    /// <returns>The text; every text that comes from outside is escaped.</returns>
    internal static string Format(Message message)
    {
        var body = TextFormat.Whole(message, MaxText, h => $"<strong>{Escape(h)}</strong>\n", l => (l.Link is { Scheme: "https" } link ? $"<a href=\"{WebUtility.HtmlEncode(link.AbsoluteUri)}\">{Escape(l.Text)}</a>" : Escape(l.Text)) + Escape(l.Rest) + "\n");
        return string.Join("\n\n", new[] { message.Title.Length > 0 ? $"<strong>{Escape(message.Title)}</strong>" : string.Empty, body, message.Footer.Length > 0 ? $"<em>{Escape(message.Footer)}</em>" : string.Empty }.Where(p => p.Length > 0)).Replace("\n", "<br>", StringComparison.Ordinal);
    }

    private static string Escape(string text) => WebUtility.HtmlEncode(TextFormat.Plain(text));

    private static string? Text(ChannelAnswer answer, string name)
        => answer.Json() is { ValueKind: JsonValueKind.Object } json && json.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    private async Task<ChannelAnswer> CallAsync(ChannelSettings settings, HttpMethod method, string path, object? body, CancellationToken cancellationToken, bool isSignedIn = true)
    {
        using var request = new HttpRequestMessage(method, settings["server"].TrimEnd('/') + Api + path) { Content = body is null ? null : JsonContent.Create(body) };
        if (isSignedIn)
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", settings["password"]);
        }

        return await http.SendAsync(Id, request, [settings["password"]], cancellationToken).ConfigureAwait(false);
    }

    [GeneratedRegex(@"^@[^\s:@]{1,200}:[A-Za-z0-9.\-]{1,200}(?::\d{1,5})?$")]
    private static partial Regex User();

    [GeneratedRegex("^[A-Za-z0-9._~+/=-]{20,}$")]
    private static partial Regex Token();
}

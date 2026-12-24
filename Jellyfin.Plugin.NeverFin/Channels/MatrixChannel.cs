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

    /// <summary>What stands before a token, where a password was: a password is never tried as a token.</summary>
    private const string Signed = "token:";

    /// <inheritdoc />
    public string Id => "matrix";

    /// <inheritdoc />
    public ConnectBy ConnectBy => ConnectBy.Code;

    /// <inheritdoc />
    public IReadOnlyList<ChannelField> Fields { get; } =
    [
        new ChannelField("server", "url", Default: "https://matrix.org"),
        new ChannelField("user", "text"),
        new ChannelField("password", "password") { MovesPeople = true }, // the rooms belong to the account, however its name is written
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
        if (settings["password"].StartsWith(Signed, StringComparison.Ordinal))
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

        return new ChannelSettings { Name = name, Values = new Dictionary<string, string>(settings.Values) { ["password"] = Signed + token } };
    }

    /// <inheritdoc />
    public async Task<(string Address, string Name)> ResolveAsync(ChannelSettings settings, Applicant person, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(person);
        if (User().Match(person.Given) is not { Success: true } match || person.Given == settings.Name || !IsServer(match.Groups[1].Value, settings.Name))
        {
            throw new ChannelException(Id, ChannelProblem.Shape, "not a user ID");
        }

        var room = new { name = "NeverFin", is_direct = true, preset = "private_chat", invite = new[] { person.Given } };
        var answer = await CallAsync(settings, HttpMethod.Post, "createRoom", room, cancellationToken).ConfigureAwait(false);
        answer.Require(answer.Status == HttpStatusCode.Unauthorized ? ChannelProblem.Token : ChannelProblem.Blocked);
        return ((Text(answer, "room_id") ?? throw new ChannelException(Id, ChannelProblem.Other, "no room")) + " " + person.Given, person.Given);
    }

    /// <summary>
    /// Leaves the room of a person, which also takes back an invitation, or ends the session of the account.
    /// </summary>
    /// <param name="settings">The settings it was used with.</param>
    /// <param name="address">The room and the person; null for the session.</param>
    /// <param name="cancellationToken">Stops the request.</param>
    /// <returns>A task.</returns>
    public async Task LeaveAsync(ChannelSettings settings, string? address, CancellationToken cancellationToken)
    {
        if (address?.Split(' ') is not [var room, var person])
        {
            (await CallAsync(settings, HttpMethod.Post, "logout", new { }, cancellationToken).ConfigureAwait(false)).Require();
            return;
        }

        room = "rooms/" + Uri.EscapeDataString(room);

        // An invitation stays on the other side when only the one who invited leaves.
        await CallAsync(settings, HttpMethod.Post, room + "/kick", new { user_id = person }, cancellationToken).ConfigureAwait(false);
        await CallAsync(settings, HttpMethod.Post, room + "/leave", new { }, cancellationToken).ConfigureAwait(false);
        (await CallAsync(settings, HttpMethod.Post, room + "/forget", new { }, cancellationToken).ConfigureAwait(false)).Require();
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
        Require(member);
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
        var answer = await CallAsync(settings, HttpMethod.Put, $"{room}/send/m.room.message/{message.Id:N}", content, cancellationToken).ConfigureAwait(false);
        Require(answer);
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

    /// <summary>
    /// Keeps the Matrix server from being sent to the inside of its own network. Its own name is always good.
    /// </summary>
    private static bool IsServer(string server, string self)
    {
        var host = server.Split(':')[0];
        return self.EndsWith(":" + server, StringComparison.OrdinalIgnoreCase)
            || !(host.Equals("localhost", StringComparison.OrdinalIgnoreCase) || IPAddress.TryParse(host, out _));
    }

    private static string Escape(string text) => WebUtility.HtmlEncode(TextFormat.Plain(text));

    /// <summary>
    /// Only Matrix itself knows that a room is closed. A proxy in front of it answers something else, and only for a while.
    /// </summary>
    private static void Require(ChannelAnswer answer) => answer.Require(
        answer.Status == HttpStatusCode.Unauthorized ? null
        : Text(answer, "errcode") is null ? ChannelProblem.Unreachable
        : answer.Status is HttpStatusCode.Forbidden or HttpStatusCode.NotFound ? ChannelProblem.Blocked
        : null);

    private static string? Text(ChannelAnswer answer, string name)
        => answer.Json() is { ValueKind: JsonValueKind.Object } json && json.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    private async Task<ChannelAnswer> CallAsync(ChannelSettings settings, HttpMethod method, string path, object? body, CancellationToken cancellationToken, bool isSignedIn = true)
    {
        using var request = new HttpRequestMessage(method, settings["server"].TrimEnd('/') + Api + path) { Content = body is null ? null : JsonContent.Create(body) };
        var secret = settings["password"];
        if (isSignedIn)
        {
            secret = secret[Math.Min(Signed.Length, secret.Length)..];
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", secret);
        }

        return await http.SendAsync(Id, request, [secret], cancellationToken).ConfigureAwait(false);
    }

    [GeneratedRegex(@"^@[^\s:@]{1,200}:([A-Za-z0-9.\-]{1,200}(?::\d{1,5})?)$")]
    private static partial Regex User();
}

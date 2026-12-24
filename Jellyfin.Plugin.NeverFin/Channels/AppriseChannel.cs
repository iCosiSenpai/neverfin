using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Jellyfin.Plugin.NeverFin.Messages;

namespace Jellyfin.Plugin.NeverFin.Channels;

/// <summary>
/// More than a hundred other services, through the admin's own Apprise server. The address of a person can name
/// any host, so only an administrator may write it.
/// </summary>
/// <param name="http">Makes the requests.</param>
public sealed partial class AppriseChannel(ChannelHttp http) : IChannel
{
    private const int MaxBytes = 30_000;

    /// <inheritdoc />
    public string Id => "apprise";

    /// <inheritdoc />
    public ConnectBy ConnectBy => ConnectBy.Address;

    /// <inheritdoc />
    public bool IsForAdmin => true;

    /// <inheritdoc />
    public IReadOnlyList<ChannelField> Fields { get; } =
    [
        // The addresses of the people contain their keys: they must not follow Apprise to another server.
        new ChannelField("server", "url") { MovesPeople = true },
        new ChannelField("user", "text", IsRequired: false, Default: "neverfin"),
        new ChannelField("password", "password", IsRequired: false) { With = "user" },
    ];

    /// <inheritdoc />
    public ChannelField? PersonField { get; } = new("url", "password");

    /// <inheritdoc />
    public async Task<ChannelSettings> CheckAsync(ChannelSettings settings, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(settings);
        using var request = Request(settings, HttpMethod.Get, "/status");
        var answer = await http.SendAsync(Id, request, [settings["password"]], cancellationToken).ConfigureAwait(false);

        // 417: something is not perfect, such as a folder it cannot write, but it can send.
        if (answer.Status != HttpStatusCode.ExpectationFailed)
        {
            answer.Require(answer.Status == HttpStatusCode.Unauthorized ? ChannelProblem.Token : ChannelProblem.Other);
        }

        if (!(answer.Json() is { ValueKind: JsonValueKind.Object } json && json.TryGetProperty("status", out _)))
        {
            throw new ChannelException(Id, ChannelProblem.Other, "this is not an Apprise server");
        }

        return settings.Named(new Uri(settings["server"]).Authority);
    }

    /// <inheritdoc />
    public Task<(string Address, string Name)> ResolveAsync(ChannelSettings settings, Applicant person, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(person);

        // Only the name of the service is shown: the rest is full of keys.
        return Address().Match(person.Given) is { Success: true } match
            ? Task.FromResult((person.Given, match.Groups[1].Value))
            : throw new ChannelException(Id, ChannelProblem.Shape, "not an address");
    }

    /// <inheritdoc />
    public async Task SendAsync(ChannelSettings settings, string address, Message message, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(message);
        using var request = Request(settings, HttpMethod.Post, "/notify/");
        request.Content = JsonContent.Create(new { urls = address, title = message.Title.Length > 0 ? TextFormat.Inert(message.Title) : "NeverFin", body = TextFormat.Body(message, MaxBytes, true), type = "info", format = "text" });

        // Apprise repeats what the service said, which can contain the keys in any shape: its words stay in its own log.
        var answer = await http.SendAsync(Id, request, null, cancellationToken).ConfigureAwait(false);
        if (answer.Status is HttpStatusCode.NoContent or HttpStatusCode.BadRequest)
        {
            throw new ChannelException(Id, ChannelProblem.Shape, "Apprise does not know this address");
        }

        answer.Require(answer.Status switch
        {
            HttpStatusCode.FailedDependency => ChannelProblem.Refused,
            HttpStatusCode.NotFound => ChannelProblem.Unreachable, // a proxy whose Apprise is off
            _ => null,
        });
    }

    private static HttpRequestMessage Request(ChannelSettings settings, HttpMethod method, string path)
    {
        var request = new HttpRequestMessage(method, settings["server"].TrimEnd('/') + path);
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        if (settings["password"].Length > 0)
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Basic", Convert.ToBase64String(Encoding.UTF8.GetBytes(settings["user"] + ":" + settings["password"])));
        }

        return request;
    }

    [GeneratedRegex(@"^([a-z][a-z0-9+.\-]{1,30})://[^\s,]+$", RegexOptions.IgnoreCase)]
    private static partial Regex Address();
}

using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using Jellyfin.Plugin.NeverFin.Messages;

namespace Jellyfin.Plugin.NeverFin.Channels;

/// <summary>
/// ntfy, on ntfy.sh or on the admin's own server. Whoever knows the name of a topic can read it, so NeverFin
/// makes up a long random one for each person.
/// </summary>
/// <param name="http">Makes the requests.</param>
public sealed class NtfyChannel(ChannelHttp http) : IChannel
{
    /// <summary>The beginning of every topic, so that a server with a login can allow them all with one rule.</summary>
    public const string Prefix = "neverfin-";

    /// <summary>ntfy turns longer messages into attachments.</summary>
    private const int MaxBytes = 3900;

    private const int MaxButtons = 3;

    private static readonly JsonSerializerOptions _json = new(JsonSerializerDefaults.Web) { DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull };

    /// <inheritdoc />
    public string Id => "ntfy";

    /// <inheritdoc />
    public ConnectBy ConnectBy => ConnectBy.Address;

    /// <inheritdoc />
    public IReadOnlyList<ChannelField> Fields { get; } =
    [
        new ChannelField("server", "url", Default: "https://ntfy.sh") { MovesPeople = true },
        new ChannelField("token", "password", IsRequired: false, IsAdvanced: true),
    ];

    /// <inheritdoc />
    public ChannelField? PersonField => null;

    /// <inheritdoc />
    public async Task<ChannelSettings> CheckAsync(ChannelSettings settings, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(settings);

        // Nobody listens to this topic. Writing is the only thing that proves that writing works.
        await PublishAsync(settings, new Publication(Prefix + "check", null, "NeverFin", Priority: 1), ChannelProblem.Other, cancellationToken).ConfigureAwait(false);
        return settings.Named(new Uri(settings["server"]).Authority);
    }

    /// <inheritdoc />
    public Task<(string Address, string Name)> ResolveAsync(ChannelSettings settings, Applicant person, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(settings);
        var topic = Prefix + RandomNumberGenerator.GetString("abcdefghijkmnpqrstuvwxyz23456789", 24);
        return Task.FromResult((topic, settings.Name));
    }

    /// <inheritdoc />
    public Task SendAsync(ChannelSettings settings, string address, Message message, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(message);
        var links = message.Sections.SelectMany(s => s.Lines).Where(l => l.Link is not null).ToList();
        return PublishAsync(
            settings,
            new Publication(
                address,
                message.Title.Length > 0 ? TextFormat.Cut(message.Title, 200) : "NeverFin",
                TextFormat.Body(message, MaxBytes, false),
                links.FirstOrDefault()?.Link,
                links.Count == 0 ? null : [.. links.Where(l => !l.IsAction).Take(MaxButtons - links.Count(l => l.IsAction)).Concat(links.Where(l => l.IsAction)).Select(l => new Button("view", TextFormat.Cut(l.Text, 40), l.Link!))]),
            ChannelProblem.Unreachable, // it was an ntfy server when the admin saved it, and it will be again
            cancellationToken);
    }

    /// <inheritdoc />
    public Subscription Subscribe(ChannelSettings settings, string address)
    {
        ArgumentNullException.ThrowIfNull(settings);
        var server = new Uri(settings["server"]);
        var app = new Uri($"ntfy://{server.Authority}{server.AbsolutePath.TrimEnd('/')}/{address}?display=NeverFin{(server.Scheme == Uri.UriSchemeHttp ? "&secure=false" : string.Empty)}");
        return new Subscription(app, settings["server"].TrimEnd('/'), address);
    }

    private async Task PublishAsync(ChannelSettings settings, Publication publication, ChannelProblem whenNotNtfy, CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, settings["server"].TrimEnd('/') + "/") { Content = JsonContent.Create(publication, options: _json) };
        if (settings["token"] is { Length: > 0 } token)
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        }

        var answer = await http.SendAsync(Id, request, [settings["token"], publication.Topic], cancellationToken).ConfigureAwait(false);

        // The web page of something else also answers 200: only ntfy gives back the message with its ID.
        if (answer.IsOk && !(answer.Json() is { ValueKind: JsonValueKind.Object } json && json.TryGetProperty("id", out _)))
        {
            throw new ChannelException(Id, whenNotNtfy, "this is not an ntfy server");
        }

        answer.Require(answer.Status is HttpStatusCode.NotFound or HttpStatusCode.MethodNotAllowed ? whenNotNtfy : null);
    }

    private sealed record Publication(string Topic, string? Title, string Message, Uri? Click = null, IReadOnlyList<Button>? Actions = null, int? Priority = null);

    private sealed record Button(string Action, string Label, Uri Url);
}

using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;
using Jellyfin.Plugin.NeverFin.Messages;

namespace Jellyfin.Plugin.NeverFin.Channels;

/// <summary>
/// Pushover, through an application of the admin. Each person gives their user key.
/// </summary>
/// <param name="http">Makes the requests.</param>
public sealed partial class PushoverChannel(ChannelHttp http) : IChannel
{
    private const string Api = "https://api.pushover.net/1/";
    private const int MaxTitle = 250;
    private const int MaxText = 1024;

    /// <inheritdoc />
    public string Id => "pushover";

    /// <inheritdoc />
    public ConnectBy ConnectBy => ConnectBy.Address;

    /// <inheritdoc />
    public int Capacity => MaxText;

    /// <inheritdoc />
    public int Size(Message message) => TextFormat.Size(message, false);

    /// <inheritdoc />
    public IReadOnlyList<ChannelField> Fields { get; } = [new ChannelField("token", "password")];

    /// <inheritdoc />
    public ChannelField? PersonField { get; } = new("key", "password");

    /// <inheritdoc />
    public async Task<ChannelSettings> CheckAsync(ChannelSettings settings, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(settings);
        if (!Key().IsMatch(settings["token"]))
        {
            throw new ChannelException(Id, ChannelProblem.Shape, "not a token");
        }

        // Nobody has this key: what matters is which of the two Pushover complains about.
        var answer = await PostAsync("users/validate.json", settings, new string('0', 30), [], cancellationToken).ConfigureAwait(false);
        if (!Complains(answer, "user"))
        {
            Require(answer);
        }

        return settings.Named("Pushover");
    }

    /// <inheritdoc />
    public async Task<(string Address, string Name)> ResolveAsync(ChannelSettings settings, Applicant person, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(person);
        if (!Key().IsMatch(person.Given))
        {
            throw new ChannelException(Id, ChannelProblem.Shape, "not a key");
        }

        Require(await PostAsync("users/validate.json", settings, person.Given, [], cancellationToken).ConfigureAwait(false));
        return (person.Given, "Pushover");
    }

    /// <inheritdoc />
    public async Task SendAsync(ChannelSettings settings, string address, Message message, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(message);
        var values = new List<KeyValuePair<string, string>>
        {
            new("title", message.Title.Length > 0 ? TextFormat.Cut(message.Title, MaxTitle) : "NeverFin"),
            new("message", TextFormat.Body(message, MaxText, false)),
        };
        if (message.Sections.SelectMany(s => s.Lines).FirstOrDefault(l => l.Link is { AbsoluteUri.Length: <= 512 }) is { Link: { } link } line)
        {
            values.Add(new("url", link.AbsoluteUri));
            values.Add(new("url_title", TextFormat.Cut(line.Text, 100)));
        }

        Require(await PostAsync("messages.json", settings, address, values, cancellationToken).ConfigureAwait(false));
    }

    /// <summary>
    /// Pushover answers 400 to everything it does not like, with the name of what is wrong.
    /// </summary>
    private static void Require(ChannelAnswer answer) => answer.Require(
        Complains(answer, "token") ? ChannelProblem.Token : Complains(answer, "user") ? ChannelProblem.Blocked : null);

    private static bool Complains(ChannelAnswer answer, string about)
        => answer.Status == HttpStatusCode.BadRequest && answer.Json() is { ValueKind: JsonValueKind.Object } json && json.TryGetProperty(about, out _);

    private async Task<ChannelAnswer> PostAsync(string path, ChannelSettings settings, string user, IEnumerable<KeyValuePair<string, string>> values, CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, Api + path) { Content = new FormUrlEncodedContent([new("token", settings["token"]), new("user", user), .. values]) };
        return await http.SendAsync(Id, request, [settings["token"], user], cancellationToken).ConfigureAwait(false);
    }

    [GeneratedRegex("^[A-Za-z0-9]{30}$")]
    private static partial Regex Key();
}

using System.Net;
using System.Net.Http.Json;
using System.Text.RegularExpressions;
using Jellyfin.Plugin.NeverFin.Messages;

namespace Jellyfin.Plugin.NeverFin.Channels;

/// <summary>
/// Slack, through an incoming webhook. Its address is a secret: whoever has it can write there.
/// </summary>
/// <param name="http">Makes the requests.</param>
public sealed partial class SlackChannel(ChannelHttp http) : IChannel
{
    private const string Api = "https://hooks.slack.com/services/";
    private const int MaxText = 10_000;

    /// <inheritdoc />
    public string Id => "slack";

    /// <inheritdoc />
    public ConnectBy ConnectBy => ConnectBy.Address;

    /// <inheritdoc />
    public IReadOnlyList<ChannelField> Fields => [];

    /// <inheritdoc />
    public ChannelField? PersonField { get; } = new("webhook", "password");

    /// <inheritdoc />
    public async Task<ChannelSettings> CheckAsync(ChannelSettings settings, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(settings);
        using var request = new HttpRequestMessage(HttpMethod.Get, "https://slack.com/api/api.test");
        (await http.SendAsync(Id, request, [], cancellationToken).ConfigureAwait(false)).Require(ChannelProblem.Unreachable);
        return settings.Named("Slack");
    }

    /// <inheritdoc />
    public async Task<(string Address, string Name)> ResolveAsync(ChannelSettings settings, Applicant person, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(person);

        // Rebuilt from its parts: a person can never make the server call anything but Slack.
        if (Webhook().Match(person.Given) is not { Success: true } match)
        {
            throw new ChannelException(Id, ChannelProblem.Shape, "not a webhook");
        }

        // A message without text is refused, but only after looking for the webhook: nothing is ever shown.
        var address = Api + match.Groups[1].Value;
        var answer = await PostAsync(address, new { }, cancellationToken).ConfigureAwait(false);
        if (answer.Status != HttpStatusCode.BadRequest || !(answer.Body.Contains("no_text", StringComparison.Ordinal) || answer.Body.Contains("invalid_payload", StringComparison.Ordinal)))
        {
            answer.Require(ChannelProblem.Token);
        }

        return (address, "Slack");
    }

    /// <inheritdoc />
    public async Task SendAsync(ChannelSettings settings, string address, Message message, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(address);
        ArgumentNullException.ThrowIfNull(message);
        var answer = await PostAsync(address, new { text = Format(message), unfurl_links = false, unfurl_media = false }, cancellationToken).ConfigureAwait(false);
        answer.Require(answer.Status is HttpStatusCode.Forbidden or HttpStatusCode.NotFound or HttpStatusCode.Gone ? ChannelProblem.Blocked : null);
    }

    /// <summary>
    /// Writes a message with Slack's own markup.
    /// </summary>
    /// <param name="message">The message.</param>
    /// <returns>The text; what comes from outside can neither mention anybody nor add links.</returns>
    internal static string Format(Message message)
    {
        var body = TextFormat.Whole(message, MaxText, h => $"*{Escape(h)}*\n", l => (l.Link is { Scheme: "https" } link ? $"<{Attribute(link)}|{Escape(l.Text)}>" : Escape(l.Text)) + Escape(l.Rest) + "\n");
        return string.Join("\n\n", new[] { message.Title.Length > 0 ? $"*{Escape(message.Title)}*" : string.Empty, body, message.Footer.Length > 0 ? $"_{Escape(message.Footer)}_" : string.Empty }.Where(p => p.Length > 0));
    }

    /// <summary>
    /// Keeps texts of other people plain. Slack has no escape for its own marks, so an invisible character stands next to them.
    /// </summary>
    private static string Escape(string text) => Mark().Replace(
        TextFormat.Plain(text)
            .Replace("&", "&amp;", StringComparison.Ordinal)
            .Replace("<", "&lt;", StringComparison.Ordinal)
            .Replace(">", "&gt;", StringComparison.Ordinal)
            .Replace('|', '¦'),
        "\u2060$0\u2060");

    private static string Attribute(Uri link) => link.AbsoluteUri.Replace("&", "&amp;", StringComparison.Ordinal).Replace("|", "%7C", StringComparison.Ordinal);

    private async Task<ChannelAnswer> PostAsync(string address, object body, CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, address) { Content = JsonContent.Create(body) };
        return await http.SendAsync(Id, request, address[Api.Length..].Split('/'), cancellationToken).ConfigureAwait(false);
    }

    [GeneratedRegex("^https://hooks\\.slack\\.com/services/(T[A-Z0-9]{5,20}/B[A-Z0-9]{5,20}/[A-Za-z0-9]{15,60})/?$")]
    private static partial Regex Webhook();

    [GeneratedRegex("[*_~`]")]
    private static partial Regex Mark();
}

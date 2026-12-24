using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using Jellyfin.Plugin.NeverFin.Messages;

namespace Jellyfin.Plugin.NeverFin.Channels;

/// <summary>
/// Discord, through a webhook of a channel. The address of a webhook is a secret: whoever has it can write there.
/// </summary>
/// <param name="http">Makes the requests.</param>
public sealed partial class DiscordChannel(ChannelHttp http) : IChannel
{
    private const string Api = "https://discord.com/api/";
    private const int MaxTitle = 250;
    private const int MaxText = 3900;
    private const int Coral = 0xFF7A59;

    private static readonly JsonSerializerOptions _json = new() { DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull };

    /// <inheritdoc />
    public string Id => "discord";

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
        using var request = new HttpRequestMessage(HttpMethod.Get, Api + "v10/gateway");
        (await http.SendAsync(Id, request, [], cancellationToken).ConfigureAwait(false)).Require(ChannelProblem.Unreachable);
        return settings.Named("Discord");
    }

    /// <inheritdoc />
    public async Task<(string Address, string Name)> ResolveAsync(ChannelSettings settings, string given, CancellationToken cancellationToken)
    {
        // Rebuilt from its parts: a person can never make the server call anything but Discord.
        if (Webhook().Match(given?.Trim() ?? string.Empty) is not { Success: true } match)
        {
            throw new ChannelException(Id, ChannelProblem.Shape, "not a webhook");
        }

        var address = $"{Api}webhooks/{match.Groups[1].Value}/{match.Groups[2].Value}";
        using var request = new HttpRequestMessage(HttpMethod.Get, address);
        var answer = await http.SendAsync(Id, request, [match.Groups[2].Value], cancellationToken).ConfigureAwait(false);
        answer.Require(ChannelProblem.Token);
        var name = answer.Json() is { ValueKind: JsonValueKind.Object } json && json.TryGetProperty("name", out var n) && n.ValueKind == JsonValueKind.String ? n.GetString()! : "Discord";
        return (address, name);
    }

    /// <inheritdoc />
    public async Task SendAsync(ChannelSettings settings, string address, Message message, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(address);
        ArgumentNullException.ThrowIfNull(message);
        using var request = new HttpRequestMessage(HttpMethod.Post, address)
        {
            Content = JsonContent.Create(new
            {
                username = "NeverFin",
                allowed_mentions = new { parse = Array.Empty<string>() },
                embeds = new[]
                {
                    new
                    {
                        title = message.Title.Length > 0 ? TextFormat.Cut(message.Title, MaxTitle) : null,
                        description = Format(message),
                        color = Coral,
                        footer = message.Footer.Length > 0 ? new { text = message.Footer } : null,
                    },
                },
            }, options: _json),
        };
        var answer = await http.SendAsync(Id, request, [address[(address.LastIndexOf('/') + 1)..]], cancellationToken).ConfigureAwait(false);
        answer.Require(answer.Status is HttpStatusCode.Unauthorized or HttpStatusCode.NotFound ? ChannelProblem.Blocked : null);
    }

    /// <summary>
    /// Writes a message with Discord's Markdown.
    /// </summary>
    /// <param name="message">The message.</param>
    /// <returns>The text; every text that comes from outside is escaped.</returns>
    internal static string Format(Message message)
    {
        var text = new StringBuilder();
        foreach (var section in message.Sections)
        {
            if (section.Heading.Length > 0)
            {
                text.Append("\n**").Append(Escape(section.Heading)).Append("**\n");
            }

            foreach (var line in section.Lines)
            {
                var written = (line.Link is { Scheme: "https" } link ? $"[{Escape(line.Text)}]({link.AbsoluteUri.Replace(")", "%29", StringComparison.Ordinal)})" : Escape(line.Text)) + Escape(line.Rest) + "\n";
                if (text.Length + written.Length > MaxText)
                {
                    break;
                }

                text.Append(written);
            }
        }

        return text.ToString().Trim('\n');
    }

    /// <summary>
    /// Keeps texts of other people plain: no formatting, no links, no mentions.
    /// </summary>
    private static string Escape(string text) => TextFormat.Plain(Markdown().Replace(text, "\\$0"));

    [GeneratedRegex(@"^https://(?:(?:ptb|canary)\.)?discord(?:app)?\.com/api/(?:v\d{1,2}/)?webhooks/(\d{5,25})/([A-Za-z0-9_-]{20,120})/?(?:\?.*)?$")]
    private static partial Regex Webhook();

    [GeneratedRegex(@"[\\`*_~|<>\[\]()#@-]")]
    private static partial Regex Markdown();
}

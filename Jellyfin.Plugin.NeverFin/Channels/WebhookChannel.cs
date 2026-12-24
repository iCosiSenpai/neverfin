using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Jellyfin.Plugin.NeverFin.Library;
using Jellyfin.Plugin.NeverFin.Messages;

namespace Jellyfin.Plugin.NeverFin.Channels;

/// <summary>
/// Any program that accepts a web request: the admin decides address, method, headers and body, with
/// placeholders for the parts of the message.
/// </summary>
/// <param name="http">Makes the requests.</param>
/// <param name="library">Knows the names of the people.</param>
public sealed partial class WebhookChannel(ChannelHttp http, ILibrary library) : IChannel
{
    /// <summary>A body most programs can read.</summary>
    public const string DefaultBody = """{"user": "{user}", "title": "{title}", "text": "{text}"}""";

    private const string Json = "application/json";
    private const int MaxBytes = 30_000;
    private const int MaxBytesInAddress = 1500;

    /// <inheritdoc />
    public string Id => "webhook";

    /// <summary>Gets what also fits in an address, where the text may go.</summary>
    public int Capacity => MaxBytesInAddress;

    /// <inheritdoc />
    public ConnectBy ConnectBy => ConnectBy.Address;

    /// <inheritdoc />
    public IReadOnlyList<ChannelField> Fields { get; } =
    [
        new ChannelField("url", "url") { IsSecret = true },
        new ChannelField("method", "select", Default: "POST") { Options = ["POST", "PUT", "PATCH", "GET"] },
        new ChannelField("headers", "textarea", IsRequired: false) { IsSecret = true, With = "url" },
        new ChannelField("body", "textarea", IsRequired: false, Default: DefaultBody),
    ];

    /// <inheritdoc />
    public ChannelField? PersonField => null;

    /// <inheritdoc />
    public async Task<ChannelSettings> CheckAsync(ChannelSettings settings, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(settings);
        if (!Fields[1].Options.Contains(settings["method"]) || Headers(settings) is not { } headers || !IsWritten(settings["body"], headers))
        {
            throw new ChannelException(Id, ChannelProblem.Shape, "a header or the body is not written well");
        }

        // The only way to know whether it works is to use it.
        await SendAsync(settings, "NeverFin", new Message("NeverFin", "Test", [new MessageSection(string.Empty, [new MessageLine("Test")])], string.Empty), cancellationToken).ConfigureAwait(false);

        // The address is a secret, its host included: people see this name.
        return settings.Named("Webhook");
    }

    /// <inheritdoc />
    public Task<(string Address, string Name)> ResolveAsync(ChannelSettings settings, Applicant person, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(person);
        return Task.FromResult((person.UserId.ToString("N"), settings.Name)); // the name may change
    }

    /// <inheritdoc />
    public async Task SendAsync(ChannelSettings settings, string address, Message message, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(message);
        var headers = Headers(settings) ?? [];
        var user = Guid.TryParse(address, out var id) && library.GetUser(id) is { } person ? person.Name : address;
        var method = new HttpMethod(settings["method"]);
        using var request = new HttpRequestMessage(method, Fill(settings["url"], user, message, MaxBytesInAddress, InAddress));
        if (method != HttpMethod.Get)
        {
            var type = ContentType(headers);
            bool Is(string part) => type.Contains(part, StringComparison.OrdinalIgnoreCase);
            var body = Fill(settings["body"], user, message, MaxBytes, IsJson(type) ? InJson : Is("x-www-form-urlencoded") ? Uri.EscapeDataString : Is("xml") || Is("html") ? WebUtility.HtmlEncode! : v => v);
            request.Content = new ByteArrayContent(Encoding.UTF8.GetBytes(body));
            request.Content.Headers.ContentType = MediaTypeHeaderValue.TryParse(type, out var parsed) ? parsed : new MediaTypeHeaderValue(Json);
        }

        foreach (var (name, value) in headers.Where(h => !h.Name.Equals("Content-Type", StringComparison.OrdinalIgnoreCase)))
        {
            request.Headers.TryAddWithoutValidation(name, value);
        }

        // The program may repeat what it received, keys included, so its words are not written anywhere.
        var answer = await http.SendAsync(Id, request, null, cancellationToken).ConfigureAwait(false);
        answer.Require(answer.Status switch
        {
            HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden => null, // the admin can write the right key, and the messages wait
            HttpStatusCode.NotFound or HttpStatusCode.Gone => ChannelProblem.Unreachable, // a program that is off, behind a proxy
            _ => ChannelProblem.Other,
        });
    }

    private static string Fill(string template, string user, Message message, int maxBytes, Func<string, string> escape) => Placeholder().Replace(template, m => escape(m.Groups[1].Value switch
    {
        "user" => user,
        "title" => message.Title.Length > 0 ? TextFormat.Inert(message.Title) : "NeverFin",
        "text" => TextFormat.Body(message, maxBytes, true),
        "brief" => TextFormat.Inert(message.Brief.Length > 0 ? message.Brief : message.Title),
        _ => message.Sections.SelectMany(s => s.Lines).FirstOrDefault(l => l.Link is not null)?.Link?.AbsoluteUri ?? string.Empty,
    }));

    /// <summary>
    /// A name made of dots would climb the path instead of filling it.
    /// </summary>
    private static string InAddress(string value) => value is "." or ".." ? "_" : Uri.EscapeDataString(value);

    private static string InJson(string value) => JsonSerializer.Serialize(value)[1..^1];

    private static string ContentType(List<(string Name, string Value)> headers)
        => headers.FirstOrDefault(h => h.Name.Equals("Content-Type", StringComparison.OrdinalIgnoreCase)).Value ?? Json;

    private static bool IsJson(string type) => type.Contains("json", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// A comma too many in the body would only be found out when a season ends.
    /// </summary>
    private static bool IsWritten(string body, List<(string Name, string Value)> headers)
    {
        if (body.Length == 0 || !IsJson(ContentType(headers)))
        {
            return true;
        }

        try
        {
            JsonDocument.Parse(Fill(body, "x", Message.Notice("x"), MaxBytes, InJson)).Dispose();
            return true;
        }
        catch (JsonException)
        {
            return false;
        }
    }

    /// <summary>
    /// Reads "Name: value" lines; null when one is something else. A dash alone means that there are none.
    /// </summary>
    private static List<(string Name, string Value)>? Headers(ChannelSettings settings)
    {
        var headers = new List<(string, string)>();
        foreach (var line in (settings["headers"].Trim() == "-" ? string.Empty : settings["headers"]).Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (Header().Match(line) is not { Success: true } match)
            {
                return null;
            }

            headers.Add((match.Groups[1].Value, match.Groups[2].Value));
        }

        return headers;
    }

    [GeneratedRegex(@"\{(user|title|text|brief|link)\}")]
    private static partial Regex Placeholder();

    [GeneratedRegex(@"^([A-Za-z0-9!#$%&'*+.^_`|~-]+):[ \t]*([\x21-\x7E][\x20-\x7E]*)$")]
    private static partial Regex Header();
}

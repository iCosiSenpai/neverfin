using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Text;
using Jellyfin.Plugin.NeverFin.Messages;
using MailKit;
using MailKit.Net.Smtp;
using MailKit.Security;
using MimeKit;

namespace Jellyfin.Plugin.NeverFin.Channels;

/// <summary>
/// Email, through the admin's mail provider.
/// </summary>
public sealed class EmailChannel : IChannel
{
    private const int DirectTls = 465;
    private const int Timeout = 30_000;

    /// <inheritdoc />
    public string Id => "email";

    /// <inheritdoc />
    public ConnectBy ConnectBy => ConnectBy.Code;

    /// <inheritdoc />
    public int Capacity => 50_000;

    /// <inheritdoc />
    public IReadOnlyList<ChannelField> Fields { get; } =
    [
        new ChannelField("server", "text"),
        new ChannelField("port", "number", Default: "587"),
        new ChannelField("user", "text", IsRequired: false),
        new ChannelField("password", "password", IsRequired: false) { With = "user" },
        new ChannelField("from", "email"),
    ];

    /// <inheritdoc />
    public ChannelField? PersonField { get; } = new("address", "email");

    /// <inheritdoc />
    public async Task<ChannelSettings> CheckAsync(ChannelSettings settings, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(settings);
        if (!int.TryParse(settings["port"], NumberStyles.None, CultureInfo.InvariantCulture, out var port) || port is 0 or > 65535
            || Uri.CheckHostName(settings["server"]) == UriHostNameType.Unknown || Read(settings["from"]) is null)
        {
            throw new ChannelException(Id, ChannelProblem.Shape, "incomplete");
        }

        await UseAsync(settings, [], (_, _) => Task.CompletedTask, cancellationToken).ConfigureAwait(false);
        return settings.Named(settings["from"]);
    }

    /// <inheritdoc />
    public Task<(string Address, string Name)> ResolveAsync(ChannelSettings settings, Applicant person, CancellationToken cancellationToken)
        => Read(person?.Given ?? string.Empty) is { } address
            ? Task.FromResult((address.Address, address.Address))
            : throw new ChannelException(Id, ChannelProblem.Shape, "not an address");

    /// <inheritdoc />
    public async Task SendAsync(ChannelSettings settings, string address, Message message, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(settings);
        using var mail = Write(settings["from"], address, message);
        await UseAsync(settings, [address], (client, token) => client.SendAsync(mail, token), cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Writes the email, as HTML and as plain text.
    /// </summary>
    /// <param name="from">The sender.</param>
    /// <param name="to">The recipient.</param>
    /// <param name="message">The message.</param>
    /// <returns>The email.</returns>
    internal static MimeMessage Write(string from, string to, Message message)
    {
        var mail = new MimeMessage
        {
            Subject = message.Title.Length > 0 ? message.Title : "NeverFin",
            Body = new BodyBuilder { TextBody = TextFormat.Body(message, 100_000, true), HtmlBody = Html(message) }.ToMessageBody(),
        };
        mail.From.Add(new MailboxAddress("NeverFin", Read(from)!.Address));
        mail.To.Add(new MailboxAddress(string.Empty, to));

        // Holiday replies must not come back.
        mail.Headers.Add(HeaderId.AutoSubmitted, "auto-generated");
        return mail;
    }

    private static string Html(Message message)
    {
        var html = new StringBuilder("<!DOCTYPE html><html><head><meta charset=\"utf-8\"><meta name=\"viewport\" content=\"width=device-width\"><meta name=\"color-scheme\" content=\"light dark\"></head>")
            .Append("<body style=\"margin:0;padding:24px 16px;font:16px/1.5 system-ui,sans-serif\"><div style=\"max-width:560px;margin:0 auto\">");
        if (message.Title.Length > 0)
        {
            html.Append("<h1 style=\"font-size:22px;line-height:1.3;margin:0 0 16px\">").Append(Encode(message.Title)).Append("</h1>");
        }

        foreach (var section in message.Sections)
        {
            if (section.Heading.Length > 0)
            {
                html.Append("<h2 style=\"font-size:17px;margin:20px 0 6px\">").Append(Encode(TextFormat.Plain(section.Heading))).Append("</h2>");
            }

            foreach (var line in section.Lines)
            {
                html.Append("<p style=\"margin:0 0 6px\">");
                html.Append(line.WebLink is { } link ? $"<a href=\"{Encode(link.AbsoluteUri)}\">{Encode(TextFormat.Plain(line.Text))}</a>" : Encode(TextFormat.Plain(line.Text)));
                html.Append(Encode(TextFormat.Plain(line.Rest))).Append("</p>");
            }
        }

        if (message.Footer.Length > 0)
        {
            html.Append("<p style=\"margin:24px 0 0;font-size:14px;opacity:.75\">").Append(Encode(message.Footer)).Append("</p>");
        }

        return html.Append("</div></body></html>").ToString();
    }

    private static string Encode(string text) => WebUtility.HtmlEncode(text);

    /// <summary>
    /// Reads one plain address: no names, no lists, nothing that could add a recipient.
    /// </summary>
    private static MailboxAddress? Read(string? text)
        => text?.Trim() is { Length: > 3 and <= 254 } address
            && MailboxAddress.TryParse(address, out var mailbox)
            && mailbox.Address == address
            && address.IndexOf('@', StringComparison.Ordinal) is > 0 and var at
            && at < address.Length - 1
            ? mailbox
            : null;

    private async Task UseAsync(ChannelSettings settings, IEnumerable<string> people, Func<SmtpClient, CancellationToken, Task> use, CancellationToken cancellationToken)
    {
        var (server, port) = (settings["server"], int.Parse(settings["port"], CultureInfo.InvariantCulture));

        // Outside the local network, the password never travels in the clear.
        var security = port == DirectTls ? SecureSocketOptions.SslOnConnect
            : ChannelHttp.IsLocal(server) ? SecureSocketOptions.StartTlsWhenAvailable
            : SecureSocketOptions.StartTls;
        using var client = new SmtpClient { Timeout = Timeout };
        try
        {
            await client.ConnectAsync(server, port, security, cancellationToken).ConfigureAwait(false);
            if (settings["user"].Length > 0)
            {
                // With these a hostile server can keep Jellyfin busy or fill its memory (GHSA-3g2r-x282-p7vr, GHSA-6r3r-9x33-g2j3).
                client.AuthenticationMechanisms.RemoveWhere(m => m == "NTLM" || m.StartsWith("SCRAM-", StringComparison.Ordinal));
                await client.AuthenticateAsync(settings["user"], settings["password"], cancellationToken).ConfigureAwait(false);
            }

            await use(client, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception e) when (Explain(e) is { } problem && !(e is OperationCanceledException && cancellationToken.IsCancellationRequested))
        {
            throw new ChannelException(Id, problem, ChannelException.Clean(e.Message, [settings["password"], settings["user"], settings["from"], .. people]));
        }

        try
        {
            await client.DisconnectAsync(true, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception e) when (e is IOException or SocketException or ProtocolException)
        {
            // The message was already accepted.
        }
    }

    private static ChannelProblem? Explain(Exception e) => e switch
    {
        SslHandshakeException => ChannelProblem.Server,
        AuthenticationException or ServiceNotAuthenticatedException => ChannelProblem.Token,
        NotSupportedException => ChannelProblem.Server, // no TLS, or no way to log in
        SmtpCommandException { StatusCode: < (SmtpStatusCode)500 } => ChannelProblem.Wait,
        SmtpCommandException { ErrorCode: SmtpErrorCode.RecipientNotAccepted } => ChannelProblem.Blocked,
        SmtpCommandException => ChannelProblem.Other,
        SocketException or IOException or ProtocolException or OperationCanceledException or TimeoutException => ChannelProblem.Unreachable,
        _ => null,
    };
}

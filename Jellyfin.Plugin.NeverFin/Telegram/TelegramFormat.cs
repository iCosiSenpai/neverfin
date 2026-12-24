using System.Text;
using System.Text.RegularExpressions;
using Jellyfin.Plugin.NeverFin.Messages;

namespace Jellyfin.Plugin.NeverFin.Telegram;

/// <summary>
/// Writes a message the way Telegram wants it.
/// </summary>
public static partial class TelegramFormat
{
    /// <summary>Telegram refuses messages over 4096 characters.</summary>
    private const int MaxLength = 3800;

    /// <summary>
    /// Formats a message.
    /// </summary>
    /// <param name="message">The message.</param>
    /// <returns>Telegram's HTML. Every text that comes from outside is escaped.</returns>
    public static string Format(Message message)
    {
        ArgumentNullException.ThrowIfNull(message);
        var html = new StringBuilder();
        if (message.Title.Length > 0)
        {
            html.Append("<b>").Append(Outside(message.Title)).Append("</b>\n");
        }

        foreach (var section in message.Sections)
        {
            if (section.Heading.Length > 0)
            {
                html.Append("\n<b>").Append(Outside(section.Heading)).Append("</b>\n");
            }

            foreach (var line in section.Lines)
            {
                var text = Outside(line.Text);
                var written = (line.Link is { Scheme: "https" } link ? $"<a href=\"{Escape(link.AbsoluteUri)}\">{text}</a>" : text) + Outside(line.Rest) + "\n";

                // Whole lines only: a cut tag would make Telegram refuse the message.
                if (html.Length + written.Length > MaxLength)
                {
                    break;
                }

                html.Append(written);
            }
        }

        if (message.Footer.Length > 0)
        {
            html.Append("\n<i>").Append(Escape(message.Footer)).Append("</i>");
        }

        return html.ToString().TrimEnd();
    }

    /// <summary>
    /// Escapes a text for Telegram's HTML. Accented letters stay as they are, unlike with WebUtility.
    /// </summary>
    /// <param name="text">The text.</param>
    /// <returns>The escaped text.</returns>
    public static string Escape(string text) => text
        .Replace("&", "&amp;", StringComparison.Ordinal)
        .Replace("<", "&lt;", StringComparison.Ordinal)
        .Replace(">", "&gt;", StringComparison.Ordinal)
        .Replace("\"", "&quot;", StringComparison.Ordinal);

    /// <summary>
    /// Escapes a text that other people wrote. Telegram turns anything like an address or a @name into a link:
    /// an invisible character keeps it plain text.
    /// </summary>
    private static string Outside(string? text) => Escape(LinkLike().Replace(text ?? string.Empty, "$0\u2060"));

    [GeneratedRegex(@"(?<=\w)\.(?=\p{L})|@(?=\w)|:(?=//)")]
    private static partial Regex LinkLike();
}

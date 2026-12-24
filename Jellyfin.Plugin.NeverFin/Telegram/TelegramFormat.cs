using System.Text;
using Jellyfin.Plugin.NeverFin.Messages;

namespace Jellyfin.Plugin.NeverFin.Telegram;

/// <summary>
/// Writes a message the way Telegram wants it.
/// </summary>
public static class TelegramFormat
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
        var html = new StringBuilder().Append("<b>").Append(Escape(message.Title)).Append("</b>\n");
        foreach (var section in message.Sections)
        {
            html.Append("\n<b>").Append(Escape(section.Heading)).Append("</b>\n");
            foreach (var line in section.Lines)
            {
                var text = Escape(line.Text);
                var written = (line.Link is { Scheme: "https" } link ? $"<a href=\"{Escape(link.AbsoluteUri)}\">{text}</a>" : text) + Escape(line.Rest) + "\n";

                // Whole lines only: a cut tag would make Telegram refuse the message.
                if (html.Length + written.Length > MaxLength)
                {
                    break;
                }

                html.Append(written);
            }
        }

        return html.Append("\n<i>").Append(Escape(message.Footer)).Append("</i>").ToString();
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
}

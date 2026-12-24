using System.Text;
using System.Text.RegularExpressions;
using Jellyfin.Plugin.NeverFin.Messages;
using Jellyfin.Plugin.NeverFin.Storage;

namespace Jellyfin.Plugin.NeverFin.Telegram;

/// <summary>
/// Writes a message the way Telegram wants it.
/// </summary>
public static partial class TelegramFormat
{
    /// <summary>Telegram refuses messages over 4096 characters.</summary>
    private const int MaxLength = 3800;

    private const string Check = "\u2713 ";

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
                var written = (line.WebLink is { } link ? $"<a href=\"{Escape(link.AbsoluteUri)}\">{text}</a>" : text) + Outside(line.Rest) + "\n";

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
    /// Writes the buttons of a message.
    /// </summary>
    /// <param name="message">The message.</param>
    /// <returns>The buttons, or null.</returns>
    public static TelegramButtons? Buttons(Message message)
    {
        ArgumentNullException.ThrowIfNull(message);
        return message.Buttons.Count == 0 ? null : new TelegramButtons([.. message.Buttons.Select(row => (IReadOnlyList<TelegramButton>)[.. row.Select(b => Button(b.Label, new Press(b.Mark, !b.IsOn, b.Anime, b.UserId)))])]);
    }

    /// <summary>
    /// Writes the same buttons after one of them was pressed.
    /// </summary>
    /// <param name="buttons">The buttons.</param>
    /// <param name="find">Finds a series by its user and its anime.</param>
    /// <returns>The buttons as they are now.</returns>
    public static TelegramButtons Refresh(TelegramButtons buttons, Func<Guid, int, Series?> find)
    {
        ArgumentNullException.ThrowIfNull(buttons);
        return new TelegramButtons([.. buttons.InlineKeyboard.Select(row => (IReadOnlyList<TelegramButton>)[.. row.Select(b =>
            Press.Read(b.CallbackData) is { } press && find(press.UserId, press.Anime) is { } series
                ? Button(b.Text.StartsWith(Check, StringComparison.Ordinal) ? b.Text[Check.Length..] : b.Text, press with { IsOn = !series.Marks.Contains(press.Mark) })
                : b)])]);
    }

    private static TelegramButton Button(string label, Press press) => new((press.IsOn ? string.Empty : Check) + label, press.ToString());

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

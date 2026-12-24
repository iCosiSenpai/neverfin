using System.Text;
using Jellyfin.Plugin.NeverFin.Messages;

namespace Jellyfin.Plugin.NeverFin.Channels;

/// <summary>
/// Writes a message as plain text, for the channels that have nothing better.
/// </summary>
public static class TextFormat
{
    /// <summary>
    /// Writes everything but the title.
    /// </summary>
    /// <param name="message">The message.</param>
    /// <param name="maxBytes">The longest text the service accepts, in UTF-8.</param>
    /// <param name="withLinks">Writes the addresses too.</param>
    /// <returns>The text. Whole lines only.</returns>
    public static string Body(Message message, int maxBytes, bool withLinks)
    {
        ArgumentNullException.ThrowIfNull(message);
        var text = new StringBuilder();
        var left = maxBytes - Encoding.UTF8.GetByteCount(message.Footer) - 2;
        foreach (var line in Lines(message, withLinks))
        {
            left -= Encoding.UTF8.GetByteCount(line) + 1;
            if (left < 0)
            {
                break;
            }

            text.Append(line).Append('\n');
        }

        return (text.ToString().Trim('\n') + (message.Footer.Length > 0 ? "\n\n" + message.Footer : string.Empty)).Trim('\n');
    }

    /// <summary>
    /// Shortens a text without breaking a character in two.
    /// </summary>
    /// <param name="text">The text.</param>
    /// <param name="max">The longest it can be.</param>
    /// <returns>The text.</returns>
    public static string Cut(string text, int max)
    {
        ArgumentNullException.ThrowIfNull(text);
        if (text.Length <= max)
        {
            return text;
        }

        var end = max - 1;
        return text[..(char.IsHighSurrogate(text[end - 1]) ? end - 1 : end)] + "…";
    }

    /// <summary>
    /// Keeps apps from turning an address somebody wrote in a public site into a link that seems to come from NeverFin.
    /// </summary>
    /// <param name="text">The text.</param>
    /// <returns>The text, which looks the same.</returns>
    public static string Plain(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        return text.Replace("://", ":\u2060//", StringComparison.Ordinal);
    }

    private static IEnumerable<string> Lines(Message message, bool withLinks)
    {
        foreach (var section in message.Sections)
        {
            if (section.Heading.Length > 0)
            {
                yield return string.Empty;
                yield return section.Heading;
            }

            foreach (var line in section.Lines)
            {
                yield return Plain(line.Text + line.Rest);
                if (withLinks && line.Link is { } link)
                {
                    yield return link.AbsoluteUri;
                }
            }
        }
    }
}

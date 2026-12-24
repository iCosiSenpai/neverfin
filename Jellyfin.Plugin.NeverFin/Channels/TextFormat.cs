using System.Text;
using System.Text.RegularExpressions;
using Jellyfin.Plugin.NeverFin.Messages;

namespace Jellyfin.Plugin.NeverFin.Channels;

/// <summary>
/// Writes a message as plain text, for the channels that have nothing better.
/// </summary>
public static partial class TextFormat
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
    /// Writes a message with some markup, stopping before a line that would not fit: half a line could leave the markup open.
    /// </summary>
    /// <param name="message">The message.</param>
    /// <param name="max">The longest text the service accepts.</param>
    /// <param name="heading">Writes a heading.</param>
    /// <param name="line">Writes a line.</param>
    /// <returns>The text, without the title and the footer.</returns>
    internal static string Whole(Message message, int max, Func<string, string> heading, Func<MessageLine, string> line)
    {
        var text = new StringBuilder();
        foreach (var part in message.Sections.SelectMany(s => s.Lines.Select(line).Prepend(s.Heading.Length > 0 ? "\n" + heading(s.Heading) : string.Empty)))
        {
            if (text.Length + part.Length > max)
            {
                break;
            }

            text.Append(part);
        }

        return text.ToString().Trim('\n', ' ');
    }

    /// <summary>
    /// Measures a message with its title.
    /// </summary>
    /// <param name="message">The message.</param>
    /// <param name="withLinks">Whether the addresses are written too.</param>
    /// <returns>The bytes of its text.</returns>
    public static int Size(Message message, bool withLinks)
    {
        ArgumentNullException.ThrowIfNull(message);
        return Encoding.UTF8.GetByteCount(message.Title) + Encoding.UTF8.GetByteCount(Body(message, int.MaxValue, withLinks)) + 2;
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
    /// Keeps apps from turning an address somebody wrote in a public site into a link that seems to come from NeverFin:
    /// an invisible character that joins words stands where one would begin.
    /// </summary>
    /// <param name="text">The text.</param>
    /// <returns>The text, which looks the same.</returns>
    public static string Plain(string text) => Address().Replace(text, "$0\u2060");

    /// <summary>
    /// Does the same with mentions, tags and markup, for a text that goes to a service whose rules are not known.
    /// </summary>
    /// <param name="text">The text.</param>
    /// <returns>The text, which looks the same.</returns>
    public static string Inert(string text) => Markup().Replace(Plain(text), "$0\u2060");

    [GeneratedRegex(@":(?=//)|\bwww(?=\.)", RegexOptions.IgnoreCase)]
    private static partial Regex Address();

    [GeneratedRegex(@"[@<]|\](?=\()")]
    private static partial Regex Markup();

    private static IEnumerable<string> Lines(Message message, bool withLinks)
    {
        foreach (var section in message.Sections)
        {
            if (section.Heading.Length > 0)
            {
                yield return string.Empty;
                yield return Inert(section.Heading);
            }

            foreach (var line in section.Lines.Where(l => withLinks || !l.IsAction))
            {
                yield return Inert(line.Text + line.Rest);
                if (withLinks && line.Link is { } link)
                {
                    yield return link.AbsoluteUri;
                }
            }
        }
    }
}

using System.Text.RegularExpressions;
using Jellyfin.Plugin.NeverFin.Messages;

namespace Jellyfin.Plugin.NeverFin.Channels;

/// <summary>
/// Writes a message with Markdown.
/// </summary>
public static partial class MarkdownFormat
{
    /// <summary>
    /// Writes everything but the title.
    /// </summary>
    /// <param name="message">The message.</param>
    /// <param name="max">The longest text the service accepts.</param>
    /// <param name="lineEnd">How a line ends: standard Markdown joins lines that do not end with two spaces.</param>
    /// <returns>The text. Whole lines only, and every text that comes from outside is escaped.</returns>
    public static string Body(Message message, int max, string lineEnd)
    {
        ArgumentNullException.ThrowIfNull(message);
        return TextFormat.Whole(message, max, h => $"**{Escape(h)}**{lineEnd}", l => (l.Link is { Scheme: "https" } link ? $"[{Escape(l.Text)}]({link.AbsoluteUri.Replace(")", "%29", StringComparison.Ordinal)})" : Escape(l.Text)) + Escape(l.Rest) + lineEnd);
    }

    /// <summary>
    /// Keeps texts of other people plain: no formatting, no links, no mentions.
    /// </summary>
    /// <param name="text">The text.</param>
    /// <returns>The escaped text.</returns>
    public static string Escape(string text) => TextFormat.Plain(Special().Replace(text, "\\$0"));

    [GeneratedRegex(@"[\\`*_~|<>\[\]()#@-]")]
    private static partial Regex Special();
}

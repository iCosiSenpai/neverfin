namespace Jellyfin.Plugin.NeverFin.Messages;

/// <summary>
/// A message without the formatting of any channel.
/// </summary>
/// <param name="Title">The title.</param>
/// <param name="Brief">One line for a TV screen; empty when there is nothing worth interrupting for.</param>
/// <param name="Sections">The full text.</param>
/// <param name="Footer">The sources of the data.</param>
public record Message(string Title, string Brief, IReadOnlyList<MessageSection> Sections, string Footer)
{
    /// <summary>Gets its ID. It stays the same when it is sent again, so a service that keeps count shows it once.</summary>
    public Guid Id { get; init; } = Guid.NewGuid();

    /// <summary>
    /// Writes a short notice, such as a test.
    /// </summary>
    /// <param name="text">The text.</param>
    /// <returns>The message.</returns>
    public static Message Notice(string text) => new(string.Empty, text, [new MessageSection(string.Empty, [new MessageLine(text)])], string.Empty);
}

/// <summary>
/// A part of a message.
/// </summary>
/// <param name="Heading">Its heading.</param>
/// <param name="Lines">Its lines.</param>
public record MessageSection(string Heading, IReadOnlyList<MessageLine> Lines);

/// <summary>
/// A line of a message.
/// </summary>
/// <param name="Text">The text.</param>
/// <param name="Link">What the first part of the text opens.</param>
/// <param name="Rest">What follows the link.</param>
public record MessageLine(string Text, Uri? Link = null, string Rest = "");

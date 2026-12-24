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

    /// <summary>Gets the buttons under it, row by row, for the channels that have buttons.</summary>
    public IReadOnlyList<IReadOnlyList<MessageButton>> Buttons { get; init; } = [];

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
public record MessageLine(string Text, Uri? Link = null, string Rest = "")
{
    /// <summary>Gets a value indicating whether it is only there to be opened: without its link it says nothing.</summary>
    public bool IsAction { get; init; }

    /// <summary>Gets the link, when it is one that a browser opens.</summary>
    public Uri? WebLink => Link is { Scheme: "https" or "http" } ? Link : null;
}

/// <summary>
/// A button under a message.
/// </summary>
/// <param name="Mark">What it does, as <see cref="Storage.Series"/> calls it.</param>
/// <param name="UserId">The Jellyfin user it belongs to.</param>
/// <param name="Anime">The anime it is about, on AniList.</param>
/// <param name="Label">What is written on it.</param>
/// <param name="IsOn">It is pressed already.</param>
/// <param name="About">The name of the series, for when several are together.</param>
public record MessageButton(string Mark, Guid UserId, int Anime, string Label, bool IsOn, string About);

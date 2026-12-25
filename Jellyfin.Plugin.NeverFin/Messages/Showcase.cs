using Jellyfin.Plugin.NeverFin.Localization;
using Jellyfin.Plugin.NeverFin.Storage;
using Jellyfin.Plugin.NeverFin.Story;

namespace Jellyfin.Plugin.NeverFin.Messages;

/// <summary>
/// Shows what some choices look like, with a story that does not exist.
/// </summary>
/// <param name="writer">Writes the messages.</param>
/// <param name="localizer">The texts.</param>
public sealed class Showcase(MessageWriter writer, Localizer localizer)
{
    /// <summary>
    /// Writes the messages that somebody with these choices would get.
    /// </summary>
    /// <param name="choices">The choices.</param>
    /// <param name="language">The language of the reader.</param>
    /// <param name="today">Now.</param>
    /// <returns>The message at the end of a season and the one with some news; null for those that would not arrive.</returns>
    public (Message? End, Message? News) Write(Choices choices, string language, DateTimeOffset today)
    {
        ArgumentNullException.ThrowIfNull(choices);
        string Text(string key) => localizer.Get(language, "example." + key);
        bool IsWanted(string happened) => choices.Where(happened) != Choices.Nowhere;
        var story = SampleStory.Create(Text, today);
        var (end, news) = (choices.Keep(story), choices.Keep(story, SampleStory.WhatIsNew));
        var parts = new MessageWriter.Parts(IsWanted(Choices.Read), IsWanted(Choices.Watch) && end.Watch.Count > 0, choices.IsBrief());
        return (
            parts.Read || parts.Watch ? WithoutLinks(writer.Write(language, Text("title"), 1, end, parts)) : null,
            IsWanted(Choices.News) && news.Watch.Count + news.Books.Count > 0 ? WithoutLinks(writer.WriteNews(language, Text("title"), news, SampleStory.WhatIsNew)) : null);
    }

    /// <summary>There is nothing behind them.</summary>
    private static Message WithoutLinks(Message message) => message with
    {
        Sections = [.. message.Sections.Select(s => s with { Lines = [.. s.Lines.Select(l => l with { Link = null })] })],
    };
}

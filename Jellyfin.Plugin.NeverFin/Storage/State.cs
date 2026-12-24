using System.Globalization;
using System.Net;
using System.Text.RegularExpressions;
using Jellyfin.Plugin.NeverFin.Messages;
using Jellyfin.Plugin.NeverFin.Story;
using Jellyfin.Plugin.NeverFin.Telegram;

namespace Jellyfin.Plugin.NeverFin.Storage;

/// <summary>
/// What NeverFin remembers. The keys of the services are in another file.
/// </summary>
public sealed partial class State
{
    /// <summary>Gets or sets where to write to each person, one address per channel.</summary>
    public List<Connection> Connections { get; set; } = [];

    /// <summary>Gets or sets what each person chose.</summary>
    public Dictionary<Guid, Preferences> People { get; set; } = [];

    /// <summary>Gets or sets what the admin corrected by hand.</summary>
    public List<Correction> Corrections { get; set; } = [];

    /// <summary>Gets or sets the finished seasons whose story is still to be found.</summary>
    public List<FinishedMedia> Finished { get; set; } = [];

    /// <summary>Gets or sets the messages still to be sent.</summary>
    public List<OutgoingMessage> Outbox { get; set; } = [];

    /// <summary>Gets or sets when each notice was given, by user, anime and channel.</summary>
    public Dictionary<string, DateTimeOffset> Notified { get; set; } = [];

    /// <summary>Gets or sets the latest things that happened, newest first.</summary>
    public List<Happening> Activity { get; set; } = [];

    /// <summary>Gets or sets the Telegram chats as 0.2.0 kept them. Only read, by <see cref="Upgrade"/>.</summary>
    public List<OldLink>? Links { get; set; }

    /// <summary>
    /// Saves where to write to a person; it takes the place of an earlier address on the same channel.
    /// </summary>
    /// <param name="connection">The address.</param>
    public void Connect(Connection connection)
    {
        ArgumentNullException.ThrowIfNull(connection);
        Connections.RemoveAll(c => c.UserId == connection.UserId && c.Channel == connection.Channel);
        Connections.Add(connection);
    }

    /// <summary>
    /// Stops writing to a person on a channel.
    /// </summary>
    /// <param name="userId">The user.</param>
    /// <param name="channel">The channel.</param>
    public void Disconnect(Guid userId, string channel)
    {
        Connections.RemoveAll(c => c.UserId == userId && c.Channel == channel);
        Outbox.RemoveAll(m => m.UserId == userId && m.Channel == channel);
    }

    /// <summary>
    /// Forgets everything about a person.
    /// </summary>
    /// <param name="userId">The user.</param>
    /// <param name="name">The name, as written in the activity.</param>
    public void Forget(Guid userId, string? name)
    {
        Connections.RemoveAll(c => c.UserId == userId);
        People.Remove(userId);
        Finished.RemoveAll(f => f.UserId == userId);
        Outbox.RemoveAll(m => m.UserId == userId);
        Activity.RemoveAll(a => a.UserId == userId || (a.UserId is null && a.User == name));
        foreach (var key in Notified.Keys.Where(k => k.StartsWith($"{userId:N}:", StringComparison.Ordinal)).ToList())
        {
            Notified.Remove(key);
        }
    }

    /// <summary>
    /// Adds a line to the activity and forgets the oldest ones.
    /// </summary>
    /// <param name="happening">What happened.</param>
    public void Add(Happening happening)
    {
        Activity.Insert(0, happening);
        if (Activity.Count > 200)
        {
            Activity.RemoveRange(200, Activity.Count - 200);
        }
    }

    /// <summary>
    /// Takes over what 0.2.0 saved: linked chats, and messages already written for Telegram.
    /// </summary>
    internal void Upgrade()
    {
        foreach (var link in Links ?? [])
        {
            Connect(new Connection(link.UserId, TelegramChannel.Key, link.ChatId.ToString(CultureInfo.InvariantCulture), link.Name, link.Language, link.LinkedAt, link.Confirmed));
        }

        Links = null;
        for (var i = 0; i < Outbox.Count; i++)
        {
            if (Outbox[i].Html is { } html)
            {
                Outbox[i] = Outbox[i] with { Html = null, Content = Message.Notice(WebUtility.HtmlDecode(Tag().Replace(html, string.Empty))) };
            }
        }

        Outbox.RemoveAll(m => m.Content is null);
    }

    [GeneratedRegex("<[^>]*>")]
    private static partial Regex Tag();
}

/// <summary>Where to write to a person.</summary>
/// <param name="UserId">The Jellyfin user.</param>
/// <param name="Channel">The channel.</param>
/// <param name="Address">The address there. For some channels it is a secret.</param>
/// <param name="Name">The name to show.</param>
/// <param name="Language">The language of the person, when the channel tells it.</param>
/// <param name="ConnectedAt">When it was connected.</param>
/// <param name="Confirmed">Someone said that the test message arrived.</param>
public sealed record Connection(Guid UserId, string Channel, string Address, string Name, string? Language, DateTimeOffset ConnectedAt, bool Confirmed = false)
{
    /// <summary>Never shows the address, wherever this ends up.</summary>
    /// <returns>The channel and the name.</returns>
    public override string ToString() => $"{Channel} {Name}";
}

/// <summary>What a person chose.</summary>
/// <param name="Language">"auto" or a language code.</param>
public sealed record Preferences(string Language = "auto");

/// <summary>What the admin says about a season or film. It always wins over what NeverFin finds.</summary>
/// <param name="Key">The season, by <see cref="KeyOf"/>.</param>
/// <param name="Title">The title in the library.</param>
/// <param name="Season">The season; null for a film.</param>
/// <param name="Anime">The anime on AniList.</param>
/// <param name="Book">The book on AniList.</param>
/// <param name="Chapter">The last chapter the anime covers.</param>
/// <param name="Volume">The last volume the anime covers.</param>
public sealed record Correction(string Key, string Title, int? Season, int? Anime, int? Book, int? Chapter, int? Volume)
{
    /// <summary>
    /// Names a season so that it is still the same after the library is built again.
    /// </summary>
    /// <param name="itemId">The season or the film.</param>
    /// <param name="item">Its IDs.</param>
    /// <returns>The key.</returns>
    public static string KeyOf(Guid itemId, FinishedItem item)
    {
        ArgumentNullException.ThrowIfNull(item);
        var series = item.Tvdb is { } tvdb ? $"tvdb:{tvdb}" : item.Tmdb is { } tmdb ? $"tmdb:{tmdb}" : item.SeriesAniList is { } aniList ? $"anilist:{aniList}" : null;
        return series is null ? $"item:{itemId:N}" : string.Create(CultureInfo.InvariantCulture, $"{series}:{item.Season?.ToString(CultureInfo.InvariantCulture) ?? "film"}");
    }
}

/// <summary>A season or film someone finished.</summary>
/// <param name="UserId">The user.</param>
/// <param name="ItemId">The last episode, or the film.</param>
/// <param name="SessionId">The session that played it; null when it was marked by hand.</param>
/// <param name="FinishedAt">When.</param>
/// <param name="Attempts">How many times its story was looked for.</param>
/// <param name="NextTry">When to look for it again.</param>
public sealed record FinishedMedia(Guid UserId, Guid ItemId, string? SessionId, DateTimeOffset FinishedAt, int Attempts, DateTimeOffset NextTry);

/// <summary>A message to send.</summary>
/// <param name="Id">Its ID.</param>
/// <param name="UserId">The user.</param>
/// <param name="Key">Its line in <see cref="State.Notified"/>, taken back if it is never delivered.</param>
/// <param name="Title">What it is about, for the activity.</param>
/// <param name="CreatedAt">When it was written.</param>
/// <param name="Attempts">How many times it was tried.</param>
/// <param name="NextTry">When to try again.</param>
/// <param name="Channel">The channel.</param>
/// <param name="Content">The message.</param>
/// <param name="Html">The text as 0.2.0 kept it.</param>
public sealed record OutgoingMessage(
    Guid Id, Guid UserId, string Key, string Title, DateTimeOffset CreatedAt, int Attempts, DateTimeOffset NextTry, string Channel = TelegramChannel.Key, Message? Content = null, string? Html = null);

/// <summary>Something that happened, for the page.</summary>
/// <param name="Time">When.</param>
/// <param name="Kind">The key of the text, such as "sent".</param>
/// <param name="User">The name of the user.</param>
/// <param name="Title">The season or film.</param>
/// <param name="Reason">The key of the reason, when something went wrong.</param>
/// <param name="UserId">The user.</param>
/// <param name="Channel">The channel, when it is about one.</param>
public sealed record Happening(DateTimeOffset Time, string Kind, string User, string Title, string? Reason = null, Guid? UserId = null, string? Channel = null);

/// <summary>A Telegram chat as 0.2.0 kept it.</summary>
/// <param name="UserId">The user.</param>
/// <param name="ChatId">The chat.</param>
/// <param name="Name">The name shown on Telegram.</param>
/// <param name="Language">The language of the person's Telegram.</param>
/// <param name="LinkedAt">When it was linked.</param>
/// <param name="Confirmed">Someone said that the test message arrived.</param>
public sealed record OldLink(Guid UserId, long ChatId, string Name, string? Language, DateTimeOffset LinkedAt, bool Confirmed = false);

namespace Jellyfin.Plugin.NeverFin.Storage;

/// <summary>
/// What NeverFin remembers. No secrets here: they are in their own file.
/// </summary>
public sealed class State
{
    /// <summary>Gets or sets the Telegram chats, one per Jellyfin user.</summary>
    public List<TelegramLink> Links { get; set; } = [];

    /// <summary>Gets or sets the finished seasons whose story is still to be found.</summary>
    public List<FinishedMedia> Finished { get; set; } = [];

    /// <summary>Gets or sets the messages still to be sent.</summary>
    public List<OutgoingMessage> Outbox { get; set; } = [];

    /// <summary>Gets or sets when each notice was given, by user, anime and channel.</summary>
    public Dictionary<string, DateTimeOffset> Notified { get; set; } = [];

    /// <summary>Gets or sets the latest things that happened, newest first.</summary>
    public List<Happening> Activity { get; set; } = [];

    /// <summary>
    /// Forgets everything about a person.
    /// </summary>
    /// <param name="userId">The user.</param>
    /// <param name="name">The name, as written in the activity.</param>
    public void Forget(Guid userId, string? name)
    {
        Links.RemoveAll(l => l.UserId == userId);
        Finished.RemoveAll(f => f.UserId == userId);
        Outbox.RemoveAll(m => m.UserId == userId);
        Activity.RemoveAll(a => a.User == name);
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
        if (Activity.Count > 60)
        {
            Activity.RemoveRange(60, Activity.Count - 60);
        }
    }
}

/// <summary>A Telegram chat linked to a Jellyfin user.</summary>
/// <param name="UserId">The user.</param>
/// <param name="ChatId">The chat.</param>
/// <param name="Name">The name shown on Telegram.</param>
/// <param name="Language">The language of the person's Telegram.</param>
/// <param name="LinkedAt">When it was linked.</param>
/// <param name="Confirmed">Someone said that the test message arrived.</param>
public sealed record TelegramLink(Guid UserId, long ChatId, string Name, string? Language, DateTimeOffset LinkedAt, bool Confirmed = false);

/// <summary>A season or film someone finished.</summary>
/// <param name="UserId">The user.</param>
/// <param name="ItemId">The last episode, or the film.</param>
/// <param name="SessionId">The session that played it; null when it was marked by hand.</param>
/// <param name="FinishedAt">When.</param>
/// <param name="Attempts">How many times its story was looked for.</param>
/// <param name="NextTry">When to look for it again.</param>
public sealed record FinishedMedia(Guid UserId, Guid ItemId, string? SessionId, DateTimeOffset FinishedAt, int Attempts, DateTimeOffset NextTry);

/// <summary>A Telegram message to send.</summary>
/// <param name="Id">Its ID.</param>
/// <param name="UserId">The user.</param>
/// <param name="Key">Its line in <see cref="State.Notified"/>, taken back if it is never delivered.</param>
/// <param name="Title">What it is about, for the activity.</param>
/// <param name="Html">The text, formatted for Telegram.</param>
/// <param name="CreatedAt">When it was written.</param>
/// <param name="Attempts">How many times it was tried.</param>
/// <param name="NextTry">When to try again.</param>
public sealed record OutgoingMessage(Guid Id, Guid UserId, string Key, string Title, string Html, DateTimeOffset CreatedAt, int Attempts, DateTimeOffset NextTry);

/// <summary>Something that happened, for the admin's page.</summary>
/// <param name="Time">When.</param>
/// <param name="Kind">The key of the text, such as "sent".</param>
/// <param name="User">The name of the user.</param>
/// <param name="Title">The season or film.</param>
/// <param name="Reason">The key of the reason, when something went wrong.</param>
public sealed record Happening(DateTimeOffset Time, string Kind, string User, string Title, string? Reason = null);

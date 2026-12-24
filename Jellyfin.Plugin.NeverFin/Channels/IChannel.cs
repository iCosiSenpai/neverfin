using System.Text.Json.Serialization;
using Jellyfin.Plugin.NeverFin.Messages;
using Jellyfin.Plugin.NeverFin.Storage;

namespace Jellyfin.Plugin.NeverFin.Channels;

/// <summary>
/// A way to reach a person. The page builds its guide from what is declared here and from the texts whose
/// key starts with "page." and the ID of the channel.
/// </summary>
public interface IChannel
{
    /// <summary>Gets the ID, such as "ntfy". It is saved, so it never changes.</summary>
    string Id { get; }

    /// <summary>Gets how a person connects.</summary>
    ConnectBy ConnectBy { get; }

    /// <summary>Gets what the admin fills in, once for the whole server.</summary>
    IReadOnlyList<ChannelField> Fields { get; }

    /// <summary>Gets what the person fills in; null when there is nothing to write.</summary>
    ChannelField? PersonField { get; }

    /// <summary>
    /// Asks the service whether the settings work. Only then are they saved.
    /// </summary>
    /// <param name="settings">What the admin wrote.</param>
    /// <param name="cancellationToken">Stops the request.</param>
    /// <returns>The settings to save, with the name to show.</returns>
    /// <exception cref="ChannelException">They do not work.</exception>
    Task<ChannelSettings> CheckAsync(ChannelSettings settings, CancellationToken cancellationToken);

    /// <summary>
    /// Works out where to write to a person.
    /// </summary>
    /// <param name="settings">The settings of the channel.</param>
    /// <param name="given">What the person wrote, if anything.</param>
    /// <param name="cancellationToken">Stops the request.</param>
    /// <returns>The address, and the name to show for it.</returns>
    /// <exception cref="ChannelException">It cannot be used.</exception>
    Task<(string Address, string Name)> ResolveAsync(ChannelSettings settings, string given, CancellationToken cancellationToken);

    /// <summary>
    /// Sends a message.
    /// </summary>
    /// <param name="settings">The settings of the channel.</param>
    /// <param name="address">Where, as given by <see cref="ResolveAsync"/>.</param>
    /// <param name="message">The message.</param>
    /// <param name="cancellationToken">Stops the request.</param>
    /// <returns>A task.</returns>
    /// <exception cref="ChannelException">It was not accepted.</exception>
    Task SendAsync(ChannelSettings settings, string address, Message message, CancellationToken cancellationToken);

    /// <summary>
    /// Gets what the person follows in the app of the channel, when there is something to follow.
    /// </summary>
    /// <param name="settings">The settings of the channel.</param>
    /// <param name="address">The address of the person.</param>
    /// <returns>What to follow, or null.</returns>
    Subscription? Subscribe(ChannelSettings settings, string address) => null;
}

/// <summary>What to follow in the app of a channel.</summary>
/// <param name="App">The address that opens the app.</param>
/// <param name="Server">The server, to write by hand.</param>
/// <param name="Topic">The topic, to write by hand.</param>
public sealed record Subscription(Uri App, string Server, string Topic);

/// <summary>How a person connects to a channel.</summary>
public enum ConnectBy
{
    /// <summary>What they write, or what NeverFin creates for them, is enough.</summary>
    Address,

    /// <summary>They receive a code and write it back: the address could be someone else's.</summary>
    Code,

    /// <summary>They press Start in the bot, which sends the code by itself.</summary>
    Start,
}

/// <summary>Something to fill in.</summary>
/// <param name="Name">Its name, which is also the last part of the key of its label.</param>
/// <param name="Type">The type of the input in the page: text, password, url, email or number.</param>
/// <param name="IsRequired">It cannot be empty.</param>
/// <param name="Default">What it contains at the beginning.</param>
/// <param name="IsAdvanced">Few people need it.</param>
public sealed record ChannelField(string Name, string Type, bool IsRequired = true, string Default = "", bool IsAdvanced = false)
{
    /// <summary>Gets a value indicating whether it goes in and never comes out.</summary>
    public bool IsSecret => Type == "password";

    /// <summary>Gets the field without which this one means nothing, such as the user of a password.</summary>
    public string? With { get; init; }
}

/// <summary>
/// The settings of a channel, secrets included. A key and the server it was checked with are saved together,
/// so that a key can never be sent somewhere else.
/// </summary>
public sealed class ChannelSettings
{
    /// <summary>Gets or sets the name to show, such as the name of the bot.</summary>
    public string Name { get; set; } = string.Empty;

    /// <summary>Gets or sets what the admin filled in, by field.</summary>
    [JsonInclude]
    public Dictionary<string, string> Values { get; internal set; } = [];

    /// <summary>
    /// Gets a value.
    /// </summary>
    /// <param name="field">The name of the field.</param>
    /// <returns>The value; empty when there is none.</returns>
    public string this[string field] => Values.GetValueOrDefault(field, string.Empty);

    /// <summary>Never shows the values, wherever this ends up.</summary>
    /// <returns>The name.</returns>
    public override string ToString() => Name;

    /// <summary>
    /// Gets the same settings under another name.
    /// </summary>
    /// <param name="name">The name.</param>
    /// <returns>The settings.</returns>
    public ChannelSettings Named(string name) => new() { Name = name, Values = Values };
}

/// <summary>The channels NeverFin can use.</summary>
/// <param name="channels">All of them, in the order of the page.</param>
public sealed class ChannelList(IEnumerable<IChannel> channels)
{
    /// <summary>Gets all of them.</summary>
    public IReadOnlyList<IChannel> All { get; } = [.. channels];

    /// <summary>
    /// Finds a channel.
    /// </summary>
    /// <param name="id">Its ID.</param>
    /// <returns>The channel, or null.</returns>
    public IChannel? Find(string id) => All.FirstOrDefault(c => c.Id == id);

    /// <summary>
    /// Gets the connections of a person that can be used now.
    /// </summary>
    /// <param name="store">Keeps them.</param>
    /// <param name="userId">The person.</param>
    /// <returns>The connections whose channel is set up.</returns>
    public IReadOnlyList<Connection> Usable(Store store, Guid userId)
        => [.. store.Read(s => s.Connections.Where(c => c.UserId == userId).ToList()).Where(c => Find(c.Channel) is not null && store.Settings(c.Channel) is not null)];
}

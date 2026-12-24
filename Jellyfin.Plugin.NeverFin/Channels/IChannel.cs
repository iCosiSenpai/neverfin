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

    /// <summary>Gets a value indicating whether only an administrator may write the address of a person, because it can name any host.</summary>
    bool IsForAdmin => false;

    /// <summary>Gets how many bytes of text fit in a message. Several stories are put together only as long as they fit.</summary>
    int Capacity => 3500;

    /// <summary>
    /// Tells whether a message can have buttons under it.
    /// </summary>
    /// <param name="settings">The settings of the channel.</param>
    /// <returns>True when it can.</returns>
    bool HasButtons(ChannelSettings settings) => false;

    /// <summary>
    /// Measures a message, as this channel writes it.
    /// </summary>
    /// <param name="message">The message.</param>
    /// <returns>How many bytes of <see cref="Capacity"/> it takes.</returns>
    int Size(Message message) => TextFormat.Size(message, true);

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
    /// <param name="person">Who asks, and what they wrote.</param>
    /// <param name="cancellationToken">Stops the request.</param>
    /// <returns>The address, and the name to show for it.</returns>
    /// <exception cref="ChannelException">It cannot be used.</exception>
    Task<(string Address, string Name)> ResolveAsync(ChannelSettings settings, Applicant person, CancellationToken cancellationToken);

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
    /// Tidies up at the service when an address, or the whole account, is not used any more.
    /// </summary>
    /// <param name="settings">The settings it was used with.</param>
    /// <param name="address">The address; null for the account of the admin.</param>
    /// <param name="cancellationToken">Stops the request.</param>
    /// <returns>A task.</returns>
    /// <exception cref="ChannelException">It could not be done; it does not matter much.</exception>
    Task LeaveAsync(ChannelSettings settings, string? address, CancellationToken cancellationToken) => Task.CompletedTask;

    /// <summary>
    /// Gets what the person follows in the app of the channel, when there is something to follow.
    /// </summary>
    /// <param name="settings">The settings of the channel.</param>
    /// <param name="address">The address of the person.</param>
    /// <returns>What to follow, or null.</returns>
    Subscription? Subscribe(ChannelSettings settings, string address) => null;
}

/// <summary>Someone who wants to connect.</summary>
/// <param name="UserId">The Jellyfin user.</param>
/// <param name="Name">Their name in Jellyfin.</param>
/// <param name="Given">What they wrote, if the channel asks for something. It may be a secret.</param>
public sealed record Applicant(Guid UserId, string Name, string Given)
{
    /// <summary>Never shows what they wrote.</summary>
    /// <returns>The name.</returns>
    public override string ToString() => Name;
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
/// <param name="Type">The type of the input in the page: text, password, url, email, number, select or textarea.</param>
/// <param name="IsRequired">It cannot be empty.</param>
/// <param name="Default">What it contains at the beginning.</param>
/// <param name="IsAdvanced">Few people need it.</param>
public sealed record ChannelField(string Name, string Type, bool IsRequired = true, string Default = "", bool IsAdvanced = false)
{
    /// <summary>Gets a value indicating whether it goes in and never comes out.</summary>
    public bool IsSecret { get; init; } = Type == "password";

    /// <summary>Gets a value indicating whether it says where the secrets go: they are kept only while it stays the same.</summary>
    public bool IsPlace => Type is not ("password" or "select" or "textarea");

    /// <summary>Gets a value indicating whether the addresses of the people stop working when it changes.</summary>
    public bool MovesPeople { get; init; }

    /// <summary>Gets what can be chosen in a select.</summary>
    public IReadOnlyList<string> Options { get; init; } = [];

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

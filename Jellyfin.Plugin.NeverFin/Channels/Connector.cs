using System.Collections.Concurrent;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Jellyfin.Plugin.NeverFin.Library;
using Jellyfin.Plugin.NeverFin.Localization;
using Jellyfin.Plugin.NeverFin.Messages;
using Jellyfin.Plugin.NeverFin.Storage;
using Jellyfin.Plugin.NeverFin.Telegram;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.NeverFin.Channels;

/// <summary>Where connecting a person to a channel stands.</summary>
/// <param name="State">"Waiting" for Start, "Code" to write, "Connected", "Expired" or "Failed".</param>
/// <param name="ExpiresAt">When the code stops working.</param>
/// <param name="Problem">The last part of the key of the text that explains the problem.</param>
/// <param name="Url">What to open on the phone.</param>
/// <param name="Address">Where the code went, as the person wrote it.</param>
public sealed record ConnectionStatus(string State, DateTimeOffset? ExpiresAt = null, string? Problem = null, Uri? Url = null, string? Address = null);

/// <summary>
/// Connects people to channels. It acts on the person it is told: who that may be is decided by the endpoints.
/// </summary>
/// <param name="store">Keeps the connections.</param>
/// <param name="linker">Waits for Start on Telegram.</param>
/// <param name="library">Knows the people and the language of the server.</param>
/// <param name="localizer">The texts.</param>
/// <param name="language">Gets the language the admin chose: "auto" or a code.</param>
/// <param name="time">The clock.</param>
/// <param name="logger">The log.</param>
public sealed class Connector(Store store, TelegramLinker linker, ILibrary library, Localizer localizer, Func<string> language, TimeProvider time, ILogger<Connector> logger)
{
    /// <summary>How long a code works.</summary>
    public static readonly TimeSpan CodeLife = TimeSpan.FromMinutes(10);

    private const string Expired = "Expired";
    private const string Connected = "Connected";
    private const int MaxGuesses = 5;
    private const int MaxCodesPerHour = 5;
    private const int MaxAttemptsPerHour = 10;

    private readonly ConcurrentDictionary<(Guid User, string Channel), Pending> _pending = new();
    private readonly Dictionary<(Guid User, string Action), List<DateTimeOffset>> _recent = [];

    /// <summary>
    /// Starts connecting a person.
    /// </summary>
    /// <param name="userId">The person.</param>
    /// <param name="channel">The channel.</param>
    /// <param name="given">What the person wrote, if the channel asks for something.</param>
    /// <param name="cancellationToken">Stops the request.</param>
    /// <returns>What to do next.</returns>
    public async Task<ConnectionStatus> StartAsync(Guid userId, IChannel channel, string given, CancellationToken cancellationToken)
    {
        if (store.Settings(channel.Id) is not { } settings)
        {
            return new ConnectionStatus("Failed", Problem: "nochannel");
        }

        if (channel.ConnectBy == ConnectBy.Start)
        {
            return Status(linker.Start(userId, settings.Name), true);
        }

        if (!MayAct(userId, "connect " + channel.Id, channel.ConnectBy == ConnectBy.Code ? MaxCodesPerHour : MaxAttemptsPerHour))
        {
            return new ConnectionStatus("Failed", Problem: "often");
        }

        try
        {
            var (address, name) = await channel.ResolveAsync(settings, new Applicant(library.GetUser(userId)?.Name ?? string.Empty, given.Trim()), cancellationToken).ConfigureAwait(false);
            var connection = new Connection(userId, channel.Id, address, name, null, time.GetUtcNow());
            if (channel.ConnectBy == ConnectBy.Address)
            {
                store.Change(s => s.Connect(connection));
                return new ConnectionStatus(Connected);
            }

            var code = RandomNumberGenerator.GetInt32(1_000_000).ToString("D6", CultureInfo.InvariantCulture);
            var expires = time.GetUtcNow() + CodeLife;
            _pending[(userId, channel.Id)] = new Pending(connection, code, expires);
            await channel.SendAsync(settings, address, Notice(userId, "notice.code", ("code", code)), cancellationToken).ConfigureAwait(false);
            return new ConnectionStatus("Code", expires, Address: name);
        }
        catch (ChannelException e)
        {
            _pending.TryRemove((userId, channel.Id), out _);
            logger.LogWarning("NeverFin could not connect a person: {Reason}", e.Message);
            return new ConnectionStatus("Failed", Problem: e.Key);
        }
    }

    /// <summary>
    /// Tells where the latest attempt stands.
    /// </summary>
    /// <param name="userId">The person.</param>
    /// <param name="channel">The channel.</param>
    /// <returns>The status; "Expired" also when there is no attempt, for example after a restart.</returns>
    public ConnectionStatus Find(Guid userId, IChannel channel)
    {
        ArgumentNullException.ThrowIfNull(channel);
        return channel.ConnectBy == ConnectBy.Start
            ? linker.Find(userId) is { } attempt ? Status(attempt, false) : new ConnectionStatus(Expired)
            : _pending.TryGetValue((userId, channel.Id), out var pending) && pending.ExpiresAt > time.GetUtcNow() ? new ConnectionStatus("Code", pending.ExpiresAt, Address: pending.Connection.Name) : new ConnectionStatus(Expired);
    }

    /// <summary>
    /// Checks the code a person received. The right one also proves that messages arrive.
    /// </summary>
    /// <param name="userId">The person.</param>
    /// <param name="channel">The channel.</param>
    /// <param name="code">What they wrote.</param>
    /// <returns>The status.</returns>
    public ConnectionStatus Confirm(Guid userId, IChannel channel, string code)
    {
        ArgumentNullException.ThrowIfNull(channel);
        ArgumentNullException.ThrowIfNull(code);
        var key = (userId, channel.Id);
        if (!_pending.TryGetValue(key, out var pending) || pending.ExpiresAt <= time.GetUtcNow())
        {
            _pending.TryRemove(key, out _);
            return new ConnectionStatus(Expired, Problem: "expired");
        }

        if (!CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(pending.Code), Encoding.UTF8.GetBytes(string.Concat(code.Where(char.IsAsciiDigit)))))
        {
            if (pending.Miss() < MaxGuesses)
            {
                return new ConnectionStatus("Code", pending.ExpiresAt, "code");
            }

            _pending.TryRemove(key, out _);
            return new ConnectionStatus(Expired, Problem: "expired");
        }

        // Only one of two answers that arrive together may use the code.
        if (!_pending.TryRemove(KeyValuePair.Create(key, pending)))
        {
            return new ConnectionStatus(Expired, Problem: "expired");
        }

        store.Change(s => s.Connect(pending.Connection with { Confirmed = true, ConnectedAt = time.GetUtcNow() }));
        return new ConnectionStatus(Connected);
    }

    /// <summary>
    /// Sends a test message.
    /// </summary>
    /// <param name="userId">The person.</param>
    /// <param name="channel">The channel.</param>
    /// <param name="cancellationToken">Stops the request.</param>
    /// <returns>The last part of the key of the text that explains what went wrong; null when it was accepted.</returns>
    public async Task<string?> TestAsync(Guid userId, IChannel channel, CancellationToken cancellationToken)
    {
        if (store.Settings(channel.Id) is not { } settings || store.Read(s => s.Connections.FirstOrDefault(c => c.UserId == userId && c.Channel == channel.Id)) is not { } connection)
        {
            return "nochannel";
        }

        if (!MayAct(userId, "test " + channel.Id, MaxAttemptsPerHour))
        {
            return "often";
        }

        try
        {
            await channel.SendAsync(settings, connection.Address, Notice(userId, "notice.test", connection.Language), cancellationToken).ConfigureAwait(false);
            return null;
        }
        catch (ChannelException e)
        {
            logger.LogWarning("NeverFin could not send a test message: {Reason}", e.Message);
            return e.Key;
        }
    }

    /// <summary>
    /// Forgets the attempts of a person.
    /// </summary>
    /// <param name="userId">The person.</param>
    public void Cancel(Guid userId)
    {
        linker.Cancel(userId);
        foreach (var key in _pending.Keys.Where(k => k.User == userId))
        {
            _pending.TryRemove(key, out _);
        }
    }

    /// <summary>
    /// Forgets the attempts of everybody on a channel, because the channel changes.
    /// </summary>
    /// <param name="channel">The channel.</param>
    /// <returns>A task.</returns>
    public async Task CancelAsync(string channel)
    {
        foreach (var key in _pending.Keys.Where(k => k.Channel == channel))
        {
            _pending.TryRemove(key, out _);
        }

        if (channel == TelegramChannel.Key)
        {
            await linker.CancelAsync().ConfigureAwait(false);
        }
    }

    private static ConnectionStatus Status(LinkAttempt attempt, bool isNew) => new(
        attempt.State == LinkState.Linked ? Connected : attempt.State.ToString(),
        attempt.ExpiresAt,
        attempt.Problem is { } problem ? ChannelException.KeyOf(problem) : null,
        isNew ? attempt.Url : null);

    private Message Notice(Guid userId, string key, params (string Name, object? Value)[] values) => Notice(userId, key, null, values);

    private Message Notice(Guid userId, string key, string? person, params (string Name, object? Value)[] values)
        => Message.Notice(localizer.Get(localizer.Choose(store.Read(s => s.People.GetValueOrDefault(userId)?.Language), language(), person, library.Language), key, values));

    /// <summary>
    /// Counts what leaves the server because a person pressed a button. Services block whoever asks too much, and that
    /// would be the server, for everybody; a code may also go to an address that belongs to someone else.
    /// </summary>
    private bool MayAct(Guid userId, string action, int maxPerHour)
    {
        lock (_recent)
        {
            var now = time.GetUtcNow();
            var recent = _recent.TryGetValue((userId, action), out var all) ? all.Where(t => now - t < TimeSpan.FromHours(1)).ToList() : [];
            if (recent.Count >= maxPerHour)
            {
                return false;
            }

            _recent[(userId, action)] = [.. recent, now];
            return true;
        }
    }

    private sealed class Pending(Connection connection, string code, DateTimeOffset expiresAt)
    {
        private int _misses;

        public Connection Connection { get; } = connection;

        public string Code { get; } = code;

        public DateTimeOffset ExpiresAt { get; } = expiresAt;

        public int Miss() => Interlocked.Increment(ref _misses);
    }
}

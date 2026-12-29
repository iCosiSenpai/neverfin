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
/// <param name="channels">The ways to reach a person.</param>
/// <param name="linker">Waits for Start on Telegram.</param>
/// <param name="library">Knows the people and the language of the server.</param>
/// <param name="localizer">The texts.</param>
/// <param name="language">Gets the language the admin chose: "auto" or a code.</param>
/// <param name="time">The clock.</param>
/// <param name="logger">The log.</param>
public sealed class Connector(Store store, ChannelList channels, TelegramLinker linker, ILibrary library, Localizer localizer, Func<string> language, TimeProvider time, ILogger<Connector> logger)
{
    /// <summary>How long a code works.</summary>
    public static readonly TimeSpan CodeLife = TimeSpan.FromMinutes(10);

    private const string Expired = "Expired";
    private const string Connected = "Connected";
    private const int MaxGuesses = 5;
    private const int MaxCodesPerHour = 5;
    private const int MaxAttemptsPerHour = 10;
    private const int MaxStartsPerHour = 30;
    private const int MaxCodesPerHourForAll = 30;

    /// <summary>An address with its keys may be long, but not like a book: what is written is also remembered for an hour, to count the attempts.</summary>
    private const int MaxLength = 2000;

    /// <summary>Tidying up at a service must not keep anybody waiting.</summary>
    private static readonly TimeSpan _patience = TimeSpan.FromSeconds(10);

    private readonly ConcurrentDictionary<(Guid User, string Channel), Pending> _pending = new();
    private readonly Dictionary<(Guid User, string Action), List<DateTimeOffset>> _recent = [];

    /// <summary>
    /// Starts connecting a person.
    /// </summary>
    /// <param name="userId">The person.</param>
    /// <param name="channel">The channel.</param>
    /// <param name="given">What the person wrote, if the channel asks for something.</param>
    /// <param name="isAllowed">Tells whether they still may, when the address is about to be saved.</param>
    /// <param name="asker">Who is asking: the person, or an administrator for them.</param>
    /// <param name="cancellationToken">Stops the request.</param>
    /// <returns>What to do next.</returns>
    public async Task<ConnectionStatus> StartAsync(Guid userId, IChannel channel, string given, Func<bool> isAllowed, Guid asker, CancellationToken cancellationToken)
    {
        if (store.Settings(channel.Id) is not { } settings)
        {
            return new ConnectionStatus("Failed", Problem: "nochannel");
        }

        if (channel.ConnectBy == ConnectBy.Start)
        {
            // Each code wakes up who listens to the bot, which is the same for everybody.
            if (!MayAct(asker == default ? userId : asker, "start " + channel.Id, MaxStartsPerHour))
            {
                return new ConnectionStatus("Failed", Problem: "often");
            }

            return Status(linker.Start(userId, settings.Name, asker, isAllowed), true);
        }

        given = given.Trim();
        if (given.Length > MaxLength)
        {
            return new ConnectionStatus("Failed", Problem: "shape");
        }

        var isCode = channel.ConnectBy == ConnectBy.Code;
        if (!MayAct(userId, "connect " + channel.Id, isCode ? MaxCodesPerHour : MaxAttemptsPerHour)

            // A code can go to anybody: several people together must not flood one address, nor get the account of the server blocked.
            || (isCode && !(MayAct(Guid.Empty, $"to {channel.Id} {given.ToLowerInvariant()}", MaxCodesPerHour) && MayAct(Guid.Empty, "codes " + channel.Id, MaxCodesPerHourForAll))))
        {
            return new ConnectionStatus("Failed", Problem: "often");
        }

        var key = (userId, channel.Id);
        try
        {
            var (address, name) = await channel.ResolveAsync(settings, new Applicant(userId, library.GetUser(userId)?.Name ?? string.Empty, given), cancellationToken).ConfigureAwait(false);
            var connection = new Connection(userId, channel.Id, address, name, null, time.GetUtcNow());
            if (!isCode)
            {
                return await SaveAsync(connection, settings, isAllowed).ConfigureAwait(false);
            }

            var code = RandomNumberGenerator.GetInt32(1_000_000).ToString("D6", CultureInfo.InvariantCulture);
            var pending = new Pending(connection, settings, code, time.GetUtcNow() + CodeLife, isAllowed);
            await DropAsync(key).ConfigureAwait(false);
            _pending[key] = pending;
            _ = ExpireAsync(key, pending);
            await channel.SendAsync(settings, address, Notice(userId, "notice.code", ("code", code)), cancellationToken).ConfigureAwait(false);
            return new ConnectionStatus("Code", pending.ExpiresAt, Address: name);
        }
        catch (ChannelException e)
        {
            await DropAsync(key).ConfigureAwait(false);
            logger.LogWarning("NeverFin could not connect a person: {Reason}", e.Message);
            return new ConnectionStatus("Failed", Problem: e.Key);
        }
    }

    /// <summary>
    /// Tells where the latest attempt stands.
    /// </summary>
    /// <param name="userId">The person.</param>
    /// <param name="channel">The channel.</param>
    /// <param name="asker">Who is asking: the person, or an administrator for them.</param>
    /// <returns>The status; "Expired" also when there is no attempt, for example after a restart.</returns>
    public ConnectionStatus Find(Guid userId, IChannel channel, Guid asker)
    {
        ArgumentNullException.ThrowIfNull(channel);
        return channel.ConnectBy == ConnectBy.Start
            ? linker.Find(userId, asker) is { } attempt ? Status(attempt, false) : new ConnectionStatus(Expired)
            : _pending.TryGetValue((userId, channel.Id), out var pending) && pending.ExpiresAt > time.GetUtcNow() ? new ConnectionStatus("Code", pending.ExpiresAt, Address: pending.Connection.Name) : new ConnectionStatus(Expired);
    }

    /// <summary>
    /// Checks the code a person received. The right one also proves that messages arrive.
    /// </summary>
    /// <param name="userId">The person.</param>
    /// <param name="channel">The channel.</param>
    /// <param name="code">What they wrote.</param>
    /// <returns>The status.</returns>
    public async Task<ConnectionStatus> ConfirmAsync(Guid userId, IChannel channel, string code)
    {
        ArgumentNullException.ThrowIfNull(channel);
        ArgumentNullException.ThrowIfNull(code);
        var key = (userId, channel.Id);
        if (!_pending.TryGetValue(key, out var pending) || pending.ExpiresAt <= time.GetUtcNow())
        {
            await DropAsync(key).ConfigureAwait(false);
            return new ConnectionStatus(Expired, Problem: "expired");
        }

        if (!CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(pending.Code), Encoding.UTF8.GetBytes(string.Concat(code.Where(char.IsAsciiDigit)))))
        {
            if (pending.Miss() < MaxGuesses)
            {
                return new ConnectionStatus("Code", pending.ExpiresAt, "code");
            }

            await DropAsync(key).ConfigureAwait(false);
            return new ConnectionStatus(Expired, Problem: "expired");
        }

        // Only one of two answers that arrive together may use the code.
        if (!_pending.TryRemove(KeyValuePair.Create(key, pending)))
        {
            return new ConnectionStatus(Expired, Problem: "expired");
        }

        return await SaveAsync(pending.Connection with { Confirmed = true, ConnectedAt = time.GetUtcNow() }, pending.Settings, pending.IsAllowed).ConfigureAwait(false);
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
    /// <returns>A task.</returns>
    public async Task CancelAsync(Guid userId)
    {
        linker.Cancel(userId);
        foreach (var key in _pending.Keys.Where(k => k.User == userId))
        {
            await DropAsync(key).ConfigureAwait(false);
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
            await DropAsync(key).ConfigureAwait(false);
        }

        if (channel == TelegramChannel.Key)
        {
            await linker.CancelAsync().ConfigureAwait(false);
        }
    }

    /// <summary>
    /// Tells the services that some addresses are not used any more. Whatever they answer, the addresses are already forgotten here.
    /// </summary>
    /// <param name="connections">The addresses.</param>
    /// <param name="settings">The settings they were used with; null for the ones in use.</param>
    /// <returns>A task.</returns>
    public async Task LeaveAsync(IEnumerable<Connection> connections, ChannelSettings? settings = null)
    {
        ArgumentNullException.ThrowIfNull(connections);
        using var patience = new CancellationTokenSource(_patience);
        foreach (var connection in connections)
        {
            if (channels.Find(connection.Channel) is { } channel && (settings ?? store.Settings(connection.Channel)) is { } used)
            {
                await LeaveAsync(channel, used, connection.Address, patience.Token).ConfigureAwait(false);
            }
        }
    }

    /// <summary>
    /// Ends the session of the admin's account on a channel, because another one takes its place or none does.
    /// </summary>
    /// <param name="channel">The channel.</param>
    /// <param name="settings">The settings that are not used any more.</param>
    /// <returns>A task.</returns>
    public async Task LeaveAsync(IChannel channel, ChannelSettings settings)
    {
        using var patience = new CancellationTokenSource(_patience);
        await LeaveAsync(channel, settings, null, patience.Token).ConfigureAwait(false);
    }

    private static ConnectionStatus Status(LinkAttempt attempt, bool isNew) => new(
        attempt.State == LinkState.Linked ? Connected : attempt.State.ToString(),
        attempt.ExpiresAt,
        attempt.Problem is { } problem ? ChannelException.KeyOf(problem) : null,
        isNew ? attempt.Url : null);

    private async Task LeaveAsync(IChannel channel, ChannelSettings settings, string? address, CancellationToken cancellationToken)
    {
        try
        {
            await channel.LeaveAsync(settings, address, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception e) when (e is ChannelException or OperationCanceledException)
        {
            logger.LogDebug("NeverFin could not tidy up: {Reason}", e.Message);
        }
    }

    /// <summary>
    /// Saves an address, unless the admin changed the channel while it was being checked: a key must not reach another
    /// server, and a channel that was closed meanwhile stays closed.
    /// </summary>
    private async Task<ConnectionStatus> SaveAsync(Connection connection, ChannelSettings settings, Func<bool> isAllowed)
    {
        List<Connection> old = [];
        var isSaved = false;
        store.Change(s =>
        {
            isSaved = ReferenceEquals(store.Settings(connection.Channel), settings) && isAllowed();
            if (isSaved)
            {
                old = [.. s.Connections.Where(c => c.UserId == connection.UserId && c.Channel == connection.Channel && c.Address != connection.Address)];
                s.Connect(connection);
            }
        });
        await LeaveAsync(isSaved ? old : [connection], settings).ConfigureAwait(false);
        return isSaved ? new ConnectionStatus(Connected) : new ConnectionStatus("Failed", Problem: "changed");
    }

    /// <summary>
    /// Forgets a code, and the address it went to.
    /// </summary>
    private async Task DropAsync((Guid User, string Channel) key, Pending? only = null)
    {
        if (only is null ? _pending.TryRemove(key, out var pending) : _pending.TryRemove(KeyValuePair.Create(key, pending = only)))
        {
            await LeaveAsync([pending.Connection], pending.Settings).ConfigureAwait(false);
        }
    }

    private async Task ExpireAsync((Guid User, string Channel) key, Pending pending)
    {
        await Task.Delay(CodeLife, time).ConfigureAwait(false);
        await DropAsync(key, pending).ConfigureAwait(false);
    }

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

            foreach (var old in _recent.Where(r => r.Value.TrueForAll(t => now - t >= TimeSpan.FromHours(1))).Select(r => r.Key).ToList())
            {
                _recent.Remove(old);
            }

            _recent[(userId, action)] = [.. recent, now];
            return true;
        }
    }

    private sealed class Pending(Connection connection, ChannelSettings settings, string code, DateTimeOffset expiresAt, Func<bool> isAllowed)
    {
        private int _misses;

        public Connection Connection { get; } = connection;

        public ChannelSettings Settings { get; } = settings;

        public string Code { get; } = code;

        public DateTimeOffset ExpiresAt { get; } = expiresAt;

        public Func<bool> IsAllowed { get; } = isAllowed;

        public int Miss() => Interlocked.Increment(ref _misses);
    }
}

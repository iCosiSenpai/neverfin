using System.Runtime.Versioning;
using System.Text.Json;
using System.Text.Json.Serialization;
using Jellyfin.Plugin.NeverFin.Channels;
using Jellyfin.Plugin.NeverFin.Telegram;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.NeverFin.Storage;

/// <summary>
/// Keeps the state and the settings of the channels on disk. A change is either saved whole or not at all.
/// </summary>
public sealed class Store
{
    private const string StateFile = "state.json";
    private const string SecretsFile = "secrets.json";
    private const string Broken = ".broken";
    private const UnixFileMode OwnerOnly = UnixFileMode.UserRead | UnixFileMode.UserWrite;

    private static readonly JsonSerializerOptions _json = new() { DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull };

    private readonly Lock _lock = new();
    private readonly string _folder;
    private readonly ILogger _logger;
    private readonly Dictionary<Guid, int> _erasures = [];
    private int _clears;
    private State _state;
    private Secrets _secrets;

    /// <summary>
    /// Initializes a new instance of the <see cref="Store"/> class.
    /// </summary>
    /// <param name="folder">Where the files are.</param>
    /// <param name="logger">The log.</param>
    public Store(string folder, ILogger logger)
    {
        _folder = folder;
        _logger = logger;
        _state = Load<State>(StateFile);
        _state.Upgrade();
        _secrets = Load<Secrets>(SecretsFile);
        _secrets.Upgrade();
    }

    /// <summary>
    /// Gets how many times something about a person was forgotten on request. Whoever has been waiting for an answer
    /// compares it before saving: what was forgotten meanwhile must not come back.
    /// </summary>
    /// <param name="userId">The person.</param>
    /// <returns>The times.</returns>
    public int ErasuresOf(Guid userId)
    {
        lock (_lock)
        {
            return _clears + _erasures.GetValueOrDefault(userId);
        }
    }

    /// <summary>
    /// Gets the settings of a channel.
    /// </summary>
    /// <param name="channel">The channel.</param>
    /// <returns>The settings; null until the admin sets it up.</returns>
    public ChannelSettings? Settings(string channel)
    {
        lock (_lock)
        {
            return _secrets.Channels.GetValueOrDefault(channel);
        }
    }

    /// <summary>
    /// Reads the state.
    /// </summary>
    /// <typeparam name="T">What to get.</typeparam>
    /// <param name="read">Gets it. It must not return the lists themselves.</param>
    /// <returns>What was read.</returns>
    public T Read<T>(Func<State, T> read)
    {
        lock (_lock)
        {
            return read(_state);
        }
    }

    /// <summary>
    /// Changes the state and saves it.
    /// </summary>
    /// <param name="change">The change.</param>
    public void Change(Action<State> change)
    {
        lock (_lock)
        {
            change(_state);
            Save(StateFile, _state);
        }
    }

    /// <summary>
    /// Changes what a person says about a series. Nothing is written when it is so already.
    /// </summary>
    /// <param name="userId">The user.</param>
    /// <param name="anime">The anime on AniList.</param>
    /// <param name="mark">The button they pressed.</param>
    /// <param name="isOn">Whether it is pressed from now on.</param>
    /// <returns>The series as it is now; null when it is not among theirs.</returns>
    public Series? Press(Guid userId, int anime, string mark, bool isOn)
    {
        lock (_lock)
        {
            var before = _state.Series;
            var series = _state.Press(userId, anime, mark, isOn);
            if (_state.Series != before)
            {
                Save(StateFile, _state);
            }

            return series;
        }
    }

    /// <summary>
    /// Saves the settings of a channel in a file only the server's own user can read.
    /// </summary>
    /// <param name="channel">The channel.</param>
    /// <param name="settings">The settings, already checked; null to forget them.</param>
    public void SetSettings(string channel, ChannelSettings? settings)
    {
        lock (_lock)
        {
            if (settings is null)
            {
                _secrets.Channels.Remove(channel);
            }
            else
            {
                _secrets.Channels[channel] = settings;
            }

            Save(SecretsFile, _secrets);
            File.Delete(Path.Combine(_folder, SecretsFile + Broken));
        }
    }

    /// <summary>
    /// Forgets a person, also in the damaged file that was kept to be repaired.
    /// </summary>
    /// <param name="userId">The person.</param>
    /// <param name="name">Their name.</param>
    public void Forget(Guid userId, string name)
    {
        lock (_lock)
        {
            _erasures[userId] = _erasures.GetValueOrDefault(userId) + 1;
            Change(s => s.Forget(userId, name));
            File.Delete(Path.Combine(_folder, StateFile + Broken));
        }
    }

    /// <summary>
    /// Forgets everything, damaged files included.
    /// </summary>
    public void Clear()
    {
        lock (_lock)
        {
            _clears++;
            _state = new State();
            _secrets = new Secrets();
            foreach (var name in new[] { StateFile, SecretsFile }.SelectMany(n => new[] { n, n + Broken, n + ".tmp" }))
            {
                if (Directory.Exists(_folder))
                {
                    File.Delete(Path.Combine(_folder, name));
                }
            }
        }
    }

    private T Load<T>(string name)
        where T : new()
    {
        var path = Path.Combine(_folder, name);
        try
        {
            return File.Exists(path) ? JsonSerializer.Deserialize<T>(File.ReadAllBytes(path)) ?? new T() : new T();
        }
        catch (Exception e) when (e is JsonException or IOException or UnauthorizedAccessException)
        {
            // Never keep Jellyfin from starting, and never overwrite what may still be repaired.
            _logger.LogError(e, "NeverFin cannot read {File}: it starts from empty and keeps the old file as {File}.broken", name, name);
            try
            {
                File.Move(path, path + Broken, true);
            }
            catch (Exception again) when (again is IOException or UnauthorizedAccessException)
            {
                _logger.LogError(again, "NeverFin cannot rename {File}", name);
            }

            return new T();
        }
    }

    private void Save<T>(string name, T content)
    {
        Directory.CreateDirectory(_folder);
        var path = Path.Combine(_folder, name);
        var temporary = path + ".tmp";
        var options = new FileStreamOptions { Mode = FileMode.Create, Access = FileAccess.Write };
        if (!OperatingSystem.IsWindows())
        {
            File.Delete(temporary); // the mode is only used for new files
            options.UnixCreateMode = OwnerOnly;
        }

        using (var stream = new FileStream(temporary, options))
        {
            if (!OperatingSystem.IsWindows())
            {
                Protect(stream, name);
            }

            JsonSerializer.Serialize(stream, content, _json);
            stream.Flush(true);
        }

        File.Move(temporary, path, true);
    }

    /// <summary>
    /// Asks again, before anything is written: folders with inherited ACLs, common on a NAS, ignore the mode a file is created with.
    /// </summary>
    [UnsupportedOSPlatform("windows")]
    private void Protect(FileStream stream, string name)
    {
        try
        {
            File.SetUnixFileMode(stream.SafeFileHandle, OwnerOnly);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            _logger.LogWarning("NeverFin cannot make {File} private on this disk: {Reason}", name, e.Message);
        }
    }

    private sealed class Secrets
    {
        public Dictionary<string, ChannelSettings> Channels { get; set; } = [];

        /// <summary>Gets or sets the bot as 0.2.0 kept it.</summary>
        public TelegramBot? Bot { get; set; }

        public void Upgrade()
        {
            if (Bot is { } bot)
            {
                Channels.TryAdd(TelegramChannel.Key, new ChannelSettings { Name = bot.Name, Values = { ["token"] = bot.Token, ["server"] = bot.Server } });
                Bot = null;
            }
        }
    }
}

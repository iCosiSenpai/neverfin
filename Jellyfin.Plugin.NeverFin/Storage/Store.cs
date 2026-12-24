using System.Runtime.Versioning;
using System.Text.Json;
using Jellyfin.Plugin.NeverFin.Telegram;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.NeverFin.Storage;

/// <summary>
/// Keeps the state and the Telegram bot on disk. A change is either saved whole or not at all.
/// </summary>
public sealed class Store
{
    private const string StateFile = "state.json";
    private const string SecretsFile = "secrets.json";
    private const string Broken = ".broken";
    private const UnixFileMode OwnerOnly = UnixFileMode.UserRead | UnixFileMode.UserWrite;

    private readonly Lock _lock = new();
    private readonly string _folder;
    private readonly ILogger _logger;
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
        _secrets = Load<Secrets>(SecretsFile);
    }

    /// <summary>Gets the Telegram bot; null until the admin sets one up.</summary>
    public TelegramBot? Bot
    {
        get
        {
            lock (_lock)
            {
                return _secrets.Bot;
            }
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
    /// Saves the Telegram bot in a file only the server's own user can read.
    /// </summary>
    /// <param name="bot">The bot, already checked.</param>
    public void SetBot(TelegramBot bot)
    {
        lock (_lock)
        {
            _secrets = new Secrets { Bot = bot };
            Save(SecretsFile, _secrets);
            File.Delete(Path.Combine(_folder, SecretsFile + Broken));
        }
    }

    /// <summary>
    /// Forgets everything, damaged files included.
    /// </summary>
    public void Clear()
    {
        lock (_lock)
        {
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

            JsonSerializer.Serialize(stream, content);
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
        public TelegramBot? Bot { get; set; }
    }
}

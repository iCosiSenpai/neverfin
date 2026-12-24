using System.Runtime.Versioning;
using System.Text.Json;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.NeverFin.Storage;

/// <summary>
/// Keeps the state and the Telegram token on disk. A change is either saved whole or not at all.
/// </summary>
public sealed class Store
{
    private const UnixFileMode OwnerOnly = UnixFileMode.UserRead | UnixFileMode.UserWrite;

    private readonly Lock _lock = new();
    private readonly string _folder;
    private readonly ILogger _logger;
    private readonly State _state;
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
        _state = Load<State>("state.json");
        _secrets = Load<Secrets>("secrets.json");
    }

    /// <summary>Gets the token of the Telegram bot.</summary>
    public string? TelegramToken
    {
        get
        {
            lock (_lock)
            {
                return _secrets.TelegramToken;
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
            Save("state.json", _state);
        }
    }

    /// <summary>
    /// Saves the token of the Telegram bot in a file only the server's own user can read.
    /// </summary>
    /// <param name="token">The token, or null to forget it.</param>
    public void SetTelegramToken(string? token)
    {
        lock (_lock)
        {
            _secrets = new Secrets { TelegramToken = token };
            Save("secrets.json", _secrets);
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
                File.Move(path, path + ".broken", true);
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
        public string? TelegramToken { get; set; }
    }
}

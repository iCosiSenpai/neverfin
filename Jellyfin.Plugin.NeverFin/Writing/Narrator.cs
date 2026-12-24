using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Jellyfin.Plugin.NeverFin.Channels;
using Jellyfin.Plugin.NeverFin.Localization;
using Jellyfin.Plugin.NeverFin.Storage;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.NeverFin.Writing;

/// <summary>
/// Has the texts written by an AI, when the admin wants one. Whatever goes wrong here, a message leaves with its usual words.
/// </summary>
/// <param name="store">Keeps the settings.</param>
/// <param name="client">Talks to the AI.</param>
/// <param name="localizer">The texts.</param>
/// <param name="folder">Where the texts are kept, to use them again.</param>
/// <param name="time">The clock.</param>
/// <param name="logger">The log.</param>
public sealed class Narrator(Store store, AiClient client, Localizer localizer, string folder, TimeProvider time, ILogger<Narrator> logger) : IDisposable
{
    private const int Attempts = 2;

    /// <summary>After an error that may pass by itself.</summary>
    private static readonly TimeSpan _shortPause = TimeSpan.FromMinutes(10);

    /// <summary>After an error that somebody has to fix, or a text that did not come out well.</summary>
    private static readonly TimeSpan _longPause = TimeSpan.FromHours(1);

    private readonly Lock _lock = new();
    private readonly Dictionary<string, Task<Answer?>> _running = [];
    private readonly Dictionary<string, DateTimeOffset> _refused = [];
    private readonly SemaphoreSlim _oneAtATime = new(1, 1);
    private readonly CancellationTokenSource _stop = new();
    private DateTimeOffset _pausedUntil;
    private CancellationTokenSource? _stopTrial;

    /// <summary>Gets a value indicating whether there is an AI, tested, and the admin wants its texts.</summary>
    public bool IsOn => store.Settings(AiProvider.Settings)?["model"].Length > 0 && store.Read(s => s.Ai.IsOn);

    /// <summary>Gets the last problem and when it happened; null when the last text came out well.</summary>
    public (string Key, DateTimeOffset Time)? LastProblem { get; private set; }

    /// <summary>Gets the last try of a model, which never throws; null when there was none.</summary>
    public Task<Trial>? Trial { get; private set; }

    /// <summary>
    /// Gets a text that is ready already.
    /// </summary>
    /// <param name="facts">The facts; null when there is nothing for an AI to say.</param>
    /// <returns>The text, or null.</returns>
    public Narration? Find(Facts? facts) => facts is not null && IsOn && Kept(FileFor(facts)) is { } answer ? Fill(answer, facts) : null;

    /// <summary>
    /// Has a text written, unless it is ready already. The work goes on also when nobody waits for it any more.
    /// </summary>
    /// <param name="facts">The facts.</param>
    /// <param name="patience">How long to wait.</param>
    /// <param name="cancellationToken">Stops the waiting.</param>
    /// <returns>Whether the text is ready.</returns>
    public async Task<bool> PrepareAsync(Facts facts, TimeSpan patience, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(facts);
        if (!IsOn)
        {
            return false;
        }

        var file = FileFor(facts);
        if (Kept(file) is not null)
        {
            return true;
        }

        Task<Answer?> work;
        lock (_lock)
        {
            var now = time.GetUtcNow();
            if (_pausedUntil > now || (_refused.TryGetValue(file, out var until) && until > now))
            {
                return false;
            }

            if (!_running.TryGetValue(file, out work!))
            {
                work = Task.Run(() => WriteAsync(file, facts), CancellationToken.None);
                _running[file] = work;
            }
        }

        try
        {
            return await work.WaitAsync(patience, time, cancellationToken).ConfigureAwait(false) is not null;
        }
        catch (TimeoutException)
        {
            return false;
        }
    }

    /// <summary>
    /// Has an example written by a model and, when it comes out well, uses that model from now on. It goes on by itself:
    /// a model on a small computer takes longer than a browser waits. A new try stops the one before.
    /// </summary>
    /// <param name="model">The name of the model.</param>
    /// <param name="example">The facts.</param>
    /// <returns>Whether there is a service to ask.</returns>
    public bool Try(string model, Facts example)
    {
        if (store.Settings(AiProvider.Settings) is not { } saved)
        {
            return false;
        }

        var settings = new ChannelSettings { Name = model, Values = new(saved.Values) { ["model"] = model } };
        settings.Values.Remove("mode");
        lock (_lock)
        {
            _stopTrial?.Cancel();
            _stopTrial?.Dispose();
            _stopTrial = CancellationTokenSource.CreateLinkedTokenSource(_stop.Token);
            var stop = _stopTrial.Token;
            Trial = Task.Run(() => TryAsync(saved, settings, example, stop), CancellationToken.None);
        }

        return true;
    }

    /// <summary>
    /// Forgets the problems, after the admin changed something.
    /// </summary>
    public void StartAgain()
    {
        lock (_lock)
        {
            _refused.Clear();
            _pausedUntil = default;
        }

        LastProblem = null;
    }

    /// <summary>
    /// Counts how many times the AI was asked today.
    /// </summary>
    /// <returns>How many.</returns>
    public int UsedToday() => store.Read(s => s.AiUsed is { } used && used.Day == Today() ? used.Count : 0);

    /// <inheritdoc />
    public void Dispose()
    {
        _stop.Cancel();
        _stopTrial?.Dispose();
        _stop.Dispose();
        _oneAtATime.Dispose();
    }

    private static Narration Fill(Answer answer, Facts facts) => new(answer.Brief is { } brief ? facts.Fill(brief) : null, facts.Fill(answer.Full));

    private DateOnly Today() => DateOnly.FromDateTime(time.GetLocalNow().DateTime);

    private string InstructionsFor(Facts facts)
    {
        var choices = store.Read(s => s.Ai);
        return Instructions.Write(facts.Language, choices.Tone, choices.Extra);
    }

    /// <summary>
    /// Gets where a text is kept. The same facts asked in the same way give the same name, so a text is used again for
    /// everybody, and never after something has changed.
    /// </summary>
    private string FileFor(Facts facts)
    {
        var settings = store.Settings(AiProvider.Settings);
        var all = string.Join('\n', settings?["provider"], settings?["server"], settings?["model"], InstructionsFor(facts), facts.Content);
        return Path.Combine(folder, $"ai-{Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(all)).AsSpan(0, 16))}.json");
    }

    private Answer? Kept(string file)
    {
        try
        {
            return File.Exists(file) ? JsonSerializer.Deserialize<Answer>(File.ReadAllBytes(file)) is { Full: not null } answer ? answer : null : null;
        }
        catch (Exception e) when (e is JsonException or IOException or UnauthorizedAccessException)
        {
            logger.LogWarning("NeverFin cannot read a text of the AI: {Reason}", e.Message);
            return null;
        }
    }

    private async Task<Answer?> WriteAsync(string file, Facts facts)
    {
        try
        {
            // One at a time: a model at home has one computer, and the others count how many come together.
            await _oneAtATime.WaitAsync(_stop.Token).ConfigureAwait(false);
            try
            {
                if (Kept(file) is { } ready)
                {
                    return ready;
                }

                if (store.Settings(AiProvider.Settings) is not { } saved || time.GetUtcNow() < _pausedUntil)
                {
                    return null;
                }

                var settings = new ChannelSettings { Name = saved.Name, Values = new(saved.Values) };
                var answer = await AskAsync(settings, facts, Count, _stop.Token).ConfigureAwait(false);
                Directory.CreateDirectory(folder);
                await File.WriteAllBytesAsync(file + ".tmp", JsonSerializer.SerializeToUtf8Bytes(answer), _stop.Token).ConfigureAwait(false);
                File.Move(file + ".tmp", file, true);
                LastProblem = null;
                return answer;
            }
            finally
            {
                _oneAtATime.Release();
            }
        }
        catch (ChannelException e)
        {
            logger.LogWarning("NeverFin uses its own words instead of the AI's: {Reason}", e.Message);
            LastProblem = (e.Key, time.GetUtcNow());
            lock (_lock)
            {
                var now = time.GetUtcNow();
                if (e.Problem == ChannelProblem.Answer)
                {
                    _refused[file] = now + _longPause;
                }
                else
                {
                    _pausedUntil = now + (e.RetryAfter ?? (e.Problem is ChannelProblem.Wait or ChannelProblem.Unreachable ? _shortPause : _longPause));
                }
            }

            return null;
        }
        catch (Exception e)
        {
            if (!_stop.IsCancellationRequested)
            {
                logger.LogError(e, "NeverFin could not have a text written");
                LastProblem = ("internal", time.GetUtcNow());
                lock (_lock)
                {
                    _pausedUntil = time.GetUtcNow() + _shortPause;
                }
            }

            return null;
        }
        finally
        {
            lock (_lock)
            {
                _running.Remove(file);
            }
        }
    }

    private async Task<Trial> TryAsync(ChannelSettings saved, ChannelSettings settings, Facts example, CancellationToken cancellationToken)
    {
        try
        {
            var answer = await AskAsync(settings, example, () => true, cancellationToken).ConfigureAwait(false);
            lock (_lock)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (!ReferenceEquals(store.Settings(AiProvider.Settings), saved))
                {
                    return new Trial("changed", null);
                }

                store.SetSettings(AiProvider.Settings, settings);
            }

            store.Change(s => s.Ai = s.Ai with { IsOn = true });
            StartAgain();
            return new Trial(null, Fill(answer, example));
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return new Trial("changed", null);
        }
        catch (ChannelException e)
        {
            logger.LogWarning("NeverFin cannot use an AI model: {Reason}", e.Message);
            return new Trial(e.Key, null);
        }
        catch (Exception e)
        {
            logger.LogError(e, "NeverFin could not try an AI model");
            return new Trial("internal", null);
        }
    }

    /// <summary>
    /// Asks, checks the answer and, when it cannot be used, says why and asks once more.
    /// </summary>
    private async Task<Answer> AskAsync(ChannelSettings settings, Facts facts, Func<bool> mayAsk, CancellationToken cancellationToken)
    {
        var fault = string.Empty;
        Answer? half = null;
        for (var i = 0; i < Attempts; i++)
        {
            if (!mayAsk())
            {
                throw new ChannelException(settings["provider"], ChannelProblem.Limit, "the limit of the day was reached");
            }

            var content = i == 0 ? facts.Content : $"{facts.Content}\n\nYour last answer cannot be used: {fault}. Write both texts again, and follow the rules.";
            var said = await client.AskAsync(settings, InstructionsFor(facts), content, cancellationToken).ConfigureAwait(false);
            (var answer, fault) = Answer.Read(said, facts, localizer);
            if (answer?.Brief is not null)
            {
                return answer;
            }

            half = answer ?? half;
        }

        return half ?? throw new ChannelException(settings["provider"], ChannelProblem.Answer, ChannelException.Clean(fault!));
    }

    private bool Count()
    {
        var today = Today();
        if (UsedToday() >= store.Read(s => s.Ai.MaxPerDay))
        {
            return false;
        }

        store.Change(s => s.AiUsed = new AiUse(today, (s.AiUsed is { } used && used.Day == today ? used.Count : 0) + 1));
        return true;
    }
}

/// <summary>How the try of a model went.</summary>
/// <param name="Problem">What is wrong, if anything.</param>
/// <param name="Text">The example; null, without a problem, while the model is still writing.</param>
public sealed record Trial(string? Problem, Narration? Text);

/// <summary>What an AI wrote about a story, with the facts in it.</summary>
/// <param name="Brief">One line for a TV screen; null when only the other text came out well.</param>
/// <param name="Full">A few lines for a phone.</param>
public sealed record Narration(string? Brief, string Full);

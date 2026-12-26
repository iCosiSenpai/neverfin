using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.NeverFin.Sources;

/// <summary>
/// A source did not answer. It says nothing about the data: try again later.
/// </summary>
/// <param name="source">The host.</param>
/// <param name="reason">What went wrong.</param>
/// <param name="inner">The cause.</param>
public class SourceException(string source, string reason, Exception? inner = null) : Exception($"{source}: {reason}", inner)
{
    /// <summary>Gets the host that did not answer.</summary>
    public string Host { get; } = source;

    /// <summary>Gets a value indicating whether it did not say what a title is, so nobody knows yet whether it is an anime.</summary>
    public bool IsAboutTitle { get; internal set; }
}

/// <summary>
/// Asks the data sources politely: answers are kept on disk, requests to one host are spaced out, and
/// a host that says "too many requests" is left alone for as long as it asks.
/// </summary>
/// <param name="http">Makes the connections.</param>
/// <param name="folder">Where the answers are kept.</param>
/// <param name="time">The clock.</param>
/// <param name="logger">The log.</param>
public sealed class SourceClient(IHttpClientFactory http, string folder, TimeProvider time, ILogger logger)
{
    /// <summary>A list of all the anime is 6 MB. Without a limit, a broken source could fill the memory of the whole server.</summary>
    /// <summary>How the answers to a search begin.</summary>
    internal const string SearchPrefix = "search-";

    private const int MaxAnswer = 32 * 1024 * 1024;

    private static readonly TimeSpan _timeout = TimeSpan.FromSeconds(45);
    private static readonly TimeSpan _longestPause = TimeSpan.FromMinutes(15);
    private static readonly TimeSpan _keep = TimeSpan.FromDays(60);

    private readonly ConcurrentDictionary<string, Turn> _turns = new();

    /// <summary>
    /// Gets an answer, from disk when it is recent enough. Only an answer that can be read replaces the one on disk.
    /// </summary>
    /// <typeparam name="T">What the answer is turned into.</typeparam>
    /// <param name="name">The file that keeps the answer.</param>
    /// <param name="maxAge">How old the kept answer may be.</param>
    /// <param name="spacing">The shortest time between two requests to this host.</param>
    /// <param name="request">Creates the request.</param>
    /// <param name="read">Reads the answer; it throws <see cref="JsonException"/> when it is not what was asked for.</param>
    /// <param name="mayBeMissing">The source may not know the item; otherwise "not found" is an error like any other.</param>
    /// <param name="cancellationToken">Stops the request.</param>
    /// <returns>The answer, or null when the source does not know the item.</returns>
    /// <exception cref="SourceException">The source did not answer and nothing is kept.</exception>
    public async Task<T?> GetAsync<T>(
        string name, TimeSpan maxAge, TimeSpan spacing, Func<HttpRequestMessage> request, Func<Stream, Task<T>> read, bool mayBeMissing, CancellationToken cancellationToken)
        where T : class
    {
        var file = new FileInfo(Path.Combine(folder, name));
        if (file.Exists && time.GetUtcNow() - file.LastWriteTimeUtc < maxAge && await KeptAsync(file, read, cancellationToken).ConfigureAwait(false) is (true, var recent))
        {
            return recent;
        }

        try
        {
            using var message = request();
            var host = message.RequestUri!.Host;
            var content = await AskAsync(message, spacing, cancellationToken).ConfigureAwait(false);
            if (content is null && !mayBeMissing)
            {
                throw new SourceException(host, "it is not there any more");
            }

            T? answer = null;
            if (content is not null)
            {
                try
                {
                    answer = await read(new MemoryStream(content)).ConfigureAwait(false);
                }
                catch (JsonException e)
                {
                    throw new SourceException(host, "the answer cannot be read", e);
                }
            }

            Directory.CreateDirectory(folder);
            var temporary = file.FullName + ".tmp";
            await File.WriteAllBytesAsync(temporary, content ?? [], cancellationToken).ConfigureAwait(false);
            File.Move(temporary, file.FullName, true);
            File.SetLastWriteTimeUtc(file.FullName, time.GetUtcNow().UtcDateTime);
            return answer;
        }
        catch (SourceException e) when (file.Exists)
        {
            if (await KeptAsync(file, read, cancellationToken).ConfigureAwait(false) is not (true, var old))
            {
                throw;
            }

            logger.LogInformation("NeverFin uses an older answer because {Reason}", e.Message);
            return old;
        }
    }

    /// <summary>
    /// Deletes the answers that nobody will need again. What people wrote to look for something goes first.
    /// </summary>
    public void CleanUp()
    {
        CleanUp(_keep);
        CleanUp(TimeSpan.FromDays(1), SearchPrefix + "*");
    }

    /// <summary>
    /// Deletes the answers that are too old.
    /// </summary>
    /// <param name="keep">How old an answer may be; zero deletes them all.</param>
    /// <param name="names">Which files.</param>
    public void CleanUp(TimeSpan keep, string names = "*")
    {
        if (!Directory.Exists(folder))
        {
            return;
        }

        try
        {
            foreach (var file in new DirectoryInfo(folder).EnumerateFiles(names).Where(f => time.GetUtcNow() - f.LastWriteTimeUtc >= keep))
            {
                file.Delete();
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            logger.LogWarning("NeverFin cannot delete old answers: {Reason}", e.Message);
        }
    }

    /// <summary>
    /// Reads the answer on disk. An empty file means that the source does not know the item.
    /// </summary>
    private static async Task<(bool IsGood, T? Answer)> KeptAsync<T>(FileInfo file, Func<Stream, Task<T>> read, CancellationToken cancellationToken)
        where T : class
    {
        var content = await File.ReadAllBytesAsync(file.FullName, cancellationToken).ConfigureAwait(false);
        try
        {
            return (true, content.Length == 0 ? null : await read(new MemoryStream(content)).ConfigureAwait(false));
        }
        catch (JsonException)
        {
            return (false, null);
        }
    }

    private async Task<byte[]?> AskAsync(HttpRequestMessage message, TimeSpan spacing, CancellationToken cancellationToken)
    {
        var host = message.RequestUri!.Host;
        var turn = _turns.GetOrAdd(host, _ => new Turn());
        await turn.Gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var wait = turn.Next - time.GetUtcNow();
            if (wait > _timeout)
            {
                throw new SourceException(host, "it asked to wait");
            }

            if (wait > TimeSpan.Zero)
            {
                await Task.Delay(wait, time, cancellationToken).ConfigureAwait(false);
            }

            message.Headers.UserAgent.Clear();
            message.Headers.UserAgent.Add(new ProductInfoHeaderValue("NeverFin", typeof(SourceClient).Assembly.GetName().Version?.ToString(3)));
            message.Headers.UserAgent.Add(new ProductInfoHeaderValue("(+https://github.com/iCosiSenpai/neverfin)"));
            using var client = http.CreateClient();
            client.Timeout = _timeout;
            client.MaxResponseContentBufferSize = MaxAnswer;
            turn.Next = time.GetUtcNow() + spacing; // also when nobody waits for the answer any more
            using var response = await client.SendAsync(message, cancellationToken).ConfigureAwait(false);
            turn.Next = time.GetUtcNow() + spacing;
            if (response.StatusCode == HttpStatusCode.NotFound)
            {
                return null;
            }

            if (!response.IsSuccessStatusCode)
            {
                var pause = response.Headers.RetryAfter is { } retry ? retry.Delta ?? retry.Date - time.GetUtcNow() : null;
                if (response.StatusCode == HttpStatusCode.TooManyRequests)
                {
                    pause ??= TimeSpan.FromMinutes(1);
                }

                if (pause > TimeSpan.Zero)
                {
                    turn.Next = time.GetUtcNow() + (pause.Value < _longestPause ? pause.Value : _longestPause);
                }

                throw new SourceException(host, $"it answered {(int)response.StatusCode}");
            }

            return await response.Content.ReadAsByteArrayAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (Exception e) when (e is HttpRequestException or IOException || (e is OperationCanceledException && !cancellationToken.IsCancellationRequested))
        {
            throw new SourceException(host, e is OperationCanceledException ? "it took too long" : "it cannot be reached", e);
        }
        finally
        {
            turn.Gate.Release();
        }
    }

    private sealed class Turn
    {
        public SemaphoreSlim Gate { get; } = new(1, 1);

        public DateTimeOffset Next { get; set; }
    }
}

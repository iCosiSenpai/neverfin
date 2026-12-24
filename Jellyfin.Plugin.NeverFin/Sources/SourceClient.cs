using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Headers;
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
    private const int MaxAnswer = 32 * 1024 * 1024;

    private static readonly TimeSpan _timeout = TimeSpan.FromSeconds(45);
    private static readonly TimeSpan _longestPause = TimeSpan.FromMinutes(15);

    private readonly ConcurrentDictionary<string, Turn> _turns = new();

    /// <summary>
    /// Gets an answer, from disk when it is recent enough.
    /// </summary>
    /// <param name="name">The file that keeps the answer.</param>
    /// <param name="maxAge">How old the kept answer may be.</param>
    /// <param name="spacing">The shortest time between two requests to this host.</param>
    /// <param name="request">Creates the request.</param>
    /// <param name="cancellationToken">Stops the request.</param>
    /// <returns>The answer, or null when the source does not know the item.</returns>
    /// <exception cref="SourceException">The source did not answer and nothing is kept.</exception>
    public async Task<byte[]?> GetAsync(string name, TimeSpan maxAge, TimeSpan spacing, Func<HttpRequestMessage> request, CancellationToken cancellationToken)
    {
        var file = new FileInfo(Path.Combine(folder, name));
        if (file.Exists && time.GetUtcNow() - file.LastWriteTimeUtc < maxAge)
        {
            return await ReadAsync(file, cancellationToken).ConfigureAwait(false);
        }

        try
        {
            using var message = request();
            var content = await AskAsync(message, spacing, cancellationToken).ConfigureAwait(false);
            Directory.CreateDirectory(folder);
            var temporary = file.FullName + ".tmp";
            await File.WriteAllBytesAsync(temporary, content ?? [], cancellationToken).ConfigureAwait(false);
            File.Move(temporary, file.FullName, true);
            File.SetLastWriteTimeUtc(file.FullName, time.GetUtcNow().UtcDateTime);
            return content;
        }
        catch (SourceException e) when (file.Exists)
        {
            logger.LogInformation("NeverFin uses an older answer because {Reason}", e.Message);
            return await ReadAsync(file, cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// Deletes the answers that are too old.
    /// </summary>
    /// <param name="keep">How old an answer may be; zero deletes them all.</param>
    public void CleanUp(TimeSpan keep)
    {
        if (!Directory.Exists(folder))
        {
            return;
        }

        try
        {
            foreach (var file in new DirectoryInfo(folder).EnumerateFiles().Where(f => time.GetUtcNow() - f.LastWriteTimeUtc >= keep))
            {
                file.Delete();
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            logger.LogWarning("NeverFin cannot delete old answers: {Reason}", e.Message);
        }
    }

    private static async Task<byte[]?> ReadAsync(FileInfo file, CancellationToken cancellationToken)
        => file.Length == 0 ? null : await File.ReadAllBytesAsync(file.FullName, cancellationToken).ConfigureAwait(false);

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

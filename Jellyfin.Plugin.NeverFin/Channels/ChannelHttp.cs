using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Text.Json;

namespace Jellyfin.Plugin.NeverFin.Channels;

/// <summary>
/// The connection of the channels that speak HTTP. Addresses and headers contain secrets, so they have their
/// own <see cref="HttpClient"/>: the server's shared one can write them to the log.
/// </summary>
public sealed class ChannelHttp : IDisposable
{
    /// <summary>No service has a reason to answer a message with more than this.</summary>
    private const int MaxAnswer = 1024 * 1024;

    private static readonly string[] _localNames = [".local", ".lan", ".home", ".internal", ".home.arpa"];

    private readonly HttpClient _http;

    /// <summary>
    /// Initializes a new instance of the <see cref="ChannelHttp"/> class.
    /// </summary>
    public ChannelHttp()
        : this(TimeSpan.FromSeconds(30))
    {
    }

    /// <summary>
    /// Initializes a new instance of the <see cref="ChannelHttp"/> class.
    /// </summary>
    /// <param name="patience">How long to wait for an answer.</param>
    /// <param name="maxAnswer">The longest answer, in bytes.</param>
    public ChannelHttp(TimeSpan patience, int maxAnswer = MaxAnswer)
        : this(new SocketsHttpHandler { PooledConnectionLifetime = TimeSpan.FromMinutes(5), AllowAutoRedirect = false }, patience, maxAnswer)
    {
    }

    /// <summary>
    /// Initializes a new instance of the <see cref="ChannelHttp"/> class.
    /// </summary>
    /// <param name="handler">Makes the connections.</param>
    /// <param name="patience">How long to wait for an answer; half a minute when it is left out.</param>
    /// <param name="maxAnswer">The longest answer, in bytes.</param>
    internal ChannelHttp(HttpMessageHandler handler, TimeSpan? patience = null, int maxAnswer = MaxAnswer)
    {
        _http = new HttpClient(handler) { Timeout = patience ?? TimeSpan.FromSeconds(30), MaxResponseContentBufferSize = maxAnswer };
        _http.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("NeverFin", typeof(ChannelHttp).Assembly.GetName().Version!.ToString(3)));
        _http.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("(+https://github.com/iCosiSenpai/neverfin)"));
    }

    /// <summary>
    /// Tells whether a key can travel to an address: encrypted, or without leaving the local network.
    /// </summary>
    /// <param name="server">The address.</param>
    /// <returns>True when it can.</returns>
    public static bool IsSafeServer(string server)
        => Uri.TryCreate(server, UriKind.Absolute, out var address)
            && address.UserInfo.Length == 0
            && (address.Scheme == Uri.UriSchemeHttps || (address.Scheme == Uri.UriSchemeHttp && IsLocal(address.DnsSafeHost)));

    /// <summary>
    /// Tells whether a host is in the local network.
    /// </summary>
    /// <param name="host">Its name or IP address.</param>
    /// <returns>True when it is.</returns>
    public static bool IsLocal(string host)
    {
        ArgumentNullException.ThrowIfNull(host);
        if (!IPAddress.TryParse(host, out var ip))
        {
            return !host.Contains('.', StringComparison.Ordinal) || _localNames.Any(n => host.EndsWith(n, StringComparison.OrdinalIgnoreCase));
        }

        if (ip.AddressFamily == AddressFamily.InterNetworkV6)
        {
            return IPAddress.IsLoopback(ip) || ip.IsIPv6UniqueLocal || ip.IsIPv6LinkLocal;
        }

        return ip.GetAddressBytes() is [10 or 127, ..] or [192, 168, ..] or [172, >= 16 and <= 31, ..] or [100, >= 64 and <= 127, ..];
    }

    /// <summary>
    /// Makes a request.
    /// </summary>
    /// <param name="channel">The channel, for the errors.</param>
    /// <param name="request">The request.</param>
    /// <param name="secrets">What must not appear in the errors; null when the answer must not appear at all.</param>
    /// <param name="cancellationToken">Stops the request.</param>
    /// <param name="patience">How long to wait, when it is less than usual.</param>
    /// <returns>The answer.</returns>
    /// <exception cref="ChannelException">There was no answer.</exception>
    public async Task<ChannelAnswer> SendAsync(string channel, HttpRequestMessage request, IReadOnlyList<string>? secrets, CancellationToken cancellationToken, TimeSpan? patience = null)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        limit.CancelAfter(patience ?? Timeout.InfiniteTimeSpan);
        try
        {
            using var response = await _http.SendAsync(request, limit.Token).ConfigureAwait(false);
            var body = await response.Content.ReadAsStringAsync(limit.Token).ConfigureAwait(false);
            var wait = response.Headers.RetryAfter;
            return new ChannelAnswer(channel, response.StatusCode, body, wait?.Delta ?? (wait?.Date is { } date ? date - DateTimeOffset.UtcNow : null), secrets);
        }
        catch (Exception e) when (e is HttpRequestException or InvalidOperationException || (e is OperationCanceledException && !cancellationToken.IsCancellationRequested))
        {
            // The original exception is not passed on: it may contain the address, and the address may contain a secret.
            throw new ChannelException(channel, ChannelProblem.Unreachable, e is OperationCanceledException ? "it took too long" : (e as HttpRequestException)?.HttpRequestError.ToString() ?? e.GetType().Name);
        }
    }

    /// <inheritdoc />
    public void Dispose() => _http.Dispose();
}

/// <summary>The answer of a service.</summary>
/// <param name="Channel">The channel.</param>
/// <param name="Status">The status.</param>
/// <param name="Body">The text.</param>
/// <param name="RetryAfter">How long it asks to wait.</param>
/// <param name="Secrets">What must not appear in the errors; null when the text must not appear at all.</param>
public sealed record ChannelAnswer(string Channel, HttpStatusCode Status, string Body, TimeSpan? RetryAfter, IReadOnlyList<string>? Secrets)
{
    /// <summary>Gets a value indicating whether the service accepted the request.</summary>
    public bool IsOk => (int)Status is >= 200 and < 300;

    /// <summary>
    /// Goes on only when the service accepted the request.
    /// </summary>
    /// <param name="problem">What the refusal means here, when it is not the usual meaning.</param>
    /// <exception cref="ChannelException">It did not.</exception>
    public void Require(ChannelProblem? problem = null)
    {
        if (IsOk)
        {
            return;
        }

        var usual = Status switch
        {
            HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden => ChannelProblem.Token,
            HttpStatusCode.NotFound or HttpStatusCode.Gone => ChannelProblem.Blocked,
            HttpStatusCode.TooManyRequests => ChannelProblem.Wait,
            HttpStatusCode.RequestTimeout or >= HttpStatusCode.InternalServerError or (>= HttpStatusCode.MultipleChoices and < HttpStatusCode.BadRequest) => ChannelProblem.Unreachable,
            _ => ChannelProblem.Other,
        };
        throw new ChannelException(
            Channel,
            usual is ChannelProblem.Wait or ChannelProblem.Unreachable ? usual : problem ?? usual,
            string.Create(CultureInfo.InvariantCulture, $"{(int)Status} {(Secrets is null ? string.Empty : ChannelException.Clean(Body, Secrets))}"),
            RetryAfter);
    }

    /// <summary>
    /// Reads the answer as JSON.
    /// </summary>
    /// <returns>The content; undefined when it is something else.</returns>
    public JsonElement Json()
    {
        try
        {
            using var document = JsonDocument.Parse(Body);
            return document.RootElement.Clone();
        }
        catch (JsonException)
        {
            return default;
        }
    }

    /// <summary>Never shows the body, which may repeat a secret.</summary>
    /// <returns>The channel and the status.</returns>
    public override string ToString() => $"{Channel}: {(int)Status}";
}

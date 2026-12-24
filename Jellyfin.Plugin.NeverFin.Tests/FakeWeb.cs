using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using Jellyfin.Plugin.NeverFin.Channels;

namespace Jellyfin.Plugin.NeverFin.Tests;

/// <summary>Answers the requests of the channels that speak HTTP.</summary>
internal sealed class FakeWeb : HttpMessageHandler
{
    public FakeWeb() => Http = new ChannelHttp(this);

    public ChannelHttp Http { get; }

    public ConcurrentQueue<(string Method, string Address, string? Authorization, JsonElement Body)> Requests { get; } = new();

    /// <summary>Gets or sets the answer; the ID is what ntfy answers and the name is what Discord does.</summary>
    public Func<HttpResponseMessage> Answer { get; set; } = () => Text(HttpStatusCode.OK, "{\"id\":\"abc\",\"name\":\"Anime\"}");

    /// <summary>Gets or sets the answers that depend on the method and the path; null when it is the usual one.</summary>
    public Func<string, HttpResponseMessage?>? Route { get; set; }

    /// <summary>Gets the headers of the last request.</summary>
    public IReadOnlyDictionary<string, string> Headers { get; private set; } = new Dictionary<string, string>();

    public static HttpResponseMessage Text(HttpStatusCode status, string body) => new(status) { Content = new StringContent(body) };

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var body = request.Content is null ? default : Read(await request.Content.ReadAsStringAsync(cancellationToken));
        Requests.Enqueue((request.Method.Method, request.RequestUri!.AbsoluteUri, request.Headers.Authorization?.ToString(), body));
        Headers = request.Headers.Concat(request.Content?.Headers.AsEnumerable() ?? []).ToDictionary(h => h.Key, h => string.Join(',', h.Value));
        return Route?.Invoke(request.Method + " " + request.RequestUri.AbsolutePath) ?? Answer();
    }

    private static JsonElement Read(string body)
    {
        try
        {
            return JsonSerializer.Deserialize<JsonElement>(body);
        }
        catch (JsonException)
        {
            return JsonSerializer.SerializeToElement(body);
        }
    }
}

/// <summary>A mail server that takes one conversation at a time and remembers it.</summary>
internal sealed class FakeMail : IDisposable
{
    private readonly TcpListener _listener = new(IPAddress.Loopback, 0);

    public FakeMail()
    {
        _listener.Start();
        _ = RunAsync();
    }

    public int Port => ((IPEndPoint)_listener.LocalEndpoint).Port;

    public ConcurrentQueue<string> Mails { get; } = new();

    /// <summary>Gets or sets what to answer to a command instead of the usual.</summary>
    public (string Command, string Answer)? Instead { get; set; }

    public ChannelSettings Settings => new() { Values = { ["server"] = "127.0.0.1", ["port"] = Port.ToString(System.Globalization.CultureInfo.InvariantCulture), ["user"] = "me", ["password"] = "not-a-real-password", ["from"] = "me@example.org" } };

    public void Dispose() => _listener.Dispose();

    private async Task RunAsync()
    {
        while (true)
        {
            using var client = await _listener.AcceptTcpClientAsync();
            try
            {
                await TalkAsync(client.GetStream());
            }
            catch (IOException)
            {
                // They hung up.
            }
        }
    }

    private async Task TalkAsync(NetworkStream stream)
    {
        using var reader = new StreamReader(stream);
        await using var writer = new StreamWriter(stream, new UTF8Encoding(false)) { NewLine = "\r\n", AutoFlush = true };
        await writer.WriteLineAsync("220 fake");
        while (await reader.ReadLineAsync() is { } line)
        {
            var command = line.Split(' ', ':')[0].ToUpperInvariant();
            if (Instead is { } instead && line.StartsWith(instead.Command, StringComparison.OrdinalIgnoreCase))
            {
                await writer.WriteLineAsync(instead.Answer);
                continue;
            }

            switch (command)
            {
                case "EHLO":
                    await writer.WriteLineAsync("250-fake\r\n250 AUTH PLAIN");
                    break;
                case "AUTH":
                    await writer.WriteLineAsync(line.EndsWith(Convert.ToBase64String("\0me\0not-a-real-password"u8), StringComparison.Ordinal) ? "235 ok" : "535 bad credentials");
                    break;
                case "DATA":
                    await writer.WriteLineAsync("354 go on");
                    var mail = new StringBuilder();
                    while (await reader.ReadLineAsync() is { } text && text != ".")
                    {
                        mail.Append(text).Append('\n');
                    }

                    Mails.Enqueue(mail.ToString());
                    await writer.WriteLineAsync("250 ok");
                    break;
                case "QUIT":
                    await writer.WriteLineAsync("221 bye");
                    return;
                default:
                    await writer.WriteLineAsync("250 ok");
                    break;
            }
        }
    }
}

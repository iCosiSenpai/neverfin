using System.Text.Json;
using Jellyfin.Plugin.NeverFin.Localization;
using Jellyfin.Plugin.NeverFin.Messages;
using Jellyfin.Plugin.NeverFin.Storage;
using Jellyfin.Plugin.NeverFin.Telegram;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Jellyfin.Plugin.NeverFin.Tests;

public sealed class TelegramTests : IAsyncLifetime
{
    private readonly FakeTelegram _telegram = new();
    private readonly TestClock _clock = new();
    private readonly string _folder = Directory.CreateTempSubdirectory("neverfin").FullName;
    private readonly Guid _anna = Guid.NewGuid();
    private readonly Store _store;
    private readonly TelegramLinker _linker;

    public TelegramTests()
    {
        _store = new Store(_folder, NullLogger.Instance);
        _store.SetBot(_telegram.Bot);
        _linker = new TelegramLinker(_telegram.Client, _store, new Localizer(), _clock, NullLogger<TelegramLinker>.Instance);
    }

    public Task InitializeAsync() => Task.CompletedTask;

    public async Task DisposeAsync()
    {
        await _linker.CancelAsync();
        await _telegram.DisposeAsync();
    }

    [Fact]
    public async Task Link_RightCode_LinksTheChatOnce()
    {
        var code = Code(await _linker.StartAsync(_anna, "neverfin_test_bot"));
        Assert.Matches("^[0-9a-f]{32}$", code);
        _telegram.Receive("/start " + code);
        await UntilAsync(() => _linker.Current?.State == LinkState.Linked);

        var link = Assert.Single(_store.Read(s => s.Links.ToList()));
        Assert.Equal((_anna, 42, "@anna_tg", "it", false), (link.UserId, link.ChatId, link.Name, link.Language, link.Confirmed));
        await UntilAsync(() => !_telegram.Sent.IsEmpty);
        Assert.StartsWith("Collegato.", _telegram.Sent.Single().Text, StringComparison.Ordinal);

        // The same code again, from someone else, while another attempt is open.
        await _linker.StartAsync(Guid.NewGuid(), "neverfin_test_bot");
        _telegram.Receive("/start " + code, chat: 666);
        await UntilAsync(() => _telegram.Sent.Count == 2);
        Assert.DoesNotContain(_store.Read(s => s.Links.ToList()), l => l.ChatId == 666);
        Assert.Equal(LinkState.Waiting, _linker.Current?.State);
    }

    [Theory]
    [InlineData("/start")]
    [InlineData("/start 00000000000000000000000000000000")]
    public async Task Link_WrongCode_ExplainsAndKeepsWaiting(string text)
    {
        await _linker.StartAsync(_anna, "neverfin_test_bot");
        _telegram.Receive(text);
        await UntilAsync(() => !_telegram.Sent.IsEmpty);
        Assert.StartsWith("Questo collegamento non è più valido", _telegram.Sent.Single().Text, StringComparison.Ordinal);
        Assert.Empty(_store.Read(s => s.Links.ToList()));
        Assert.Equal(LinkState.Waiting, _linker.Current?.State);
    }

    [Fact]
    public async Task Link_InAGroup_IsIgnored()
    {
        var code = Code(await _linker.StartAsync(_anna, "neverfin_test_bot"));
        _telegram.Receive("/start " + code, chat: -5, type: "group");
        _telegram.Receive("/start wrong");
        await UntilAsync(() => !_telegram.Sent.IsEmpty);
        Assert.Empty(_store.Read(s => s.Links.ToList()));
    }

    [Fact]
    public async Task Link_ExpiredCode_DoesNotWork()
    {
        var code = Code(await _linker.StartAsync(_anna, "neverfin_test_bot"));
        _clock.Now += TelegramLinker.CodeLife;
        _telegram.Receive("/start " + code);
        await UntilAsync(() => _linker.Current?.State == LinkState.Expired);
        Assert.Empty(_store.Read(s => s.Links.ToList()));
    }

    [Fact]
    public async Task Link_ThatWorked_IsNotShownAsFailed()
    {
        var code = Code(await _linker.StartAsync(_anna, "neverfin_test_bot"));
        _telegram.AfterReceiving = () =>
        {
            _telegram.FailingMethod = "getUpdates";
            _telegram.Error = (502, "Bad Gateway", null);
        };
        _telegram.Receive("/start " + code);
        await UntilAsync(() => _telegram.Refused > 0);
        Assert.Equal(LinkState.Linked, _linker.Current?.State);
        await Task.Delay(100);
        Assert.Equal(LinkState.Linked, _linker.Current?.State);
    }

    [Fact]
    public async Task Link_BotUsedByAnotherProgram_SaysSo()
    {
        _telegram.FailingMethod = "getUpdates";
        _telegram.Error = (409, "Conflict: terminated by other getUpdates request", null);
        await _linker.StartAsync(_anna, "neverfin_test_bot");
        await UntilAsync(() => _linker.Current?.State == LinkState.Failed);
        Assert.Equal(TelegramProblem.Busy, _linker.Current?.Problem);
    }

    [Theory]
    [InlineData(401, "Unauthorized", TelegramProblem.Token)]
    [InlineData(403, "Forbidden: bot was blocked by the user", TelegramProblem.Blocked)]
    [InlineData(400, "Bad Request: chat not found", TelegramProblem.Blocked)]
    [InlineData(429, "Too Many Requests: retry after 7", TelegramProblem.Wait)]
    [InlineData(502, "Bad Gateway", TelegramProblem.Unreachable)]
    public async Task Client_ExplainsErrors_WithoutTheToken(int code, string description, TelegramProblem problem)
    {
        _telegram.Error = (code, description, code == 429 ? 7 : null);
        var e = await Assert.ThrowsAsync<TelegramException>(() => _telegram.Client.SendAsync(_telegram.Bot, 42, "x", default));
        Assert.Equal((problem, code == 429 ? TimeSpan.FromSeconds(7) : null), (e.Problem, e.RetryAfter));
        Assert.DoesNotContain("not-a-real", e.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Client_ServerThatDoesNotExist_IsUnreachable_WithoutTheToken()
    {
        using var client = new TelegramClient();
        var e = await Assert.ThrowsAsync<TelegramException>(() => client.GetMeAsync(_telegram.Bot with { Server = "http://127.0.0.1:1" }, default));
        Assert.Equal(TelegramProblem.Unreachable, e.Problem);
        Assert.DoesNotContain("not-a-real", e.ToString(), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(FakeTelegram.Token, true)]
    [InlineData("123456789", false)]
    [InlineData("123456789:short", false)]
    [InlineData("123456789:TEST-ONLY_not-a-real-token_0123456789/../x", false)]
    public void LooksLikeToken(string text, bool expected) => Assert.Equal(expected, TelegramClient.LooksLikeToken(text));

    [Fact]
    public void Token_IsKeptApart_InAFileOnlyTheServerCanRead()
    {
        _store.Change(s => s.Add(new Happening(_clock.Now, "sent", "anna", "x")));
        Assert.DoesNotContain("not-a-real", File.ReadAllText(Path.Combine(_folder, "state.json")), StringComparison.Ordinal);
        var secrets = Path.Combine(_folder, "secrets.json");
        Assert.Contains("not-a-real", File.ReadAllText(secrets), StringComparison.Ordinal);
        if (!OperatingSystem.IsWindows())
        {
            Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(secrets));
        }
    }

    [Fact]
    public void BrokenFile_StartsFromEmptyAndKeepsIt()
    {
        File.WriteAllText(Path.Combine(_folder, "state.json"), "{ \"Links\": [");
        Assert.Empty(new Store(_folder, NullLogger.Instance).Read(s => s.Links.ToList()));
        Assert.True(File.Exists(Path.Combine(_folder, "state.json.broken")));
    }

    [Fact]
    public void Clear_LeavesNothing_NotEvenInDamagedFiles()
    {
        File.WriteAllText(Path.Combine(_folder, "secrets.json"), "{ \"Bot\": { \"Token\": \"" + FakeTelegram.Token);
        var store = new Store(_folder, NullLogger.Instance);
        Assert.Null(store.Bot);
        Assert.True(File.Exists(Path.Combine(_folder, "secrets.json.broken")));
        store.Change(s => s.Links.Add(new TelegramLink(_anna, 42, "x", null, _clock.Now)));
        store.Clear();
        Assert.Empty(Directory.GetFiles(_folder));
        Assert.Empty(store.Read(s => s.Links.ToList()));
    }

    /// <summary>A server chosen by the admin may repeat the address in its error, and the address contains the token.</summary>
    [Fact]
    public async Task Client_ServerThatRepeatsTheToken_DoesNotPutItInTheLog()
    {
        _telegram.Error = (400, "bad path /bot" + FakeTelegram.Token + "/x\n[ERR] a false line " + new string('x', 500), null);
        var e = await Assert.ThrowsAsync<TelegramException>(() => _telegram.Client.SendAsync(_telegram.Bot, 42, "x", default));
        Assert.DoesNotContain("not-a-real", e.ToString(), StringComparison.Ordinal);
        Assert.DoesNotContain('\n', e.Message);
        Assert.InRange(e.Message.Length, 1, 260);
        Assert.Equal("@neverfin_test_bot", _telegram.Bot.ToString());
    }

    [Theory]
    [InlineData("https://api.telegram.org", true)]
    [InlineData("https://bots.example.org/api", true)]
    [InlineData("http://127.0.0.1:8081", true)]
    [InlineData("http://172.16.0.5:8081", true)]
    [InlineData("http://telegram-bot-api:8081", true)]
    [InlineData("http://nas.local", true)]
    [InlineData("http://[fd00::1]:8081", true)]
    [InlineData("http://api.telegram.org", false)]
    [InlineData("http://8.8.8.8", false)]
    [InlineData("http://172.32.0.1", false)]
    [InlineData("ftp://nas.local", false)]
    [InlineData("api.telegram.org", false)]
    public void Server_TheTokenNeverTravelsInTheClear(string server, bool expected) => Assert.Equal(expected, TelegramBot.IsSafeServer(server));

    /// <summary>Titles and notes are written by the users of the sources: Telegram must not turn them into links.</summary>
    [Fact]
    public void Format_TextsOfOthers_DoNotBecomeLinks()
    {
        var html = TelegramFormat.Format(new Message("Dr.STONE", string.Empty, [new MessageSection("H", [new MessageLine("Chap 5.5, free at evil.example/read, https://evil.example, @evil")])], "F"));
        Assert.DoesNotContain("evil.example", html, StringComparison.Ordinal);
        Assert.DoesNotContain("://", html, StringComparison.Ordinal);
        Assert.DoesNotContain("@evil", html, StringComparison.Ordinal);
        Assert.Contains("Chap 5.5, free at evil.\u2060example/read", html, StringComparison.Ordinal);
    }

    [Fact]
    public void Format_EscapesAndNeverCutsATag()
    {
        var lines = Enumerable.Repeat(new MessageLine("<b>&", new Uri("https://example.org/?a=1&b=\"2"), " <i>"), 200).ToList();
        var html = TelegramFormat.Format(new Message("A <script>", string.Empty, [new MessageSection("H", lines)], "F"));
        Assert.InRange(html.Length, 3000, 4096);
        Assert.StartsWith("<b>A &lt;script&gt;</b>", html, StringComparison.Ordinal);
        Assert.Contains("<a href=\"https://example.org/?a=1&amp;b=%222\">&lt;b&gt;&amp;</a> &lt;i&gt;\n", html, StringComparison.Ordinal);
        Assert.Equal(html.Split("<a ").Length, html.Split("</a>").Length);
        Assert.EndsWith("<i>F</i>", html, StringComparison.Ordinal);
    }

    internal static async Task UntilAsync(Func<bool> condition)
    {
        for (var i = 0; i < 500; i++)
        {
            if (condition())
            {
                return;
            }

            await Task.Delay(10);
        }

        Assert.Fail("it never happened");
    }

    private static string Code(LinkAttempt attempt) => attempt.Url.Query["?start=".Length..];
}

/// <summary>A clock that moves only when a test says so.</summary>
internal sealed class TestClock : TimeProvider
{
    public DateTimeOffset Now { get; set; } = new(2026, 12, 24, 12, 0, 0, TimeSpan.Zero);

    public override DateTimeOffset GetUtcNow() => Now;
}

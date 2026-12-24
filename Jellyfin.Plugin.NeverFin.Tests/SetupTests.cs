using Jellyfin.Plugin.NeverFin.Api;
using Jellyfin.Plugin.NeverFin.Delivery;
using Jellyfin.Plugin.NeverFin.Library;
using Jellyfin.Plugin.NeverFin.Localization;
using Jellyfin.Plugin.NeverFin.Messages;
using Jellyfin.Plugin.NeverFin.Sources;
using Jellyfin.Plugin.NeverFin.Storage;
using Jellyfin.Plugin.NeverFin.Story;
using Jellyfin.Plugin.NeverFin.Telegram;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Jellyfin.Plugin.NeverFin.Tests;

/// <summary>The endpoints that change the bot and the linked people. Their permissions are checked on a real server.</summary>
public sealed class SetupTests : IAsyncLifetime
{
    private const string OtherToken = "987654321:TEST-ONLY_another-token_not-a-real-one_01";

    private readonly string _folder = Directory.CreateTempSubdirectory("neverfin").FullName;
    private readonly FakeTelegram _mine = new();
    private readonly FakeTelegram _other = new();
    private readonly TestClock _clock = new();
    private readonly Guid _anna = Guid.NewGuid();
    private readonly Store _store;
    private readonly TelegramLinker _linker;
    private readonly Courier _courier;
    private readonly SetupController _setup;

    public SetupTests()
    {
        var library = new OnlyAnna(_anna);
        _store = new Store(_folder, NullLogger.Instance);
        _store.SetBot(_mine.Bot);
        var localizer = new Localizer();
        var fake = new FakeSources();
        var sources = new SourceClient(fake, Path.Combine(_folder, "cache"), _clock, NullLogger.Instance);
        _linker = new TelegramLinker(_mine.Client, _store, localizer, _clock, NullLogger<TelegramLinker>.Instance);
        _courier = new Courier(_store, library, sources, new StoryResolver(fake.Create()), new MessageWriter(localizer), _mine.Client, localizer, () => "auto", _clock, NullLogger<Courier>.Instance);
        _setup = new SetupController(_store, _mine.Client, _linker, _courier, localizer, sources, library, null!);
    }

    public Task InitializeAsync() => Task.CompletedTask;

    public async Task DisposeAsync()
    {
        await _linker.CancelAsync();
        _courier.Dispose();
        await _mine.DisposeAsync();
        await _other.DisposeAsync();
    }

    /// <summary>The saved token must never reach a server it was not saved with.</summary>
    [Fact]
    public async Task NewServer_ThatFails_NeverSeesTheOldToken()
    {
        var answer = await _setup.SaveToken(new TokenDto { Token = OtherToken, Server = _other.Bot.Server }, default);
        Assert.Equal("token", answer.Value?.Problem);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => _setup.SaveToken(new TokenDto { Token = OtherToken, Server = _other.Bot.Server }, new CancellationToken(true)));

        Assert.Equal(_mine.Bot, _store.Bot);
        await _mine.Client.SendAsync(_store.Bot!, 42, "x", default);
        Assert.Single(_mine.Sent);
        Assert.All(_other.Tokens, t => Assert.Equal(OtherToken, t));
    }

    [Fact]
    public async Task SameBotOnAnotherServer_KeepsThePeople()
    {
        Link();
        Assert.Null((await _setup.SaveToken(new TokenDto { Token = " " + FakeTelegram.Token + "\n", Server = _other.Bot.Server }, default)).Value?.Problem);
        Assert.Equal(_other.Bot, _store.Bot);
        Assert.Single(_store.Read(s => s.Links.ToList()));
    }

    [Theory]
    [InlineData("123", null, "shape")]
    [InlineData(OtherToken, "http://api.telegram.org", "server")]
    [InlineData(OtherToken, "nonsense", "server")]
    public async Task BadInput_IsExplained(string token, string? server, string problem)
        => Assert.Equal(problem, (await _setup.SaveToken(new TokenDto { Token = token, Server = server }, default)).Value?.Problem);

    [Fact]
    public void Token_IsNotWritten_WhenTheRequestIsLogged()
        => Assert.DoesNotContain(OtherToken, new TokenDto { Token = OtherToken }.ToString(), StringComparison.Ordinal);

    [Fact]
    public async Task Unlink_ForgetsThePerson_AndAnOpenCode()
    {
        Link();
        _store.Change(s =>
        {
            s.Notified[$"{_anna:N}:1:telegram"] = _clock.Now;
            s.Notified[$"{Guid.Empty:N}:1:telegram"] = _clock.Now;
            s.Add(new Happening(_clock.Now, "sent", "anna", "x"));
            s.Add(new Happening(_clock.Now, "sent", "bruno", "x"));
        });
        var code = (await _linker.StartAsync(_anna, "neverfin_test_bot")).Url.Query["?start=".Length..];
        await _setup.Unlink(new PersonRequest(_anna));
        Assert.Null(_linker.Current);
        Assert.Equal((0, 1, "bruno"), _store.Read(s => (s.Links.Count, s.Notified.Count, Assert.Single(s.Activity).User)));

        // The old code is worth nothing, even while another one is open.
        await _linker.StartAsync(Guid.NewGuid(), "neverfin_test_bot");
        _mine.Receive("/start " + code);
        await TelegramTests.UntilAsync(() => !_mine.Sent.IsEmpty);
        Assert.Empty(_store.Read(s => s.Links.ToList()));
    }

    private void Link() => _store.Change(s => s.Links.Add(new TelegramLink(_anna, 42, "x", "it", _clock.Now)));

    private sealed class OnlyAnna(Guid anna) : ILibrary
    {
        public string Language => "en-US";

        public LibraryMedia? Read(Guid itemId) => null;

        public LibraryUser? GetUser(Guid userId) => userId == anna ? new LibraryUser("anna", false) : null;

        public Presence Find(Guid userId, AnimeIds ids, int? episodes) => Presence.Absent;

        public Task<bool> ShowAsync(Guid userId, string sessionId, string title, string text, CancellationToken cancellationToken) => Task.FromResult(false);
    }
}

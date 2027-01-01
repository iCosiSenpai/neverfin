using System.Security.Claims;
using Jellyfin.Plugin.NeverFin.Api;
using Jellyfin.Plugin.NeverFin.Channels;
using Jellyfin.Plugin.NeverFin.Delivery;
using Jellyfin.Plugin.NeverFin.Following;
using Jellyfin.Plugin.NeverFin.Library;
using Jellyfin.Plugin.NeverFin.Localization;
using Jellyfin.Plugin.NeverFin.Messages;
using Jellyfin.Plugin.NeverFin.Sources;
using Jellyfin.Plugin.NeverFin.Storage;
using Jellyfin.Plugin.NeverFin.Story;
using Jellyfin.Plugin.NeverFin.Telegram;
using Jellyfin.Plugin.NeverFin.Web;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Abstractions;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Jellyfin.Plugin.NeverFin.Tests;

/// <summary>The endpoints that change channels and people. Their permissions are checked on a real server.</summary>
public sealed class SetupTests : IAsyncLifetime
{
    private const string OtherToken = "987654321:TEST-ONLY_another-token_not-a-real-one_01";

    private readonly string _folder = Directory.CreateTempSubdirectory("neverfin").FullName;
    private readonly FakeTelegram _mine = new();
    private readonly FakeTelegram _other = new();
    private readonly FakeWeb _web = new();
    private readonly FakeMail _mail = new();
    private readonly TestClock _clock = new();
    private readonly Guid _anna = Guid.NewGuid();
    private readonly Guid _bruno = Guid.NewGuid();
    private readonly Guid _carla = Guid.NewGuid();
    private readonly Store _store;
    private readonly TelegramLinker _linker;
    private readonly Courier _courier;
    private readonly WebScreens _screens = new();
    private readonly SetupController _setup;
    private readonly PersonServices _services;

    public SetupTests()
    {
        var library = new FakeLibrary { People = { [_anna] = false, [_bruno] = false } };
        _store = new Store(_folder, NullLogger.Instance);
        _store.SetSettings("telegram", _mine.Settings);
        var localizer = new Localizer();
        var fake = new FakeSources();
        var sources = new SourceClient(fake, Path.Combine(_folder, "cache"), _clock, NullLogger.Instance);
        var channels = new ChannelList([new TelegramChannel(_mine.Client), new NtfyChannel(_web.Http), new DiscordChannel(_web.Http), new EmailChannel(), new MatrixChannel(_web.Http), new AppriseChannel(_web.Http), new WebhookChannel(_web.Http, library)]);
        _linker = new TelegramLinker(_mine.Client, _store, localizer, _clock, NullLogger<TelegramLinker>.Instance);
        var connector = new Connector(_store, channels, _linker, library, localizer, () => "auto", _clock, NullLogger<Connector>.Instance);
        _courier = new Courier(_store, library, sources, new StoryResolver(fake.Create(), TimeProvider.System, NullLogger<StoryResolver>.Instance), new MessageWriter(localizer), Ai.None(_store), channels, _screens, localizer, () => "auto", _clock, NullLogger<Courier>.Instance);
        _setup = new SetupController(_store, channels, connector, _courier, sources, new Recognition(fake.Create(), _clock, NullLogger<Recognition>.Instance), null!, NullLogger<SetupController>.Instance);
        var (anime, resolver) = (fake.Create(), new StoryResolver(fake.Create(), TimeProvider.System, NullLogger<StoryResolver>.Instance));
        _services = new PersonServices(_store, channels, connector, library, localizer, _courier, anime, new Shelf(_store, library, anime, resolver, new Recognition(anime, _clock, NullLogger<Recognition>.Instance), _clock), new Showcase(new MessageWriter(localizer), localizer), new Crowd(_clock));
    }

    public Task InitializeAsync() => Task.CompletedTask;

    public async Task DisposeAsync()
    {
        await _linker.CancelAsync();
        _courier.Dispose();
        _mail.Dispose();
        await _mine.DisposeAsync();
        await _other.DisposeAsync();
    }

    /// <summary>The saved token must never reach a server it was not saved with.</summary>
    [Fact]
    public async Task NewServer_NeverSeesTheOldToken()
    {
        Assert.Equal("token", await SaveAsync("telegram", ("token", OtherToken), ("server", _other.Bot.Server)));
        Assert.Equal("again", await SaveAsync("telegram", ("token", string.Empty), ("server", _other.Bot.Server)));

        Assert.Equal(_mine.Bot, TelegramChannel.Bot(_store.Settings("telegram")));
        Assert.All(_other.Tokens, t => Assert.Equal(OtherToken, t));
    }

    [Fact]
    public async Task EmptyToken_KeepsTheSavedOne_OnTheSameServer()
    {
        Assert.Null(await SaveAsync("telegram", ("token", string.Empty), ("server", _mine.Bot.Server)));
        Assert.Equal(_mine.Bot, TelegramChannel.Bot(_store.Settings("telegram")));
    }

    [Fact]
    public async Task SameBotOnAnotherServer_KeepsThePeople()
    {
        Connect("telegram", "42");
        Assert.Null(await SaveAsync("telegram", ("token", " " + FakeTelegram.Token + "\n"), ("server", _other.Bot.Server)));
        Assert.Equal(_other.Bot, TelegramChannel.Bot(_store.Settings("telegram")));
        Assert.Single(_store.Read(s => s.Connections.ToList()));
    }

    /// <summary>The topics people follow are on the old server: writing to the new one would reach nobody.</summary>
    [Fact]
    public async Task AnotherNtfyServer_AsksEverybodyToConnectAgain()
    {
        Assert.Null(await SaveAsync("ntfy", ("server", "https://ntfy.example")));
        Connect("ntfy", "neverfin-x");
        Assert.Null(await SaveAsync("ntfy", ("server", "https://ntfy.example"), ("token", "tk_x")));
        Assert.Single(_store.Read(s => s.Connections.ToList()));
        Assert.Null(await SaveAsync("ntfy", ("server", string.Empty), ("token", "tk_x"))); // empty: the public one
        Assert.Equal("https://ntfy.sh", _store.Settings("ntfy")!["server"]);
        Assert.Empty(_store.Read(s => s.Connections.ToList()));
    }

    [Theory]
    [InlineData("telegram", "123", null, "shape")]
    [InlineData("telegram", "", null, "empty")]
    [InlineData("telegram", OtherToken, "http://api.telegram.org", "server")]
    [InlineData("telegram", OtherToken, "nonsense", "server")]
    [InlineData("ntfy", "", "http://ntfy.sh", "server")]
    [InlineData("ntfy", "", "https://me:pass@ntfy.sh", "server")]
    [InlineData("email", "", "smtp.example.org", "empty")]
    public async Task BadInput_IsExplained(string channel, string token, string? server, string problem)
    {
        _store.SetSettings("telegram", null);
        Assert.Equal(problem, await SaveAsync(channel, ("token", token), ("server", server ?? string.Empty)));
    }

    [Fact]
    public void Secrets_AreNotWritten_WhenARequestIsLogged()
    {
        Assert.DoesNotContain(OtherToken, new FieldsDto { Values = { ["token"] = OtherToken } }.ToString(), StringComparison.Ordinal);
        Assert.DoesNotContain(OtherToken, new ValueDto { Value = OtherToken }.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Forget_ForgetsThePerson_AndAnOpenCode()
    {
        Connect("telegram", "42");
        _store.Change(s =>
        {
            s.People[_anna] = new Preferences("it");
            s.Notified[$"{_anna:N}:1:telegram"] = _clock.Now;
            s.Notified[$"{_bruno:N}:1:telegram"] = _clock.Now;
            s.Add(new Happening(_clock.Now, "sent", "someone", "x", UserId: _anna));
            s.Add(new Happening(_clock.Now, "sent", "bruno", "x", UserId: _bruno));
        });
        var code = _linker.Start(_anna, "neverfin_test_bot").Url.Query["?start=".Length..];
        await As(_anna).Forget();
        Assert.Null(_linker.Find(_anna));
        Assert.Equal((0, 0, 1, "bruno"), _store.Read(s => (s.Connections.Count, s.People.Count, s.Notified.Count, Assert.Single(s.Activity).User)));

        // The old code is worth nothing, even while another one is open.
        _linker.Start(_bruno, "neverfin_test_bot");
        _mine.Receive("/start " + code);
        await TelegramTests.UntilAsync(() => !_mine.Sent.IsEmpty);
        Assert.Empty(_store.Read(s => s.Connections.ToList()));
    }

    [Fact]
    public async Task Email_ConnectsOnlyWithTheCode()
    {
        _store.SetSettings("email", _mail.Settings);
        var me = As(_anna);
        Assert.Equal("Code", (await me.Connect("email", new ValueDto { Value = "anna@example.org" }, default)).Value?.State);
        Assert.Empty(_store.Read(s => s.Connections.ToList()));
        var code = Code(_mail.Mails.Last());
        Assert.Equal(("Expired", "expired"), await CheckAsync(As(_bruno), code)); // the code of someone else
        Assert.Equal(("Code", "code"), await CheckAsync(me, code == "000000" ? "000001" : "000000"));
        Assert.Equal(("Connected", null), await CheckAsync(me, $" {code[..3]} {code[3..]} "));
        var connection = Assert.Single(_store.Read(s => s.Connections.ToList()));
        Assert.Equal((_anna, "anna@example.org", true), (connection.UserId, connection.Address, connection.Confirmed));
        Assert.Equal(("Expired", "expired"), await CheckAsync(me, code)); // it works once
    }

    [Fact]
    public async Task Email_CodeCannotBeGuessed_NorUsedToFloodSomeone()
    {
        _store.SetSettings("email", _mail.Settings);
        var me = As(_anna);
        await me.Connect("email", new ValueDto { Value = "anna@example.org" }, default);
        var code = Code(_mail.Mails.Last());
        var wrong = code == "000000" ? "000001" : "000000";
        for (var i = 0; i < 5; i++)
        {
            await CheckAsync(me, wrong);
        }

        Assert.Equal(("Expired", "expired"), await CheckAsync(me, code));

        await me.Connect("email", new ValueDto { Value = "anna@example.org" }, default);
        code = Code(_mail.Mails.Last());
        _clock.Now += Connector.CodeLife;
        Assert.Equal(("Expired", "expired"), await CheckAsync(me, code));

        for (var i = 0; i < 5; i++)
        {
            await me.Connect("email", new ValueDto { Value = "anna@example.org" }, default);
        }

        Assert.Equal("often", (await me.Connect("email", new ValueDto { Value = "anna@example.org" }, default)).Value?.Problem);
        Assert.Equal(5, _mail.Mails.Count);
    }

    /// <summary>What is written is remembered to count the attempts: whole books would fill the memory.</summary>
    [Fact]
    public async Task VeryLongAddress_IsRefusedAtOnce_AndNotCounted()
    {
        _store.SetSettings("email", _mail.Settings);
        var me = As(_anna);
        for (var i = 0; i < 6; i++)
        {
            Assert.Equal("shape", (await me.Connect("email", new ValueDto { Value = new string('a', 2001) + i }, default)).Value?.Problem);
        }

        Assert.Equal("Code", (await me.Connect("email", new ValueDto { Value = "anna@example.org" }, default)).Value?.State);
    }

    [Fact]
    public async Task Ntfy_ConnectsAtOnce_AndIsTested()
    {
        _store.SetSettings("ntfy", new ChannelSettings { Name = "ntfy.example", Values = { ["server"] = "https://ntfy.example" } });
        var me = As(_anna);
        Assert.Equal("Connected", (await me.Connect("ntfy", new ValueDto(), default)).Value?.State);
        var channel = me.GetPage().Value!.Channels.Single(c => c.Id == "ntfy");
        Assert.Equal((false, "https://ntfy.example"), (channel.Connection!.Confirmed, channel.Subscription!.Server));
        Assert.Null((await me.Test("ntfy", default)).Value?.Problem);
        Assert.Equal(channel.Subscription.Topic, Assert.Single(_web.Requests).Body.GetProperty("topic").GetString());
        me.Arrived("ntfy");
        Assert.True(me.GetPage().Value!.Channels.Single(c => c.Id == "ntfy").Connection!.Confirmed);
        await me.Disconnect("ntfy");
        Assert.Equal("nochannel", (await me.Test("ntfy", default)).Value?.Problem);
    }

    /// <summary>Services block the server, not the person: nobody may use it all up for the others.</summary>
    [Fact]
    public async Task ButtonsPressedTooOften_StopLeavingTheServer()
    {
        _store.SetSettings("ntfy", new ChannelSettings { Values = { ["server"] = "https://ntfy.example" } });
        _store.SetSettings("discord", new ChannelSettings());
        var me = As(_anna);
        await me.Connect("ntfy", new ValueDto(), default);
        for (var i = 0; i < 10; i++)
        {
            Assert.Null((await me.Test("ntfy", default)).Value?.Problem);
        }

        Assert.Equal("often", (await me.Test("ntfy", default)).Value?.Problem);
        Assert.Equal(10, _web.Requests.Count);

        _web.Requests.Clear();
        _web.Answer = () => FakeWeb.Text(System.Net.HttpStatusCode.Unauthorized, "{}");
        var problems = new List<string?>();
        for (var i = 0; i < 12; i++)
        {
            problems.Add((await me.Connect("discord", new ValueDto { Value = $"https://discord.com/api/webhooks/123456789012345678/TEST-ONLY_not-a-real-one_{i:D2}" }, default)).Value?.Problem);
        }

        Assert.Equal(("token", "often", "often"), (problems[9], problems[10], problems[11]));
        Assert.Equal(10, _web.Requests.Count);
        _web.Answer = () => FakeWeb.Text(System.Net.HttpStatusCode.OK, "{\"id\":\"abc\"}");
        Assert.Equal("Connected", (await As(_bruno).Connect("ntfy", new ValueDto(), default)).Value?.State);
        _clock.Now += TimeSpan.FromHours(1);
        Assert.Null((await me.Test("ntfy", default)).Value?.Problem);
    }

    /// <summary>From one's own server to one without a login: an empty optional key means none, never the old one.</summary>
    [Fact]
    public async Task NewServer_WithoutTheOptionalKey_IsSaved()
    {
        Assert.Null(await SaveAsync("ntfy", ("server", "https://mine.example"), ("token", "tk_TEST-ONLY")));
        Assert.Null(await SaveAsync("ntfy", ("server", "https://mine.example"), ("token", string.Empty)));
        Assert.Null(await SaveAsync("ntfy", ("server", "https://other.example"), ("token", string.Empty)));
        Assert.Equal(["Bearer tk_TEST-ONLY", "Bearer tk_TEST-ONLY", null], _web.Requests.Select(r => r.Authorization));
        Assert.Equal(string.Empty, _store.Settings("ntfy")!["token"]);
    }

    [Fact]
    public async Task SameServer_WithOneMoreSlash_KeepsThePeople()
    {
        Assert.Null(await SaveAsync("ntfy", ("server", "https://ntfy.example")));
        await As(_anna).Connect("ntfy", new ValueDto(), default);
        Assert.Null(await SaveAsync("ntfy", ("server", "https://ntfy.example/")));
        Assert.Single(_store.Read(s => s.Connections.ToList()));
        Assert.Equal("https://ntfy.example", _store.Settings("ntfy")!["server"]);
        Assert.Null(await SaveAsync("ntfy", ("server", "https://other.example")));
        Assert.Empty(_store.Read(s => s.Connections.ToList()));
    }

    /// <summary>The address of a webhook is a secret too: it never comes out, and what is written next to it can change without writing it again.</summary>
    [Fact]
    public async Task Webhook_KeepsItsSecrets_WhileTheBodyChanges()
    {
        const string Url = "https://home.example/api/webhook/TEST-ONLY-secret/";
        Assert.Null(await SaveAsync("webhook", ("url", Url), ("headers", "Authorization: Bearer TEST-ONLY-key"), ("body", "{}")));
        Assert.Null(await SaveAsync("webhook", ("url", string.Empty), ("body", """{"message": "{text}"}""")));
        Assert.Equal((Url, "Bearer TEST-ONLY-key"), (_web.Requests.Last().Address, _web.Requests.Last().Authorization));
        Assert.Equal("again", await SaveAsync("webhook", ("url", "https://other.example/x")));
        Assert.Null(await SaveAsync("webhook", ("url", "https://other.example/x"), ("headers", "-")));
        Assert.Equal(("https://other.example/x", null), (_web.Requests.Last().Address, _web.Requests.Last().Authorization));

        var shown = new WebhookChannel(_web.Http, new FakeLibrary()).Fields.Select(f => FieldDto.From(f, _store.Settings("webhook"))).ToDictionary(f => f.Name);
        Assert.DoesNotContain("other.example", System.Text.Json.JsonSerializer.Serialize(shown), StringComparison.Ordinal);
        Assert.Equal((true, WebhookChannel.DefaultBody), (shown["url"].IsSaved, shown["body"].Value));
        Assert.Null(await SaveAsync("webhook", ("url", string.Empty), ("body", string.Empty))); // emptied on purpose
        Assert.Equal(string.Empty, _store.Settings("webhook")!["body"]);
        await As(_anna).Connect("webhook", new ValueDto(), default);
        Assert.DoesNotContain("other.example", System.Text.Json.JsonSerializer.Serialize(As(_anna).GetPage().Value), StringComparison.Ordinal);
    }

    /// <summary>The addresses contain the keys of the people: they stay with the server they were given to.</summary>
    [Fact]
    public async Task Apprise_AnotherServer_NeverSeesTheKeys()
    {
        _web.Answer = () => FakeWeb.Text(System.Net.HttpStatusCode.OK, """{"status":{"details":["OK"]}}""");
        Assert.Null(await SaveAsync("apprise", ("server", "http://apprise:8000")));
        Connect("apprise", "tgram://TEST-ONLY/42");
        Assert.Null(await SaveAsync("apprise", ("server", "https://other.example")));
        Assert.Empty(_store.Read(s => s.Connections.ToList()));
    }

    /// <summary>The admin changes the server while a person is connecting to the old one.</summary>
    [Fact]
    public async Task ChannelChangedMeanwhile_DoesNotKeepTheAddress()
    {
        _store.SetSettings("ntfy", new ChannelSettings { Values = { ["server"] = "https://ntfy.example" } });
        _store.SetSettings("discord", new ChannelSettings { Name = "Discord" });
        _web.Route = _ =>
        {
            _store.SetSettings("discord", new ChannelSettings { Name = "Discord" });
            return null;
        };
        var answer = await As(_anna).Connect("discord", new ValueDto { Value = "https://discord.com/api/webhooks/123456789012345678/TEST-ONLY_not-a-real-one_00" }, default);
        Assert.Equal("changed", answer.Value?.Problem);
        Assert.Empty(_store.Read(s => s.Connections.ToList()));
    }

    /// <summary>An invitation somebody did not ask for is taken back, and nobody receives many.</summary>
    [Fact]
    public async Task Matrix_InvitationsAreFew_AndDoNotStay()
    {
        _store.SetSettings("matrix", new ChannelSettings { Name = "@neverfin:example.org", Values = { ["server"] = "https://matrix.example", ["password"] = "token:TEST-ONLY_token_0123456789" } });
        _web.Answer = () => FakeWeb.Text(System.Net.HttpStatusCode.OK, """{"room_id":"!room:example.org","membership":"invite"}""");
        var anna = new ValueDto { Value = "@anna:example.org" };
        for (var i = 0; i < 3; i++)
        {
            Assert.Equal("Code", (await As(_anna).Connect("matrix", anna, default)).Value?.State);
        }

        int Count(string what) => _web.Requests.Count(r => r.Address.EndsWith(what, StringComparison.Ordinal));
        Assert.Equal((3, 2), (Count("/createRoom"), Count("/leave"))); // each new code closes the room of the one before
        await As(_anna).Disconnect("matrix");
        Assert.Equal(3, Count("/leave"));

        await As(_bruno).Connect("matrix", anna, default);
        await As(_bruno).Connect("matrix", new ValueDto { Value = " @Anna:example.org " }, default);
        Assert.Equal("often", (await As(_bruno).Connect("matrix", anna, default)).Value?.Problem);
        Assert.Equal(5, Count("/createRoom"));
    }

    [Theory]
    [InlineData("http://home.example/x", "", "", "server")]
    [InlineData("https://{user}.example/x", "", "", "server")]
    [InlineData("", "", "", "empty")]
    [InlineData("https://home.example/x", "", "{\"text\": {text}}", "shape")]
    [InlineData("https://home.example/x", "no colon", "", "shape")]
    [InlineData("https://home.example/x", "X-Key: caffè", "", "shape")]
    [InlineData("https://home.example/x", "Content-Type: text/plain", "{text}", null)]
    public async Task Webhook_BadInput_IsExplained(string url, string headers, string body, string? problem)
        => Assert.Equal(problem, await SaveAsync("webhook", ("url", url), ("headers", headers), ("body", body)));

    /// <summary>R-073: the address for Apprise can name any host, so a person can neither write it nor see that it exists.</summary>
    [Fact]
    public async Task Apprise_IsConnectedOnlyByAnAdministrator()
    {
        _store.SetSettings("apprise", new ChannelSettings { Values = { ["server"] = "http://apprise:8000" } });
        var given = new ValueDto { Value = "gotify://nas.local/TEST-ONLY-token" };
        Assert.IsType<NotFoundResult>((await As(_anna).Connect("apprise", given, default)).Result);
        Assert.DoesNotContain(As(_anna).GetPage().Value!.Channels, c => c.Id == "apprise");

        Assert.Equal("Connected", (await AsAdminFor(_anna).Connect("apprise", given, default)).Value?.State);
        var mine = As(_anna).GetPage().Value!.Channels.Single(c => c.Id == "apprise");
        Assert.Equal("gotify", mine.Connection!.Name);
        Assert.Null((await As(_anna).Test("apprise", default)).Value?.Problem);
        await As(_anna).Disconnect("apprise");
        Assert.DoesNotContain(As(_anna).GetPage().Value!.Channels, c => c.Id == "apprise");
    }

    /// <summary>R-042: the admin keeps a channel to themselves; who was there already stays.</summary>
    [Fact]
    public async Task ReservedChannel_IsConnectedOnlyByAnAdministrator()
    {
        _store.SetSettings("ntfy", new ChannelSettings { Name = "ntfy.example", Values = { ["server"] = "https://ntfy.example" } });
        await As(_anna).Connect("ntfy", new ValueDto(), default);
        Assert.IsType<NoContentResult>(await _setup.ReserveChannel("ntfy", new ReserveDto(true)));
        Assert.IsType<NotFoundResult>(await _setup.ReserveChannel("pigeon", new ReserveDto(true)));
        Assert.IsType<NotFoundResult>((await As(_bruno).Connect("ntfy", new ValueDto(), default)).Result);
        Assert.DoesNotContain(As(_bruno).GetPage().Value!.Channels, c => c.Id == "ntfy");
        Assert.NotNull(As(_anna).GetPage().Value!.Channels.Single(c => c.Id == "ntfy").Connection);
        Assert.Equal("Connected", (await AsAdminFor(_bruno).Connect("ntfy", new ValueDto(), default)).Value?.State);
        await _setup.ReserveChannel("ntfy", new ReserveDto(false));
        await As(_bruno).Disconnect("ntfy");
        Assert.Contains(As(_bruno).GetPage().Value!.Channels, c => c.Id == "ntfy");
    }

    /// <summary>On Windows the only choice was UTC, because nothing there is called "Europe/Rome".</summary>
    [Fact]
    public void Zones_OfWindows_HaveTheirUsualNames()
    {
        var zones = Zones.FromWindows(["W. Europe Standard Time", "Tokyo Standard Time", "UTC"]).ToList();
        Assert.Contains("Europe/Rome", zones);
        Assert.Contains("Europe/Berlin", zones);
        Assert.Contains("Asia/Tokyo", zones);
        Assert.Contains("UTC", zones);
    }

    /// <summary>R-032: what a person can put right is explained, not only refused. Chrome says "Asia/Calcutta", Jellyfin's container does not know it.</summary>
    [Fact]
    public void Choices_ThatCannotWork_AreExplained()
    {
        string? Save(Choices choices)
        {
            var mine = As(_anna).SaveChoices(new ChoicesDto(choices)).Value!.Problem;
            Assert.Equal(mine, _setup.SaveDefaults(choices).Value!.Problem);
            return mine;
        }

        Assert.Equal("zone", Save(new Choices { Zone = "Etc/Unknown" }));
        Assert.Equal("hours", Save(new Choices { QuietFrom = 8, QuietTo = 8 }));
        Assert.False(As(_anna).GetPage().Value!.IsChosen);
        var zones = As(_anna).GetPage().Value!.Zones;
        Assert.Contains("Europe/Rome", zones);
        Assert.All(zones, z => Assert.Null(new Choices { Zone = z }.FindProblem()));
        Assert.Null(Save(new Choices { Zone = "Europe/Rome", QuietFrom = 22, QuietTo = 8 }));
    }

    /// <summary>The seasons of one story are one line, under the title that is followed: a mark is about all of them.</summary>
    [Fact]
    public void Series_OneLineForAStory()
    {
        _store.Change(s => s.Series.AddRange([
            new Series(_anna, 151807, "Solo Leveling", 1, _clock.Now.AddDays(-3), [], [176496], []),
            new Series(_anna, 176496, "Solo Leveling", 2, _clock.Now.AddDays(-2), [], [151807], []) { IsFollowed = true },
            new Series(_anna, 184694, "ReAwakening", null, _clock.Now.AddDays(-1), [], [151807], []),
            new Series(_anna, 143270, "Lycoris Recoil", 1, _clock.Now, [], [], []),
            new Series(_bruno, 16498, "Attack on Titan", 1, _clock.Now, [], [], [])]));
        var mine = As(_anna).GetPage().Value!.Series;
        Assert.Equal(["Solo Leveling", "Lycoris Recoil"], mine.Select(s => s.Title));
        Assert.Equal((176496, "nowhere"), (mine[0].Anime, mine[0].Silence));
        Assert.Equal([1, 2], mine[0].Seasons);
        Assert.Equal(["ReAwakening"], mine[0].Others);
        Assert.Equal([151807, 176496, 184694], mine[0].Ids.Order());
        Assert.Equal([Series.Follow], mine[0].Marks);
    }

    /// <summary>Whoever is under parental control cannot look for what they may not see, nor follow it by its number.</summary>
    [Fact]
    public async Task Search_IsNotForThoseUnderParentalControl()
    {
        Assert.True(As(_anna).GetPage().Value!.MaySearch);
        var found = (await As(_anna).Search(" solo leveling ", "it", default)).Value!;
        Assert.Contains(found.Anime, a => a is { Id: 151807, Title: "Solo Leveling", Kind: "serie", Year: 2024 });
        Assert.Empty((await As(_anna).Search("s", "it", default)).Value!.Anime);
        Assert.Empty((await As(_anna).Search(new string('s', 101), "it", default)).Value!.Anime);
        Assert.Equal(151807, Assert.Single((await As(_anna).Add(151807, default)).Value!.Series).Anime);

        ((FakeLibrary)_services.Library).People[_bruno] = true;
        Assert.False(As(_bruno).GetPage().Value!.MaySearch);
        Assert.IsType<NotFoundResult>((await As(_bruno).Search("solo", "it", default)).Result);
        Assert.IsType<NotFoundResult>((await As(_bruno).Add(151807, default)).Result);
        Assert.Empty(_store.Read(s => s.Series.Where(x => x.UserId == _bruno).ToList()));
    }

    [Fact]
    public async Task Next_IsOnlyAboutTheirOwnSeries()
    {
        await As(_anna).Add(151807, default);
        var next = (await As(_anna).GetNext(151807, "it", default)).Value!;
        Assert.Equal((null, "Dopo Solo Leveling"), (next.Problem, next.Message?.Title));
        Assert.IsType<NotFoundResult>((await As(_bruno).GetNext(151807, "it", default)).Result);
    }

    /// <summary>The limits can come after a series was finished, or added: its title and its picture are not shown any more.</summary>
    [Fact]
    public void Series_HiddenLater_AreNotListed()
    {
        var (library, item) = ((FakeLibrary)_services.Library, Guid.NewGuid());
        library.Items[item] = new FinishedItem(2, 13, 389597, null, null, null);
        _store.Change(s => s.Series.AddRange([
            new Series(_anna, 176496, "Solo Leveling", 2, _clock.Now, [], [], []) { IsFollowed = true, ItemId = item },
            new Series(_anna, 127230, "Chainsaw Man", null, _clock.Now, [], [], []) { IsFollowed = true, IsAdded = true }]));
        Assert.Equal([item, null], As(_anna).GetPage().Value!.Series.OrderBy(s => s.Title.Length).ThenByDescending(s => s.Title).Reverse().Select(s => s.Picture));
        library.Secret.Add(item);
        Assert.Equal(["Chainsaw Man"], As(_anna).GetPage().Value!.Series.Select(s => s.Title));
        library.People[_anna] = true;
        Assert.Empty(As(_anna).GetPage().Value!.Series);
    }

    /// <summary>What happened has the titles too. And a season that was removed and added again has another ID: it is still hidden.</summary>
    [Fact]
    public void Activity_AndSeriesAddedAgain_AreHiddenToo()
    {
        var (library, gone, again) = ((FakeLibrary)_services.Library, Guid.NewGuid(), Guid.NewGuid());
        library.Items[gone] = library.Items[again] = new FinishedItem(2, 13, 389597, null, null, null);
        library.Found = [new LibraryEntry(again, "Solo Leveling", 2, 2025)];
        library.People[_anna] = true;
        _store.Change(s =>
        {
            s.Series.Add(new Series(_anna, 176496, "Solo Leveling", 2, _clock.Now, [], [], []) { IsFollowed = true, ItemId = gone });
            foreach (var title in new[] { "Solo Leveling", "Solo Leveling S2", "Chainsaw Man S1" })
            {
                s.Add(new Happening(_clock.Now, "sent", "anna", title, null, _anna, "telegram"));
            }
        });
        Assert.Equal((1, 3), (As(_anna).GetPage().Value!.Series.Count, As(_anna).GetPage().Value!.Activity.Count));
        library.Secret.UnionWith([gone, again]);
        Assert.Empty(As(_anna).GetPage().Value!.Series);
        Assert.Equal(["Chainsaw Man S1"], As(_anna).GetPage().Value!.Activity.Select(a => a.Title));
        library.Items.Remove(gone);
        Assert.Empty(As(_anna).GetPage().Value!.Series);
        Assert.Equal(["Chainsaw Man S1"], As(_anna).GetPage().Value!.Activity.Select(a => a.Title));

        // What was not finished is not among their series: what happened says what it is about.
        _store.Change(s => s.Add(new Happening(_clock.Now, "sent", "anna", "Solo Leveling S3", null, _anna, "telegram") { About = again }));
        Assert.Equal(["Chainsaw Man S1"], As(_anna).GetPage().Value!.Activity.Select(a => a.Title));
    }

    /// <summary>A script with new titles all day long would keep the messages of the others waiting.</summary>
    [Fact]
    public async Task TooManyQuestionsInAnHour_WaitForTheNext()
    {
        Assert.Equal(Crowd.MaxPerHour, Enumerable.Range(0, Crowd.MaxPerHour + 5).Count(_ => _services.Crowd.MayAsk(_anna)));
        Assert.Equal("often", (await As(_anna).Search("solo", "en", default)).Value!.Problem);
        Assert.Equal("often", (await As(_anna).Add(151807, default)).Value!.Problem);
        Assert.True(_services.Crowd.MayAsk(_bruno));
        _clock.Now += TimeSpan.FromHours(1);
        Assert.Null((await As(_anna).Search("solo", "en", default)).Value!.Problem);
    }

    /// <summary>One person cannot fill the line that everybody waits in.</summary>
    [Fact]
    public async Task TooManyQuestionsAtOnce_WaitForTheirTurn()
    {
        var places = Enumerable.Range(0, 5).Select(_ => _services.Crowd.Enter(_anna)).ToList();
        Assert.Equal(1, places.Count(p => p is null));
        Assert.Equal("crowd", (await As(_anna).Search("solo", "en", default)).Value!.Problem);
        Assert.Equal("crowd", (await As(_anna).Add(151807, default)).Value!.Problem);
        Assert.Equal("crowd", (await As(_anna).AddEarlier(default)).Value!.Problem);
        Assert.Null((await As(_bruno).Search("solo", "en", default)).Value!.Problem);
        places.ForEach(p => p?.Dispose());
        Assert.Null((await As(_anna).Search("solo", "en", default)).Value!.Problem);
        Assert.Equal(4, Enumerable.Range(0, 5).Count(_ => _services.Crowd.Enter(_anna) is not null));
    }

    /// <summary>The example takes only what the form can send, and saves nothing.</summary>
    [Fact]
    public void Preview_SavesNothing()
    {
        var shown = As(_anna).Preview(new ChoicesDto(new Choices { Profile = Choices.Essential }), "en").Value!;
        Assert.Contains("The Paper Lighthouse", shown.End!.Title, StringComparison.Ordinal);
        Assert.IsType<BadRequestResult>(As(_anna).Preview(new ChoicesDto(null), "en").Result);
        Assert.IsType<BadRequestResult>(As(_anna).Preview(new ChoicesDto(new Choices { Profile = "mine" }), "en").Result);
        Assert.False(As(_anna).GetPage().Value!.IsChosen);
    }

    /// <summary>A code that was already on its way does not open a channel that was closed meanwhile.</summary>
    [Fact]
    public async Task ReservedChannel_ClosesWhatWasAlreadyOpen()
    {
        _store.SetSettings("email", _mail.Settings);
        await As(_anna).Connect("email", new ValueDto { Value = "anna@example.org" }, default);
        await _setup.ReserveChannel("email", new ReserveDto(true));
        Assert.Equal(("Expired", "expired"), await CheckAsync(As(_anna), Code(_mail.Mails.Last())));

        var start = (await As(_anna).Connect("telegram", new ValueDto(), default)).Value!.Url!.Query["?start=".Length..];
        await _setup.ReserveChannel("telegram", new ReserveDto(true));
        await AsAdminFor(_bruno).Connect("telegram", new ValueDto(), default); // somebody the admin connects, so the bot listens
        _mine.Receive("/start " + start);
        await TelegramTests.UntilAsync(() => !_mine.Sent.IsEmpty);

        _store.SetSettings("discord", new ChannelSettings());
        _web.Answer = () =>
        {
            _store.Change(s => s.Reserved.Add("discord")); // while the address is being checked
            return FakeWeb.Text(System.Net.HttpStatusCode.OK, "{\"name\":\"Anime\"}");
        };
        Assert.Equal("changed", (await As(_anna).Connect("discord", new ValueDto { Value = "https://discord.com/api/webhooks/123456789012345678/TEST-ONLY_not-a-real-webhook_0123456789abcdef" }, default)).Value?.Problem);
        Assert.Empty(_store.Read(s => s.Connections.ToList()));

        // The admin takes the channel away and puts it back: it is still theirs.
        _store.Change(s => s.Remove("discord"));
        Assert.Contains("discord", _store.Read(s => s.Reserved.ToList()));
    }

    /// <summary>R-040, R-042: the admin decides where people start, and each of them can decide otherwise.</summary>
    [Fact]
    public void Choices_StartFromTheAdmin_AndBelongToThePerson()
    {
        var me = As(_anna);
        Assert.Equal((Choices.Recommended, false), (me.GetPage().Value!.Choices.Profile, me.GetPage().Value!.IsChosen));
        Assert.Null(_setup.SaveDefaults(new Choices { Profile = Choices.Essential, When = Choices.Weekly }).Value!.Problem);
        Assert.Equal((Choices.Essential, Choices.Weekly, false), (me.GetPage().Value!.Choices.Profile, me.GetPage().Value!.Choices.When, me.GetPage().Value!.IsChosen));

        me.SaveSettings(new SettingsDto("it"));
        Assert.False(me.GetPage().Value!.IsChosen);
        Assert.Null(me.SaveChoices(new ChoicesDto(new Choices { Profile = Choices.Everything })).Value!.Problem);
        me.SaveSettings(new SettingsDto("en")); // one does not undo the other
        Assert.Equal((Choices.Everything, "en", true), (me.GetPage().Value!.Choices.Profile, me.GetPage().Value!.Language, me.GetPage().Value!.IsChosen));
        Assert.Equal(Choices.Essential, As(_bruno).GetPage().Value!.Choices.Profile);

        me.SaveChoices(new ChoicesDto(null));
        Assert.Equal((Choices.Essential, "en", false), (me.GetPage().Value!.Choices.Profile, me.GetPage().Value!.Language, me.GetPage().Value!.IsChosen));
    }

    [Theory]
    [InlineData("""{"Profile":"loud"}""")]
    [InlineData("""{"Events":{"read":"pigeon"}}""")]
    [InlineData("""{"Events":{"birthday":"all"}}""")]
    [InlineData("""{"Events":null}""")]
    [InlineData("""{"When":"never"}""")]
    [InlineData("""{"Day":7}""")]
    [InlineData("""{"Hour":24}""")]
    [InlineData("""{"QuietFrom":22}""")]
    [InlineData("""{"QuietFrom":-1,"QuietTo":3}""")]
    [InlineData("""{"MaxPerDay":-1}""")]
    public void Choices_ThatDoNotExist_AreRefused(string json)
    {
        var choices = System.Text.Json.JsonSerializer.Deserialize<Choices>(json)!;
        Assert.IsType<BadRequestResult>(As(_anna).SaveChoices(new ChoicesDto(choices)).Result);
        Assert.IsType<BadRequestResult>(_setup.SaveDefaults(choices).Result);
        Assert.False(As(_anna).GetPage().Value!.IsChosen);
    }

    /// <summary>A room belongs to the account that opened it.</summary>
    [Fact]
    public async Task Matrix_AnotherAccount_AsksEverybodyToConnectAgain_AndThePasswordIsNotSaved()
    {
        _web.Answer = () => FakeWeb.Text(System.Net.HttpStatusCode.OK, """{"user_id": "@neverfin:example.org", "access_token": "TEST-ONLY_token_0123456789"}""");
        Assert.Null(await SaveAsync("matrix", ("server", "https://matrix.example"), ("user", "neverfin"), ("password", "TEST-ONLY password")));
        Assert.Equal("token:TEST-ONLY_token_0123456789", _store.Settings("matrix")!["password"]);
        Connect("matrix", "!room:example.org @anna:example.org");
        Assert.Null(await SaveAsync("matrix", ("server", "https://matrix.example"), ("user", "neverfin"), ("password", string.Empty)));
        Assert.Single(_store.Read(s => s.Connections.ToList()));
        Assert.Equal("again", await SaveAsync("matrix", ("server", "https://matrix.example"), ("user", "other"), ("password", string.Empty)));
        _web.Answer = () => FakeWeb.Text(System.Net.HttpStatusCode.OK, """{"user_id": "@neverfin:example.org", "access_token": "TEST-ONLY_token_0123456788"}""");
        Assert.Null(await SaveAsync("matrix", ("server", "https://matrix.example"), ("user", "@neverfin:example.org"), ("password", "TEST-ONLY password")));
        Assert.Single(_store.Read(s => s.Connections.ToList())); // the same account, written in full
        Assert.Contains(_web.Requests, r => r.Address.EndsWith("/logout", StringComparison.Ordinal));
        _web.Answer = () => FakeWeb.Text(System.Net.HttpStatusCode.OK, """{"user_id": "@other:example.org", "access_token": "TEST-ONLY_token_0123456780"}""");
        Assert.Null(await SaveAsync("matrix", ("server", "https://matrix.example"), ("user", "other"), ("password", "TEST-ONLY password")));
        Assert.Empty(_store.Read(s => s.Connections.ToList()));
    }

    /// <summary>A password belongs to its user: without one there is nothing to write again.</summary>
    [Fact]
    public async Task Email_WithoutALogin_CanBeSaved()
    {
        var port = _mail.Settings["port"];
        Assert.Null(await SaveAsync("email", ("server", "127.0.0.1"), ("port", port), ("user", "me"), ("password", "not-a-real-password"), ("from", "me@example.org")));
        Assert.Equal("again", await SaveAsync("email", ("server", "127.0.0.1"), ("port", port), ("user", "other"), ("password", string.Empty), ("from", "me@example.org")));
        Assert.Null(await SaveAsync("email", ("server", "127.0.0.1"), ("port", port), ("user", string.Empty), ("password", string.Empty), ("from", "me@example.org")));
        Assert.Equal(string.Empty, _store.Settings("email")!["password"]);
    }

    /// <summary>The page may be loaded again while the person reads the code in another app.</summary>
    [Fact]
    public async Task EmailCode_IsStillThereAfterReloading()
    {
        _store.SetSettings("email", _mail.Settings);
        await As(_anna).Connect("email", new ValueDto { Value = "anna@example.org" }, default);
        var attempt = As(_anna).GetAttempt("email").Value!;
        Assert.Equal(("Code", "anna@example.org"), (attempt.State, attempt.Address));
        Assert.Equal(("Expired", null), (As(_bruno).GetAttempt("email").Value!.State, As(_bruno).GetAttempt("email").Value!.Address));
    }

    /// <summary>The file kept to be repaired is about people too.</summary>
    [Fact]
    public async Task Forget_AlsoDeletesTheDamagedFile()
    {
        var damaged = Path.Combine(_folder, "state.json.broken");
        File.WriteAllText(damaged, "anna@example.org");
        await As(_anna).Forget();
        Assert.False(File.Exists(damaged));
    }

    /// <summary>What a page shows must be enough to recognise an address, never enough to use it.</summary>
    [Fact]
    public void Page_ShowsOnlyMyThings_AndNoSecrets()
    {
        _store.SetSettings("discord", new ChannelSettings { Name = "Discord" });
        Connect("discord", "https://discord.com/api/webhooks/1/secret");
        _store.Change(s =>
        {
            s.Add(new Happening(_clock.Now, "sent", "someone", "mine", UserId: _anna));
            s.Add(new Happening(_clock.Now, "sent", "bruno", "theirs", UserId: _bruno));
        });
        var page = As(_anna).GetPage().Value!;
        Assert.Equal("mine", Assert.Single(page.Activity).Title);
        Assert.DoesNotContain("secret", System.Text.Json.JsonSerializer.Serialize(page), StringComparison.Ordinal);
        Assert.Equal(["telegram", "discord"], page.Channels.Select(c => c.Id));
        Assert.Null(As(_bruno).GetPage().Value!.Channels.Single(c => c.Id == "discord").Connection);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("00000000-0000-0000-0000-000000000000")]
    [InlineData("5b8a1c0e-0000-0000-0000-000000000001")]
    public void Nobody_IsRefused(string? id)
    {
        var context = Context(id);
        new MeController(_services, _screens) { ControllerContext = context.Controller }.OnActionExecuting(context.Executing);
        Assert.IsType<NotFoundResult>(context.Executing.Result);
    }

    [Fact]
    public async Task RemovedChannel_TakesItsPeopleAway_AndTheMessagesWaitForAnother()
    {
        Connect("telegram", "42");
        _store.Change(s => s.Outbox.Add(new OutgoingMessage(Guid.NewGuid(), _anna, "k", "x", _clock.Now, 0, _clock.Now, "telegram", Message.Notice("x"))));
        await _setup.RemoveChannel("telegram");
        Assert.Null(_store.Settings("telegram"));
        Assert.Equal((0, 1), _store.Read(s => (s.Connections.Count, s.Outbox.Count)));
    }

    /// <summary>Files written by 0.2.0: the bot, the linked phones and a message that was waiting are all still there.</summary>
    [Fact]
    public async Task Upgrade_From020_LosesNothing()
    {
        var folder = Directory.CreateTempSubdirectory("neverfin").FullName;
        await File.WriteAllTextAsync(Path.Combine(folder, "secrets.json"), $$"""{"Bot":{"Token":"{{FakeTelegram.Token}}","Server":"{{_mine.Bot.Server}}","Name":"neverfin_test_bot"} }""");
        await File.WriteAllTextAsync(Path.Combine(folder, "state.json"), $$"""
            {"Links":[{"UserId":"{{_anna}}","ChatId":42,"Name":"@anna_tg","Language":"it","LinkedAt":"2026-12-20T10:00:00+00:00","Confirmed":true}],
             "Finished":[],
             "Outbox":[{"Id":"{{Guid.NewGuid()}}","UserId":"{{_anna}}","Key":"{{_anna:N}}:1:telegram","Title":"X S1","Html":"\u003Cb\u003EHai finito X \u0026amp; Y\u003C/b\u003E\nDal capitolo 5","CreatedAt":"2026-12-24T11:00:00+00:00","Attempts":1,"NextTry":"2026-12-24T11:00:00+00:00"}],
             "Notified":{"{{_anna:N}}:1:telegram":"2026-12-24T11:00:00+00:00"},
             "Activity":[{"Time":"2026-12-24T11:00:00+00:00","Kind":"waiting","User":"someone","Title":"X S1","Reason":"unreachable"}]}
            """);
        for (var start = 0; start < 2; start++)
        {
            var store = new Store(folder, NullLogger.Instance);
            Assert.Equal(_mine.Bot, TelegramChannel.Bot(store.Settings("telegram")));
            var connection = Assert.Single(store.Read(s => s.Connections.ToList()));
            Assert.Equal((_anna, "telegram", "42", "@anna_tg", "it", true), (connection.UserId, connection.Channel, connection.Address, connection.Name, connection.Language, connection.Confirmed));
            var message = Assert.Single(store.Read(s => s.Outbox.ToList()));
            await new TelegramChannel(_mine.Client).SendAsync(store.Settings("telegram")!, connection.Address, message.Content!, default);
            Assert.Equal((1, 1), store.Read(s => (s.Notified.Count, s.Activity.Count)));
            Assert.Equal("telegram", store.Read(s => s.Activity[0].Channel));
            store.Change(s => s.Add(new Happening(_clock.Now, "sent", "x", "y"))); // written again, in the new shape
            store.Change(s => s.Activity.RemoveAt(0));
        }

        Assert.Equal(["Hai finito X &amp; Y\nDal capitolo 5"], _mine.Sent.Select(m => m.Text).Distinct());
    }

    private static string Code(string mail) => System.Text.RegularExpressions.Regex.Match(mail, @"code is (\d{6})").Groups[1].Value;

    /// <summary>"I will write to you" is only said to whom it is true for.</summary>
    [Fact]
    public void Follow_SaysWhenNothingWouldArrive()
    {
        _store.Change(s => s.Series.Add(new Series(_anna, 176496, "Solo Leveling", 2, default, [105398], [], [])));
        string? Press() => Assert.Single((IReadOnlyList<SeriesDto>)((ObjectResult)As(_anna).Mark(176496, new MarkDto(Series.Follow, true)).Result!).Value!).Silence;
        Assert.Equal("nowhere", Press());

        Connect("telegram", "42");
        Assert.Null(Press());
        _store.Change(s => s.People[_anna] = new Preferences("en", new Choices { Profile = Choices.Custom, Events = new Dictionary<string, string> { [Choices.News] = Choices.Nowhere } }));
        Assert.Equal("unwanted", Press());
    }

    /// <summary>The page inside Jellyfin gets the message for who is signed in, on the browser that is asking.</summary>
    [Fact]
    public async Task Screen_OnlyWhenThereIsTheScript()
    {
        var me = As(_anna);
        Assert.IsType<NotFoundResult>((await me.GetScreen("en", default)).Result);
        _screens.IsInstalled = true;
        var page = me.GetScreen("en", default);
        var message = new ScreenMessage("en", Message.Notice("hello"));
        Assert.True(await _screens.ShowAsync(_anna, "browser", _ => message, TimeSpan.Zero, default));
        Assert.Same(message, (await page).Value);

        using var closed = new CancellationTokenSource();
        await closed.CancelAsync();
        Assert.IsType<NoContentResult>((await me.GetScreen("en", closed.Token)).Result);
    }

    /// <summary>The first setup appears by itself, once, and can be asked for again.</summary>
    [Fact]
    public void FirstSetup_IsShownOnce_AndCanBeRepeated()
    {
        Assert.False(As(_anna).GetPage().Value!.IsSetUp);
        Assert.IsType<NoContentResult>(As(_anna).SaveSetUp(new SetUpDto(true)));
        Assert.True(As(_anna).GetPage().Value!.IsSetUp);
        Assert.False(As(_bruno).GetPage().Value!.IsSetUp);

        // What they chose has nothing to do with it.
        Assert.IsType<NoContentResult>(As(_anna).SaveSettings(new SettingsDto("en")));
        Assert.True(As(_anna).GetPage().Value!.IsSetUp);
        Assert.IsType<NoContentResult>(As(_anna).SaveSetUp(new SetUpDto(false)));
        Assert.False(As(_anna).GetPage().Value!.IsSetUp);
        Assert.Equal("en", As(_anna).GetPage().Value!.Language);
    }

    /// <summary>Somebody goes on from the same step on another device, and finds nothing to do again in the app they added at the last one.</summary>
    [Fact]
    public void FirstSetup_GoesOnElsewhere()
    {
        Assert.Null(As(_anna).GetPage().Value!.Step);
        Assert.IsType<NoContentResult>(As(_anna).SaveSetUp(new SetUpDto(false, "connect")));
        var page = As(_anna).GetPage().Value!;
        Assert.Equal((false, "connect"), (page.IsSetUp, page.Step));
        Assert.Null(As(_bruno).GetPage().Value!.Step);

        Assert.IsType<NoContentResult>(As(_anna).SaveSetUp(new SetUpDto(true, "done")));
        page = As(_anna).GetPage().Value!;
        Assert.Equal((true, null), (page.IsSetUp, page.Step));

        // A page that is still at a step, here or elsewhere, does not open it again.
        Assert.IsType<NoContentResult>(As(_anna).SaveSetUp(new SetUpDto(false, "earlier")));
        page = As(_anna).GetPage().Value!;
        Assert.Equal((true, null), (page.IsSetUp, page.Step));

        Assert.All(new[] { "", "Done!", new string('a', 21) }, step => Assert.IsType<BadRequestResult>(As(_anna).SaveSetUp(new SetUpDto(false, step))));
        Assert.True(As(_anna).GetPage().Value!.IsSetUp);
    }

    /// <summary>Until 0.11.4 the setup was over only when Finish was pressed: for who gets messages already it does not come back.</summary>
    [Fact]
    public void FirstSetup_OfWhoGetsMessagesAlready_IsOverAfterUpdating()
    {
        Connection To(Guid user, bool isConfirmed) => new(user, "ntfy", "a", "a", null, DateTimeOffset.UtcNow, isConfirmed);
        Guid somebody = Guid.NewGuid(), halfway = Guid.NewGuid();
        var state = new State { Connections = [To(_anna, true), To(_bruno, false), To(somebody, true), To(halfway, true)] };
        state.People[_anna] = new Preferences("it");
        state.People[halfway] = new Preferences { Step = "choices" };
        state.Upgrade();
        Assert.Equal(("it", true), (state.People[_anna].Language, state.People[_anna].IsSetUp));
        Assert.True(state.People[somebody].IsSetUp);
        Assert.False(state.People[halfway].IsSetUp); // goes on from there
        Assert.DoesNotContain(_bruno, state.People.Keys);
    }

    /// <summary>The page speaks the language somebody chose; without a choice it follows the browser.</summary>
    [Fact]
    public void Page_SpeaksTheChosenLanguage()
    {
        Assert.Null(As(_anna).GetPage().Value!.PageLanguage);
        As(_anna).SaveSettings(new SettingsDto("en"));
        Assert.Equal("en", As(_anna).GetPage().Value!.PageLanguage);
        As(_anna).SaveSettings(new SettingsDto("auto"));
        Assert.Null(As(_anna).GetPage().Value!.PageLanguage);
        Assert.IsType<BadRequestResult>(As(_anna).SaveSettings(new SettingsDto("xx")));
    }

    /// <summary>A code takes minutes to come back: who asked for it as an admin, also for somebody else, may not be one any more.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ReservedChannel_WhoIsNotAnAdminAnyMore_CannotFinish(bool isForSomebodyElse)
    {
        var library = (FakeLibrary)_services.Library;
        library.Admins.Add(_anna);
        _store.Change(s => s.Reserved.Add("telegram"));
        var (page, asker, person) = isForSomebodyElse ? (AsAdminFor(_bruno), _carla, _bruno) : ((PersonController)As(_anna), _anna, _anna);
        var code = (await page.Connect("telegram", new ValueDto(), default)).Value!.Url!.Query["?start=".Length..];
        library.Admins.Remove(asker);
        _mine.Receive("/start " + code);
        await TelegramTests.UntilAsync(() => _linker.Find(person, asker)?.State != LinkState.Waiting);
        Assert.Equal(LinkState.Expired, _linker.Find(person, asker)?.State);
        Assert.Empty(_store.Read(s => s.Connections.ToList()));
    }

    /// <summary>The page has one more part for whoever looks after the server.</summary>
    [Fact]
    public void Page_KnowsWhoLooksAfterTheServer()
    {
        ((FakeLibrary)_services.Library).Admins.Add(_anna);
        _store.Change(s => s.Reserved.Add("telegram"));
        var anna = As(_anna).GetPage().Value!;
        Assert.True(anna.IsAdmin);
        Assert.Equal(_anna, anna.Id);
        Assert.Contains(anna.Channels, c => c.Id == "telegram"); // also those only the admin may connect
        var bruno = As(_bruno).GetPage().Value!;
        Assert.False(bruno.IsAdmin);
        Assert.DoesNotContain(bruno.Channels, c => c.Id == "telegram");
    }

    /// <summary>The code a phone looks at opens the page where the way to install it is.</summary>
    [Fact]
    public void AppAddress_IsOneThatAPhoneCanOpen()
    {
        var here = As(_anna).GetApp("http://172.16.1.10:8096/NeverFin").Value!;
        Assert.Equal("http://172.16.1.10:8096/NeverFin#app", here.Url.ToString());
        Assert.NotEmpty(here.Qr);
        foreach (var useless in new[] { null, string.Empty, "NeverFin", "javascript:alert(1)", "http://localhost:8096/NeverFin", "http://127.0.0.1/NeverFin", "https://user@example.org/NeverFin", "https://example.org/" + new string('a', 300) })
        {
            Assert.IsType<NoContentResult>(As(_anna).GetApp(useless).Result);
        }

        // The admin's address also works away from home.
        _store.Change(s => s.Address = new Uri("https://jellyfin.example.org/NeverFin"));
        Assert.Equal("https://jellyfin.example.org/NeverFin#app", As(_anna).GetApp("http://localhost:8096/NeverFin").Value!.Url.ToString());
    }

    private static async Task<(string? State, string? Problem)> CheckAsync(MeController me, string code)
        => (await me.CheckCode("email", new ValueDto { Value = code })).Value is { } answer ? (answer.State, answer.Problem) : default;

    private static (ControllerContext Controller, ActionExecutingContext Executing) Context(string? id)
    {
        var http = new DefaultHttpContext { User = new ClaimsPrincipal(new ClaimsIdentity(id is null ? [] : [new Claim(MeController.UserClaim, id), new Claim(MeController.DeviceClaim, "browser")])) };
        var action = new ActionContext(http, new RouteData(), new ActionDescriptor());
        return (new ControllerContext { HttpContext = http }, new ActionExecutingContext(action, [], new Dictionary<string, object?>(), new object()));
    }

    /// <summary>The personal page of someone who is signed in.</summary>
    private MeController As(Guid user)
    {
        var context = Context(user.ToString("N"));
        var me = new MeController(_services, _screens) { ControllerContext = context.Controller };
        me.OnActionExecuting(context.Executing);
        Assert.Null(context.Executing.Result);
        return me;
    }

    private PeopleController AsAdminFor(Guid user)
    {
        // Who may open this page is an admin, and that is asked again later.
        var library = (FakeLibrary)_services.Library;
        library.People[_carla] = false;
        library.Admins.Add(_carla);
        var context = Context(_carla.ToString("N"));
        context.Controller.RouteData = new RouteData { Values = { ["userId"] = user.ToString() } };
        var person = new PeopleController(_services) { ControllerContext = context.Controller };
        person.OnActionExecuting(context.Executing);
        Assert.Null(context.Executing.Result);
        return person;
    }

    private async Task<string?> SaveAsync(string channel, params (string Name, string Value)[] values)
        => (await _setup.SaveChannel(channel, new FieldsDto { Values = values.ToDictionary(v => v.Name, v => v.Value) }, default)).Value!.Problem;

    private void Connect(string channel, string address) => _store.Change(s => s.Connect(new Connection(_anna, channel, address, "x", "it", _clock.Now)));
}

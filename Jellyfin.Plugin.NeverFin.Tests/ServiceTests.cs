using System.Net;
using System.Text.Json;
using Jellyfin.Plugin.NeverFin.Channels;
using Jellyfin.Plugin.NeverFin.Messages;
using Xunit;
using static Jellyfin.Plugin.NeverFin.Tests.ChannelTests;

namespace Jellyfin.Plugin.NeverFin.Tests;

/// <summary>The channels of 0.4.0. The answers are those the real services give.</summary>
public sealed class ServiceTests : IDisposable
{
    private const string Slack = "https://hooks.slack.com/" + "services/T00000000/B00000000/TESTONLYnotarealwebhook1";
    private const string Key = "TESTONLYnotarealkey00000000001";
    private const string Room = "!room:example.org @anna:example.org";
    private const string Series = "https://www.mangaupdates.com/series/a?b=(1)&c=2";

    private static readonly Message _message = new(
        "You finished X, season 2",
        "short",
        [new MessageSection("Continue reading", [new MessageLine("X_y", new Uri(Series), " (manhwa)"), new MessageLine("From chapter 111"), new MessageLine("evil https://evil.example @everyone *x* <!channel>")])],
        "Data: MangaUpdates");

    private readonly FakeWeb _web = new();

    public void Dispose() => _web.Http.Dispose();

    [Fact]
    public async Task Gotify_SendsMarkdown_AndOpensTheFirstLink()
    {
        await new GotifyChannel(_web.Http).SendAsync(Settings(("server", "https://gotify.example/")), "TEST-ONLY.token", _message, default);
        var (method, address, _, body) = Assert.Single(_web.Requests);
        Assert.Equal(("POST", "https://gotify.example/message", "TEST-ONLY.token"), (method, address, _web.Headers["X-Gotify-Key"]));
        Assert.Equal(Series, body.GetProperty("extras").GetProperty("client::notification").GetProperty("click").GetProperty("url").GetString());
        Assert.Equal(
            "**Continue reading**  \n[X\\_y](https://www.mangaupdates.com/series/a?b=(1%29&c=2) \\(manhwa\\)  \nFrom chapter 111  \nevil https:\u2060//evil.example \\@everyone \\*x\\* \\<!channel\\>\n\n*Data: MangaUpdates*",
            body.GetProperty("message").GetString());
    }

    [Theory]
    [InlineData(HttpStatusCode.BadRequest, """{"error":"Bad Request","errorDescription":"Field 'message' is required"}""", null)]
    [InlineData(HttpStatusCode.Unauthorized, """{"error":"Unauthorized"}""", ChannelProblem.Token)]
    [InlineData(HttpStatusCode.Forbidden, """{"error":"Forbidden"}""", ChannelProblem.Token)]
    [InlineData(HttpStatusCode.BadGateway, "", ChannelProblem.Unreachable)]
    public async Task Gotify_ChecksTheToken_WithoutShowingAnything(HttpStatusCode status, string answer, ChannelProblem? problem)
    {
        _web.Answer = () => FakeWeb.Text(status, answer);
        var connecting = new GotifyChannel(_web.Http).ResolveAsync(Settings(("server", "https://gotify.example")), By("TEST-ONLY.token"), default);
        Assert.Equal(problem, await ProblemAsync(connecting));
        Assert.Equal("{}", Assert.Single(_web.Requests).Body.GetRawText());
    }

    [Fact]
    public async Task Gotify_IsNotAnyServer()
    {
        var gotify = new GotifyChannel(_web.Http);
        Assert.Equal(ChannelProblem.Other, await ProblemAsync(gotify.CheckAsync(Settings(("server", "https://nas.example")), default)));
        Assert.Equal(ChannelProblem.Shape, await ProblemAsync(gotify.ResolveAsync(Settings(("server", "https://nas.example")), By("two\nlines-of-token"), default)));
        _web.Answer = () => FakeWeb.Text(HttpStatusCode.OK, """{"version":"3.2.0"}""");
        Assert.Equal("nas.example", (await gotify.CheckAsync(Settings(("server", "https://nas.example")), default)).Name);
    }

    /// <summary>Pushover always answers 400: what is wrong is in the name of a field.</summary>
    [Theory]
    [InlineData("""{"token":"invalid","errors":["application token is invalid"],"status":0}""", ChannelProblem.Token, ChannelProblem.Token)]
    [InlineData("""{"user":"invalid","errors":["user identifier is not a valid user, group, or subscribed user key"],"status":0}""", null, ChannelProblem.Blocked)]
    [InlineData("""{"message":"cannot be blank","status":0}""", ChannelProblem.Other, ChannelProblem.Other)]
    public async Task Pushover_KnowsWhichKeyIsWrong(string answer, ChannelProblem? forTheAdmin, ChannelProblem forThePerson)
    {
        _web.Answer = () => FakeWeb.Text(HttpStatusCode.BadRequest, answer);
        var (pushover, settings) = (new PushoverChannel(_web.Http), Settings(("token", Key)));
        Assert.Equal(forTheAdmin, await ProblemAsync(pushover.CheckAsync(settings, default)));
        Assert.Equal(forThePerson, await ProblemAsync(pushover.ResolveAsync(settings, By(Key), default)));
        Assert.Equal(forThePerson, await ProblemAsync(pushover.SendAsync(settings, Key, _message, default)));
    }

    [Fact]
    public async Task Pushover_LongText_FitsTheLimits()
    {
        var lines = Enumerable.Repeat(new MessageLine("人間不信の冒険者たち", new Uri(Series)), 100).ToList();
        await new PushoverChannel(_web.Http).SendAsync(Settings(("token", Key)), Key, _message with { Title = new string('x', 300), Sections = [new MessageSection("H", lines)] }, default);
        var values = System.Web.HttpUtility.ParseQueryString(Assert.Single(_web.Requests).Body.GetString()!);
        Assert.InRange(values["title"]!.Length, 200, 250);
        Assert.InRange(System.Text.Encoding.UTF8.GetByteCount(values["message"]!), 900, 1024);
        Assert.Equal((Series, "人間不信の冒険者たち"), (values["url"], values["url_title"]));
    }

    [Fact]
    public async Task Slack_MentionsNobody()
    {
        await new SlackChannel(_web.Http).SendAsync(Settings(), Slack, _message, default);
        var (_, address, _, body) = Assert.Single(_web.Requests);
        Assert.Equal(Slack, address);
        Assert.Equal(
            "*You finished X, season 2*\n\n*Continue reading*\n<https://www.mangaupdates.com/series/a?b=(1)&amp;c=2|X\u2060_\u2060y> (manhwa)\nFrom chapter 111\nevil https:\u2060//evil.example @everyone \u2060*\u2060x\u2060*\u2060 &lt;!channel&gt;\n\n_Data: MangaUpdates_",
            body.GetProperty("text").GetString());
    }

    /// <summary>R-073: a person cannot make the server call an address of their choice.</summary>
    [Theory]
    [InlineData(Slack, HttpStatusCode.BadRequest, "no_text", null)]
    [InlineData(Slack + "/", HttpStatusCode.BadRequest, "invalid_payload", null)]
    [InlineData(Slack, HttpStatusCode.NotFound, "no_team", ChannelProblem.Token)]
    [InlineData(Slack, HttpStatusCode.Forbidden, "invalid_token", ChannelProblem.Token)]
    [InlineData("https://hooks.slack.com.evil.example/services/T00000000/B00000000/TESTONLYnotarealwebhook1", HttpStatusCode.OK, "", ChannelProblem.Shape)]
    [InlineData("https://hooks.slack.com/services/T00000000/B00000000/../../../x", HttpStatusCode.OK, "", ChannelProblem.Shape)]
    [InlineData("http://127.0.0.1:8096", HttpStatusCode.OK, "", ChannelProblem.Shape)]
    public async Task Slack_ChecksTheWebhook_WithoutWriting(string given, HttpStatusCode status, string answer, ChannelProblem? problem)
    {
        _web.Answer = () => FakeWeb.Text(status, answer);
        Assert.Equal(problem, await ProblemAsync(new SlackChannel(_web.Http).ResolveAsync(Settings(), By(given), default)));
        Assert.All(_web.Requests, r => Assert.Equal((Slack, "{}"), (r.Address, r.Body.GetRawText())));
        Assert.Equal(problem != ChannelProblem.Shape, !_web.Requests.IsEmpty);
    }

    [Fact]
    public async Task Matrix_KeepsATokenInsteadOfThePassword()
    {
        var matrix = new MatrixChannel(_web.Http);
        var settings = Settings(("server", "https://matrix.example"), ("user", "neverfin"), ("password", "a password with spaces, è"));
        _web.Route = path => path == "POST /_matrix/client/v3/login" ? FakeWeb.Text(HttpStatusCode.OK, """{"user_id":"@neverfin:example.org","access_token":"TEST-ONLY_token_0123456789"}""") : null;
        var saved = await matrix.CheckAsync(settings, default);
        Assert.Equal(("@neverfin:example.org", "TEST-ONLY_token_0123456789"), (saved.Name, saved["password"]));
        Assert.Null(Assert.Single(_web.Requests).Authorization);

        // The next time the token is enough. When the server has forgotten it, it is not tried as a password for ever.
        _web.Requests.Clear();
        _web.Route = path => FakeWeb.Text(HttpStatusCode.OK, """{"user_id":"@neverfin:example.org"}""");
        Assert.Equal(saved["password"], (await matrix.CheckAsync(saved, default))["password"]);
        Assert.Equal(("https://matrix.example/_matrix/client/v3/account/whoami", "Bearer TEST-ONLY_token_0123456789"), (_web.Requests.Single().Address, _web.Requests.Single().Authorization));
        _web.Route = path => path.EndsWith("whoami", StringComparison.Ordinal) ? FakeWeb.Text(HttpStatusCode.Unauthorized, """{"errcode":"M_UNKNOWN_TOKEN"}""") : FakeWeb.Text(HttpStatusCode.Forbidden, """{"errcode":"M_FORBIDDEN"}""");
        Assert.Equal(ChannelProblem.Token, await ProblemAsync(matrix.CheckAsync(saved, default)));
    }

    [Theory]
    [InlineData("anna", false)]
    [InlineData("@anna", false)]
    [InlineData("@anna:example.org @bruno:example.org", false)]
    [InlineData("@neverfin:example.org", false)]
    [InlineData("@anna:example.org", true)]
    public async Task Matrix_InvitesOnePerson(string given, bool isGood)
    {
        _web.Answer = () => FakeWeb.Text(HttpStatusCode.OK, """{"room_id":"!room:example.org"}""");
        var inviting = new MatrixChannel(_web.Http).ResolveAsync(MatrixSettings, By(given), default);
        Assert.Equal(isGood ? null : ChannelProblem.Shape, await ProblemAsync(inviting));
        if (isGood)
        {
            Assert.Equal((Room, given), await inviting);
            Assert.Equal(given, Assert.Single(Assert.Single(_web.Requests).Body.GetProperty("invite").EnumerateArray()).GetString());
        }
    }

    /// <summary>The server takes messages for a room with nobody in it: the person would never know.</summary>
    [Theory]
    [InlineData("join", null)]
    [InlineData("invite", null)]
    [InlineData("leave", ChannelProblem.Blocked)]
    [InlineData("ban", ChannelProblem.Blocked)]
    public async Task Matrix_WritesOnlyWhereThePersonIs(string membership, ChannelProblem? problem)
    {
        _web.Route = path => path.StartsWith("GET", StringComparison.Ordinal) ? FakeWeb.Text(HttpStatusCode.OK, $$"""{"membership":"{{membership}}"}""") : null;
        Assert.Equal(problem, await ProblemAsync(new MatrixChannel(_web.Http).SendAsync(MatrixSettings, Room, _message, default)));
        Assert.Equal("https://matrix.example/_matrix/client/v3/rooms/%21room%3Aexample.org/state/m.room.member/%40anna%3Aexample.org", _web.Requests.First().Address);
        Assert.Equal(problem is null ? 2 : 1, _web.Requests.Count);
        if (problem is null)
        {
            var body = _web.Requests.Last().Body;
            Assert.StartsWith("You finished X, season 2\n\nContinue reading\nX_y (manhwa)\nhttps://www.mangaupdates.com/", body.GetProperty("body").GetString(), StringComparison.Ordinal);
            Assert.Equal(
                "<strong>You finished X, season 2</strong><br><br><strong>Continue reading</strong><br><a href=\"https://www.mangaupdates.com/series/a?b=(1)&amp;c=2\">X_y</a> (manhwa)<br>From chapter 111<br>evil https:\u2060//evil.example @everyone *x* &lt;!channel&gt;<br><br><em>Data: MangaUpdates</em>",
                body.GetProperty("formatted_body").GetString());
        }
    }

    [Fact]
    public async Task Apprise_PassesTheMessageOn()
    {
        var (apprise, settings) = (new AppriseChannel(_web.Http), Settings(("server", "http://apprise:8000"), ("user", "me"), ("password", "x")));
        Assert.Equal(("tgram://TEST-ONLY/42", "tgram"), await apprise.ResolveAsync(settings, By("tgram://TEST-ONLY/42"), default));
        await apprise.SendAsync(settings, "tgram://TEST-ONLY/42", _message, default);
        var (_, address, authorization, body) = Assert.Single(_web.Requests);
        Assert.Equal(("http://apprise:8000/notify/", "Basic bWU6eA==", "tgram://TEST-ONLY/42"), (address, authorization, body.GetProperty("urls").GetString()));
        Assert.Contains(Series, body.GetProperty("body").GetString(), StringComparison.Ordinal);
        Assert.Equal(ChannelProblem.Shape, (await Assert.ThrowsAsync<ChannelException>(() => apprise.ResolveAsync(settings, By("tgram://a/1, mailto://b"), default))).Problem);
    }

    [Theory]
    [InlineData(HttpStatusCode.BadRequest, """{"error":"There was no valid URLs provided to notify"}""", ChannelProblem.Shape)]
    [InlineData(HttpStatusCode.NoContent, "", ChannelProblem.Shape)]
    [InlineData(HttpStatusCode.Unauthorized, "", ChannelProblem.Token)]
    [InlineData(HttpStatusCode.FailedDependency, """{"error":"One or more notifications could not be sent","details":[["WARNING","","Failed: TEST-ONLY-key"]]}""", ChannelProblem.Unreachable)]
    public async Task Apprise_ExplainsARefusal_WithoutTheKey(HttpStatusCode status, string answer, ChannelProblem problem)
    {
        _web.Answer = () => FakeWeb.Text(status, answer);
        var e = await Assert.ThrowsAsync<ChannelException>(() => new AppriseChannel(_web.Http).SendAsync(Settings(("server", "http://apprise:8000")), "x://user:TEST-ONLY-key@host", _message, default));
        Assert.Equal(problem, e.Problem);
        Assert.DoesNotContain("TEST-ONLY", e.ToString(), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(HttpStatusCode.OK, """{"status":{"details":["OK"]}}""", null)]
    [InlineData(HttpStatusCode.ExpectationFailed, """{"status":{"details":["ATTACH_PERMISSION_ISSUE"]}}""", null)]
    [InlineData(HttpStatusCode.OK, "<html>OK", ChannelProblem.Other)]
    [InlineData(HttpStatusCode.Unauthorized, "", ChannelProblem.Token)]
    public async Task Apprise_IsRecognised(HttpStatusCode status, string answer, ChannelProblem? problem)
    {
        _web.Answer = () => FakeWeb.Text(status, answer);
        Assert.Equal(problem, await ProblemAsync(new AppriseChannel(_web.Http).CheckAsync(Settings(("server", "http://apprise:8000")), default)));
    }

    /// <summary>R-024. What fills the placeholders cannot break out of the place it is put in.</summary>
    [Fact]
    public async Task Webhook_FillsAddressAndBody()
    {
        var webhook = new WebhookChannel(_web.Http);
        var nasty = _message with { Title = "a\"b\\c&d=e/../f" };
        await webhook.SendAsync(Settings(("url", "https://home.example/{user}?t={title}"), ("method", "PUT"), ("headers", "X-Key: one\nAuthorization: Bearer two"), ("body", """{"t": "{title}", "l": "{link}", "x": "{other}"}""")), "Anna B", nasty, default);
        var (method, address, authorization, body) = Assert.Single(_web.Requests);
        Assert.Equal(("PUT", "https://home.example/Anna%20B?t=a%22b%5Cc%26d%3De%2F..%2Ff", "Bearer two"), (method, address, authorization));
        Assert.Equal((nasty.Title, Series, "{other}"), (body.GetProperty("t").GetString(), body.GetProperty("l").GetString(), body.GetProperty("x").GetString()));
        Assert.Equal(("one", "application/json"), (_web.Headers["X-Key"], _web.Headers["Content-Type"]));

        await webhook.SendAsync(Settings(("url", "https://home.example/x"), ("method", "POST"), ("headers", "content-type: text/plain; charset=utf-8"), ("body", "{user}: {title}\n{text}")), "Anna", nasty, default);
        Assert.StartsWith("Anna: a\"b\\c&d=e/../f\nContinue reading\nX_y (manhwa)\n" + Series, _web.Requests.Last().Body.GetString(), StringComparison.Ordinal);

        await webhook.SendAsync(Settings(("url", "https://home.example/x?m={text}"), ("method", "GET"), ("body", "ignored")), "Anna", _message with { Sections = [new MessageSection("H", [.. Enumerable.Repeat(new MessageLine("人間不信の冒険者たち"), 500)])] }, default);
        Assert.Equal(JsonValueKind.Undefined, _web.Requests.Last().Body.ValueKind);
        Assert.InRange(_web.Requests.Last().Address.Length, 3000, 6000);
    }

    [Fact]
    public async Task Webhook_Refusal_NeverRepeatsTheAddress()
    {
        _web.Answer = () => FakeWeb.Text(HttpStatusCode.NotFound, "no hook TEST-ONLY-secret for TEST-ONLY-key");
        var settings = Settings(("url", "https://home.example/api/webhook/TEST-ONLY-secret"), ("method", "POST"), ("headers", "X-Key: TEST-ONLY-key"), ("body", "{}"));
        var e = await Assert.ThrowsAsync<ChannelException>(() => new WebhookChannel(_web.Http).CheckAsync(settings, default));
        Assert.Equal(ChannelProblem.Other, e.Problem);
        Assert.DoesNotContain("TEST-ONLY", e.ToString(), StringComparison.Ordinal);
    }

    private static ChannelSettings MatrixSettings => Settings(("server", "https://matrix.example"), ("password", "TEST-ONLY_token_0123456789")).Named("@neverfin:example.org");

    private static ChannelSettings Settings(params (string Name, string Value)[] values) => new() { Values = values.ToDictionary(v => v.Name, v => v.Value) };

    private static async Task<ChannelProblem?> ProblemAsync(Task action)
    {
        try
        {
            await action;
            return null;
        }
        catch (ChannelException e)
        {
            return e.Problem;
        }
    }
}

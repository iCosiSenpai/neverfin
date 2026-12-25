using System.Net;
using System.Text.Json;
using Jellyfin.Plugin.NeverFin.Channels;
using Jellyfin.Plugin.NeverFin.Messages;
using Jellyfin.Plugin.NeverFin.Telegram;
using MimeKit;
using Xunit;

namespace Jellyfin.Plugin.NeverFin.Tests;

/// <summary>What each channel sends, and how it explains a refusal. Telegram has its own tests.</summary>
public sealed class ChannelTests : IDisposable
{
    private const string Webhook = "https://discord.com/api/webhooks/123456789012345678/TEST-ONLY_not-a-real-webhook_0123456789abcdef";

    private static readonly Message _message = new(
        "You finished X, season 2",
        "short",
        [new MessageSection("Continue reading", [new MessageLine("X_y", new Uri("https://www.mangaupdates.com/series/a?b=(1)"), " (manhwa)"), new MessageLine("From chapter 111"), new MessageLine("evil https://evil.example @everyone **x** <b>")])],
        "Data: MangaUpdates");

    private readonly FakeWeb _web = new();
    private readonly FakeMail _mail = new();
    private readonly EmailChannel _email = new();
    private readonly NtfyChannel _ntfy;
    private readonly DiscordChannel _discord;
    private readonly ChannelSettings _server = new() { Values = { ["server"] = "https://ntfy.example/", ["token"] = "tk_not-a-real-one" } };

    public ChannelTests() => (_ntfy, _discord) = (new NtfyChannel(_web.Http), new DiscordChannel(_web.Http));

    /// <summary>Gets every channel there is; they are only asked about themselves.</summary>
    internal static IReadOnlyList<IChannel> Channels { get; } =
        [.. typeof(Plugin).Assembly.GetTypes().Where(t => t.IsClass && t.IsAssignableTo(typeof(IChannel))).Select(t => (IChannel)Activator.CreateInstance(t, [.. t.GetConstructors()[0].GetParameters().Select(_ => (object?)null)])!)];

    /// <summary>Somebody who writes something, as the connector passes it on.</summary>
    internal static Applicant By(string given) => new(FakeLibrary.Someone, "someone", given.Trim());

    public void Dispose()
    {
        _web.Http.Dispose();
        _mail.Dispose();
    }

    [Fact]
    public async Task Ntfy_SendsTextAndButtons()
    {
        var (topic, _) = await _ntfy.ResolveAsync(_server, By(string.Empty), default);
        Assert.Matches("^neverfin-[a-z2-9]{24}$", topic);
        await _ntfy.SendAsync(_server, topic, _message, default);
        var (method, address, authorization, body) = Assert.Single(_web.Requests);
        Assert.Equal(("POST", "https://ntfy.example/", "Bearer tk_not-a-real-one"), (method, address, authorization));
        Assert.Equal((topic, "You finished X, season 2"), (body.GetProperty("topic").GetString(), body.GetProperty("title").GetString()));
        Assert.StartsWith("Continue reading\nX_y (manhwa)\nFrom chapter 111\n", body.GetProperty("message").GetString(), StringComparison.Ordinal);
        Assert.Equal("https://www.mangaupdates.com/series/a?b=(1)", body.GetProperty("click").GetString());
        Assert.Equal("X_y", Assert.Single(body.GetProperty("actions").EnumerateArray()).GetProperty("label").GetString());
        Assert.False(body.TryGetProperty("priority", out _));
    }

    [Fact]
    public async Task Ntfy_LongText_StaysAMessage()
    {
        var lines = Enumerable.Repeat(new MessageLine("人間不信の冒険者たち"), 500).ToList();
        await _ntfy.SendAsync(_server, "t", _message with { Sections = [new MessageSection("H", lines)] }, default);
        var text = Assert.Single(_web.Requests).Body.GetProperty("message").GetString()!;
        Assert.InRange(System.Text.Encoding.UTF8.GetByteCount(text), 3000, 4096);
        Assert.EndsWith("冒険者たち\n\nData: MangaUpdates", text, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("https://ntfy.example/", "ntfy://ntfy.example/t?display=NeverFin", "https://ntfy.example")]
    [InlineData("http://nas.local:8080/ntfy", "ntfy://nas.local:8080/ntfy/t?display=NeverFin&secure=false", "http://nas.local:8080/ntfy")]
    public void Ntfy_TellsWhatToFollow(string server, string app, string shown)
    {
        var subscription = _ntfy.Subscribe(new ChannelSettings { Values = { ["server"] = server } }, "t");
        Assert.Equal((app, shown, "t"), (subscription.App.AbsoluteUri, subscription.Server, subscription.Topic));
    }

    [Theory]
    [InlineData(HttpStatusCode.Forbidden, "{}", ChannelProblem.Token)]
    [InlineData(HttpStatusCode.NotFound, "x", ChannelProblem.Other)]
    [InlineData(HttpStatusCode.OK, "<html>a router", ChannelProblem.Other)]
    [InlineData(HttpStatusCode.Redirect, "", ChannelProblem.Unreachable)]
    [InlineData(HttpStatusCode.BadGateway, "", ChannelProblem.Unreachable)]
    [InlineData(HttpStatusCode.TooManyRequests, "{}", ChannelProblem.Wait)]
    public async Task Ntfy_ExplainsARefusal(HttpStatusCode status, string body, ChannelProblem problem)
    {
        _web.Answer = () => FakeWeb.Text(status, body);
        Assert.Equal(problem, (await Assert.ThrowsAsync<ChannelException>(() => _ntfy.CheckAsync(_server, default))).Problem);
    }

    [Fact]
    public async Task Refusal_NeverRepeatsTheKey()
    {
        _web.Answer = () => FakeWeb.Text(HttpStatusCode.BadRequest, "bad key tk_not-a-real-one\nand neverfin-topic");
        var e = await Assert.ThrowsAsync<ChannelException>(() => _ntfy.SendAsync(_server, "neverfin-topic", _message, default));
        Assert.DoesNotContain("not-a-real", e.ToString(), StringComparison.Ordinal);
        Assert.DoesNotContain("neverfin-topic", e.ToString(), StringComparison.Ordinal);
        Assert.DoesNotContain('\n', e.Message);
        _web.Answer = () => throw new HttpRequestException("cannot reach " + Webhook);
        e = await Assert.ThrowsAsync<ChannelException>(() => _discord.SendAsync(_server, Webhook, _message, default));
        Assert.Equal(ChannelProblem.Unreachable, e.Problem);
        Assert.DoesNotContain("not-a-real", e.ToString(), StringComparison.Ordinal);
    }

    /// <summary>Logs end up in public issues.</summary>
    [Fact]
    public async Task Email_RefusedAddress_IsNotRepeated()
    {
        _mail.Instead = ("RCPT", "550 5.1.1 <anna@example.org>: Recipient address rejected for me@example.org");
        var e = await Assert.ThrowsAsync<ChannelException>(() => _email.SendAsync(_mail.Settings, "anna@example.org", _message, default));
        Assert.Equal(ChannelProblem.Blocked, e.Problem);
        Assert.DoesNotContain("@example.org", e.ToString(), StringComparison.Ordinal);
    }

    /// <summary>Anyone can write in the sources: their addresses must not become links in a message of NeverFin.</summary>
    [Fact]
    public async Task AddressesInTexts_AreNotLinks()
    {
        await _ntfy.SendAsync(_server, "t", _message, default);
        var text = Assert.Single(_web.Requests).Body.GetProperty("message").GetString()!;
        Assert.Contains("evil https:\u2060//evil.example", text, StringComparison.Ordinal);
        using var mail = EmailChannel.Write("me@example.org", "anna@example.org", _message);
        Assert.All(new[] { mail.TextBody, mail.HtmlBody }, b => Assert.DoesNotContain("https://evil", b, StringComparison.Ordinal));
        Assert.Contains("https://www.mangaupdates.com/series/a?b=(1)", mail.TextBody, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Discord_SendsAnEmbed_WhereNobodyIsMentioned()
    {
        await _discord.SendAsync(_server, Webhook, _message, default);
        var (_, address, authorization, body) = Assert.Single(_web.Requests);
        Assert.Equal((Webhook, null), (address, authorization));
        Assert.Empty(body.GetProperty("allowed_mentions").GetProperty("parse").EnumerateArray());
        var embed = Assert.Single(body.GetProperty("embeds").EnumerateArray());
        Assert.Equal("You finished X, season 2", embed.GetProperty("title").GetString());
        Assert.Equal(
            "**Continue reading**\n[X\\_y](https://www.mangaupdates.com/series/a?b=(1%29) \\(manhwa\\)\nFrom chapter 111\nevil https:\u2060//evil.example \\@everyone \\*\\*x\\*\\* \\<b\\>",
            embed.GetProperty("description").GetString());
    }

    [Fact]
    public async Task Discord_LongText_FitsTheLimits()
    {
        var lines = Enumerable.Repeat(new MessageLine(new string('*', 90)), 200).ToList();
        await _discord.SendAsync(_server, Webhook, _message with { Title = new string('x', 400), Sections = [new MessageSection("H", lines)] }, default);
        var embed = Assert.Single(_web.Requests).Body.GetProperty("embeds")[0];
        Assert.InRange(embed.GetProperty("title").GetString()!.Length, 200, 256);
        Assert.InRange(embed.GetProperty("description").GetString()!.Length, 3000, 4096);
    }

    /// <summary>R-073: a person cannot make the server call an address of their choice.</summary>
    [Theory]
    [InlineData(Webhook, true)]
    [InlineData(" https://ptb.discord.com/api/v10/webhooks/123456789012345678/TEST-ONLY_not-a-real-webhook_0123456789abcdef?wait=true ", true)]
    [InlineData("https://discordapp.com/api/webhooks/123456789012345678/TEST-ONLY_not-a-real-webhook_0123456789abcdef", true)]
    [InlineData("http://discord.com/api/webhooks/123456789012345678/TEST-ONLY_not-a-real-webhook_0123456789abcdef", false)]
    [InlineData("https://discord.com.evil.example/api/webhooks/123456789012345678/TEST-ONLY_not-a-real-webhook_0123456789abcdef", false)]
    [InlineData("https://discord.com@127.0.0.1/api/webhooks/123456789012345678/TEST-ONLY_not-a-real-webhook_0123456789abcdef", false)]
    [InlineData("https://discord.com/api/webhooks/1/../../users/@me", false)]
    [InlineData("http://127.0.0.1:8096", false)]
    [InlineData("", false)]
    public async Task Discord_OnlyItsOwnAddresses(string given, bool isGood)
    {
        if (isGood)
        {
            Assert.Equal((Webhook, "Anime"), await _discord.ResolveAsync(_server, By(given), default));
            Assert.Equal(("GET", Webhook), (_web.Requests.Single().Method, _web.Requests.Single().Address));
        }
        else
        {
            Assert.Equal(ChannelProblem.Shape, (await Assert.ThrowsAsync<ChannelException>(() => _discord.ResolveAsync(_server, By(given), default))).Problem);
            Assert.Empty(_web.Requests);
        }
    }

    [Fact]
    public async Task Discord_DeletedWebhook_IsExplained()
    {
        _web.Answer = () => FakeWeb.Text(HttpStatusCode.NotFound, "{\"code\":10015}");
        Assert.Equal(ChannelProblem.Token, (await Assert.ThrowsAsync<ChannelException>(() => _discord.ResolveAsync(_server, By(Webhook), default))).Problem);
        Assert.Equal(ChannelProblem.Blocked, (await Assert.ThrowsAsync<ChannelException>(() => _discord.SendAsync(_server, Webhook, _message, default))).Problem);
    }

    [Fact]
    public async Task Email_ArrivesAsTextAndHtml()
    {
        Assert.Equal("me@example.org", (await _email.CheckAsync(_mail.Settings, default)).Name);
        Assert.Empty(_mail.Mails);
        await _email.SendAsync(_mail.Settings, "anna@example.org", _message, default);
        using var stream = new MemoryStream(System.Text.Encoding.UTF8.GetBytes(Assert.Single(_mail.Mails)));
        var mail = await MimeMessage.LoadAsync(stream);
        Assert.Equal(("You finished X, season 2", "\"NeverFin\" <me@example.org>", "anna@example.org"), (mail.Subject, mail.From.ToString(), mail.To.ToString()));
        Assert.Contains("X_y (manhwa)\nhttps://www.mangaupdates.com/series/a?b=(1)\nFrom chapter 111", mail.TextBody!.ReplaceLineEndings("\n"), StringComparison.Ordinal);
        Assert.Contains("<a href=\"https://www.mangaupdates.com/series/a?b=(1)\">X_y</a> (manhwa)", mail.HtmlBody, StringComparison.Ordinal);
        Assert.Contains("**x** &lt;b&gt;", mail.HtmlBody, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("AUTH", "535 5.7.8 Username and Password not accepted", ChannelProblem.Token)]
    [InlineData("RCPT", "550 5.1.1 no such user", ChannelProblem.Blocked)]
    [InlineData("RCPT", "450 4.2.1 try later", ChannelProblem.Wait)]
    [InlineData("MAIL", "553 sender not allowed", ChannelProblem.Other)]
    public async Task Email_ExplainsARefusal(string command, string answer, ChannelProblem problem)
    {
        _mail.Instead = (command, answer);
        var e = await Assert.ThrowsAsync<ChannelException>(() => _email.SendAsync(_mail.Settings, "anna@example.org", _message, default));
        Assert.Equal(problem, e.Problem);
        Assert.DoesNotContain("not-a-real", e.ToString(), StringComparison.Ordinal);
    }

    /// <summary>These ways to sign in let a hostile server fill the memory of Jellyfin: they are not even tried.</summary>
    [Fact]
    public async Task Email_DangerousWaysToSignIn_AreNotUsed()
    {
        _mail.Instead = ("EHLO", "250-fake\r\n250 AUTH NTLM SCRAM-SHA-1 SCRAM-SHA-256 SCRAM-SHA-256-PLUS");
        Assert.Equal(ChannelProblem.Server, (await Assert.ThrowsAsync<ChannelException>(() => _email.CheckAsync(_mail.Settings, default))).Problem);
    }

    [Fact]
    public async Task Email_NoServer_IsUnreachable()
    {
        var settings = _mail.Settings;
        settings.Values["port"] = "1";
        Assert.Equal(ChannelProblem.Unreachable, (await Assert.ThrowsAsync<ChannelException>(() => _email.CheckAsync(settings, default))).Problem);
    }

    [Theory]
    [InlineData("anna@example.org", true)]
    [InlineData(" anna@example.org ", true)]
    [InlineData("anna", false)]
    [InlineData("anna@", false)]
    [InlineData("a@example.org, b@example.org", false)]
    [InlineData("Anna <anna@example.org>", false)]
    [InlineData("anna@example.org\r\nBcc: b@example.org", false)]
    public async Task Email_OnlyOnePlainAddress(string given, bool isGood)
    {
        if (isGood)
        {
            Assert.Equal("anna@example.org", (await _email.ResolveAsync(_mail.Settings, By(given), default)).Address);
        }
        else
        {
            Assert.Equal(ChannelProblem.Shape, (await Assert.ThrowsAsync<ChannelException>(() => _email.ResolveAsync(_mail.Settings, By(given), default))).Problem);
        }
    }

    [Fact]
    public void Settings_AreNotWritten_WhenLogged() => Assert.DoesNotContain("not-a-real", _mail.Settings.Named("x").ToString(), StringComparison.Ordinal);
}

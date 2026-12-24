using System.Net;
using System.Net.Http.Headers;
using Jellyfin.Plugin.NeverFin.Sources;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Jellyfin.Plugin.NeverFin.Tests;

public class SourceClientTests
{
    private readonly FakeSources _fake = new();
    private readonly Clock _clock = new();
    private readonly SourceClient _client;

    public SourceClientTests() => _client = new SourceClient(_fake, Directory.CreateTempSubdirectory("neverfin").FullName, _clock, NullLogger.Instance);

    [Fact]
    public async Task RecentAnswer_IsNotAskedAgain()
    {
        await AskAsync();
        await AskAsync();
        Assert.Single(_fake.Asked);
        _clock.Now += TimeSpan.FromHours(2);
        await AskAsync();
        Assert.Equal(2, _fake.Asked.Count);
    }

    [Fact]
    public async Task SourceDown_UsesTheOldAnswer()
    {
        var first = await AskAsync();
        _clock.Now += TimeSpan.FromDays(3);
        _fake.Instead["api.mangabaka.org"] = () => new HttpResponseMessage(HttpStatusCode.BadGateway);
        Assert.Equal(first, await AskAsync());
    }

    [Fact]
    public async Task TooManyRequests_LeavesTheHostAlone()
    {
        _fake.Instead["api.mangabaka.org"] = () =>
        {
            var answer = new HttpResponseMessage(HttpStatusCode.TooManyRequests);
            answer.Headers.RetryAfter = new RetryConditionHeaderValue(TimeSpan.FromMinutes(5));
            return answer;
        };
        await Assert.ThrowsAsync<SourceException>(AskAsync);
        _fake.Instead.Clear();
        await Assert.ThrowsAsync<SourceException>(AskAsync);
        Assert.Single(_fake.Asked);
        _clock.Now += TimeSpan.FromMinutes(5);
        Assert.NotNull(await AskAsync());
    }

    [Fact]
    public async Task CleanUp_DeletesOnlyWhatIsOld()
    {
        _client.CleanUp(); // no folder yet
        await AskAsync();
        _clock.Now += TimeSpan.FromDays(59);
        _client.CleanUp();
        _fake.Instead["api.mangabaka.org"] = () => new HttpResponseMessage(HttpStatusCode.BadGateway);
        Assert.NotNull(await AskAsync());
        _clock.Now += TimeSpan.FromDays(2);
        _client.CleanUp();
        await Assert.ThrowsAsync<SourceException>(AskAsync);
    }

    [Fact]
    public async Task UnknownItem_IsNullAndIsRemembered()
    {
        Task<byte[]?> Unknown() => _client.GetAsync("x", TimeSpan.FromHours(1), TimeSpan.Zero, () => new HttpRequestMessage(HttpMethod.Get, "https://api.mangabaka.org/v1/source/anilist/1"), default);
        Assert.Null(await Unknown());
        Assert.Null(await Unknown());
        Assert.Single(_fake.Asked);
    }

    private Task<byte[]?> AskAsync() => _client.GetAsync(
        "a.json",
        TimeSpan.FromHours(1),
        TimeSpan.Zero,
        () => new HttpRequestMessage(HttpMethod.Get, "https://api.mangabaka.org/v1/source/anilist/105398"),
        default);

    private sealed class Clock : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = DateTimeOffset.UtcNow;

        public override DateTimeOffset GetUtcNow() => Now;
    }
}

using System.Net;
using System.Net.Http.Headers;
using System.Text.Json.Nodes;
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

    /// <summary>The lists of IDs are large, and every season needs them.</summary>
    [Fact]
    public async Task Lists_AreReadOnceAnHour()
    {
        var sources = _fake.Create(time: _clock);
        var first = await sources.GetIdsAsync(default);
        Assert.Same(first, await sources.GetIdsAsync(default));
        _clock.Now += TimeSpan.FromMinutes(61);
        Assert.NotSame(first, await sources.GetIdsAsync(default));
        Assert.Single(_fake.Asked);
        _clock.Now += TimeSpan.FromDays(3);
        await sources.GetIdsAsync(default);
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
        var keep = TimeSpan.FromDays(60);
        _client.CleanUp(keep); // no folder yet
        await AskAsync();
        _clock.Now += TimeSpan.FromDays(59);
        _client.CleanUp(keep);
        _fake.Instead["api.mangabaka.org"] = () => new HttpResponseMessage(HttpStatusCode.BadGateway);
        Assert.NotNull(await AskAsync());
        _clock.Now += TimeSpan.FromDays(2);
        _client.CleanUp(keep);
        await Assert.ThrowsAsync<SourceException>(AskAsync);
    }

    /// <summary>What people wrote to look for something does not stay for months.</summary>
    [Fact]
    public async Task CleanUp_SearchesGoFirst()
    {
        var folder = Directory.CreateTempSubdirectory("neverfin").FullName;
        var sources = _fake.Create(folder, _clock);
        await sources.SearchAsync("solo", default);
        await sources.GetIdsAsync(default);
        _clock.Now += TimeSpan.FromDays(2);
        sources.CleanUp();
        Assert.DoesNotContain(Directory.GetFiles(folder), f => Path.GetFileName(f).StartsWith("search-", StringComparison.Ordinal));
        Assert.Single(Directory.GetFiles(folder));
    }

    /// <summary>A request that nobody waits for any more was made all the same: the next one keeps its distance.</summary>
    [Fact]
    public async Task GivenUp_StillKeepsTheDistance()
    {
        using var stop = new CancellationTokenSource();
        _fake.Instead["graphql.anilist.co"] = () =>
        {
            stop.Cancel();
            throw new OperationCanceledException(stop.Token);
        };
        var sources = _fake.Create(time: _clock);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => sources.SearchAsync("solo", stop.Token));
        _fake.Instead.Clear();
        var next = sources.SearchAsync("frieren", default);
        await Task.Delay(300);
        Assert.False(next.IsCompleted);
        Assert.Single(_fake.Asked);
    }

    /// <summary>A small compressed answer can become hundreds of megabytes.</summary>
    [Fact]
    public async Task AnswerWithoutEnd_IsRefused()
    {
        _fake.Instead["api.mangabaka.org"] = () => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StreamContent(new Endless()) };
        await Assert.ThrowsAsync<SourceException>(AskAsync);
    }

    [Fact]
    public async Task UnknownItem_IsNullAndIsRemembered()
    {
        Task<string?> Unknown() => AskAsync(1, true);
        Assert.Null(await Unknown());
        Assert.Null(await Unknown());
        Assert.Single(_fake.Asked);
    }

    /// <summary>A file that was moved, or a page that says "maintenance", must not replace good data for days.</summary>
    [Theory]
    [InlineData(HttpStatusCode.NotFound, "")]
    [InlineData(HttpStatusCode.OK, "<html>maintenance</html>")]
    public async Task WrongAnswer_NeverReplacesAGoodOne(HttpStatusCode code, string text)
    {
        var good = await AskAsync();
        _clock.Now += TimeSpan.FromHours(2);
        _fake.Instead["api.mangabaka.org"] = () => new HttpResponseMessage(code) { Content = new StringContent(text) };
        Assert.Equal(good, await AskAsync());
        _fake.Instead.Clear();
        Assert.Equal(good, await AskAsync());
        Assert.Equal(3, _fake.Asked.Count);
    }

    [Fact]
    public async Task WrongAnswer_WithNothingKept_IsAskedAgainNextTime()
    {
        _fake.Instead["api.mangabaka.org"] = () => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("<html>") };
        await Assert.ThrowsAsync<SourceException>(AskAsync);
        _fake.Instead.Clear();
        Assert.NotNull(await AskAsync());
    }

    private Task<string?> AskAsync() => AskAsync(105398, false);

    private Task<string?> AskAsync(int id, bool mayBeMissing) => _client.GetAsync(
        id + ".json",
        TimeSpan.FromHours(1),
        TimeSpan.Zero,
        () => new HttpRequestMessage(HttpMethod.Get, "https://api.mangabaka.org/v1/source/anilist/" + id),
        async s => (await JsonNode.ParseAsync(s))!.ToJsonString(),
        mayBeMissing,
        default);

    /// <summary>Zeros that never stop, up to a size that would hurt a server.</summary>
    private sealed class Endless : MemoryStream
    {
        private long _left = 200L * 1024 * 1024;

        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            var count = (int)Math.Min(buffer.Length, _left);
            _left -= count;
            return ValueTask.FromResult(count);
        }

        public override Task CopyToAsync(Stream destination, int bufferSize, CancellationToken cancellationToken) => Copy(destination, cancellationToken);

        private async Task Copy(Stream destination, CancellationToken cancellationToken)
        {
            var buffer = new byte[1024 * 1024];
            while (await ReadAsync(buffer, cancellationToken) is > 0 and var count)
            {
                await destination.WriteAsync(buffer.AsMemory(0, count), cancellationToken);
            }

            Assert.Fail("everything was read");
        }
    }

    private sealed class Clock : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = DateTimeOffset.UtcNow;

        public override DateTimeOffset GetUtcNow() => Now;
    }
}

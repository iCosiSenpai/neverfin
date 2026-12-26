using System.Text.Json.Nodes;
using Xunit;

namespace Jellyfin.Plugin.NeverFin.Tests;

/// <summary>What is taken from the page of a book, with real answers of MangaUpdates.</summary>
public class BookTests
{
    private const int SoloLeveling = 105398;
    private const string Ragnarok = "47955563021";

    private readonly FakeSources _fake = new();

    [Fact]
    public async Task Related_AreTheClosestThree_SequelsFirst()
    {
        var book = await _fake.Create().GetBookAsync(SoloLeveling, null, default);
        Assert.Equal(["Solo Leveling: Ragnarok", "Solo Leveling: Arise"], book!.Related.Select(r => r.Title));
        Assert.Equal(new Uri("https://www.mangaupdates.com/series/6z1uqw7/solo-leveling"), book.Url);
    }

    /// <summary>R-018: a work for everyone can have relatives that are not.</summary>
    [Fact]
    public async Task Related_ForAdults_IsNotNamed()
    {
        _fake.ChangeBook = (id, b) =>
        {
            if (id == Ragnarok)
            {
                b["genres"] = new JsonArray(new JsonObject { ["genre"] = "Adult" });
            }
        };
        var book = await _fake.Create().GetBookAsync(SoloLeveling, null, default);
        Assert.False(book!.IsAdult);
        Assert.Equal(["Solo Leveling: Arise"], book.Related.Select(r => r.Title));
    }

    /// <summary>People write MangaUpdates: an odd address must neither become a link nor lose the message.</summary>
    [Theory]
    [InlineData("https://evil.example/read")]
    [InlineData("/series/6z1uqw7")]
    [InlineData("javascript:alert(1)")]
    [InlineData(null)]
    public async Task OddAddress_IsReplacedWithThePageOfTheBook(string? address)
    {
        _fake.ChangeBook = (_, b) => b["url"] = address;
        var book = await _fake.Create().GetBookAsync(SoloLeveling, null, default);
        Assert.Equal(new Uri("https://www.mangaupdates.com/series/6z1uqw7"), book!.Url);
        Assert.Equal("MangaUpdates", book.Source);
    }
}

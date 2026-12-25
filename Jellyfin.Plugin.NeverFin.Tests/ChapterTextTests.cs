using System.Text.Json;
using Jellyfin.Plugin.NeverFin.Story;
using Xunit;

namespace Jellyfin.Plugin.NeverFin.Tests;

/// <summary>
/// The texts are real answers of MangaUpdates, collected on 2026-12-23.
/// </summary>
public class ChapterTextTests
{
    /// <summary>People write these texts: digits of other alphabets are not numbers for a computer, and a very long line must not keep it busy.</summary>
    [Fact]
    public void StrangeTexts_AreNotRead_AndDoNoHarm()
    {
        Assert.Null(Assert.Single(ChapterText.Parse("Chap ٣٠")).Chapter);
        Assert.Null(ChapterText.ReadSeason("S٣"));
        Assert.Equal(new BookLength(null, null), BookLength.Read("٣٠ Volumes (Complete)\n٣٠ Chapters (Complete)", true, null, null));
        var time = System.Diagnostics.Stopwatch.StartNew();
        ChapterText.Parse("Chap 1" + new string(' ', 200_000) + "x");
        Assert.True(time.Elapsed < TimeSpan.FromSeconds(5), $"It took {time.Elapsed}.");
    }

    private static readonly Dictionary<string, (string Start, string End)> _books = JsonSerializer
        .Deserialize<List<Book>>(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", "chapter-texts.json")))!
        .ToDictionary(b => b.Title, b => (b.Start, b.End));

    [Theory]
    [InlineData("Solo Leveling", 1, 1, 1, "1,2", 46, null)]
    [InlineData("Solo Leveling", 2, 1, 1, "1,2", 111, null)]
    [InlineData("Jujutsu Kaisen", 1, 1, 1, "1,2,3", 64, 8)]
    [InlineData("Jujutsu Kaisen", 2, 1, 1, "1,2,3", 138, 16)]
    [InlineData("Attack on Titan", 1, 1, 1, "1,2,3,4", 35, 9)] // "S1 + OVA 1"
    [InlineData("Attack on Titan", 3, 2, 2, "1,2,3,4", 91, 23)] // "S3P2"
    [InlineData("Attack on Titan", 4, 3, 3, "1,2,3,4", 140, null)]
    [InlineData("SPY x FAMILY", 1, 2, 2, "1,2,3", 39, 7)]
    [InlineData("Kaguya-sama: Love is War", 3, 1, 1, "1,2,3", 138, 14)] // "PV+S3"
    [InlineData("My Hero Academia", 8, 1, 1, "1,2,3,4,5,6,7,8", 432, null)] // "S8 + More OVA"
    [InlineData("Frieren: Beyond Journey’s End", 2, 1, 1, "1,2", 81, null)]
    public void Find_KnownSeason_GivesTheNextChapter(string title, int season, int part, int lastPart, string finished, int chapter, int? volume)
    {
        var end = Find(title, new SeasonPlace(season, false, part, lastPart, Seasons(finished), 9));
        Assert.Equal(Certainty.Confirmed, end.Certainty);
        Assert.Equal(chapter, end.NextChapter);
        Assert.Equal(volume, end.NextVolume);
    }

    [Fact]
    public void Find_StopsInsideAChapter_ContinuesFromTheSameChapter()
    {
        Assert.Equal(181, Find("Jujutsu Kaisen", new SeasonPlace(3, true, 1, 1, Seasons("1,2,3"), 4)).NextChapter);
        var demonSlayer = Find("Demon Slayer: Kimetsu no Yaiba", new SeasonPlace(1, false, 1, 1, Seasons("1,2,3,4,5"), 8));
        Assert.Equal((54, 7), (demonSlayer.NextChapter, demonSlayer.NextVolume));
    }

    /// <summary>
    /// TheTVDB counts the Mugen Train arc as season 2 of Demon Slayer, MangaUpdates does not. The
    /// Entertainment District (season 3 on TheTVDB) ends at chapter 97, not at the 127 of "S3".
    /// </summary>
    [Theory]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    [InlineData(5)]
    public void Find_SeasonsCountedDifferently_StatesNothing(int season)
    {
        var end = Find("Demon Slayer: Kimetsu no Yaiba", new SeasonPlace(season, false, 1, 1, Seasons("1,2,3,4,5"), 8));
        Assert.Equal(Certainty.Unconfirmed, end.Certainty);
        Assert.Null(end.NextChapter);
        Assert.Contains("Vol 11, Chap 97 (S2)", end.Text, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("SPY x FAMILY", 1, 1, 2, "1,2,3")] // the text only knows "S1P2"
    [InlineData("Black Clover", 2, 1, 1, "1,2")] // season 2 not written yet
    [InlineData("Bleach", 17, 1, 4, "17")] // "TYBW P1"
    [InlineData("Horimiya", 1, 1, 1, "1")] // "S1 + The Missing Pieces"
    [InlineData("Tower of God", 1, 1, 1, "1,2")] // chapters restart with every season
    [InlineData("One Piece", 1, 1, 1, "1")] // "As of EP 1180"
    [InlineData("Chainsaw Man", null, 1, 1, "1")] // a film
    public void Find_WhenInDoubt_ShowsTheTextInsteadOfAChapter(string title, int? season, int part, int lastPart, string finished)
    {
        var end = Find(title, new SeasonPlace(season, false, part, lastPart, Seasons(finished), 3));
        Assert.Equal(Certainty.Unconfirmed, end.Certainty);
        Assert.Null(end.NextChapter);
        Assert.Equal(_books[title].End, end.Text);
    }

    [Fact]
    public void Find_MangaUpdatesCountsPartsAsSeasons_StatesNothingForTheSecondPart()
        => Assert.Equal(
            Certainty.Unconfirmed,
            SeasonEnd.Find(null, "Chap 20 (S1) / Chap 40 (S2)", new SeasonPlace(1, false, 2, 2, Seasons("1"), 2)).Certainty);

    [Theory]
    [InlineData("The Promised Neverland", 2, "1,2")]
    [InlineData("Tokyo Ghoul", 2, "1,2")]
    public void Find_AnimeWithItsOwnStory_SaysSo(string title, int season, string finished)
    {
        // Tokyo Ghoul's second season is named "Root A" there, so it is not even matched.
        var end = Find(title, new SeasonPlace(season, true, 1, 1, Seasons(finished), 2));
        Assert.Equal(Certainty.Unconfirmed, end.Certainty);
        Assert.Equal(title == "The Promised Neverland", end.Diverges);
    }

    [Fact]
    public void Find_OneTextWithoutLabel_FitsOnlyAnAnimeOnItsOwn()
    {
        var alone = Find("A Silent Voice", new SeasonPlace(null, false, 1, 1, Seasons(string.Empty), 1));
        Assert.Equal((Certainty.Confirmed, 58), (alone.Certainty, alone.NextChapter));
        Assert.Equal("Heavily abridged, Skips Chap 58-62", alone.Point!.Note);
        Assert.Equal(Certainty.Unconfirmed, Find("A Silent Voice", new SeasonPlace(1, false, 1, 1, Seasons("1,2"), 2)).Certainty);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("N/A")]
    [InlineData("  ")]
    [InlineData(" / / ")]
    public void Find_NoText_IsMissing(string? text)
        => Assert.Equal(Certainty.Missing, SeasonEnd.Find(text, text, new SeasonPlace(1, false, 1, 1, Seasons("1"), 1)).Certainty);

    [Fact]
    public void Find_OnlyWords_AreShownAsTheyAre()
    {
        var end = SeasonEnd.Find(null, "Ending diverges", new SeasonPlace(1, false, 1, 1, Seasons("1"), 1));
        Assert.Equal((Certainty.Unconfirmed, true, "Ending diverges"), (end.Certainty, end.Diverges, end.Text));
    }

    [Fact]
    public void Parse_NeverThrows_AndNeverStatesARange()
    {
        Assert.All(_books.Values, b => Assert.NotEmpty(ChapterText.Parse(b.End)));
        Assert.Null(ChapterText.Parse("Vol 3, Chap 0-9 (Golden Age Arc)")[0].Chapter);
    }

    [Theory]
    [InlineData("200 Chapters + Prologue (Complete)  \n15 Volumes (Complete)", true, 201, 201, 200, 15)]
    [InlineData("30 Volumes (Complete)", true, 271, 272, 271, 30)]
    [InlineData("20 Volumes (Complete)", true, 1, 181, null, 20)] // The Promised Neverland: latest chapter "1"
    [InlineData("27 Volumes (Complete)  \n150 Webtoon Chapters (Ongoing)", true, 176, 116, null, 27)]
    [InlineData("16 Volumes (Complete)", true, 101, 201, null, 16)] // Mob Psycho 100: two ways of counting
    [InlineData("40 Volumes (Ongoing)", false, 272, null, null, 40)] // Blue Lock: out of date by a hundred chapters
    [InlineData("652 Chapters (Ongoing)  \n20 Volumes (Ongoing)", false, 235, null, null, 20)]
    [InlineData(null, true, null, null, null, null)]
    public void Length_TrustsNoSourceAlone(string? status, bool complete, int? latest, int? aniList, int? chapters, int? volumes)
        => Assert.Equal(new BookLength(chapters, volumes), BookLength.Read(status, complete, latest, aniList));

    /// <summary>MangaUpdates' "completed" is about the translation: the status text is what counts.</summary>
    [Theory]
    [InlineData("8 Volumes + 3 Gaiden Volumes (Complete)", false, true)] // Golden Time
    [InlineData("10 Volumes (1990 - Complete)  \n8 Bunkoban (2004 - Complete)", true, true)]
    [InlineData("15 Volumes (Hiatus)", true, false)]
    [InlineData("25 Volumes | 125 Chapters (Ongoing)", true, false)]
    [InlineData("27 Volumes (Complete)  \n150 Webtoon Chapters (Ongoing)", false, true)]
    [InlineData("", true, true)]
    [InlineData(null, false, false)]
    public void Complete_ComesFromTheStatus(string? status, bool translated, bool expected) => Assert.Equal(expected, BookLength.IsComplete(status, translated));

    /// <summary>When a number is left over, the ones before it were not understood.</summary>
    [Theory]
    [InlineData("Vol 5, Chap 37-38")]
    [InlineData("Vol 5 Page 30")]
    [InlineData("Vol 1-4")]
    [InlineData("Vol 7.5")]
    [InlineData("Vol 5, Chap 37, Chap 40")]
    [InlineData("Chap 120", true)]
    public void Find_NumbersNotUnderstood_AreShownAsTheyAre(string text, bool isNovel = false)
    {
        var end = SeasonEnd.Find(null, text, new SeasonPlace(1, false, 1, 1, Seasons("1"), 1), isNovel);
        Assert.Equal((Certainty.Unconfirmed, null, null, text), (end.Certainty, end.NextChapter, end.NextVolume, end.Text));
    }

    [Theory]
    [InlineData("Vol 5, Chapter 37")]
    [InlineData("Vol 5, Ch 37")]
    [InlineData("Volume 5 Ch. 37")]
    public void Find_OtherWaysToWriteAChapter(string text)
        => Assert.Equal(38, SeasonEnd.Find(null, text, new SeasonPlace(1, false, 1, 1, Seasons("1"), 1)).NextChapter);

    /// <summary>Rent-a-Girlfriend is written like this.</summary>
    [Fact]
    public void Parse_SeparatorWithASpaceMissing()
        => Assert.Equal(["S1", "S2", "S3"], ChapterText.Parse("Vol 6, Chap 50 (S1) /Vol 12, Chap 102 (S2)/ Vol 20, Chap 167 (S3)").Select(p => p.Label));

    private static SeasonEnd Find(string title, SeasonPlace place) => SeasonEnd.Find(_books[title].Start, _books[title].End, place);

    private static HashSet<int> Seasons(string numbers)
        => [.. numbers.Split(',', StringSplitOptions.RemoveEmptyEntries).Select(n => int.Parse(n, System.Globalization.CultureInfo.InvariantCulture))];

    private sealed record Book(string Title, string Start, string End);
}

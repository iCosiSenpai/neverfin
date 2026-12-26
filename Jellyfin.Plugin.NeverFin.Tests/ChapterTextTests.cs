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

    /// <summary>What nobody writes about the season itself can still be said through what comes before, after or together with it.</summary>
    [Theory]
    [InlineData("Vol 17, Chap 127 (S1 + The Missing Pieces)", 128, "The Missing Pieces")]
    [InlineData("Vol 4, Chap 32 (S1 \n 2023 Specials)", 33, "2023 Specials")]
    [InlineData("Vol 9, Chap 37 (S1+OVA)", 38, null)]
    [InlineData("Vol 7, Chap 108 (EP 12) Heavily abridged", 109, null)] // the last episode is the end
    [InlineData("Vol 7, Chap 124 (Changed and adapted chapters out of order)", 125, null)]
    [InlineData("Vol 3, Chap 11 (Stories thereafter aren´t adapted)", 12, null)]
    [InlineData("Vol 12, Chap 59 (The Redial OVA adapts the missing section of Chap 59)", 60, null)]
    [InlineData("Vol 3, Chap 16 (TV) / Vol 5, Chap 28 (Movie 1)", 17, null)]
    [InlineData("Vol 7, Chap 29 (1999) / Vol 27, Chap 108 (2009)", 109, null)]
    [InlineData("Vol 7, Chap 29 (Old Show) / Vol 27, Chap 108 (Brotherhood)", 109, null)]
    public void Find_OtherLabels_AreUnderstood(string text, int chapter, string? together)
    {
        var place = new SeasonPlace(1, false, 1, 1, Seasons("1"), 1) { Episodes = 12, Year = 2009, Titles = ["The Alchemist: Brotherhood"], OtherTitles = ["The Alchemist"] };
        var end = SeasonEnd.Find(null, text, place);
        Assert.Equal((Certainty.Confirmed, chapter, together, together is null), (end.Certainty, end.NextChapter, end.Together, end.IsExact));
    }

    [Fact]
    public void Find_TheOtherHalfOfTheLabel_IsTheWhole()
        => Assert.True(SeasonEnd.Find(null, "Vol 17, Chap 127 (S1 + The Missing Pieces)", new SeasonPlace(1, false, 1, 1, Seasons("1"), 2) { Titles = ["Horimiya: The Missing Pieces"] }).IsExact);

    /// <summary>A point that comes before the end for sure: whoever starts there misses nothing.</summary>
    [Theory]
    [InlineData(null, "Vol 7, Chap 29 (As of EP 9)", 1, 1, 1, "1", 30)]
    [InlineData(null, "Vol 8, Chap 34 (S1) / Vol 12, Chap 50 (S2) / Vol 22, Chap 90 (S3P2)", 3, 1, 2, "1,2,3", 51)]
    [InlineData("Vol 1, Chap 1 (S1) / Vol 9, Chap 70 (S2)", "Vol 8, Chap 60 (S1)", 2, 1, 1, "1,2", 70)]
    [InlineData(null, "Vol 4, Chap 40 (S1) / Vol 8, Chap 80 (S3)", 2, 1, 1, "1,2,3", 41)]
    [InlineData(null, "Vol 4, Chap 40 (S1) / Vol 8, Chap 80 (S2)", 3, 1, 1, "1,2,3", 41)] // it may be the second or the third one there
    public void Find_EndNotWritten_GivesASafeStart(string? start, string end, int season, int part, int lastPart, string finished, int chapter)
    {
        var found = SeasonEnd.Find(start, end, new SeasonPlace(season, false, part, lastPart, Seasons(finished), 9) { Episodes = 12 });
        Assert.NotEqual(Certainty.Confirmed, found.Certainty);
        Assert.Equal(chapter, found.Safe?.Chapter);
    }

    /// <summary>Where the next season starts, this one has ended.</summary>
    [Fact]
    public void Find_OnlyTheNextStartIsKnown_GoesOnFromThere()
    {
        const string Starts = "Vol 1, Chap 1 (S1) / Vol 4, Chap 23 (S2)";
        var end = SeasonEnd.Find(Starts, null, new SeasonPlace(1, false, 1, 1, Seasons("1,2"), 2));
        Assert.Equal((Certainty.Confirmed, 23, 4), (end.Certainty, end.NextChapter, end.NextVolume));

        // The other half of the season is still to come, or already there: the next one starts after that.
        Assert.Null(SeasonEnd.Find(Starts, null, new SeasonPlace(1, false, 1, 1, Seasons("1,2"), 2) { Parts = 2 }).NextChapter);
        Assert.Null(SeasonEnd.Find(Starts, null, new SeasonPlace(1, false, 1, 2, Seasons("1,2"), 3)).NextChapter);
    }

    [Theory]
    [InlineData("Vol 7, Chap 38 (S1P2)", 1, 1, 2, "1", 2, After.Part, 2, 39)]
    [InlineData("Vol 4, Chap 52 (S2)", 1, 1, 1, "1,2", 2, After.Season, 2, 53)]
    [InlineData("Vol 5, Chap 22", 1, 1, 1, "1", 2, After.Everything, null, 23)]
    public void Find_PointReachedLater_SaysAfterWhat(string text, int season, int part, int lastPart, string finished, int entries, After what, int? number, int chapter)
    {
        var later = SeasonEnd.Find(null, text, new SeasonPlace(season, false, part, lastPart, Seasons(finished), entries)).Later;
        Assert.Equal((what, number, chapter), (later?.What, later?.Number, later?.End.NextChapter));
    }

    /// <summary>
    /// Urusei Yatsura has one text for the version of 2022, which went on in 2024. Its first season is not the end of anything.
    /// </summary>
    [Theory]
    [InlineData("Vol 34, Chap 366 (2022)", 0, null, After.Everything)]
    [InlineData("Vol 34, Chap 366 (2022)", 1, null, After.Whole)]
    [InlineData("Vol 34, Chap 374 (1981) / Vol 34, Chap 366 (2022)", 1, null, After.Whole)]
    [InlineData("Vol 9, Chap 80 (2022) / Vol 34, Chap 366 (2024)", 0, 81, null)] // each has its own
    [InlineData("Vol 9, Chap 80 (2022) / Vol 34, Chap 366 (2024)", 1, 367, null)]
    [InlineData("Vol 9, Chap 80 (2022) / Vol 34, Chap 366 (2026)", 1, null, null)] // the one in the middle is not written
    public void Find_ARemakeCalledByItsYear_IsAsLongAsItsSeasons(string text, int index, int? chapter, After? what)
    {
        var place = new SeasonPlace(index + 1, false, 1, 1, Seasons("1,2"), 2) { Index = index, Year = 2022 + (2 * index), Line = [new(1, false, [1], 2022), new(2, false, [1], 2024), .. text.Contains("2026", StringComparison.Ordinal) ? new ToldSeason[] { new(3, false, [1], 2026) } : []] };
        var end = SeasonEnd.Find(null, text, place);
        Assert.Equal((chapter, what), (end.NextChapter, end.Later?.What));
    }

    /// <summary>Of two halves with as many episodes, "EP 12" is the end of the first.</summary>
    [Theory]
    [InlineData("Vol 7, Chap 29 (As of EP 12)")]
    [InlineData("Vol 7, Chap 29 (S1 EP12)")]
    public void Find_AnEpisodeOfTheFirstHalf_IsNotTheEndOfTheSecond(string text)
    {
        var end = SeasonEnd.Find(null, text, new SeasonPlace(1, false, 2, 2, Seasons("1"), 2) { Episodes = 12, EpisodesBefore = 12 });
        Assert.NotEqual(Certainty.Confirmed, end.Certainty);
        Assert.Equal(30, end.Safe?.Chapter); // but whoever starts there misses nothing
    }

    /// <summary>Whoever has just finished the last season is not told to see all of it.</summary>
    [Fact]
    public void Find_OneTextForAll_AfterTheLastSeason_KnowsItIsTheLast()
    {
        SeasonPlace place = new(1, false, 2, 2, Seasons("1"), 2) { Index = 1, Line = [new(1, false, [1]), new(1, false, [1])] };
        Assert.Equal(After.Whole, SeasonEnd.Find(null, "Vol 4", place).Later?.What);
        Assert.Equal(After.Everything, SeasonEnd.Find(null, "Vol 4", place with { Part = 1, Index = 0 }).Later?.What);
    }

    /// <summary>AniList does not say what the second season comes from: the third could be the second one there.</summary>
    [Fact]
    public void Find_ASeasonWithoutABook_CountsNothing()
    {
        SeasonPlace place = new(3, false, 1, 1, Seasons("1,2,3"), 3) { Index = 2, Line = [new(1, false, [1]), new(2, false, []), new(3, false, [1])] };
        Assert.NotEqual(Certainty.Confirmed, SeasonEnd.Find(null, "Vol 6, Chap 58 (S1) / Vol 16, Chap 179 (S2)", place, false, 1).Certainty);
    }

    /// <summary>After a season with an ending of its own, its last chapter is not a place where nothing is missed.</summary>
    [Fact]
    public void Find_AfterASeasonThatLeavesTheBook_NoStartIsSafe()
        => Assert.Null(SeasonEnd.Find(null, "Vol 5, Chap 37 (S1) Original ending", new SeasonPlace(2, false, 1, 1, Seasons("1,2"), 2)).Safe);

    /// <summary>Two seasons there, three here: the numbers count only when the order of release proves them.</summary>
    [Theory]
    [InlineData(2, false, 59)]
    [InlineData(3, false, 180)]
    [InlineData(3, true, null)]
    public void Find_AnotherBookOfTheStory_CountsItsOwnSeasons(int season, bool isUnclear, int? chapter)
    {
        var place = new SeasonPlace(season, false, 1, 1, Seasons("1,2,3"), 3)
        {
            Index = season - 1,
            Line = [new(1, false, isUnclear ? [2] : [1]), new(2, false, [2]), new(3, false, [2])],
        };
        Assert.Equal(chapter, SeasonEnd.Find(null, "Vol 6, Chap 58 (S1) / Vol 16, Chap 179 (S2)", place, false, 2).NextChapter);
    }

    [Theory]
    [InlineData("Skips Chap 30, 34,75", "30,34,75", false, false, false)]
    [InlineData("Heavily abridged, Skips Chap 58-62", "58-62", true, false, false)]
    [InlineData("Anime skips chapters", "", false, false, false)]
    [InlineData("Out of order, skips chapters", "", false, true, false)]
    [InlineData("Some differences", null, false, false, true)]
    [InlineData("Partly in colour", null, false, false, false)]
    public void ReadChanges_KeepsOnlyWhatItUnderstands(string note, string? skipped, bool shortened, bool reordered, bool changed)
        => Assert.Equal(new BookChanges(skipped, shortened, reordered, changed), ChapterText.ReadChanges(note));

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

using System.Text.Json;
using Jellyfin.Plugin.NeverFin.Sources;
using Jellyfin.Plugin.NeverFin.Story;
using Xunit;

namespace Jellyfin.Plugin.NeverFin.Tests;

/// <summary>
/// The ID lists and the AniList answers are real, collected on 2026-12-23.
/// </summary>
public class SeasonMappingTests
{
    private static readonly List<AnimeIds> _ids = AnimeIds.ReadAsync(File.OpenRead(Fixture("anime-ids.json")), default).GetAwaiter().GetResult();

    private static readonly Dictionary<int, AniListMedia> _media = JsonSerializer
        .Deserialize<List<AniListMedia>>(File.ReadAllText(Fixture("anilist.json")), JsonSerializerOptions.Web)!
        .ToDictionary(m => m.Id);

    [Theory]
    [InlineData("Solo Leveling S1", 389597, 1, 12, 151807, 1, 1)]
    [InlineData("Solo Leveling S2", 389597, 2, 13, 176496, 2, 1)]
    [InlineData("Attack on Titan S1", 267440, 1, 25, 16498, 1, 1)]
    [InlineData("Attack on Titan S3, both parts", 267440, 3, 22, 104578, 3, 2)]
    [InlineData("Attack on Titan S3, first part only", 267440, 3, 12, 99147, 3, 1)]
    [InlineData("Attack on Titan S4 with the specials", 267440, 4, 30, 146984, 4, 3)]
    [InlineData("Mushoku Tensei S1, both parts", 371310, 1, 23, 127720, 1, 2)]
    [InlineData("Mushoku Tensei S2, first part only: AniList also counts episode 0", 371310, 2, 12, 146065, 2, 1)]
    [InlineData("Jujutsu Kaisen S3, second part still to come", 377543, 3, 12, 172463, 3, 1)]
    [InlineData("Demon Slayer, Entertainment District", 348545, 3, 11, 142329, 3, 1)]
    [InlineData("Lycoris Recoil", 414057, 1, 13, 143270, 1, 1)]
    public void Find_SeasonOnTheTvdb(string what, int tvdb, int season, int last, int aniList, int number, int part)
    {
        var found = Find(new FinishedItem(season, last, tvdb, null, null, null));
        Assert.True(found is not null, what);
        Assert.Equal((aniList, true, number, part), (found.Anime.Id, found.IsOver, found.Place.Number, found.Place.Part));
    }

    /// <summary>
    /// Tokyo Revengers in one season, as on TMDB: its list puts the next part one episode early, TheTVDB does not agree,
    /// and the 37th episode exists. A library that stops at 36 may be missing the ending.
    /// </summary>
    [Fact]
    public void Find_NextPartThatBeginsEarly_CountsOnlyWhenBothListsSaySo()
    {
        Assert.False(Find(new FinishedItem(1, 36, null, 105009, null, null))?.IsOver);
        var found = Find(new FinishedItem(1, 37, null, 105009, null, null));
        Assert.Equal((142853, true), (found?.Anime.Id, found?.IsOver));
    }

    /// <summary>TMDB keeps some shows in one long season, and AniList still tells the seasons apart.</summary>
    [Theory]
    [InlineData(305089, 25, 21355)]
    [InlineData(305089, 85, 189046)]
    [InlineData(424536, 28, 154587)]
    [InlineData(424536, 38, 182255)]
    [InlineData(389597, 25, 176496)] // not even TMDB does this, but absolute numbering is common
    public void Find_OneLongSeason_UsesTheNumberOfEpisodes(int tvdb, int last, int aniList)
    {
        var found = Find(new FinishedItem(1, last, tvdb, null, null, null));
        Assert.Equal((aniList, true), (found?.Anime.Id, found?.IsOver));
    }

    [Theory]
    [InlineData("half a season", 389597, 1, 8)]
    [InlineData("middle of the second part", 267440, 3, 15)]
    [InlineData("too many episodes to be this season", 389597, 1, 20)]
    public void Find_SeasonNotOver(string what, int tvdb, int season, int last)
        => Assert.False(Find(new FinishedItem(season, last, tvdb, null, null, null))?.IsOver ?? false, what);

    /// <summary>
    /// Libraries that number everything in a row, as TMDB does with Frieren: the first episodes of season 2 are
    /// not extras of season 1.
    /// </summary>
    [Theory]
    [InlineData(424536, 29)]
    [InlineData(424536, 30)]
    [InlineData(389597, 13)]
    [InlineData(389597, 14)]
    public void Find_FirstEpisodesOfTheNextSeason_AreNotTheEndOfThisOne(int tvdb, int last)
        => Assert.False(Find(new FinishedItem(1, last, tvdb, null, null, null))?.IsOver ?? false);

    /// <summary>
    /// "War of Underworld (2nd Season)" is not season 2 of Sword Art Online, and "Season 2 Part 2" of Tokyo
    /// Revengers is season 3 for everybody else. Bungo Stray Dogs is right to call "3" what TheTVDB calls 2.
    /// </summary>
    [Theory]
    [InlineData("SAO, War of Underworld", 259640, 4, 23, null, "Vol 4 (S1) / Vol 8 (S2) / Vol 18 (S3P3)", null, null)]
    [InlineData("SAO II", 259640, 2, 24, 2, "Vol 4 (S1) / Vol 8 (S2) / Vol 18 (S3P3)", null, 9)]
    [InlineData("Tokyo Revengers, Tenjiku", 393478, 3, 13, null, "Vol 9, Chap 73 (S1) / Vol 14, Chap 125 (S2) / Vol 21, Chap 185 (S3)", 186, null)] // three seasons, in order
    [InlineData("Bungo Stray Dogs 3", 305075, 2, 12, 3, "Vol 4, Chap 16 (S1) / Vol 9, Chap 37 (S2+OVA+Movie) / Vol 13, Chap 53 (S3) / Vol 17, Chap 77 (S4) / Vol 25, Chap 113 (S5)", 54, null)]
    public void Find_NumberInTheTitle_CountsOnlyWhenItIsNotSomeoneElses(string what, int tvdb, int season, int last, int? number, string text, int? chapter, int? volume)
    {
        var found = Find(new FinishedItem(season, last, tvdb, null, null, null));
        Assert.Equal((what, true, number), (what, found?.IsOver, found?.Place.Number));
        var end = SeasonEnd.Find(null, text, found!.Place);
        Assert.Equal((what, chapter, volume), (what, end.NextChapter, end.NextVolume));
    }

    [Fact]
    public void Find_NothingToSay_ReturnsNull()
    {
        Assert.Null(Find(new FinishedItem(1, 8, 81797, null, null, null))); // One Piece: one endless entry without seasons
        Assert.Null(Find(new FinishedItem(7, 8, 389597, null, null, null)));
        Assert.Empty(SeasonMapping.Franchise(_ids, new FinishedItem(1, 8, 999999999, null, null, null)));
        Assert.Empty(SeasonMapping.Franchise(_ids, new FinishedItem(1, 8, null, null, null, null)));
    }

    /// <summary>Many anime libraries keep every season as a series of its own, always "season 1".</summary>
    [Theory]
    [InlineData(20958, 12, 2, 1)] // Attack on Titan Season 2
    [InlineData(104578, 10, 3, 2)] // Attack on Titan Season 3 Part 2
    [InlineData(127720, 12, 1, 2)] // Mushoku Tensei Cour 2
    public void Find_EverySeasonIsASeries_TrustsTheAniListId(int aniList, int last, int number, int part)
    {
        var found = Find(new FinishedItem(1, last, null, null, aniList, null));
        Assert.Equal((aniList, true, number, part), (found?.Anime.Id, found?.IsOver, found?.Place.Number, found?.Place.Part));
    }

    [Fact]
    public void Find_AniListIdOfTheSeries_LeadsToTheOtherSeasons()
        => Assert.Equal(176496, Find(new FinishedItem(2, 13, null, null, 151807, null))?.Anime.Id);

    [Fact]
    public void Find_AnimeMissingFromTheLists_TrustsTheIdOnTheSeason()
    {
        var known = _ids.Where(e => e.AniList != 176496).ToList();
        var item = new FinishedItem(2, 13, 389597, null, null, 176496);
        var found = SeasonMapping.Find(SeasonMapping.Franchise(known, item), _media, item);
        Assert.Equal((176496, true, 2), (found?.Anime.Id, found?.IsOver, found?.Place.Number));
    }

    [Fact]
    public void Find_Film()
    {
        var found = Find(new FinishedItem(null, 0, null, 378064, null, null));
        Assert.Equal((20954, true, null), (found?.Anime.Id, found?.IsOver, found?.Place.Number));
        Assert.Equal(1, found?.Place.FinishedEntries);
    }

    [Theory]
    [InlineData(176496, 2)]
    [InlineData(182255, 2)]
    [InlineData(209939, 3)] // "3rd Season"
    [InlineData(17074, null)] // "Monogatari Series Second Season" is not the second season
    [InlineData(151807, null)]
    public void TitleSeason_ReadsOnlyNumbers(int aniList, int? season) => Assert.Equal(season, SeasonMapping.TitleSeason(_media[aniList]));

    private static MappedSeason? Find(FinishedItem item) => SeasonMapping.Find(SeasonMapping.Franchise(_ids, item), _media, item);

    private static string Fixture(string name) => Path.Combine(AppContext.BaseDirectory, "Fixtures", name);
}

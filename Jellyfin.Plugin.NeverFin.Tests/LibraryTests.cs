using Jellyfin.Plugin.NeverFin.Library;
using Xunit;

namespace Jellyfin.Plugin.NeverFin.Tests;

public class LibraryTests
{
    /// <summary>"In your library" is said only when that very part is there.</summary>
    [Theory]
    [InlineData(1, 1, 0, 12, true)]
    [InlineData(1, 12, 12, 11, false)] // the first part does not mean that the second is there
    [InlineData(1, 13, 12, 11, true)]
    [InlineData(1, 24, 12, 11, false)]
    [InlineData(4, 20, 16, null, true)] // still airing: nobody knows how many
    [InlineData(0, 3, 0, 8, false)] // some special: it can be anything
    [InlineData(0, 9, 8, 2, true)]
    [InlineData(0, 9, 8, null, false)]
    public void IsPart(int season, int episode, int offset, int? episodes, bool expected) => Assert.Equal(expected, JellyfinLibrary.IsPart(season, episode, offset, episodes));
}

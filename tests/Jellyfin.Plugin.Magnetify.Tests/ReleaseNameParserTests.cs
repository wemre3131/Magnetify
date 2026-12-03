using Jellyfin.Plugin.Magnetify.Core;
using Xunit;

namespace Jellyfin.Plugin.Magnetify.Tests;

public sealed class ReleaseNameParserTests
{
    [Fact]
    public void ParsesSeasonEpisodeRelease()
    {
        var result = ReleaseNameParser.Parse("Show.Name.S02E05.1080p.WEB-DL.mkv");

        Assert.True(result.IsEpisode);
        Assert.Equal(2, result.Season);
        Assert.Equal(5, result.Episode);
        Assert.Equal("Show Name", result.Title);
        Assert.Null(result.Year);
    }

    [Fact]
    public void ParsesAbsoluteNumberedAnime()
    {
        var result = ReleaseNameParser.Parse("[SubsPlease] Sousou no Frieren - 12 (1080p) [ABC123].mkv", 1);

        Assert.True(result.IsEpisode);
        Assert.Equal(1, result.Season);
        Assert.Equal(12, result.Episode);
        Assert.Equal("Sousou no Frieren", result.Title);
    }

    [Fact]
    public void ParsesMovieYearAndCleansReleaseTags()
    {
        var title = ReleaseNameParser.CleanTitle("The.Matrix.1999.1080p.BluRay.x264.AAC.mkv");

        Assert.Equal("The Matrix 1999", title);
        Assert.Equal(1999, ReleaseNameParser.ParseYear("The.Matrix.1999.1080p.mkv"));
    }

    [Theory]
    [InlineData("Movie.Name.CD1.mkv", 1)]
    [InlineData("Movie Name - Part 2.avi", 2)]
    [InlineData("Movie.Name.Disc3.mp4", 3)]
    public void DetectsMultiPartMovies(string path, int expected)
    {
        Assert.Equal(expected, ReleaseNameParser.ParseMultiPart(path));
    }
}

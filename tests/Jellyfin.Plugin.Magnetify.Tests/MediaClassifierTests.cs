using Jellyfin.Plugin.Magnetify.Core;
using Jellyfin.Plugin.Magnetify.Models;
using Xunit;

namespace Jellyfin.Plugin.Magnetify.Tests;

public sealed class MediaClassifierTests
{
    [Fact]
    public void ASeasonPackIsASeries()
    {
        var files = new[]
        {
            new TorrentFileInfo(0, "Show/Season 01/Show.S01E01.mkv", 100),
            new TorrentFileInfo(1, "Show/Season 01/Show.S01E02.mkv", 110),
            new TorrentFileInfo(2, "Show/Season 01/Show.S01E02.en.srt", 2)
        };

        var result = MediaClassifier.Classify("Show.Complete.Season.1", files);

        Assert.Equal(EntryKind.Series, result.Kind);
        Assert.Equal(2, result.Files.Count(file => file.Role == EntryFileRole.Video));
        Assert.Contains(result.Files, file => file.Role == EntryFileRole.Subtitle);
        Assert.Equal("Show", result.SeriesName);
    }

    [Fact]
    public void AForcedMovieRemainsAUsableMovie()
    {
        var files = new[]
        {
            new TorrentFileInfo(0, "The.Matrix.1999.1080p.BluRay.mkv", 8_000),
            new TorrentFileInfo(1, "The.Matrix.1999.1080p.en.srt", 10)
        };

        var result = MediaClassifier.Classify(
            "The.Matrix.1999",
            files,
            EntryKind.Movie,
            "The Matrix");

        Assert.Equal(EntryKind.Movie, result.Kind);
        Assert.Equal("The Matrix", result.MovieTitle);
        Assert.Equal(1999, result.Year);
        Assert.Single(result.Files, file => file.Role == EntryFileRole.Video);
    }
}

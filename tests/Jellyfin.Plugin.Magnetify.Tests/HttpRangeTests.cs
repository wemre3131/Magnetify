using Jellyfin.Plugin.Magnetify.Core;
using Xunit;

namespace Jellyfin.Plugin.Magnetify.Tests;

public sealed class HttpRangeTests
{
    [Fact]
    public void NoHeaderReturnsTheWholeFile()
    {
        var result = HttpRange.Parse(null, 1000);

        Assert.NotNull(result);
        Assert.False(result!.IsPartial);
        Assert.Equal(0, result.Range.Start);
        Assert.Equal(999, result.Range.End);
        Assert.Equal(1000, result.Range.Length);
    }

    [Fact]
    public void ParsesAClosedRange()
    {
        var result = HttpRange.Parse("bytes=100-199", 1000);

        Assert.NotNull(result);
        Assert.True(result!.IsPartial);
        Assert.Equal(100, result.Range.Start);
        Assert.Equal(199, result.Range.End);
    }

    [Fact]
    public void ParsesOpenEndedAndSuffixRanges()
    {
        var open = HttpRange.Parse("bytes=900-", 1000);
        var suffix = HttpRange.Parse("bytes=-100", 1000);

        Assert.NotNull(open);
        Assert.Equal(900, open!.Range.Start);
        Assert.Equal(999, open.Range.End);

        Assert.NotNull(suffix);
        Assert.Equal(900, suffix!.Range.Start);
        Assert.Equal(999, suffix.Range.End);
    }

    [Fact]
    public void RejectsUnsatisfiableAndMalformedRanges()
    {
        Assert.Null(HttpRange.Parse("bytes=1000-", 1000));
        Assert.Null(HttpRange.Parse("items=0-100", 1000));
        Assert.Null(HttpRange.Parse("bytes=abc-def", 1000));
    }
}

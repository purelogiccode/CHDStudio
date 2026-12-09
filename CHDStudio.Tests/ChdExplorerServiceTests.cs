using CHDStudio.Services;
using VideoGameFileSystemParser.Models;

namespace CHDStudio.Tests;

/// <summary>
///     Tests for the CHD explorer's extraction diagnostics (bug 70889: a file entry read returned
///     zero bytes and the extractor only reported the byte counts).
/// </summary>
public class ChdExplorerServiceTests
{
    [Fact]
    public void DescribeShortRead_ZeroBytesNamesTheEntryAndSuggestsAnotherParser()
    {
        var entry = new FileEntry
        {
            Name = "CDDA9",
            Lba = 1234,
            Size = 13_414_400
        };

        var message = ChdExplorerService.DescribeShortRead(entry, 0, 4_000_000_000);

        Assert.Contains("CDDA9", message, StringComparison.Ordinal);
        Assert.Contains("1234", message, StringComparison.Ordinal);
        Assert.Contains("13414400", message, StringComparison.Ordinal);
        Assert.Contains("Try another file system parser", message, StringComparison.Ordinal);
        Assert.Contains("truncated or damaged", message, StringComparison.Ordinal);
    }

    [Fact]
    public void DescribeShortRead_PartialBytesKeepsTheCounts()
    {
        var entry = new FileEntry
        {
            Name = "MOVIE.PSS",
            Lba = 500,
            Size = 4096
        };

        var message = ChdExplorerService.DescribeShortRead(entry, 2048, 4096);

        Assert.Contains("expected 4096 bytes, got 2048", message, StringComparison.Ordinal);
        Assert.Contains("MOVIE.PSS", message, StringComparison.Ordinal);
    }
}

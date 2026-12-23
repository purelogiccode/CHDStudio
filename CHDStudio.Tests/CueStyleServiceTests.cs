using CHDSharp.Models;
using CHDStudio.Services;

namespace CHDStudio.Tests;

/// <summary>Tests for CUE style detection, hashing and conversion helpers.</summary>
public class CueStyleServiceTests : IDisposable
{
    private readonly string _tempDir;

    public CueStyleServiceTests()
    {
        _tempDir = Path.Join(Path.GetTempPath(), $"CueStyleServiceTests_{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempDir);
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_tempDir))
                Directory.Delete(_tempDir, true);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            /* ignore */
        }

        GC.SuppressFinalize(this);
    }

    private string PathFor(string name)
    {
        return Path.Join(_tempDir, name);
    }

    private const string RedumpCue =
        "FILE \"disc.bin\" BINARY\r\n  TRACK 01 MODE1/2352\r\n    INDEX 01 00:00:00\r\n";

    [Fact]
    public void MatchIdentifiesEachStyleFromItsNormalizedHash()
    {
        foreach (var style in new[] { CueStyle.Chdman, CueStyle.Redump, CueStyle.RedumpCatalog })
        {
            var expected = CueStyleService.ComputeHash(RedumpCue, style);
            var result = CueStyleService.Match(RedumpCue, expected.ToUpperInvariant());

            Assert.Equal(style, result.Style);
            Assert.Equal(expected, result.Hash);
            Assert.NotNull(result.CueData);
            Assert.Contains(
                CueStyleService.DescribeStyle(style),
                CueStyleService.DescribeMatch(result, expected),
                StringComparison.Ordinal
            );
        }
    }

    [Fact]
    public void MatchReturnsNoStyleWhenHashDoesNotMatch()
    {
        var result = CueStyleService.Match(RedumpCue, new string('0', 40));

        Assert.Null(result.Style);
        Assert.Null(result.CueData);
        Assert.Contains(
            "No style matched",
            CueStyleService.DescribeMatch(result, new string('0', 40)),
            StringComparison.Ordinal
        );
    }

    [Fact]
    public void ConvertProducesStyleSpecificFileNameAndCatalog()
    {
        var chdman = CueStyleService.Convert(RedumpCue, CueStyle.Chdman);
        var redump = CueStyleService.Convert(chdman, CueStyle.Redump);
        var catalog = CueStyleService.Convert(RedumpCue, CueStyle.RedumpCatalog);

        Assert.Contains("FILE \"disc (Track 1).bin\" BINARY", chdman, StringComparison.Ordinal);
        Assert.Contains("FILE \"disc.bin\" BINARY", redump, StringComparison.Ordinal);
        Assert.StartsWith("CATALOG 0000000000000\r\n", catalog, StringComparison.Ordinal);
    }

    [Fact]
    public void ConvertForSaveKeepsOriginalBinReferenceWhenRenamedFileIsMissing()
    {
        var outputPath = PathFor("disc_chdman.cue");

        var converted = CueStyleService.ConvertForSave(
            RedumpCue,
            outputPath,
            CueStyle.Chdman,
            out var preserved
        );

        Assert.Equal("disc.bin", preserved);
        Assert.Contains("FILE \"disc.bin\" BINARY", converted, StringComparison.Ordinal);
        Assert.DoesNotContain("(Track 1)", converted, StringComparison.Ordinal);
    }

    [Fact]
    public void ConvertForSaveUsesRenamedReferenceWhenFileExists()
    {
        var outputPath = PathFor("disc_chdman_exists.cue");
        File.WriteAllBytes(PathFor("disc (Track 1).bin"), [1, 2, 3]);

        var converted = CueStyleService.ConvertForSave(
            RedumpCue,
            outputPath,
            CueStyle.Chdman,
            out var preserved
        );

        Assert.Null(preserved);
        Assert.Contains("FILE \"disc (Track 1).bin\" BINARY", converted, StringComparison.Ordinal);
    }

    [Fact]
    public void ConvertFileAndSaveConvertedFileRoundTrip()
    {
        var cuePath = PathFor("disc.cue");
        var outputPath = PathFor("converted.cue");
        File.WriteAllText(cuePath, RedumpCue);

        CueStyleService.SaveConvertedFile(cuePath, CueStyle.RedumpCatalog, outputPath);

        var converted = File.ReadAllText(outputPath);
        Assert.StartsWith("CATALOG 0000000000000", converted, StringComparison.Ordinal);
        Assert.Equal(CueStyleService.ConvertFile(cuePath, CueStyle.RedumpCatalog), converted);
    }
}

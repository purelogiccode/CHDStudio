using CHDStudio.Services;
using CHDStudio.Utilities;
using CHDSharp;
using CHDSharp.Models;

namespace CHDStudio.Tests;

/// <summary>
///     Tests for the verification checksum report writer.
/// </summary>
public class ChdChecksumReportTests : IDisposable
{
    private readonly string _tempDir;

    public ChdChecksumReportTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), $"ChdChecksumReportTests_{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempDir);
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_tempDir)) Directory.Delete(_tempDir, true);
        }
        catch
        {
            /* ignore */
        }

        GC.SuppressFinalize(this);
    }

    private string PathFor(string name)
    {
        return Path.Combine(_tempDir, name);
    }

    [Fact]
    public void Write_CdReportHasWholeImageAndPerTrackHashes()
    {
        File.WriteAllBytes(PathFor("game.bin"), new byte[2352 * 5]);
        var cuePath = PathFor("game.cue");
        File.WriteAllText(
            cuePath,
            "FILE \"game.bin\" BINARY\n  TRACK 01 MODE1/2352\n    INDEX 01 00:00:00\n"
        );
        var chdPath = PathFor("game.chd");
        ChdSharpEncoderService.Encode(
            "createcd",
            cuePath,
            chdPath,
            false,
            2,
            CancellationToken.None
        );

        var reportPath = ChdChecksumReport.Write(chdPath, null, CancellationToken.None);

        // The top SHA-1/SHA-256 must be the hashes of the whole decompressed image, not the CHD
        // header's combined hash (which differs for V4/V5).
        var wholeImage = Chd
            .ComputeHashes(
                chdPath,
                ChdHashType.Sha1 | ChdHashType.Sha256,
                null,
                false,
                null,
                CancellationToken.None
            )
            .First();
        var wholeImageSha1 = wholeImage.ToHex(ChdHashType.Sha1);
        var wholeImageSha256 = wholeImage.ToHex(ChdHashType.Sha256);

        Assert.Equal(Path.ChangeExtension(chdPath, ChdChecksumReport.ReportExtension), reportPath);
        var report = File.ReadAllText(reportPath);
        Assert.Contains($"SHA-1:      {wholeImageSha1}", report, StringComparison.Ordinal);
        Assert.Contains($"SHA-256:    {wholeImageSha256}", report, StringComparison.Ordinal);
        Assert.Contains("Track 01", report, StringComparison.Ordinal);
        Assert.Contains("    SHA-256: ", report, StringComparison.Ordinal);
        Assert.Contains("CRC-32:", report, StringComparison.Ordinal);
        Assert.Contains("XXH3-64:", report, StringComparison.Ordinal);
    }

    [Fact]
    public void Write_DvdReportHasWholeImageHashesAndNoTracks()
    {
        File.WriteAllBytes(PathFor("disc.iso"), new byte[2048 * 20]);
        var chdPath = PathFor("disc.chd");
        ChdSharpEncoderService.Encode(
            "createdvd",
            PathFor("disc.iso"),
            chdPath,
            false,
            2,
            CancellationToken.None
        );

        var reportPath = ChdChecksumReport.Write(chdPath, null, CancellationToken.None);

        var report = File.ReadAllText(reportPath);
        Assert.DoesNotContain("Track 01", report, StringComparison.Ordinal);
        Assert.DoesNotContain("(not available)", report, StringComparison.Ordinal);
        Assert.Contains("SHA-256:", report, StringComparison.Ordinal);
        Assert.Contains("CRC-32:", report, StringComparison.Ordinal);
        Assert.Contains("XXH3-64:", report, StringComparison.Ordinal);
    }
}

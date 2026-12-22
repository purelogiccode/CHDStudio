using CHDStudio.Services;
using CHDStudio.Utilities;

namespace CHDStudio.Tests;

/// <summary>
///     Tests for the Explorer's Image Info report builder.
/// </summary>
public class ChdInfoReportTests : IDisposable
{
    private readonly string _tempDir;

    public ChdInfoReportTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), $"ChdInfoReportTests_{Guid.NewGuid():N}");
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
    public void Build_ReportsCdHeaderTracksMetadataAndHunks()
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

        var report = ChdInfoReport.Build(chdPath);

        Assert.Contains("Version:     V5", report, StringComparison.Ordinal);
        Assert.Contains("Type:        CD", report, StringComparison.Ordinal);
        Assert.Contains("Metadata:", report, StringComparison.Ordinal);
        Assert.Contains("Tracks:", report, StringComparison.Ordinal);
        Assert.Contains("Hunks:", report, StringComparison.Ordinal);
        Assert.Contains("SHA-1:", report, StringComparison.Ordinal);
    }

    [Fact]
    public void Build_ReportsDvdWholeImageWithoutTracks()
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

        var report = ChdInfoReport.Build(chdPath);

        Assert.Contains("Type:        DVD", report, StringComparison.Ordinal);
        Assert.DoesNotContain("Tracks:", report, StringComparison.Ordinal);
    }

    [Fact]
    public void Build_UnreadableHeaderIsReportedNotThrown()
    {
        var path = PathFor("garbage.chd");
        File.WriteAllBytes(path, new byte[1024]);

        var report = ChdInfoReport.Build(path);

        Assert.Contains("could not be read", report, StringComparison.Ordinal);
    }

    [Fact]
    public void Build_ReportsRicherHeaderAndHunkDetails()
    {
        File.WriteAllBytes(PathFor("details.iso"), new byte[2048 * 64]);
        var chdPath = PathFor("details.chd");
        ChdSharpEncoderService.Encode(
            "createdvd",
            PathFor("details.iso"),
            chdPath,
            false,
            2,
            CancellationToken.None
        );

        var report = ChdInfoReport.Build(chdPath);

        Assert.Contains("Raw SHA-1:", report, StringComparison.Ordinal);
        Assert.Contains("Unit count:", report, StringComparison.Ordinal);
        Assert.Contains("Map offset:", report, StringComparison.Ordinal);
        Assert.Contains("Hunks:", report, StringComparison.Ordinal);
        Assert.Contains("Codecs:", report, StringComparison.Ordinal);
    }

    [Fact]
    public void Build_ReportsImageFlagsAndDecodedIdentKeyCisMetadata()
    {
        File.WriteAllBytes(PathFor("rich.iso"), new byte[2048 * 8]);
        var chdPath = PathFor("rich.chd");
        ChdSharpEncoderService.Encode(
            "createdvd",
            PathFor("rich.iso"),
            chdPath,
            false,
            2,
            CancellationToken.None
        );

        var ident = new byte[512];
        WriteAtaString(ident, 27, 20, "WDC WD400");
        WriteAtaString(ident, 10, 10, "WD-ABC12345");
        WriteAtaString(ident, 23, 4, "01.02");
        WriteUInt16(ident, 1, 100);
        WriteUInt16(ident, 3, 16);
        WriteUInt16(ident, 6, 63);
        WriteUInt16(ident, 49, 0x0200);
        WriteUInt32(ident, 60, 123456);
        ChdMetadataService.SetEntry(chdPath, "IDNT", ident, 0, true);
        ChdMetadataService.SetEntry(chdPath, "KEY ", [0x01, 0xAB, 0xCD, 0xEF], 0, true);
        ChdMetadataService.SetEntry(chdPath, "CIS ", [0x01, 0x03, 0x41, 0x42], 0, true);

        var report = ChdInfoReport.Build(chdPath);

        Assert.Contains("Image flags: DVD", report, StringComparison.Ordinal);
        Assert.Contains("V5 has no on-disk header flags", report, StringComparison.Ordinal);
        Assert.Contains("ATA IDENTIFY (IDNT):", report, StringComparison.Ordinal);
        Assert.Contains("WDC WD400", report, StringComparison.Ordinal);
        Assert.Contains("WD-ABC12345", report, StringComparison.Ordinal);
        Assert.Contains("Firmware:    01.02", report, StringComparison.Ordinal);
        Assert.Contains(
            "100 cylinders, 16 heads, 63 sectors/track",
            report,
            StringComparison.Ordinal
        );
        Assert.Contains("LBA28 sectors: 123,456", report, StringComparison.Ordinal);
        Assert.Contains("KEY (encryption key):", report, StringComparison.Ordinal);
        Assert.Contains("01ABCDEF", report, StringComparison.Ordinal);
        Assert.Contains("PCMCIA CIS:", report, StringComparison.Ordinal);
        Assert.Contains("01034142", report, StringComparison.Ordinal);
    }

    private static void WriteAtaString(
        byte[] data,
        int startWord,
        int wordCount,
        string value
    )
    {
        var chars = value.PadRight(wordCount * 2).ToCharArray();
        var offset = startWord * 2;
        for (var index = 0; index < wordCount; index++)
        {
            data[offset + (index * 2)] = (byte)chars[index * 2 + 1];
            data[offset + (index * 2) + 1] = (byte)chars[index * 2];
        }
    }

    private static void WriteUInt16(byte[] data, int wordIndex, ushort value)
    {
        var offset = wordIndex * 2;
        data[offset] = (byte)(value & 0xFF);
        data[offset + 1] = (byte)(value >> 8);
    }

    private static void WriteUInt32(byte[] data, int wordIndex, uint value)
    {
        WriteUInt16(data, wordIndex, (ushort)(value & 0xFFFF));
        WriteUInt16(data, wordIndex + 1, (ushort)(value >> 16));
    }
}

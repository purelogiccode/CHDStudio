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
    public void Build_ReportsRawChdAsRawAndLaserDiscByMetadata()
    {
        var rawInput = PathFor("raw-report.bin");
        File.WriteAllBytes(rawInput, new byte[4096 * 4]);
        var rawPath = PathFor("raw-report.chd");
        ChdSharpEncoderService.Encode(
            "createraw",
            rawInput,
            rawPath,
            false,
            2,
            CancellationToken.None
        );

        var rawReport = ChdInfoReport.Build(rawPath);

        Assert.Contains("Type:        Raw", rawReport, StringComparison.Ordinal);
        Assert.Contains("Image flags: raw", rawReport, StringComparison.Ordinal);
        Assert.DoesNotContain("A/V (laserdisc)", rawReport, StringComparison.Ordinal);

        var aviPath = Path.Join(
            AppContext.BaseDirectory,
            "Fixtures",
            "laserdisc-small.avi"
        );
        Assert.True(File.Exists(aviPath), $"AVI fixture missing: {aviPath}");
        var laserDiscPath = PathFor("laserdisc-report.chd");
        ChdSharpEncoderService.Encode(
            "createld",
            aviPath,
            laserDiscPath,
            false,
            2,
            CancellationToken.None
        );

        var laserDiscReport = ChdInfoReport.Build(laserDiscPath);

        Assert.Contains("Type:        A/V (laserdisc)", laserDiscReport, StringComparison.Ordinal);
        Assert.Contains(
            "Image flags: A/V (laserdisc)",
            laserDiscReport,
            StringComparison.Ordinal
        );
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

    [Fact]
    public void Build_ReportsTrackLbaMsfAndDecodedLaserdiscMetadata()
    {
        File.WriteAllBytes(PathFor("tracks.bin"), new byte[2352 * 8]);
        var cuePath = PathFor("tracks.cue");
        File.WriteAllText(
            cuePath,
            "FILE \"tracks.bin\" BINARY\n  TRACK 01 MODE1/2352\n    INDEX 01 00:00:00\n"
        );
        var chdPath = PathFor("tracks.chd");
        ChdSharpEncoderService.Encode(
            "createcd",
            cuePath,
            chdPath,
            false,
            2,
            CancellationToken.None
        );
        ChdMetadataService.SetEntry(
            chdPath,
            "AVAV",
            "FPS:29.970000 WIDTH:720 HEIGHT:480 INTERLACED:1 CHANNELS:2 SAMPLERATE:48000\0"u8.ToArray(),
            0,
            true
        );
        var avld = new byte[32];
        avld[3] = 1;
        avld[4] = 0x12;
        avld[5] = 0x34;
        avld[6] = 0x56;
        avld[16] = 0;
        avld[17] = 0;
        avld[18] = 1;
        avld[23] = 0xAB;
        avld[24] = 0xCD;
        avld[25] = 0xEF;
        avld[29] = 0xAB;
        avld[30] = 0xCD;
        avld[31] = 0xEF;
        ChdMetadataService.SetEntry(chdPath, "AVLD", avld, 0, false);

        var report = ChdInfoReport.Build(chdPath);

        Assert.Contains("LBA 0 (00:02:00)", report, StringComparison.Ordinal);
        Assert.Contains("Laserdisc metadata:", report, StringComparison.Ordinal);
        Assert.Contains("AVAV (A/V parameters):", report, StringComparison.Ordinal);
        Assert.Contains("FPS:         29.970000", report, StringComparison.Ordinal);
        Assert.Contains("Resolution:  720x480", report, StringComparison.Ordinal);
        Assert.Contains("Interlaced:  yes", report, StringComparison.Ordinal);
        Assert.Contains("Channels:    2", report, StringComparison.Ordinal);
        Assert.Contains("Sample rate: 48000 Hz", report, StringComparison.Ordinal);
        Assert.Contains("AVLD (laserdisc VBI):", report, StringComparison.Ordinal);
        Assert.Contains("Records:     2 frame(s) (32 bytes)", report, StringComparison.Ordinal);
        Assert.Contains("Frame range: 0..1", report, StringComparison.Ordinal);
        Assert.Contains("White flag:  1 of 2 frames", report, StringComparison.Ordinal);
        Assert.Contains("line16=0x123456", report, StringComparison.Ordinal);
        Assert.Contains("line17/18=0xABCDEF", report, StringComparison.Ordinal);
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

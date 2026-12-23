using CHDSharp;
using CHDSharp.Models;
using CHDStudio.Models;
using CHDStudio.Services;

namespace CHDStudio.Tests;

/// <summary>
///     Tests for CD/GD-ROM extraction layouts: single-BIN CUE, split-BIN CUE, GD-ROM Redump
///     CUE/BIN, GDI and cdrdao TOC, including raw-frame output.
/// </summary>
public class ChdExtractionServiceTests : IDisposable
{
    private readonly string _tempDir;

    public ChdExtractionServiceTests()
    {
        _tempDir = Path.Join(
            Path.GetTempPath(),
            $"ChdExtractionServiceTests_{Guid.NewGuid():N}"
        );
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

    private string CreateCdChd()
    {
        File.WriteAllBytes(PathFor("data.bin"), PatternedBytes(2352 * 8));
        File.WriteAllBytes(PathFor("audio.bin"), PatternedBytes(2352 * 12));
        var cuePath = PathFor("game.cue");
        File.WriteAllText(
            cuePath,
            "FILE \"data.bin\" BINARY\n"
                + "  TRACK 01 MODE1/2352\n"
                + "    INDEX 01 00:00:00\n"
                + "FILE \"audio.bin\" BINARY\n"
                + "  TRACK 02 AUDIO\n"
                + "    INDEX 00 00:00:00\n"
                + "    INDEX 01 00:00:02\n"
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
        return chdPath;
    }

    private string CreateGdRomChd()
    {
        File.WriteAllBytes(PathFor("track01.bin"), new byte[2352 * 450]);
        File.WriteAllBytes(PathFor("track02.bin"), new byte[2352 * 676]);
        File.WriteAllBytes(PathFor("track03.bin"), PatternedBytes(2352 * 100));
        var cuePath = PathFor("dreamcast.cue");
        File.WriteAllText(
            cuePath,
            "REM SINGLE-DENSITY AREA\n"
                + "FILE \"track01.bin\" BINARY\n"
                + "  TRACK 01 MODE1/2352\n"
                + "    INDEX 01 00:00:00\n"
                + "FILE \"track02.bin\" BINARY\n"
                + "  TRACK 02 AUDIO\n"
                + "    INDEX 00 00:00:00\n"
                + "    INDEX 01 00:02:00\n"
                + "REM HIGH-DENSITY AREA\n"
                + "FILE \"track03.bin\" BINARY\n"
                + "  TRACK 04 MODE1/2352\n"
                + "    INDEX 01 00:00:00\n"
        );
        var chdPath = PathFor("dreamcast.chd");
        ChdSharpEncoderService.Encode(
            "createcd",
            cuePath,
            chdPath,
            false,
            2,
            CancellationToken.None
        );
        return chdPath;
    }

    private static byte[] PatternedBytes(int length)
    {
        var data = new byte[length];
        for (var i = 0; i < data.Length; i++)
            data[i] = (byte)(i % 251);
        return data;
    }

    private static ChdFile Open(string chdPath)
    {
        var error = ChdFile.Open(chdPath, out var chd);
        Assert.Equal(ChdError.Chderrnone, error);
        Assert.NotNull(chd);
        return chd;
    }

    [Fact]
    public void ExtractSingleCd_Cooked_ProducesSingleBinAndCue()
    {
        var chdPath = CreateCdChd();
        using var chd = Open(chdPath);
        var outputDir = PathFor("single-cooked");
        Directory.CreateDirectory(outputDir);

        var created = ChdExtractionService.ExtractCdToDirectory(
            chd,
            ChdExtractionLayout.SingleCd,
            rawFrames: false,
            outputDir,
            "disc",
            null,
            CancellationToken.None
        );

        Assert.Equal(2, created.Count);
        var binPath = Path.Join(outputDir, "disc.bin");
        var cuePath = Path.Join(outputDir, "disc.cue");
        Assert.True(File.Exists(binPath));
        Assert.True(File.Exists(cuePath));
        Assert.Contains("FILE \"disc.bin\" BINARY", File.ReadAllText(cuePath), StringComparison.Ordinal);
        Assert.Equal(
            chd.Tracks!.Sum(static track => (long)track.Frames * track.DataSize),
            new FileInfo(binPath).Length
        );
    }

    [Fact]
    public void ExtractSingleCd_RawFrames_WritesFullFrames()
    {
        var chdPath = CreateCdChd();
        using var chd = Open(chdPath);
        var outputDir = PathFor("single-raw");
        Directory.CreateDirectory(outputDir);

        ChdExtractionService.ExtractCdToDirectory(
            chd,
            ChdExtractionLayout.SingleCd,
            rawFrames: true,
            outputDir,
            "disc",
            null,
            CancellationToken.None
        );

        Assert.Equal(
            checked((long)chd.TotalBytes),
            new FileInfo(Path.Join(outputDir, "disc.bin")).Length
        );
    }

    [Fact]
    public void ExtractSplitCd_Cooked_WritesPerTrackFilesAndMultiFileCue()
    {
        var chdPath = CreateCdChd();
        using var chd = Open(chdPath);
        var outputDir = PathFor("split-cooked");
        Directory.CreateDirectory(outputDir);

        var created = ChdExtractionService.ExtractCdToDirectory(
            chd,
            ChdExtractionLayout.SplitCd,
            rawFrames: false,
            outputDir,
            "disc",
            null,
            CancellationToken.None
        );

        Assert.Equal(3, created.Count);
        var cuePath = Path.Join(outputDir, "disc.cue");
        var cue = File.ReadAllText(cuePath);
        Assert.Contains("FILE \"disc01.bin\" BINARY", cue, StringComparison.Ordinal);
        Assert.Contains("FILE \"disc02.bin\" BINARY", cue, StringComparison.Ordinal);
        Assert.Contains("TRACK 01 MODE1/2352", cue, StringComparison.Ordinal);
        Assert.Contains("TRACK 02 AUDIO", cue, StringComparison.Ordinal);
        Assert.Equal(
            (long)chd.Tracks![0].Frames * chd.Tracks[0].DataSize,
            new FileInfo(Path.Join(outputDir, "disc01.bin")).Length
        );
        Assert.Equal(
            (long)chd.Tracks[1].Frames * chd.Tracks[1].DataSize,
            new FileInfo(Path.Join(outputDir, "disc02.bin")).Length
        );
        Assert.Equal(
            [Path.Join(outputDir, "disc01.bin"), Path.Join(outputDir, "disc02.bin")],
            ChdExtractionService.GetCueReferencedFiles(cuePath)
        );
    }

    [Fact]
    public void ExtractSplitCd_RawFrames_UsesFullUnitFrames()
    {
        var chdPath = CreateCdChd();
        using var chd = Open(chdPath);
        var outputDir = PathFor("split-raw");
        Directory.CreateDirectory(outputDir);

        ChdExtractionService.ExtractCdToDirectory(
            chd,
            ChdExtractionLayout.SplitCd,
            rawFrames: true,
            outputDir,
            "disc",
            null,
            CancellationToken.None
        );

        Assert.Equal(
            (chd.Tracks![0].Frames + chd.Tracks[0].ExtraFrames) * chd.UnitBytes,
            new FileInfo(Path.Join(outputDir, "disc01.bin")).Length
        );
        Assert.Equal(
            (chd.Tracks[1].Frames + chd.Tracks[1].ExtraFrames) * chd.UnitBytes,
            new FileInfo(Path.Join(outputDir, "disc02.bin")).Length
        );
    }

    [Fact]
    public void ExtractToc_ProducesTocDescriptorAndSingleBin()
    {
        var chdPath = CreateCdChd();
        using var chd = Open(chdPath);
        var outputDir = PathFor("toc");
        Directory.CreateDirectory(outputDir);

        var created = ChdExtractionService.ExtractCdToDirectory(
            chd,
            ChdExtractionLayout.Toc,
            rawFrames: false,
            outputDir,
            "disc",
            null,
            CancellationToken.None
        );

        Assert.Equal(2, created.Count);
        var tocPath = Path.Join(outputDir, "disc.toc");
        var binPath = Path.Join(outputDir, "disc.bin");
        Assert.True(File.Exists(tocPath));
        Assert.True(File.Exists(binPath));
        var toc = File.ReadAllText(tocPath);
        Assert.Contains("DATAFILE \"disc.bin\"", toc, StringComparison.Ordinal);
        Assert.Contains("// Track 1", toc, StringComparison.Ordinal);
        Assert.Contains("// Track 2", toc, StringComparison.Ordinal);
        Assert.Contains("TRACK MODE1_RAW", toc, StringComparison.Ordinal);
        Assert.Equal(
            chd.Tracks!.Sum(static track =>
                (long)track.Frames
                * (track.DataSize + (track.SubType != ChdSubType.None ? track.SubSize : 0))
            ),
            new FileInfo(binPath).Length
        );
    }

    [Fact]
    public void ExtractGdi_OnNonGdRomCd_ReportsWhyItCannotRun()
    {
        var chdPath = CreateCdChd();
        using var chd = Open(chdPath);
        var outputDir = PathFor("gdi-error");
        Directory.CreateDirectory(outputDir);

        var error = Assert.Throws<InvalidDataException>(() =>
            ChdExtractionService.ExtractCdToDirectory(
                chd,
                ChdExtractionLayout.Gdi,
                rawFrames: false,
                outputDir,
                "disc",
                null,
                CancellationToken.None
            )
        );
        Assert.Contains("GD-ROM", error.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void ExtractGdi_WithRawFrames_RejectsInsteadOfWritingMismatchedDescriptor()
    {
        var chdPath = CreateGdRomChd();
        using var chd = Open(chdPath);
        var outputDir = PathFor("gdi-raw");
        Directory.CreateDirectory(outputDir);

        var error = Assert.Throws<InvalidDataException>(() =>
            ChdExtractionService.ExtractCdToDirectory(
                chd,
                ChdExtractionLayout.Gdi,
                rawFrames: true,
                outputDir,
                "dreamcast",
                null,
                CancellationToken.None
            )
        );

        Assert.Contains("raw", error.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("GDI", error.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Empty(Directory.GetFiles(outputDir));
    }

    [Fact]
    public void ExtractGdi_OnGdRom_ProducesDescriptorAndTrackFiles()
    {
        var chdPath = CreateGdRomChd();
        using var chd = Open(chdPath);
        var outputDir = PathFor("gdi");
        Directory.CreateDirectory(outputDir);

        var created = ChdExtractionService.ExtractCdToDirectory(
            chd,
            ChdExtractionLayout.Gdi,
            rawFrames: false,
            outputDir,
            "dreamcast",
            null,
            CancellationToken.None
        );

        Assert.Equal(4, created.Count);
        var gdiPath = Path.Join(outputDir, "dreamcast.gdi");
        Assert.True(File.Exists(gdiPath));
        Assert.StartsWith("3\r\n", File.ReadAllText(gdiPath), StringComparison.Ordinal);
        Assert.All(created, path => Assert.True(new FileInfo(path).Length > 0));
    }

    [Fact]
    public void ExtractSingleCd_RedumpCatalogStyle_AddsCatalogAndKeepsBinReference()
    {
        var chdPath = CreateCdChd();
        using var chd = Open(chdPath);
        var outputDir = PathFor("single-redump-catalog");
        Directory.CreateDirectory(outputDir);

        ChdExtractionService.ExtractCdToDirectory(
            chd,
            ChdExtractionLayout.SingleCd,
            rawFrames: false,
            outputDir,
            "disc",
            null,
            CancellationToken.None,
            ChdCueStyle.RedumpCatalog
        );

        var cue = File.ReadAllText(Path.Join(outputDir, "disc.cue"));
        Assert.StartsWith("CATALOG 0000000000000\r\n", cue, StringComparison.Ordinal);
        Assert.Contains("FILE \"disc.bin\" BINARY", cue, StringComparison.Ordinal);
    }

    [Fact]
    public void ExtractSplitCd_RedumpCatalogStyle_AddsCatalogToMultiFileCue()
    {
        var chdPath = CreateCdChd();
        using var chd = Open(chdPath);
        var outputDir = PathFor("split-redump-catalog");
        Directory.CreateDirectory(outputDir);

        ChdExtractionService.ExtractCdToDirectory(
            chd,
            ChdExtractionLayout.SplitCd,
            rawFrames: false,
            outputDir,
            "disc",
            null,
            CancellationToken.None,
            ChdCueStyle.RedumpCatalog
        );

        var cue = File.ReadAllText(Path.Join(outputDir, "disc.cue"));
        Assert.StartsWith("CATALOG 0000000000000\r\n", cue, StringComparison.Ordinal);
        Assert.Contains("FILE \"disc01.bin\" BINARY", cue, StringComparison.Ordinal);
        Assert.Contains("FILE \"disc02.bin\" BINARY", cue, StringComparison.Ordinal);
    }

    [Fact]
    public void ApplyCueStyle_ChdmanSingleFileDoesNotRenameReference()
    {
        const string singleTrack =
            "FILE \"disc.bin\" BINARY\r\n  TRACK 01 MODE1/2352\r\n    INDEX 01 00:00:00\r\n";
        var applied = ChdExtractionService.ApplyCueStyle(singleTrack, ChdCueStyle.Chdman);

        Assert.Equal(singleTrack, applied);
        Assert.Equal(
            CueStyle.RedumpCatalog,
            ChdExtractionService.MapCueStyle(ChdCueStyle.RedumpCatalog)
        );
    }

    [Fact]
    public void ExtractGdRomCue_Cooked_ProducesRedumpCueAndSequentialTrackFiles()
    {
        var chdPath = CreateGdRomChd();
        using var chd = Open(chdPath);
        Assert.True(chd.IsGdRom);
        var outputDir = PathFor("gdrom-cue");
        Directory.CreateDirectory(outputDir);

        var created = ChdExtractionService.ExtractCdToDirectory(
            chd,
            ChdExtractionLayout.GdRomCue,
            rawFrames: false,
            outputDir,
            "dreamcast",
            null,
            CancellationToken.None
        );

        Assert.Equal(4, created.Count);
        var cuePath = Path.Join(outputDir, "dreamcast.cue");
        Assert.True(File.Exists(cuePath));
        Assert.True(File.Exists(Path.Join(outputDir, "dreamcast01.bin")));
        Assert.True(File.Exists(Path.Join(outputDir, "dreamcast02.bin")));
        Assert.True(File.Exists(Path.Join(outputDir, "dreamcast03.bin")));
        Assert.False(File.Exists(Path.Join(outputDir, "dreamcast04.bin")));
        Assert.All(
            new[]
            {
                Path.Join(outputDir, "dreamcast01.bin"),
                Path.Join(outputDir, "dreamcast02.bin"),
                Path.Join(outputDir, "dreamcast03.bin")
            },
            path => Assert.True(new FileInfo(path).Length > 0)
        );

        var cue = File.ReadAllText(cuePath);
        Assert.Contains("REM SINGLE-DENSITY AREA", cue, StringComparison.Ordinal);
        Assert.Contains("REM HIGH-DENSITY AREA", cue, StringComparison.Ordinal);
        Assert.Contains("TRACK 01 MODE1/2352", cue, StringComparison.Ordinal);
        Assert.Contains("TRACK 02 AUDIO", cue, StringComparison.Ordinal);
        Assert.Contains("TRACK 03 MODE1/2352", cue, StringComparison.Ordinal);
        Assert.DoesNotContain("TRACK 04", cue, StringComparison.Ordinal);
        Assert.Equal(3, ChdExtractionService.GetCueReferencedFiles(cuePath).Count);
    }

    [Fact]
    public void ExtractGdRomCue_RawFrames_UsesRedumpTrackBoundaries()
    {
        var chdPath = CreateGdRomChd();
        using var chd = Open(chdPath);
        Assert.True(chd.IsGdRom);
        var outputDir = PathFor("gdrom-cue-raw");
        Directory.CreateDirectory(outputDir);

        var created = ChdExtractionService.ExtractCdToDirectory(
            chd,
            ChdExtractionLayout.GdRomCue,
            rawFrames: true,
            outputDir,
            "dreamcast",
            null,
            CancellationToken.None
        );

        Assert.Equal(4, created.Count);
        var track1 = Path.Join(outputDir, "dreamcast01.bin");
        var track2 = Path.Join(outputDir, "dreamcast02.bin");
        var track3 = Path.Join(outputDir, "dreamcast03.bin");
        Assert.Equal(450L * 2448, new FileInfo(track1).Length);
        Assert.Equal(676L * 2448, new FileInfo(track2).Length);
        Assert.Equal(100L * 2448, new FileInfo(track3).Length);
        var track3Bytes = File.ReadAllBytes(track3);
        var sourceTrack3 = File.ReadAllBytes(PathFor("track03.bin"));
        Assert.Equal(
            sourceTrack3.AsSpan(0, 2352).ToArray(),
            track3Bytes.AsSpan(0, 2352).ToArray()
        );
        Assert.Equal(
            sourceTrack3.AsSpan(2352, 2352).ToArray(),
            track3Bytes.AsSpan(2448, 2352).ToArray()
        );
    }

    [Theory]
    [InlineData((int)ChdExtractionFormat.Cd, "extractcd", false, (int)ChdExtractionLayout.SingleCd)]
    [InlineData((int)ChdExtractionFormat.Cd, "extractcd", true, (int)ChdExtractionLayout.GdRomCue)]
    [InlineData((int)ChdExtractionFormat.CdSplit, "extractcd", false, (int)ChdExtractionLayout.SplitCd)]
    [InlineData((int)ChdExtractionFormat.CdSplit, "extractcd", true, (int)ChdExtractionLayout.GdRomCue)]
    [InlineData((int)ChdExtractionFormat.Gdi, "extractcd", true, (int)ChdExtractionLayout.Gdi)]
    [InlineData((int)ChdExtractionFormat.Toc, "extractcd", false, (int)ChdExtractionLayout.Toc)]
    [InlineData((int)ChdExtractionFormat.Auto, "extractcd", false, (int)ChdExtractionLayout.SingleCd)]
    [InlineData((int)ChdExtractionFormat.Auto, "extractcd", true, (int)ChdExtractionLayout.Gdi)]
    public void ResolveLayout_MapsSelectionAndGdRom(
        int formatValue,
        string command,
        bool isGdRom,
        int expectedValue
    )
    {
        Assert.Equal(
            (ChdExtractionLayout)expectedValue,
            ChdExtractionService.ResolveLayout(
                (ChdExtractionFormat)formatValue,
                command,
                isGdRom
            )
        );
    }

    [Fact]
    public void BuildSplitCueSheet_FormatsPregapsPostgapAndTracks()
    {
        var tracks = new[]
        {
            new ChdTrackInfo
            {
                TrackNumber = 1,
                TrackType = ChdTrackType.Mode1Raw,
                DataSize = 2352,
                Frames = 100
            },
            new ChdTrackInfo
            {
                TrackNumber = 2,
                TrackType = ChdTrackType.Audio,
                DataSize = 2352,
                Frames = 50,
                PreGap = 150
            },
            new ChdTrackInfo
            {
                TrackNumber = 4,
                TrackType = ChdTrackType.Mode1Raw,
                DataSize = 2352,
                Frames = 25,
                PreGap = 75,
                PreGapDataSize = 2352,
                PostGap = 150
            }
        };

        var cue = ChdExtractionService.BuildSplitCueSheet(
            tracks,
            ["disc01.bin", "disc02.bin", "disc03.bin"]
        );

        Assert.Contains("FILE \"disc01.bin\" BINARY", cue, StringComparison.Ordinal);
        Assert.Contains("  TRACK 01 MODE1/2352", cue, StringComparison.Ordinal);
        Assert.Contains("    INDEX 01 00:00:00", cue, StringComparison.Ordinal);
        Assert.Contains("  TRACK 02 AUDIO", cue, StringComparison.Ordinal);
        Assert.Contains("    PREGAP 00:02:00", cue, StringComparison.Ordinal);
        Assert.Contains("  TRACK 03 MODE1/2352", cue, StringComparison.Ordinal);
        Assert.Contains("    INDEX 00 00:00:00", cue, StringComparison.Ordinal);
        Assert.Contains("    INDEX 01 00:01:00", cue, StringComparison.Ordinal);
        Assert.Contains("    POSTGAP 00:02:00", cue, StringComparison.Ordinal);
        Assert.DoesNotContain("TRACK 04", cue, StringComparison.Ordinal);
        Assert.Throws<ArgumentException>(() =>
            ChdExtractionService.BuildSplitCueSheet(tracks, ["only-one.bin"])
        );
    }

    [Fact]
    public void GetCueReferencedFiles_ReadsQuotedAndUnquotedNames()
    {
        var subDir = PathFor("cue-refs");
        Directory.CreateDirectory(subDir);
        var cuePath = Path.Join(subDir, "disc.cue");
        File.WriteAllText(
            cuePath,
            "FILE \"track 1.bin\" BINARY\n"
                + "  TRACK 01 MODE1/2352\n"
                + "    INDEX 01 00:00:00\n"
                + "FILE track2.bin BINARY\n"
                + "  TRACK 02 AUDIO\n"
                + "    INDEX 01 00:00:00\n"
        );

        var references = ChdExtractionService.GetCueReferencedFiles(cuePath);

        Assert.Equal(
            [Path.Join(subDir, "track 1.bin"), Path.Join(subDir, "track2.bin")],
            references
        );
        Assert.Empty(
            ChdExtractionService.GetCueReferencedFiles(Path.Join(subDir, "missing.cue"))
        );
    }
}

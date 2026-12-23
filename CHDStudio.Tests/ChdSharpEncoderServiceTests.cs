using CHDStudio.Services;
using CHDSharp;
using CHDSharp.Encoder;
using CHDSharp.Encoder.Models;
using CHDSharp.Models;

namespace CHDStudio.Tests;

/// <summary>
///     Tests for the in-process CHDSharp encoder used on every platform (and as the Windows
///     fallback behind chdman).
/// </summary>
public class ChdSharpEncoderServiceTests : IDisposable
{
    private readonly string _tempDir;

    public ChdSharpEncoderServiceTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), $"ChdSharpEncoderServiceTests_{Guid.NewGuid():N}");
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

    private static ChdHeaderInfo ReadHeader(string chdPath)
    {
        var error = Chd.ReadHeader(chdPath, out var header);
        Assert.Equal(ChdError.Chderrnone, error);
        return header!;
    }

    private static void AssertVerifies(string chdPath)
    {
        using var stream = File.OpenRead(chdPath);
        var result = Chd.CheckFile(stream, Path.GetFileName(chdPath), true);
        Assert.True(result.IsSuccess, $"CHD verification failed: {result.Error.GetMessage()}");
    }

    [Fact]
    public void CreateCd_EncodesVerifiableCdChd()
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

        AssertVerifies(chdPath);
        Assert.Equal(2448u, ReadHeader(chdPath).UnitBytes);
    }

    [Fact]
    public void CreateDvd_CustomCodecTags_EncodesVerifiableChd()
    {
        File.WriteAllBytes(PathFor("custom.iso"), new byte[2048 * 64]);
        var chdPath = PathFor("custom.chd");

        ChdSharpEncoderService.Encode(
            "createdvd",
            PathFor("custom.iso"),
            chdPath,
            false,
            2,
            CancellationToken.None,
            codecTags: [CodecTags.Zlib]
        );

        AssertVerifies(chdPath);
        Assert.Contains(ChdCodec.Zlib, ReadHeader(chdPath).Compression);
    }

    [Fact]
    public void CreateCd_ConservativeCodecs_EncodesVerifiableCdChd()
    {
        // The verification-failure retry uses the zlib-only codec set; it must still produce a
        // valid CHD from the same source.
        File.WriteAllBytes(PathFor("compat.bin"), new byte[2352 * 5]);
        var cuePath = PathFor("compat.cue");
        File.WriteAllText(
            cuePath,
            "FILE \"compat.bin\" BINARY\n  TRACK 01 MODE1/2352\n    INDEX 01 00:00:00\n"
        );
        var chdPath = PathFor("compat.chd");

        ChdSharpEncoderService.Encode(
            "createcd",
            cuePath,
            chdPath,
            false,
            2,
            CancellationToken.None,
            conservativeCodecs: true
        );

        AssertVerifies(chdPath);
        Assert.Equal(2448u, ReadHeader(chdPath).UnitBytes);
    }

    [Fact]
    public void CreateCd_ZeroLeadOutMultisessionCue_EncodesInsteadOfGoingNegative()
    {
        // A single-bin multisession cue whose REM LEAD-OUT sits before the session's last track
        // used to trim that track to a negative length (the reported -11400/-53048/-122045
        // failures). chdman skips the trim with its unsigned comparison, and CHDSharp 1.5.1 does
        // the same, so the encode must succeed.
        File.WriteAllBytes(PathFor("disc.bin"), new byte[2352 * 100]);
        var cuePath = PathFor("disc.cue");
        File.WriteAllText(
            cuePath,
            "REM SESSION 01\n"
                + "FILE \"disc.bin\" BINARY\n"
                + "  TRACK 01 AUDIO\n"
                + "    INDEX 01 00:00:00\n"
                + "  TRACK 02 AUDIO\n"
                + "    INDEX 01 00:00:10\n"
                + "REM LEAD-OUT 00:00:00\n"
                + "REM SESSION 02\n"
                + "  TRACK 03 AUDIO\n"
                + "    INDEX 01 00:00:20\n"
        );
        var chdPath = PathFor("disc.chd");

        ChdSharpEncoderService.Encode(
            "createcd",
            cuePath,
            chdPath,
            false,
            2,
            CancellationToken.None
        );

        AssertVerifies(chdPath);
    }

    [Fact]
    public void CreateDvd_EncodesVerifiableDvdChd()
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

        AssertVerifies(chdPath);
        Assert.Equal(2048u, ReadHeader(chdPath).UnitBytes);
    }

    [Fact]
    public void CreateDvd_Psp2048Hunk_EncodesVerifiableChd()
    {
        File.WriteAllBytes(PathFor("psp.iso"), new byte[2048 * 20]);
        var chdPath = PathFor("psp.chd");

        ChdSharpEncoderService.Encode(
            "createdvd",
            PathFor("psp.iso"),
            chdPath,
            false,
            2,
            CancellationToken.None,
            hunkBytesOverride: 2048
        );

        AssertVerifies(chdPath);
        var header = ReadHeader(chdPath);
        Assert.Equal(2048u, header.UnitBytes);
        Assert.Equal(2048u, header.HunkBytes);
    }

    [Fact]
    public void CreateDvd_InvalidHunkSize_Throws()
    {
        File.WriteAllBytes(PathFor("invalid.iso"), new byte[2048 * 20]);

        var ex = Assert.Throws<ArgumentException>(() =>
            ChdSharpEncoderService.Encode(
                "createdvd",
                PathFor("invalid.iso"),
                PathFor("invalid.chd"),
                false,
                2,
                CancellationToken.None,
                hunkBytesOverride: 3000
            )
        );

        Assert.Contains("multiple of the", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void CreateHd_EncodesVerifiableHardDiskChd()
    {
        File.WriteAllBytes(PathFor("disk.img"), new byte[512 * 2048]);
        var chdPath = PathFor("disk.chd");

        ChdSharpEncoderService.Encode(
            "createhd",
            PathFor("disk.img"),
            chdPath,
            false,
            2,
            CancellationToken.None
        );

        AssertVerifies(chdPath);
        Assert.Equal(512u, ReadHeader(chdPath).UnitBytes);
    }

    [Fact]
    public void CreateRaw_EncodesVerifiableRawChd()
    {
        File.WriteAllBytes(PathFor("track.raw"), new byte[2352 * 10]);
        var chdPath = PathFor("track.chd");

        ChdSharpEncoderService.Encode(
            "createraw",
            PathFor("track.raw"),
            chdPath,
            true,
            2,
            CancellationToken.None
        );

        AssertVerifies(chdPath);
        Assert.Equal(2352u, ReadHeader(chdPath).UnitBytes);
    }

    [Fact]
    public void CreateDvd_ByteSlice_EncodesOnlyRequestedRange()
    {
        var source = new byte[2048 * 8];
        for (var i = 0; i < source.Length; i++)
            source[i] = (byte)((i * 13) % 251);
        var inputPath = PathFor("slice.iso");
        File.WriteAllBytes(inputPath, source);
        var chdPath = PathFor("slice.chd");

        ChdSharpEncoderService.Encode(
            "createdvd",
            inputPath,
            chdPath,
            false,
            2,
            CancellationToken.None,
            inputStartBytes: 2048 * 2,
            inputLengthBytes: 2048 * 3
        );

        AssertVerifies(chdPath);
        Assert.Equal(2048UL * 3UL, ReadHeader(chdPath).TotalBytes);
        Assert.Equal(ChdError.Chderrnone, ChdFile.Open(chdPath, out var chd));
        using (chd)
        {
            Assert.NotNull(chd);
            var extracted = new byte[2048 * 3];
            Assert.Equal(
                ChdError.Chderrnone,
                chd.Read(0, extracted, 0, extracted.Length, CancellationToken.None)
            );
            Assert.Equal(source.AsSpan(2048 * 2, 2048 * 3).ToArray(), extracted);
        }
    }

    [Fact]
    public void CreateHd_ByteSlice_UsesSliceLengthForGeometry()
    {
        var source = new byte[512 * 256];
        for (var i = 0; i < source.Length; i++)
            source[i] = (byte)(i % 251);
        var inputPath = PathFor("slice-hd.img");
        File.WriteAllBytes(inputPath, source);
        var chdPath = PathFor("slice-hd.chd");

        ChdSharpEncoderService.Encode(
            "createhd",
            inputPath,
            chdPath,
            false,
            2,
            CancellationToken.None,
            inputStartBytes: 512 * 32,
            inputLengthBytes: 512 * 64
        );

        AssertVerifies(chdPath);
        var expected = MetadataWriter.GuessChs(512UL * 64UL, 512);
        var header = ReadHeader(chdPath);
        Assert.Equal(
            (ulong)expected.Cylinders * expected.Heads * expected.Sectors * 512UL,
            header.TotalBytes
        );
    }

    [Fact]
    public void CreateLd_ReportsEncodingInfoThroughCallback()
    {
        var aviPath = Path.Join(
            AppContext.BaseDirectory,
            "Fixtures",
            "laserdisc-small.avi"
        );
        Assert.True(File.Exists(aviPath), $"AVI fixture missing: {aviPath}");
        var chdPath = PathFor("laserdisc-info.chd");
        LaserDiscEncodingInfo? reported = null;

        ChdSharpEncoderService.Encode(
            "createld",
            aviPath,
            chdPath,
            false,
            2,
            CancellationToken.None,
            onLaserDiscEncoded: info => reported = info
        );

        Assert.NotNull(reported);
        Assert.True(reported.Width > 0);
        Assert.True(reported.Height > 0);
        Assert.True(reported.Channels > 0);
        Assert.True(reported.SampleRate > 0);
        Assert.Equal(4UL, reported.Frames);
        Assert.True(reported.HunkBytes >= reported.BytesPerFrame);
        var description = ChdSharpEncoderService.DescribeLaserDiscEncoding(reported);
        Assert.Contains("fps", description, StringComparison.Ordinal);
        Assert.Contains($"{reported.Width}x{reported.Height}", description, StringComparison.Ordinal);
        Assert.Contains(reported.SampleRate.ToString(System.Globalization.CultureInfo.InvariantCulture), description, StringComparison.Ordinal);
        Assert.Contains("frames 0..3 (4 frames)", description, StringComparison.Ordinal);
        Assert.Contains("hunk", description, StringComparison.Ordinal);
    }

    [Fact]
    public void CreateDvd_CustomHunkAndUnitSize_EncodesVerifiableChd()
    {
        File.WriteAllBytes(PathFor("custom-unit.iso"), new byte[4096 * 8]);
        var chdPath = PathFor("custom-unit.chd");

        ChdSharpEncoderService.Encode(
            "createdvd",
            PathFor("custom-unit.iso"),
            chdPath,
            false,
            2,
            CancellationToken.None,
            hunkBytesOverride: 16384,
            unitBytesOverride: 4096
        );

        AssertVerifies(chdPath);
        var header = ReadHeader(chdPath);
        Assert.Equal(16384u, header.HunkBytes);
        Assert.Equal(4096u, header.UnitBytes);
    }

    [Fact]
    public void CreateHd_CustomUnitSize_WritesMatchingGeometryMetadata()
    {
        File.WriteAllBytes(PathFor("custom-hd.img"), new byte[4096 * 4]);
        var chdPath = PathFor("custom-hd.chd");

        ChdSharpEncoderService.Encode(
            "createhd",
            PathFor("custom-hd.img"),
            chdPath,
            false,
            2,
            CancellationToken.None,
            hunkBytesOverride: 8192,
            unitBytesOverride: 4096
        );

        AssertVerifies(chdPath);
        var header = ReadHeader(chdPath);
        Assert.Equal(8192u, header.HunkBytes);
        Assert.Equal(4096u, header.UnitBytes);
        var error = ChdFile.Open(chdPath, out var chd);
        Assert.Equal(ChdError.Chderrnone, error);
        using (chd)
        {
            Assert.NotNull(chd);
            Assert.Contains(
                "BPS:4096",
                chd.Metadata
                    .Single(entry => string.Equals(entry.Tag, "GDDD", StringComparison.Ordinal))
                    .GetText(),
                StringComparison.Ordinal
            );
        }
    }

    [Fact]
    public void Encode_CustomUnitSizeRejectedForCdAndLaserdisc()
    {
        File.WriteAllBytes(PathFor("unit-cd.bin"), new byte[2352 * 2]);
        var cuePath = PathFor("unit-cd.cue");
        File.WriteAllText(
            cuePath,
            "FILE \"unit-cd.bin\" BINARY\n  TRACK 01 MODE1/2352\n    INDEX 01 00:00:00\n"
        );

        Assert.Throws<ArgumentException>(() =>
            ChdSharpEncoderService.Encode(
                "createcd",
                cuePath,
                PathFor("unit-cd.chd"),
                false,
                1,
                CancellationToken.None,
                unitBytesOverride: 4096
            )
        );
        Assert.Throws<ArgumentException>(() =>
            ChdSharpEncoderService.Encode(
                "createld",
                Path.Join(AppContext.BaseDirectory, "Fixtures", "laserdisc-small.avi"),
                PathFor("unit-ld.chd"),
                false,
                1,
                CancellationToken.None,
                unitBytesOverride: 4096
            )
        );
    }

    [Fact]
    public void CreateLd_FrameSlice_EncodesRequestedFrames()
    {
        var aviPath = Path.Join(
            AppContext.BaseDirectory,
            "Fixtures",
            "laserdisc-small.avi"
        );
        Assert.True(File.Exists(aviPath), $"AVI fixture missing: {aviPath}");
        var chdPath = PathFor("laserdisc-slice.chd");

        ChdSharpEncoderService.Encode(
            "createld",
            aviPath,
            chdPath,
            false,
            2,
            CancellationToken.None,
            inputStartFrame: 1,
            inputLengthFrames: 2
        );

        AssertVerifies(chdPath);
        Assert.Equal(2u, ReadHeader(chdPath).TotalHunks);
    }

    [Fact]
    public void Encode_ByteSliceNotDivisibleByUnit_Throws()
    {
        File.WriteAllBytes(PathFor("slice-bad.iso"), new byte[2048 * 4]);
        var chdPath = PathFor("slice-bad.chd");

        var error = Assert.Throws<InvalidDataException>(() =>
            ChdSharpEncoderService.Encode(
                "createdvd",
                PathFor("slice-bad.iso"),
                chdPath,
                false,
                1,
                CancellationToken.None,
                inputLengthBytes: 2049
            )
        );

        Assert.Contains("not divisible", error.Message, StringComparison.OrdinalIgnoreCase);
        Assert.False(File.Exists(chdPath));
    }

    [Fact]
    public void Encode_ByteSliceStartingAtEnd_Throws()
    {
        var inputPath = PathFor("slice-eof.iso");
        File.WriteAllBytes(inputPath, new byte[2048 * 4]);
        var chdPath = PathFor("slice-eof.chd");

        var error = Assert.Throws<InvalidDataException>(() =>
            ChdSharpEncoderService.Encode(
                "createdvd",
                inputPath,
                chdPath,
                false,
                1,
                CancellationToken.None,
                inputStartBytes: 2048 * 4
            )
        );

        Assert.Contains("end of input", error.Message, StringComparison.OrdinalIgnoreCase);
        Assert.False(File.Exists(chdPath));
    }

    [Fact]
    public void Encode_SliceOnUnsupportedCommand_Throws()
    {
        File.WriteAllBytes(PathFor("slice-cd.bin"), new byte[2352 * 2]);
        var cuePath = PathFor("slice-cd.cue");
        File.WriteAllText(
            cuePath,
            "FILE \"slice-cd.bin\" BINARY\n  TRACK 01 MODE1/2352\n    INDEX 01 00:00:00\n"
        );

        Assert.Throws<ArgumentException>(() =>
            ChdSharpEncoderService.Encode(
                "createcd",
                cuePath,
                PathFor("slice-cd.chd"),
                false,
                1,
                CancellationToken.None,
                inputStartBytes: 1
            )
        );
        Assert.Throws<ArgumentException>(() =>
            ChdSharpEncoderService.Encode(
                "createdvd",
                PathFor("slice-cd.bin"),
                PathFor("slice-cd-dvd.chd"),
                false,
                1,
                CancellationToken.None,
                inputStartFrame: 1
            )
        );
    }

    [Fact]
    public void CreateDvd_ReportsHunkProgress()
    {
        File.WriteAllBytes(PathFor("disc.iso"), new byte[2048 * 20]);
        var chdPath = PathFor("disc.chd");
        var reported = new List<HunkProgress>();

        ChdSharpEncoderService.Encode(
            "createdvd",
            PathFor("disc.iso"),
            chdPath,
            false,
            2,
            CancellationToken.None,
            reported.Add
        );

        Assert.Equal(10, reported.Count);
        Assert.All(reported, p => Assert.Equal(10u, p.HunkCount));
        Assert.Equal(0u, reported[0].HunkIndex);
        Assert.Equal(9u, reported[^1].HunkIndex);
    }

    [Fact]
    public void CreateLd_EncodesVerifiableLaserdiscChd()
    {
        var aviPath = Path.Combine(AppContext.BaseDirectory, "Fixtures", "laserdisc-small.avi");
        Assert.True(File.Exists(aviPath), $"AVI fixture missing: {aviPath}");
        var chdPath = PathFor("laserdisc.chd");
        var reported = new List<HunkProgress>();

        ChdSharpEncoderService.Encode(
            "createld",
            aviPath,
            chdPath,
            false,
            2,
            CancellationToken.None,
            reported.Add
        );

        AssertVerifies(chdPath);
        Assert.Equal(4u, ReadHeader(chdPath).TotalHunks);
        Assert.Equal(4, reported.Count);
    }

    [Fact]
    public void CreateLd_NonAviInput_Throws()
    {
        var input = PathFor("not-an-avi.bin");
        File.WriteAllBytes(input, new byte[4096]);

        Assert.Throws<InvalidDataException>(() =>
            ChdSharpEncoderService.Encode(
                "createld",
                input,
                PathFor("not-an-avi.chd"),
                false,
                1,
                CancellationToken.None
            )
        );
    }

    [Fact]
    public async Task DetectExtractCommand_CdChdIsExtractCd()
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

        var command = await MainWindow.DetectChdExtractCommandAsync(
            chdPath,
            CancellationToken.None
        );

        Assert.Equal("extractcd", command);
    }

    [Fact]
    public void CreateDvd_ConservativeCodecs_EncodesVerifiableChd()
    {
        // Raw/DVD images use the zlib-only set on the verification-failure retry.
        File.WriteAllBytes(PathFor("compat.iso"), new byte[2048 * 20]);
        var chdPath = PathFor("compat-dvd.chd");

        ChdSharpEncoderService.Encode(
            "createdvd",
            PathFor("compat.iso"),
            chdPath,
            false,
            2,
            CancellationToken.None,
            conservativeCodecs: true
        );

        AssertVerifies(chdPath);
    }

    [Fact]
    public async Task DetectExtractCommand_DvdChdIsExtractDvd()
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

        var command = await MainWindow.DetectChdExtractCommandAsync(
            chdPath,
            CancellationToken.None
        );

        Assert.Equal("extractdvd", command);
    }

    [Fact]
    public async Task DetectExtractCommand_LaserdiscChdIsExtractLd()
    {
        var aviPath = Path.Combine(AppContext.BaseDirectory, "Fixtures", "laserdisc-small.avi");
        Assert.True(File.Exists(aviPath), $"AVI fixture missing: {aviPath}");
        var chdPath = PathFor("laserdisc.chd");
        ChdSharpEncoderService.Encode(
            "createld",
            aviPath,
            chdPath,
            false,
            2,
            CancellationToken.None
        );

        var command = await MainWindow.DetectChdExtractCommandAsync(
            chdPath,
            CancellationToken.None
        );

        Assert.Equal("extractld", command);
    }

    [Theory]
    [InlineData("createdvd", 2048, false)]
    [InlineData("createhd", 512, false)]
    [InlineData("createraw", 2352, true)]
    public void PartialTrailingUnit_IsRejected(string command, int unitBytes, bool rawUnits)
    {
        // chdman refuses a size that is not a whole number of units; the built-in encoder must
        // too, otherwise the tail is silently dropped and the source could be deleted as success.
        var input = PathFor("partial.img");
        File.WriteAllBytes(input, new byte[unitBytes * 3 + 10]);

        Assert.Throws<InvalidDataException>(() =>
            ChdSharpEncoderService.Encode(
                command,
                input,
                PathFor("partial.chd"),
                rawUnits,
                1,
                CancellationToken.None
            )
        );
        Assert.False(File.Exists(PathFor("partial.chd")));
    }

    [Fact]
    public void UnsupportedCommand_Throws()
    {
        var input = PathFor("in.bin");
        File.WriteAllBytes(input, new byte[16]);

        Assert.Throws<ArgumentException>(() =>
            ChdSharpEncoderService.Encode(
                "createx",
                input,
                PathFor("out.chd"),
                false,
                1,
                CancellationToken.None
            )
        );
    }

    [Fact]
    public void DiagnosticHelpers_DescribeCodecsAndGeometry()
    {
        Assert.Equal(
            "cdlz,cdzl,cdfl",
            ChdSharpEncoderService.DescribeCodecs("createcd", false, null)
        );
        Assert.Equal(
            "cdzl",
            ChdSharpEncoderService.DescribeCodecs("createcd", true, null)
        );
        Assert.Equal(
            "none",
            ChdSharpEncoderService.DescribeCodecs("createcd", false, [CodecTags.None])
        );
        Assert.Equal(
            "lzma,zlib,huff,flac",
            ChdSharpEncoderService.DescribeCodecs("createdvd", false, null)
        );
        Assert.Equal("zlib", ChdSharpEncoderService.DescribeCodecs("createdvd", true, null));
        Assert.Equal("avhu", ChdSharpEncoderService.DescribeCodecs("createld", true, null));
        Assert.Equal("avhu", ChdSharpEncoderService.DescribeUncompressedCodecs("createld"));
        Assert.Equal("none", ChdSharpEncoderService.DescribeUncompressedCodecs("createdvd"));

        Assert.Equal((19584u, 2448u), ChdSharpEncoderService.ResolveGeometry("createcd", false, null));
        Assert.Equal((4096u, 2048u), ChdSharpEncoderService.ResolveGeometry("createdvd", false, null));
        Assert.Equal((4096u, 512u), ChdSharpEncoderService.ResolveGeometry("createhd", false, null));
        Assert.Equal((4096u, 512u), ChdSharpEncoderService.ResolveGeometry("createraw", false, null));
        Assert.Equal((2352u, 2352u), ChdSharpEncoderService.ResolveGeometry("createraw", true, null));
        Assert.Equal((2048u, 2048u), ChdSharpEncoderService.ResolveGeometry("createdvd", false, 2048));
        Assert.Equal((0u, 0u), ChdSharpEncoderService.ResolveGeometry("createld", false, null));
        Assert.Equal((0u, 0u), ChdSharpEncoderService.ResolveGeometry("unknown", false, null));
    }

    [Fact]
    public void ExtractCd_CookedMatchesOriginalBin_RawAddsSubcode()
    {
        // Regression test for Armored Core (USA) (Rerelease): the app extracted with
        // cooked:false (full 2448-byte raw frames), producing a 546,178,176-byte BIN
        // (223112 x 2448, SHA1 072ea00f...) instead of chdman's cooked 524,759,424-byte
        // BIN (223112 x 2352, SHA1 9b4c1b51...). The extraction must use cooked:true.
        const int frames = 8;
        const int dataSize = 2352;
        const int rawFrameSize = 2448;
        var original = new byte[frames * dataSize];
        for (var i = 0; i < original.Length; i++)
            original[i] = (byte)(i % 251);
        File.WriteAllBytes(PathFor("mode2.bin"), original);
        var cuePath = PathFor("mode2.cue");
        File.WriteAllText(
            cuePath,
            "FILE \"mode2.bin\" BINARY\n  TRACK 01 MODE2/2352\n    INDEX 01 00:00:00\n"
        );
        var chdPath = PathFor("mode2.chd");
        ChdSharpEncoderService.Encode(
            "createcd",
            cuePath,
            chdPath,
            false,
            2,
            CancellationToken.None
        );
        AssertVerifies(chdPath);

        var err = ChdFile.Open(chdPath, out var chd);
        Assert.Equal(ChdError.Chderrnone, err);
        using (chd)
        {
            var cookedDir = PathFor("cooked");
            var cooked = chd!.ExtractToDirectoryWithReporting(
                cookedDir,
                "game",
                null,
                CancellationToken.None,
                cooked: true
            );
            Assert.Equal(ChdError.Chderrnone, cooked.Error);
            var cookedBin = Path.Combine(cookedDir, "game.bin");
            Assert.True(File.Exists(cookedBin));
            Assert.Equal(original.Length, new FileInfo(cookedBin).Length);
            Assert.Equal(original, File.ReadAllBytes(cookedBin));

            var rawDir = PathFor("raw");
            var raw = chd.ExtractToDirectoryWithReporting(
                rawDir,
                "game",
                null,
                CancellationToken.None,
                cooked: false
            );
            Assert.Equal(ChdError.Chderrnone, raw.Error);
            var rawBin = Path.Combine(rawDir, "game.bin");
            Assert.True(File.Exists(rawBin));
            Assert.Equal(frames * rawFrameSize, new FileInfo(rawBin).Length);
        }
    }
}
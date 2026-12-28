using System.Text;
using CHDSharp;
using CHDSharp.Models;
using CHDStudio.Services;
using CHDStudio.Utilities;

namespace CHDStudio.Tests;

/// <summary>
///     Tests for MainWindow helper methods used by the conversion pipeline.
/// </summary>
public class MainWindowHelperTests : IDisposable
{
    private readonly string _tempDir;

    public MainWindowHelperTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), $"MainWindowHelperTests_{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempDir);
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_tempDir)) Directory.Delete(_tempDir, true);
        }
        catch (Exception ex)
            when (ex is IOException or UnauthorizedAccessException or ArgumentException
                or NotSupportedException
            )
        {
            /* ignore */
        }

        GC.SuppressFinalize(this);
    }

    [Fact]
    public void BuildChdmanCopyArguments_IncludesParentAndCodecs()
    {
        var args = MainWindow.BuildChdmanCopyArguments(
            @"C:\in\game.chd",
            @"C:\out\game.chd",
            @"C:\in\parent.chd",
            "cdlz,cdzl",
            8
        );

        Assert.Equal(
            "copy -i \"C:\\in\\game.chd\" -o \"C:\\out\\game.chd\" -f -np 8 -ip \"C:\\in\\parent.chd\" -c cdlz,cdzl",
            args
        );
    }

    [Fact]
    public void BuildChdmanCopyArguments_OmitsOptionalPartsAndClampsCores()
    {
        var args = MainWindow.BuildChdmanCopyArguments(
            @"C:\in\game.chd",
            @"C:\out\game.chd",
            null,
            null,
            999
        );

        Assert.Equal(
            "copy -i \"C:\\in\\game.chd\" -o \"C:\\out\\game.chd\" -f -np 64",
            args
        );
    }

    [Fact]
    public void BuildChdmanCopyArguments_IncludesOutputParentAndHunkSize()
    {
        var args = MainWindow.BuildChdmanCopyArguments(
            @"C:\in\game.chd",
            @"C:\out\game.chd",
            @"C:\in\source-parent.chd",
            "zlib",
            4,
            @"C:\in\output-parent.chd",
            8192
        );

        Assert.Equal(
            "copy -i \"C:\\in\\game.chd\" -o \"C:\\out\\game.chd\" -f -np 4 -ip \"C:\\in\\source-parent.chd\" -op \"C:\\in\\output-parent.chd\" -hs 8192 -c zlib",
            args
        );
    }

    [Fact]
    public void BuildChdmanCopyArguments_IncludesSliceRange()
    {
        var args = MainWindow.BuildChdmanCopyArguments(
            @"C:\in\game.chd",
            @"C:\out\game.chd",
            null,
            "zlib",
            4,
            inputStartBytes: 4096,
            inputLengthBytes: 8192
        );

        Assert.Equal(
            "copy -i \"C:\\in\\game.chd\" -o \"C:\\out\\game.chd\" -f -np 4 -isb 4096 -ib 8192 -c zlib",
            args
        );
    }

    [Fact]
    public void BuildChdmanCreateSliceArguments_UsesBytesForRawAndFramesForLd()
    {
        Assert.Equal(
            " -isb 2048 -ib 65536",
            MainWindow.BuildChdmanCreateSliceArguments("createdvd", 2048, 65536)
        );
        Assert.Equal(
            " -isb 512",
            MainWindow.BuildChdmanCreateSliceArguments("createraw", 512, null)
        );
        Assert.Equal(
            " -isf 10 -if 25",
            MainWindow.BuildChdmanCreateSliceArguments("createld", 10, 25)
        );
        Assert.Equal(
            string.Empty,
            MainWindow.BuildChdmanCreateSliceArguments("createcd", 2048, 4096)
        );
    }

    [Theory]
    [InlineData(null, null, 0L, null)]
    [InlineData("", "", 0L, null)]
    [InlineData("0", "", 0L, null)]
    [InlineData("2048", "65536", 2048L, 65536L)]
    [InlineData(" 12 ", " 34 ", 12L, 34L)]
    public void TryParseConversionSlice_AcceptsValidValues(
        string? startText,
        string? lengthText,
        long expectedStart,
        long? expectedLength
    )
    {
        Assert.True(
            MainWindow.TryParseConversionSlice(
                startText,
                lengthText,
                out var start,
                out var length,
                out var error
            )
        );
        Assert.Null(error);
        Assert.Equal(expectedStart, start);
        Assert.Equal(expectedLength, length);
    }

    [Theory]
    [InlineData("-1", "", "start")]
    [InlineData("abc", "", "start")]
    [InlineData("0", "0", "length")]
    [InlineData("0", "-5", "length")]
    [InlineData("0", "abc", "length")]
    public void TryParseConversionSlice_RejectsInvalidValues(
        string startText,
        string lengthText,
        string expectedErrorPart
    )
    {
        Assert.False(
            MainWindow.TryParseConversionSlice(
                startText,
                lengthText,
                out _,
                out _,
                out var error
            )
        );
        Assert.Contains(expectedErrorPart, error, StringComparison.OrdinalIgnoreCase);
    }

    [Theory]
    [InlineData(null, null)]
    [InlineData("", null)]
    [InlineData("   ", null)]
    [InlineData("16", 16u)]
    [InlineData("4096", 4096u)]
    [InlineData("1048576", 1048576u)]
    public void TryParseOptionalHunkSize_AcceptsBlankAndValidSizes(string? text, uint? expected)
    {
        Assert.True(
            MainWindow.TryParseOptionalHunkSize(text, out var hunkBytes, out var error)
        );
        Assert.Null(error);
        Assert.Equal(expected, hunkBytes);
    }

    [Theory]
    [InlineData("0")]
    [InlineData("15")]
    [InlineData("1048577")]
    [InlineData("-4096")]
    [InlineData("abc")]
    public void TryParseOptionalHunkSize_RejectsInvalidSizes(string text)
    {
        Assert.False(
            MainWindow.TryParseOptionalHunkSize(text, out _, out var error)
        );
        Assert.Contains("hunk size", error, StringComparison.OrdinalIgnoreCase);
    }

    [Theory]
    [InlineData(59, false)]
    [InlineData(61, true)]
    public void IsStaleTempDirectory_RespectsMinimumAge(int ageMinutes, bool expected)
    {
        var directory = Path.Join(_tempDir, $"temp_{Guid.NewGuid():N}");
        Directory.CreateDirectory(directory);

        var utcNow = DateTime.UtcNow;
        Directory.SetLastWriteTimeUtc(directory, utcNow.AddMinutes(-ageMinutes));

        Assert.Equal(
            expected,
            MainWindow.IsStaleTempDirectory(directory, utcNow, TimeSpan.FromHours(1))
        );
    }

    [Fact]
    public async Task AwaitFileScanAsync_CancelledScanIsIgnored()
    {
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        await MainWindow.AwaitFileScanAsync(Task.Run(static () => { }, cts.Token));
    }

    [Fact]
    public async Task AwaitFileScanAsync_RealFailurePropagates()
    {
        await Assert.ThrowsAsync<InvalidOperationException>(
            () =>
                MainWindow.AwaitFileScanAsync(
                    Task.FromException(new InvalidOperationException("scan failed"))
                )
        );
    }

    [Fact]
    public async Task StripUtf8BomIfPresentAsync_RemovesBom()
    {
        var path = Path.Combine(_tempDir, "bom.cue");
        await File.WriteAllTextAsync(path, "FILE \"track1.bin\" BINARY", Encoding.UTF8);

        Assert.Equal(0xEF, (await File.ReadAllBytesAsync(path))[0]);

        await MainWindow.StripUtf8BomIfPresentAsync(path, CancellationToken.None);

        var bytes = await File.ReadAllBytesAsync(path);
        Assert.False(bytes is [0xEF, 0xBB, 0xBF, ..], "BOM must be removed");
        Assert.StartsWith(
            "FILE \"track1.bin\" BINARY",
            Encoding.UTF8.GetString(bytes),
            StringComparison.Ordinal
        );
    }

    [Fact]
    public async Task StripUtf8BomIfPresentAsync_LeavesBomFreeFileUntouched()
    {
        var path = Path.Combine(_tempDir, "plain.cue");
        const string content = "FILE \"track1.bin\" BINARY";
        await File.WriteAllTextAsync(path, content, new UTF8Encoding(false));

        await MainWindow.StripUtf8BomIfPresentAsync(path, CancellationToken.None);

        Assert.Equal(content, await File.ReadAllTextAsync(path));
    }

    [Fact]
    public async Task StripUtf8BomIfPresentAsync_MissingFileIsIgnored()
    {
        // Best-effort helper: must not throw for a missing file.
        await MainWindow.StripUtf8BomIfPresentAsync(
            Path.Join(_tempDir, "nope.cue"),
            CancellationToken.None
        );
    }

    [Theory]
    [InlineData("The CHD header could not be read (File not found).", true)]
    [InlineData("The CHD header could not be read (Read error).", true)]
    [InlineData("The CHD header could not be read (Decompression failed).", true)]
    [InlineData("This is a child CHD. Select its parent CHD to verify it.", false)]
    [InlineData("The selected parent CHD does not exist: D:\\parent.chd", false)]
    [InlineData(null, false)]
    public void IsRecoverableHeaderReadFailure_OnlyMatchesHeaderReadErrors(
        string? error,
        bool expected
    )
    {
        Assert.Equal(expected, MainWindow.IsRecoverableHeaderReadFailure(error));
    }

    [Fact]
    public void SelectChdmanErrorLine_SkipsProgressLinesAndReturnsLastRealError()
    {
        const string errorText =
            "Compressing, 0.0% complete... (ratio=100.0%)\r\n"
            + "Output bytes: 1234\r\n"
            + "ERROR: couldn't find bin file [track1.bin]";

        var line = MainWindow.SelectChdmanErrorLine(errorText);

        Assert.Equal("ERROR: couldn't find bin file [track1.bin]", line);
    }

    [Fact]
    public void SelectChdmanErrorLine_ProgressOnly_ReturnsLastLine()
    {
        const string errorText =
            "Compressing, 10.0% complete... (ratio=95.0%)\nConverting, 20.0% complete...";

        var line = MainWindow.SelectChdmanErrorLine(errorText);

        Assert.Equal("Converting, 20.0% complete...", line);
    }

    [Fact]
    public void SelectChdmanErrorLine_SingleErrorLineIsReturned()
    {
        var line = MainWindow.SelectChdmanErrorLine(
            "Unit size must be specified if no output parent CHD is supplied"
        );

        Assert.Equal("Unit size must be specified if no output parent CHD is supplied", line);
    }

    [Fact]
    public void SelectChdmanErrorLine_EmptyInputReturnsEmpty()
    {
        Assert.Equal(string.Empty, MainWindow.SelectChdmanErrorLine(string.Empty));
        Assert.Equal(string.Empty, MainWindow.SelectChdmanErrorLine(" \r\n \n "));
    }

    [Fact]
    public void SelectChdmanErrorLine_SkipsFatalErrorSummaryAndReturnsRealCause()
    {
        // chdman prints the actual cause before its "Fatal error occurred: N" exit summary.
        const string errorText =
            "Compressing, 0.0% complete... (ratio=100.0%)\r\n"
            + "ERROR: Input file is not a valid CD image\r\n"
            + "Fatal error occurred: 1";

        var line = MainWindow.SelectChdmanErrorLine(errorText);

        Assert.Equal("ERROR: Input file is not a valid CD image", line);
    }

    [Fact]
    public void SelectChdmanErrorLine_FatalSummaryOnly_ReturnsDescriptiveMessage()
    {
        const string errorText =
            "Compressing, 0.0% complete... (ratio=100.0%)\nFatal error occurred: 1";

        var line = MainWindow.SelectChdmanErrorLine(errorText);

        Assert.Equal(
            "chdman encountered an error. The file may be corrupted, in an unsupported format, or a required codec may be missing.",
            line
        );
    }

    [Fact]
    public void SelectChdmanErrorLine_DoesNotSkipUnhandledExceptionLine()
    {
        // chdman C++ runtime crash lines are real causes and must be kept.
        const string errorText =
            "Unhandled exception: cannot create std::vector larger than max_size()";

        var line = MainWindow.SelectChdmanErrorLine(errorText);

        Assert.Equal("Unhandled exception: cannot create std::vector larger than max_size()", line);
    }

    [Theory]
    [InlineData("libc++abi: Pure virtual function called!", true)]
    [InlineData("terminate called after throwing an instance of 'std::bad_alloc'", true)]
    [InlineData("terminate called without an active exception", true)]
    [InlineData("LIBC++ABI: PURE VIRTUAL FUNCTION CALLED!", true)]
    [InlineData("ERROR: couldn't find bin file [track1.bin]", false)]
    [InlineData("Fatal error occurred: 1", false)]
    [InlineData("", false)]
    public void IsChdmanRuntimeCrashText_DetectsCppRuntimeAborts(string errorText, bool expected)
    {
        // A C++ runtime abort exits with a positive code on Windows, so the text is the only
        // signal that chdman crashed rather than reporting a conversion error.
        Assert.Equal(expected, MainWindow.IsChdmanRuntimeCrashText(errorText));
    }

    [Fact]
    public void GetChdExtractionErrorMessage_DecompressionFailure_AddsGuidance()
    {
        var message = MainWindow.GetChdExtractionErrorMessage(
            "Failed to read hunk 0: Chderrdecompressionerror"
        );

        Assert.Contains("A/V (laserdisc)", message, StringComparison.Ordinal);
        Assert.DoesNotContain("Retrying with chdman", message, StringComparison.Ordinal);
        Assert.StartsWith(
            "Failed to read hunk 0: Chderrdecompressionerror",
            message,
            StringComparison.Ordinal
        );
    }

    [Fact]
    public void GetChdExtractionErrorMessage_OtherFailures_AreUnchanged()
    {
        const string message = "No files extracted.";

        Assert.Equal(message, MainWindow.GetChdExtractionErrorMessage(message));
    }

    [Theory]
    [InlineData("CHD error occurred (main): A device which does not exist was specified.")]
    [InlineData("The device is not ready")]
    [InlineData("The system cannot find the drive specified")]
    public void IsMissingDeviceError_DeviceFailures_ReturnsTrue(string errorOutput)
    {
        Assert.True(MainWindow.IsMissingDeviceError(errorOutput));
    }

    [Theory]
    [InlineData("")]
    [InlineData(null)]
    [InlineData("Input/output error")]
    [InlineData("Access denied")]
    [InlineData("couldn't find bin file")]
    public void IsMissingDeviceError_OtherFailures_ReturnsFalse(string? errorOutput)
    {
        Assert.False(MainWindow.IsMissingDeviceError(errorOutput));
    }

    [Theory]
    [InlineData("CHD error occurred (main): The request failed due to a fatal device hardware error.")]
    [InlineData("The request could not be performed because of an I/O device error.")]
    [InlineData("Input/output error")]
    [InlineData("read error")]
    public void IsIoError_StorageIoFailures_ReturnsTrue(string errorOutput)
    {
        Assert.True(MainWindow.IsIoError(errorOutput));
    }

    [Theory]
    [InlineData("")]
    [InlineData(null)]
    [InlineData("Access denied")]
    [InlineData("couldn't find bin file")]
    [InlineData("Error parsing input file")]
    public void IsIoError_OtherFailures_ReturnsFalse(string? errorOutput)
    {
        Assert.False(MainWindow.IsIoError(errorOutput));
    }

    [Fact]
    public void BuildChdmanExtractArgs_ExtractCd_PinsBinAndForces()
    {
        var args = MainWindow.BuildChdmanExtractArgs(
            "extractcd",
            @"D:\roms\game.chd",
            @"D:\out\game.cue"
        );

        Assert.Contains("extractcd -i \"D:\\roms\\game.chd\"", args, StringComparison.Ordinal);
        Assert.Contains("-o \"D:\\out\\game.cue\"", args, StringComparison.Ordinal);
        Assert.Contains("-ob \"D:\\out\\game.bin\"", args, StringComparison.Ordinal);
        Assert.EndsWith("-f", args, StringComparison.Ordinal);
    }

    [Fact]
    public void BuildChdmanExtractArgs_ExtractCdSplit_UsesTrackTemplateAndSplitSwitch()
    {
        var args = MainWindow.BuildChdmanExtractArgs(
            "extractcd",
            @"D:\roms\game.chd",
            @"D:\out\game.cue",
            splitBin: true
        );

        Assert.Contains("extractcd -i \"D:\\roms\\game.chd\"", args, StringComparison.Ordinal);
        Assert.Contains("-o \"D:\\out\\game.cue\"", args, StringComparison.Ordinal);
        Assert.Contains("-ob \"D:\\out\\game%02t.bin\"", args, StringComparison.Ordinal);
        Assert.Contains("-sb", args, StringComparison.Ordinal);
        Assert.EndsWith("-f", args, StringComparison.Ordinal);
    }

    [Fact]
    public void BuildChdmanExtractArgs_WithSlice_UsesFramesForLdAndBytesForBulk()
    {
        var ldArgs = MainWindow.BuildChdmanExtractArgs(
            "extractld",
            @"D:\roms\movie.chd",
            @"D:\out\movie.avi",
            sliceStart: 10,
            sliceLength: 25
        );
        Assert.Contains("extractld -i \"D:\\roms\\movie.chd\"", ldArgs, StringComparison.Ordinal);
        Assert.Contains("-isf 10", ldArgs, StringComparison.Ordinal);
        Assert.Contains("-if 25", ldArgs, StringComparison.Ordinal);

        foreach (var command in new[] { "extractdvd", "extracthd", "extractraw" })
        {
            var args = MainWindow.BuildChdmanExtractArgs(
                command,
                @"D:\roms\disc.chd",
                @"D:\out\disc.img",
                sliceStart: 2048,
                sliceLength: 8192
            );
            Assert.Contains($"{command} -i \"D:\\roms\\disc.chd\"", args, StringComparison.Ordinal);
            Assert.Contains("-isb 2048", args, StringComparison.Ordinal);
            Assert.Contains("-ib 8192", args, StringComparison.Ordinal);
        }

        var cdArgs = MainWindow.BuildChdmanExtractArgs(
            "extractcd",
            @"D:\roms\disc.chd",
            @"D:\out\disc.cue",
            sliceStart: 2048,
            sliceLength: 8192
        );
        Assert.DoesNotContain("-isb", cdArgs, StringComparison.Ordinal);
        Assert.DoesNotContain("-ib", cdArgs, StringComparison.Ordinal);
    }

    [Fact]
    public void ExtractChdToSingleFile_WithSlice_WritesExactByteRange()
    {
        var source = new byte[512 * 16];
        for (var i = 0; i < source.Length; i++)
            source[i] = (byte)((i * 11) % 251);
        var inputPath = Path.Join(_tempDir, "slice-input.raw");
        File.WriteAllBytes(inputPath, source);
        var chdPath = Path.Join(_tempDir, "slice-input.chd");
        ChdSharpEncoderService.Encode(
            "createraw",
            inputPath,
            chdPath,
            false,
            2,
            CancellationToken.None
        );
        var outputPath = Path.Join(_tempDir, "slice-out.img");
        Assert.Equal(ChdError.Chderrnone, ChdFile.Open(chdPath, out var chd));
        Assert.NotNull(chd);
        using (chd)
        {
            MainWindow.ExtractChdToSingleFile(
                chd,
                outputPath,
                512 * 4,
                512 * 8,
                new ChdSharpProgressLogger(static _ => { }, "Extracting"),
                CancellationToken.None
            );
        }

        Assert.Equal(source.AsSpan(512 * 4, 512 * 8).ToArray(), File.ReadAllBytes(outputPath));

        Assert.Equal(ChdError.Chderrnone, ChdFile.Open(chdPath, out var chd2));
        Assert.NotNull(chd2);
        using (chd2)
        {
            Assert.Throws<InvalidDataException>(() =>
                MainWindow.ExtractChdToSingleFile(
                    chd2,
                    Path.Join(_tempDir, "bad-start.img"),
                    source.Length,
                    null,
                    new ChdSharpProgressLogger(static _ => { }, "Extracting"),
                    CancellationToken.None
                )
            );
            Assert.Throws<InvalidDataException>(() =>
                MainWindow.ExtractChdToSingleFile(
                    chd2,
                    Path.Join(_tempDir, "bad-length.img"),
                    0,
                    source.Length + 1L,
                    new ChdSharpProgressLogger(static _ => { }, "Extracting"),
                    CancellationToken.None
                )
            );
        }
    }

    [Fact]
    public void GetVerifiedChdmanOutputs_ChecksCueReferencesAndTocBin()
    {
        var cueDir = Path.Join(_tempDir, "cue");
        Directory.CreateDirectory(cueDir);
        var cuePath = Path.Join(cueDir, "disc.cue");
        var track1 = Path.Join(cueDir, "disc01.bin");
        var track2 = Path.Join(cueDir, "disc02.bin");
        File.WriteAllText(
            cuePath,
            "FILE \"disc01.bin\" BINARY\r\n  TRACK 01 MODE1/2352\r\n"
                + "FILE \"disc02.bin\" BINARY\r\n  TRACK 02 AUDIO\r\n"
        );
        File.WriteAllBytes(track1, [1]);
        File.WriteAllBytes(track2, [2]);

        var outputs = MainWindow.GetVerifiedChdmanOutputs("extractcd", cuePath, ".cue");

        Assert.NotNull(outputs);
        Assert.Equal([cuePath, track1, track2], outputs);

        File.WriteAllBytes(track2, []);
        Assert.Null(MainWindow.GetVerifiedChdmanOutputs("extractcd", cuePath, ".cue"));

        var tocPath = Path.Join(_tempDir, "disc.toc");
        var tocBin = Path.ChangeExtension(tocPath, ".bin");
        File.WriteAllText(tocPath, "CD_ROM\r\n");
        File.WriteAllBytes(tocBin, [1]);
        Assert.Equal(
            [tocPath, tocBin],
            MainWindow.GetVerifiedChdmanOutputs("extractcd", tocPath, ".toc")
        );
        File.WriteAllBytes(tocBin, []);
        Assert.Null(MainWindow.GetVerifiedChdmanOutputs("extractcd", tocPath, ".toc"));

        var isoPath = Path.Join(_tempDir, "disc.iso");
        File.WriteAllBytes(isoPath, [1]);
        Assert.Equal([isoPath], MainWindow.GetVerifiedChdmanOutputs("extractdvd", isoPath, ".iso"));
    }

    [Theory]
    [InlineData("extractdvd", ".iso")]
    [InlineData("extracthd", ".img")]
    [InlineData("extractld", ".avi")]
    [InlineData("extractraw", ".raw")]
    public void BuildChdmanExtractArgs_OtherCommands_InputOutputForce(string command, string ext)
    {
        var output = $@"D:\out\game{ext}";
        var args = MainWindow.BuildChdmanExtractArgs(command, @"D:\roms\game.chd", output);

        Assert.Contains($"{command} -i \"D:\\roms\\game.chd\"", args, StringComparison.Ordinal);
        Assert.Contains($"-o \"{output}\"", args, StringComparison.Ordinal);
        Assert.DoesNotContain("-ob", args, StringComparison.Ordinal);
        Assert.EndsWith("-f", args, StringComparison.Ordinal);
    }

    [Fact]
    public void GetChdExtractionErrorMessage_WriteFailure_AddsDriveGuidance()
    {
        var message = MainWindow.GetChdExtractionErrorMessage(
            "Extraction failed; track 3: Chderrwriteerror [CHD v5 compression=Cdzstd]"
        );

        Assert.Contains("full, disconnected, read-only", message, StringComparison.Ordinal);
        Assert.StartsWith("Extraction failed", message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("Extraction failed; track 3: Chderrwriteerror", true)]
    [InlineData("extraction failed; track 1: chderrwriteerror", true)]
    [InlineData("Extraction failed; track 1: Chderrdecompressionerror", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void IsChdWriteFailure_ClassifiesWriteErrors(string? message, bool expected)
    {
        Assert.Equal(expected, MainWindow.IsChdWriteFailure(message));
    }

    [Theory]
    [InlineData(
        "Error creating CHD file (I:\\Game.chdtmp): A required privilege is not held by the client.",
        true
    )]
    [InlineData("Error creating CHD file: Access denied", true)]
    [InlineData("Error creating CHD file: Permission denied", true)]
    [InlineData("Error creating CHD file: UnauthorizedAccessException", true)]
    [InlineData("Error creating CHD file: The disk is full", false)]
    public void IsPermissionError_ClassifiesWindowsPrivilegeFailure(string message, bool expected)
    {
        Assert.Equal(expected, MainWindow.IsPermissionError(message));
    }

    [Theory]
    [InlineData(
        "Error creating CHD file (C:\\roms\\Game.60de8523.chdtmp): No such file or directory",
        true
    )]
    [InlineData("error creating chd file (D:\\out\\Game.chdtmp): Permission denied", true)]
    [InlineData("Error parsing input file (C:\\roms\\Game.iso: No such file or directory)", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void IsChdmanOutputCreationError_ClassifiesOutputOpenFailures(
        string? message,
        bool expected
    )
    {
        Assert.Equal(expected, MainWindow.IsChdmanOutputCreationError(message));
    }

    [Fact]
    public void GetStagingOutputPath_IncludesGuidAndStagingSuffix()
    {
        Assert.Equal(
            @"C:\roms\Game.00000000.chdtmp",
            MainWindow.GetStagingOutputPath(@"C:\roms\Game.chd")
        );
        Assert.Equal("Game.00000000.chdtmp", MainWindow.GetStagingOutputPath("Game.chd"));
    }

    [Fact]
    public void IsDamagedPbpBlock_ShortDeflateStream_ReturnsTrue()
    {
        // Exact shape of the reports: a deflate stream that ends before the full 16-sector block.
        const string error =
            "Failed to extract disc 1 of 1: DecompressionError (code 8); blocks=19267, isoSize=725048688, "
            + "discId=SCUS94358, psarOffset=0x10000; block 2380 of 19267 (disc 1, id SCUS94358): "
            + "fileOffset=0x3481D91, length=28556, read=28556, uncompressed=False, isoSize=725048688, "
            + "first bytes ECBC0B3894EDDA3F7CDDB333C6301BD2; the PSAR block did not inflate as raw "
            + "deflate (the deflate stream produced only 28,130 of 37,632 bytes.) or as a zlib stream "
            + "(Header checksum illegal).";

        Assert.True(MainWindow.IsDamagedPbpBlock(error));
    }

    [Theory]
    [InlineData("the PSAR block did not inflate as raw deflate (broken uncompressed block)", true)]
    [InlineData("Invalid ISO block length in PSAR index.", true)]
    [InlineData("Failed to open PBP file: CorruptFile (code 4)", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void IsDamagedPbpBlock_OtherMessages(string? message, bool expected)
    {
        Assert.Equal(expected, MainWindow.IsDamagedPbpBlock(message));
    }

    [Fact]
    public void ValidateStagedChd_DeltaOutput_VerifiesAgainstParent()
    {
        var parentBytes = new byte[4096 * 64];
        for (var i = 0; i < parentBytes.Length; i++)
            parentBytes[i] = (byte)(i * 17);
        var parentSource = Path.Combine(_tempDir, "delta-parent.bin");
        File.WriteAllBytes(parentSource, parentBytes);
        var parentChd = Path.Combine(_tempDir, "delta-parent.chd");
        ChdSharpEncoderService.Encode(
            "createraw",
            parentSource,
            parentChd,
            false,
            2,
            CancellationToken.None
        );

        var childBytes = (byte[])parentBytes.Clone();
        for (var i = 0; i < 2048; i++)
            childBytes[i] = (byte)(255 - childBytes[i]);
        var childSource = Path.Combine(_tempDir, "delta-child.bin");
        File.WriteAllBytes(childSource, childBytes);
        var childChd = Path.Combine(_tempDir, "delta-child.chd");
        ChdSharpEncoderService.Encode(
            "createraw",
            childSource,
            childChd,
            false,
            2,
            CancellationToken.None,
            parentPath: parentChd
        );

        var result = MainWindow.ValidateStagedChd(
            childChd,
            parentChd,
            CancellationToken.None
        );

        Assert.True(result.IsSuccess, result.Error.GetMessage());
    }
}
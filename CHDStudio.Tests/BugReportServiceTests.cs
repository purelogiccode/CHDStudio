using System.Net;
using System.Text;
using CHDStudio.Services;

namespace CHDStudio.Tests;

public class BugReportServiceTests
{
    private const string TestApiUrl = "https://example.com/api/bugreport";
    private const string TestApiKey = "test-api-key";
    private const string TestAppName = "TestApp";

    [Fact]
    public void ConstructorStoresParametersCorrectly()
    {
        var service = new BugReportService(TestApiUrl, TestApiKey, TestAppName);

        Assert.Equal(TestApiUrl, service.ApiUrl);
        Assert.Equal(TestApiKey, service.ApiKey);
        Assert.Equal(TestAppName, service.ApplicationName);
    }

    [Fact]
    public void BuildFormattedReportIncludesMessageAndAppName()
    {
        var service = new BugReportService(TestApiUrl, TestApiKey, TestAppName);

        var result = service.BuildFormattedReport("Test error message", null);
        Assert.Contains("Test error message", result, StringComparison.Ordinal);
        Assert.Contains(TestAppName, result, StringComparison.Ordinal);
    }

    [Fact]
    public void BuildFormattedReportIncludesExceptionDetails()
    {
        var service = new BugReportService(TestApiUrl, TestApiKey, TestAppName);

        var ex = new InvalidOperationException("Something went wrong");
        var result = service.BuildFormattedReport("Error summary", ex);
        Assert.Contains("Error summary", result, StringComparison.Ordinal);
        Assert.Contains("InvalidOperationException", result, StringComparison.Ordinal);
        Assert.Contains("Something went wrong", result, StringComparison.Ordinal);
    }

    [Fact]
    public void BuildFormattedReportIncludesInnerException()
    {
        var service = new BugReportService(TestApiUrl, TestApiKey, TestAppName);

#pragma warning disable MA0015
        var inner = new ArgumentException("Inner error");
#pragma warning restore MA0015
        var outer = new InvalidOperationException("Outer error", inner);
        var result = service.BuildFormattedReport("Error summary", outer);
        Assert.Contains("Inner Exception", result, StringComparison.Ordinal);
        Assert.Contains("Inner error", result, StringComparison.Ordinal);
    }

    [Fact]
    public void GetExceptionStackTraceNullReturnsNa()
    {
        var result = BugReportService.GetExceptionStackTrace(null);
        Assert.Equal("N/A", result);
    }

    [Fact]
    public void GetExceptionStackTraceIncludesExceptionDetails()
    {
        var ex = new InvalidOperationException("Test error");
        var result = BugReportService.GetExceptionStackTrace(ex);
        Assert.Contains("InvalidOperationException", result, StringComparison.Ordinal);
        Assert.Contains("Test error", result, StringComparison.Ordinal);
    }

    [Fact]
    public void GetExceptionStackTraceHandlesNestedExceptions()
    {
        var deep = new FormatException("Deep");
#pragma warning disable MA0015
        var mid = new ArgumentException("Mid", deep);
#pragma warning restore MA0015
        var top = new InvalidOperationException("Top", mid);
        var result = BugReportService.GetExceptionStackTrace(top);
        Assert.Contains("Top", result, StringComparison.Ordinal);
        Assert.Contains("Mid", result, StringComparison.Ordinal);
        Assert.Contains("Deep", result, StringComparison.Ordinal);
    }

    [Fact]
    public void GetExceptionStackTraceLimitsDepth()
    {
        var inner = new InvalidOperationException("deepest");
        var current = inner;
        for (var i = 0; i < 10; i++) current = new InvalidOperationException($"level {i}", current);

        var result = BugReportService.GetExceptionStackTrace(current);
        Assert.Contains("level 9", result, StringComparison.Ordinal);
        Assert.Contains("level 5", result, StringComparison.Ordinal);
        Assert.DoesNotContain("level 4", result, StringComparison.Ordinal);
        Assert.DoesNotContain("deepest", result, StringComparison.Ordinal);
    }

    [Fact]
    public void GetApplicationVersionReturnsValidValue()
    {
        var result = BugReportService.GetApplicationVersion();
        Assert.NotEmpty(result);
    }

    [Fact]
    public void AppendExceptionDetailsWithNullStackTraceDoesNotCrash()
    {
        var sb = new StringBuilder();
        var ex = new InvalidOperationException("No stack");
        var record = Record.Exception(() => BugReportService.AppendExceptionDetails(sb, ex));
        Assert.Null(record);
        Assert.Contains("No stack", sb.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task SendBugReportAsyncReturnsFalseOnNetworkError()
    {
        var service = new BugReportService(
            "https://invalid.example.invalid/api",
            TestApiKey,
            TestAppName
        );
        var result = await service.SendBugReportAsync("Test message");
        Assert.False(result);
    }

    [Fact]
    public void BuildFormattedReportExceptionWithNullFieldsDoesNotCrash()
    {
        var service = new BugReportService(TestApiUrl, TestApiKey, TestAppName);

        var ex = Record.Exception(() =>
        {
            // Exception with no message and no stack trace
            var customEx = new InvalidOperationException(null);
            var result = service.BuildFormattedReport("Error summary", customEx);
            Assert.Contains("Error summary", result, StringComparison.Ordinal);
        });

        Assert.Null(ex);
    }

    [Fact]
    public void BuildFormattedReportEmptyMessageDoesNotCrash()
    {
        var service = new BugReportService(TestApiUrl, TestApiKey, TestAppName);

        var result = service.BuildFormattedReport("", null);
        Assert.Contains("=== Error Details ===", result, StringComparison.Ordinal);
    }

    [Fact]
    public void BuildFormattedReportExceptionWithoutStackTraceDoesNotCrash()
    {
        var service = new BugReportService(TestApiUrl, TestApiKey, TestAppName);

        // Create exception using parameterless constructor which may not populate StackTrace immediately
        var customEx = new InvalidOperationException("Error with no explicit stack");
        var result = service.BuildFormattedReport("Error with null stack", customEx);
        Assert.Contains("Error with null stack", result, StringComparison.Ordinal);
        Assert.Contains("InvalidOperationException", result, StringComparison.Ordinal);
    }

    [Fact]
    public void AppendExceptionDetailsHandlesExceptionWithoutSource()
    {
        var sb = new StringBuilder();
        var ex = Record.Exception(() => BugReportService.AppendExceptionDetails(sb, new InvalidOperationException())
        );

        Assert.Null(ex);
        Assert.Contains("InvalidOperationException", sb.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task SendBugReportAsyncSendsCorrectHttpMethod()
    {
        HttpMethod? capturedMethod = null;
        var handler = new FakeHttpMessageHandler(req =>
        {
            capturedMethod = req.Method;
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("{\"message\":\"ok\",\"id\":1}")
            };
        });
        using var httpClient = new HttpClient(handler);
        var service = new BugReportService(TestApiUrl, TestApiKey, TestAppName, httpClient);

        await service.SendBugReportAsync("Test");

        Assert.Equal(HttpMethod.Post, capturedMethod);
    }

    [Fact]
    public async Task SendBugReportAsyncIncludesApiKeyHeader()
    {
        string? capturedKey = null;
        var handler = new FakeHttpMessageHandler(req =>
        {
            capturedKey = req.Headers.GetValues("X-API-KEY").FirstOrDefault();
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("{\"message\":\"ok\",\"id\":1}")
            };
        });
        using var httpClient = new HttpClient(handler);
        var service = new BugReportService(TestApiUrl, TestApiKey, TestAppName, httpClient);

        await service.SendBugReportAsync("Test");

        Assert.Equal(TestApiKey, capturedKey);
    }

    [Fact]
    public async Task SendBugReportAsyncSendsApplicationNameInBody()
    {
        string? capturedBody = null;
        var handler = FakeHttpMessageHandler.WithAsyncHandler(async req =>
        {
            capturedBody = await req.Content!.ReadAsStringAsync().ConfigureAwait(false);
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("{\"message\":\"ok\",\"id\":1}")
            };
        });
        using var httpClient = new HttpClient(handler);
        var service = new BugReportService(TestApiUrl, TestApiKey, TestAppName, httpClient);

        await service.SendBugReportAsync("Test");

        Assert.NotNull(capturedBody);
        Assert.Contains(TestAppName, capturedBody, StringComparison.Ordinal);
    }

    [Fact]
    public async Task SendBugReportAsyncReturnsTrueOnSuccess()
    {
        var handler = new FakeHttpMessageHandler(
            HttpStatusCode.OK,
            "{\"message\":\"Bug report received\",\"id\":42}"
        );
        using var httpClient = new HttpClient(handler);
        var service = new BugReportService(TestApiUrl, TestApiKey, TestAppName, httpClient);

        var result = await service.SendBugReportAsync("Test bug");

        Assert.True(result);
    }

    [Fact]
    public async Task SendBugReportAsyncReturnsFalseOnServerError()
    {
        var handler = new FakeHttpMessageHandler(
            HttpStatusCode.InternalServerError,
            "{\"error\":\"Server error\"}"
        );
        using var httpClient = new HttpClient(handler);
        var service = new BugReportService(TestApiUrl, TestApiKey, TestAppName, httpClient);

        var result = await service.SendBugReportAsync("Test");

        Assert.False(result);
    }

    [Fact]
    public async Task SendBugReportAsyncReturnsFalseOnBadRequest()
    {
        var handler = new FakeHttpMessageHandler(
            HttpStatusCode.BadRequest,
            "{\"error\":\"Missing required field: message\"}"
        );
        using var httpClient = new HttpClient(handler);
        var service = new BugReportService(TestApiUrl, TestApiKey, TestAppName, httpClient);

        var result = await service.SendBugReportAsync("");

        Assert.False(result);
    }

    #region IsExcludedFromBugReport

    [Theory]
    [InlineData("chdman.exe not found")]
    [InlineData("chdman.exe was not found, so conversions will run on the built-in CHDSharp encoder.")]
    [InlineData("chdman failed for 'game.cue'. Falling back to the built-in CHDSharp encoder...")]
    [InlineData(
        "Kensei - Sacred Fist [SLUS-00600] [U] [ccd+cue+img+sub].chd was already produced earlier in this batch; keeping the first one.")]
    [InlineData(
        "CHDSharp could not read or write the image: The semaphore timeout period has expired. : 'D:\\ROMs\\ps2\\Devil May Cry (USA).iso'.")]
    [InlineData(
        "Conversion of 'game.cue' failed due to an I/O error. The source file may be on a failing disk, a disconnected network drive, or the file may be corrupt.")]
    [InlineData(@"Failed to convert 'game.cue': Error parsing input file (C:\temp\game.cue: Unsupported format)")]
    [InlineData(
        "Failed to convert 'game.cue': chdman exited with code -1 and its output is not a valid CHD (Decompression failed); discarding it.")]
    [InlineData(
        "game.zip: the extension says an archive but the content is an unrecognised format, and it is not a usable disc image. The download is probably incomplete.")]
    [InlineData(
        "Alone In The Dark - The New Nightmare CD1.iso: this file is already a CHD. Copy it to the output folder rather than converting it.")]
    [InlineData("CRITICAL ERROR: The following required component is missing")]
    [InlineData("Failed to record usage statistics")]
    [InlineData("Explorer: Not a valid CHD file")]
    [InlineData("Explorer: Invalid or corrupt data")]
    [InlineData("Explorer: Cannot open file")]
    [InlineData(@"Partial extraction: 1 file(s) remain in temp directory: C:\temp\x")]
    [InlineData("Fatal error occurred: 1")]
    [InlineData("Unhandled exception: cannot create std::vector larger than max_size()")]
    [InlineData("Temp drive (")]
    [InlineData("Output drive (")]
    [InlineData("drive has 1.5 GB")]
    [InlineData("drive (C:)")]
    [InlineData("input files total")]
    [InlineData("CHD files total")]
    [InlineData("You may run out of disk space")]
    [InlineData("Temporary files are created during conversion")]
    [InlineData("CHD compression usually reduces")]
    [InlineData("Extracted files are typically larger")]
    [InlineData("disk space")]
    [InlineData("disk full")]
    [InlineData("No supported primary files found in archive")]
    [InlineData("referenced files are missing")]
    [InlineData("could not be resolved")]
    [InlineData(
        " 3DO Storage Manager (JP).cue — the cue declares no TRACK entries, so there is nothing to convert. Skipping.")]
    [InlineData(
        " Virtua Tennis 2 (USA).mds cannot be converted: the .mdf data file was not found next to the .mds descriptor."
    )]
    // A drive disconnected while converting: the classified message names the reconnect remedy.
    [InlineData(
        " Conversion of 'Otogi 2 - Immortal Warriors (USA).iso' failed because a drive or device is no longer available. The source or output drive was disconnected or removed while converting (USB drive, network share, or virtual drive)."
    )]
    // An Alcohol .mdf that does not match its descriptor's track layout (truncated, still being
    // copied, or a mismatched download) is user data, not an app defect.
    [InlineData(
        " Q-Bert.mds cannot be converted: Q-Bert.mdf is 205,110,245 bytes, which is not a whole number of 2448-byte sectors, so it is truncated, still being copied, or not the image its descriptor describes. Re-copy or re-download the .mds/.mdf pair and try again."
    )]
    [InlineData(
        " Mixed.mds cannot be converted: the descriptor stores different sector sizes per track (2352/2448) but records no track lengths, so the data file cannot be split into tracks."
    )]
    // A GDI whose first line declares fewer tracks than it lists, or whose entries do not form a
    // consecutive 1..N track list, is a malformed user descriptor.
    [InlineData("CHDSharp encoding failed: Track 3 is out of expected range of 1 to 2")]
    [InlineData(
        " Game.gdi cannot be converted: the GDI's first line declares 2 track(s), but it lists 3 track entries (1 to 3). Correct the first line to 3 and try again."
    )]
    [InlineData(" Empty.gdi cannot be converted: the GDI file is empty.")]
    [InlineData(
        " Broken.gdi cannot be converted: the GDI's first line ('not-a-number') is not a track count."
    )]
    [InlineData(" Empty.gdi cannot be converted: the GDI lists no track entries.")]
    [InlineData(
        " Gappy.gdi cannot be converted: the GDI's track entries are not numbered 1 to N consecutively (listed: 1, 3). Re-create the GDI descriptor; the track numbers and the first line must agree."
    )]
    // A recompression source deleted or moved after the folder was scanned: the stale list entry is
    // reported with the rescan remedy, not as an encoder failure.
    [InlineData(
        " Skipping recompression of 'Mega Man X3 (Europe) (Track 02).chd': the file no longer exists (it may have been deleted or moved after the folder was scanned). Rescan the folder."
    )]
    [InlineData(
        " Failed to recompress 'Mega Man X3 (Europe) (Track 02).chd': The CHD no longer exists: 'G:\\Emulation\\ROMs\\psx\\Mega Man X3 (Europe)\\Mega Man X3 (Europe) (Track 02).chd'. It may have been deleted or moved after the folder was scanned; rescan the folder and try again."
    )]
    [InlineData("MP3 audio track could not be decoded")]
    [InlineData("Could not normalize track02.wav: The file is corrupt; ffmpeg fallback also failed: Invalid data found when processing input")]
    [InlineData("is not divisible by")]
    [InlineData(
        "Zero Divide [SLUS_001.83].mdf.ecm: the decoded image is not a whole number of 2352-byte CD sectors or 2048-byte data sectors, so the .ecm file is probably damaged."
    )]
    [InlineData("could not validate referenced files")]
    [InlineData("The file or directory is corrupted and unreadable")]
    [InlineData("Retry via temp failed")]
    [InlineData(
        " Source file appears to be corrupt: Sega Rally 2 v1.003 (1999)(Sega)(NTSC)(US)[!].gdi")]
    [InlineData("archive file may be corrupted")]
    [InlineData("archive is invalid or corrupt")]
    [InlineData("archive file appears to be incomplete")]
    [InlineData("archive file may be corrupted or in an unsupported format")]
    [InlineData("archive file may be corrupted or unsupported")]
    [InlineData("Archive is encrypted")]
    [InlineData("compression method that is not supported")]
    // Running the app from inside an archive manager (or an incomplete extraction) leaves the
    // bundled 7-Zip extractor unavailable; the message names the tool and the extraction remedy.
    [InlineData(
        "Could not start the bundled 7-Zip extractor 'C:\\Users\\admin\\AppData\\Local\\Temp\\Rar$EXa14212.033\\7za.exe': the file is missing. The CHD Studio release archive was not extracted completely, or CHD Studio was started directly from inside an archive manager. Extract the complete release archive to a permanent folder (keep 7za.exe beside the CHDStudio executable) and try again, or extract 'Soulcalibur.zip' manually and add the extracted image."
    )]
    [InlineData("CCDSharp: Conversion error")]
    [InlineData("File not found, skipping:")]
    [InlineData(
        "Explorer: Could not parse 'AH3 - Thunderstrike (USA).chd' as Xbox (the file system could not be parsed). Try another file system parser."
    )]
    [InlineData(
        "chdman.exe terminated abnormally during the startup check (exit code -1073741511; 0xC0000139, STATUS_ENTRYPOINT_NOT_FOUND - a required DLL entry point is missing (the build is incompatible with this Windows version; install Windows updates / the latest Visual C++ redistributable or use a chdman build for your OS))."
    )]
    [InlineData(
        "Failed to convert 'Xeno Crisis (World) (Unl).cue': chdman terminated abnormally (exit code -1073741795; 0xC000001D, STATUS_ILLEGAL_INSTRUCTION - the CPU executed an unsupported instruction)."
    )]
    [InlineData(" The output folder is not available: F:\\compressed iso")]
    [InlineData(
        " Cannot convert 'Backup #3 (disc 4).iso': the output folder is not available (Could not find a part of the path 'F:\\compressed iso')."
    )]
    [InlineData(
        "Chocobo's Magical Dungeon 2 [NTSC-U] [SLUS-00814].bin.ecm: the ECM file ends part way through a block, so it is truncated. Re-download it and try again."
    )]
    [InlineData(
        "SPYRO.mds could not be read as an Alcohol descriptor: Descriptor reports 8233 sessions, so it is corrupt or truncated."
    )]
    [InlineData(
        "Sweet Home (Homebrew) [mdf] (Wld).mds cannot be converted: the image's track data is encrypted (password-protected or TAGES), so it cannot be decoded. Re-save it without a password first."
    )]
    [InlineData(
        "Game.mds cannot be converted: the track data is encrypted and no password was supplied (or the image is corrupt)."
    )]
    [InlineData(
        "Failed to convert 'Bujingai - The Forsaken City (USA).iso': CHD error occurred (main): A device which does not exist was specified."
    )]
    [InlineData(
        "The bundled chdman.exe may be incompatible with this computer's CPU or Windows version, or was damaged/quarantined by antivirus software."
    )]
    [InlineData("Could not delete temp dir: CHDStudio_Temp_0020ffeda67e48c48634889815498f48")]
    // Move Failed is a user action; already-moved, locked or uncontained sets are not app bugs.
    [InlineData(" 'D:\\games\\Game.cue' is already in the Failed folder.")]
    [InlineData(" Could not move 'D:\\games\\Game.iso': the file no longer exists.")]
    [InlineData(" Could not move 'D:\\games\\Game\\Game.cue' to 'D:\\games\\Failed\\Game\\Game.cue' (it may be locked by another program).")]
    [InlineData(" Could not move 'D:\\games\\Game.cue': the set references 'D:\\shared\\Game.bin', which is outside its own folder; move it manually.")]
    [InlineData(" Could not move 'D:\\games\\Game.cue' to 'D:\\games\\Failed\\Game.cue' after retries.")]
    [InlineData(" 2 failed file(s) could not be moved: Game.iso, Other.iso.")]
    [InlineData("Could not move the failed files: Access to the path is denied.")]
    [InlineData(" Could not delete the temporary sample ZIP: The process cannot access the file.")]
    [InlineData(" Could not write the checksum report for 'game.chd': Access to the path is denied.")]
    // A source file still held open by another program (mounted ISO, antivirus) or read-only
    // after a successful conversion: the CHD is valid and the warning names the remedy.
    [InlineData(
        " Could not delete original file: Prince of Persia WW.iso - it is in use by another program or mounted as a virtual drive. This does not affect the result; close any program using the file, unmount it, or delete it manually."
    )]
    [InlineData(
        "Unable to load shared library 'libHarfBuzzSharp' or one of its dependencies. ... /home/user/Downloads/libHarfBuzzSharp.so: cannot open shared object file: No such file or directory"
    )]
    [InlineData("libSkiaSharp.so: cannot open shared object file: No such file or directory")]
    [InlineData(
        "CHDSharp encoding failed: Track 33: the session lead-out values leave a negative length (-24208 frames); the cue's REM SESSION/LEAD-OUT values do not match the image."
    )]
    [InlineData(
        "CHDSharp encoding failed: Unable to determine size of track 1, missing INDEX 01 markers?"
    )]
    [InlineData(
        @"CHDSharp encoding failed: Unexpected end of file [C:\Users\CARLOS-MENDIETA\Desktop\Fighting Force\Fighting Force.bin]"
    )]
    [InlineData(
        "The CHD's CD track metadata is missing or damaged (no tracks could be read). [CHD v5 compression=Cdlzma,Cdzlib,Cdflac,None hunks=13870 tracks=0 metadata=CHT2(93)]"
    )]
    [InlineData("Failed to convert 'NanoTek Warrior (USA).cue': libc++abi: Pure virtual function called!")]
    [InlineData("terminate called after throwing an instance of 'std::bad_alloc'")]
    [InlineData("terminate called without an active exception")]
    // A damaged .ecm download: the whole-image checksum stored in the file does not match the
    // data the decoder restored. The file is corrupt, not the decoder.
    [InlineData(
        "Cool Boarders 3 [NTSC-U] [SCUS-94251].bin.ecm: the ECM file's checksum does not match the data it decoded to (expected D81CF2FD, got C42AEB94), so the file is damaged."
    )]
    // A laserdisc AVI whose video codec chdman's avhuff cannot handle either (Indeo 5 here).
    [InlineData(
        "CHDSharp encoding failed: Unsupported AVI video format 'IV50'; YUY2, VYUY or UYVY is required"
    )]
    // A damaged, truncated or non-AVI file rejected by chdman and the built-in AVI reader.
    [InlineData(
        @"Failed to convert 'BEAST.AVI': Error opening AVI file (C:\Users\julie\AppData\Local\Temp\CHDStudio_Temp_f512ae3359344e4c9149af10ce7ffc0b\AVI\BEAST.AVI): invalid data"
    )]
    [InlineData("CHDSharp encoding failed: Not an AVI file (missing RIFF/'AVI ' header)")]
    [InlineData("CHDSharp encoding failed: AVI file contains no video frames")]
    [InlineData("CHDSharp encoding failed: Unexpected end of AVI file at offset 16")]
    // A truncated/misaligned ISO: both encoders reject the same input, so it is user data.
    [InlineData(
        "CHDSharp encoding failed: Unrecognized ISO sector size (4479647748 bytes is not a multiple of 2048, 2336 or 2352)"
    )]
    // A malformed cue whose TRACK type is not one of the accepted tokens.
    [InlineData("CHDSharp encoding failed: Unknown track type [UNKNOWN]")]
    // A CHD verified against its own stored hashes: a mismatch means the user's file is corrupt
    // or was modified, not that the application failed.
    [InlineData(
        "CHDSharp.Chd: Data Decompress Failed: Chderrdecompressionerror | file is 199,362,115 bytes: header raw SHA-1 mismatch: computed d8fd384f55575438319753d34eb44c3999f97321, header stores 5414323c7372cd8acb37c5bba618e519129fd051 - the decompressed data does not match the hashes recorded in the CHD header"
    )]
    // The extraction pre-flight could not read the selected CHD's header; extraction is retried
    // and the real error is reported by the extraction path.
    [InlineData("The CHD header could not be read (File not found).")]
    [InlineData("The CHD header could not be read (Read error).")]
    // A stale extraction list after the source was deleted or moved.
    [InlineData(
        " Skipping extraction of 'game.chd': the file no longer exists (it may have been deleted or moved after the folder was scanned). Rescan the folder."
    )]
    // Selecting a child CHD without its parent, or an unusable explicit parent, is a user action.
    [InlineData(
        "This is a child CHD. Select its parent CHD, or place the parent in the same folder as the child."
    )]
    [InlineData(@"The selected parent CHD does not exist: D:\roms\parent.chd")]
    [InlineData(@"The selected parent is not a readable CHD (File not found): D:\roms\parent.chd")]
    [InlineData(
        "The selected parent CHD does not match the parent hash stored in the child header. Verification may fail."
    )]
    [InlineData("Unsupported AVI audio format (PCM 8/16-bit required, got 24-bit)")]
    [InlineData(
        " Uncompressed output is not supported for laserdisc images; using the compatible codec set instead."
    )]
    // A write failure while extracting a CHD: full, disconnected or read-only output volume.
    [InlineData(
        " Could not write the extracted files for 'Zusar Vasar (JP).chd': Extraction failed; track 3: Chderrwriteerror The output drive could not be written: it may be full, disconnected, read-only, or access may be denied."
    )]
    // The staging folder for an extraction could not be created in the chosen output folder.
    [InlineData(
        " Could not create the extraction folder for 'TengaiII_KO_Native_v54.chd': The output folder \"C:\\Users\\player\\Downloads\" cannot be written (access was denied)."
    )]
    // Conversion-time permission guidance for a write-protected output folder.
    [InlineData(
        " Conversion of 'Need for Speed - Hot Pursuit 2 (Europe, Australia) (En,Fr,De,Es,It,Sv) (v2.00).iso' failed due to a permission error. The output folder may be write-protected or require administrator rights."
    )]
    // A device that became unready mid-batch (removable card reader, network share).
    [InlineData(" Cannot create the output folder: The device is not ready. : 'H:\\roms\\ps1'.")]
    [InlineData(" Cannot convert 'game.iso': the source or output could not be read or written (The device is not ready. : 'F:\\CHDStudio_Temp\\x.iso').")]
    // A .pbp whose header is not PBP magic and whose content is not a known image format.
    [InlineData(
        "Failed to extract PBP file: Bloody Roar.PBP (190,840,832 bytes) - Failed to open PBP file: InvalidHeader (code 1)"
    )]
    [InlineData(
        " Bloody Roar.PBP is not a PBP (its header is missing) and its content is not a disc image the app recognises — skipping."
    )]
    // A genuinely damaged PBP block: the message already tells the user to re-download it.
    [InlineData(
        " Tekken.PBP: the PBP's disc data is damaged (a compressed block ends before a full 16-sector block) — skipping. Re-download the file."
    )]
    // A .cso with a missing/damaged header is an incomplete or mislabelled user file.
    [InlineData(" CSOSharp failed to decompress Bomberman.cso: InvalidHeader")]
    [InlineData(
        " Bomberman.cso is not a valid CSO image (its header is missing or damaged) — skipping. Re-download the file if it should be a CSO."
    )]
    // chdman hitting a failing disk or bad sector reports a Win32 device error.
    [InlineData(" CHD error occurred (main): The request failed due to a fatal device hardware error.")]
    [InlineData(
        " Failed to convert 'Dragon Slayer - The Legend of Heroes II (Japan).cue': CHD error occurred (main): The request failed due to a fatal device hardware error. [encoder diagnostics: encoder=chdman(chdman.exe); command=createcd]"
    )]
    [InlineData(
        " CHD error occurred (main): The request could not be performed because of an I/O device error."
    )]
    // No default browser / headless session: the app copies the URL instead.
    [InlineData("Failed to open browser: An error occurred trying to start process 'https://example.com' with working directory 'C:\\app'. Class not registered")]
    [InlineData("Error opening URL: https://example.com")]
    // A release bundle missing the optional MDSSharp assembly.
    [InlineData(
        "Could not load file or assembly 'MDSSharp, Version=1.2.3.0, Culture=neutral, PublicKeyToken=null'. The system cannot find the file specified."
    )]
    // A Windows privilege failure while the encoder opens its output file.
    [InlineData(
        "Failed to convert 'Death Connection (Japan).iso': Error creating CHD file (I:\\Death Connection (Japan).6f9e52f6.chdtmp): A required privilege is not held by the client."
    )]
    // A cue whose referenced track file is missing or empty cannot be encoded.
    [InlineData(
        @"CHDSharp encoding failed: Couldn't find bin file [C:\games\007 Racing (USA).bin]"
    )]
    [InlineData(
        "CHDSharp encoding failed: CD image contains no data (the track files are empty or shorter than one CD sector) [encoder diagnostics: encoder=CHDSharp 1.7.7; command=createcd]"
    )]
    // A zero-byte image is an incomplete download and is rejected before encoding.
    [InlineData(
        " X-Men Legends II - Rise of Apocalypse (USA).iso is empty (0 bytes) and cannot be converted. Re-download or copy the complete file and try again."
    )]
    [InlineData("CHDSharp encoding failed: Input image contains no data (0 bytes)")]
    // A cue with a TRACK entry before any FILE line is malformed user data.
    [InlineData(
        " broken.cue cannot be converted: the cue has a TRACK entry ('TRACK 01 MODE2/2352') with no preceding FILE line; put the FILE line above the first TRACK and try again."
    )]
    [InlineData(
        "CHDSharp encoding failed: TRACK command without a preceding FILE command: TRACK 01 MODE2/2352"
    )]
    [InlineData("Explorer: Cache size must be a whole number of hunks between 1 and 4096.")]
    [InlineData(
        "Explorer: Preload limit must be a whole number of megabytes between 1 and 8192."
    )]
    public void IsExcludedFromBugReport_KnownPatterns_ReturnsTrue(string message)
    {
        Assert.True(BugReportService.IsExcludedFromBugReport(message));
    }

    [Theory]
    [InlineData("")]
    [InlineData("A real application error occurred")]
    [InlineData("NullReferenceException")]
    [InlineData("Unhandled exception in conversion pipeline")]
    [InlineData("Failed to initialize service")]
    [InlineData("Unexpected error during processing")]
    [InlineData("Failed to open PBP file: DecompressionError (code 8)")]
    [InlineData(
        "Failed to extract PBP file: Ridge Racer Type 4.PBP (650,000,000 bytes) - Failed to extract disc 1 of 2: DecompressionError (code 8)"
    )]
    // Real CSOSharp decode failures still reach the bug API.
    [InlineData(" CSOSharp failed to decompress Bomberman.cso: DecompressionError")]
    [InlineData(" CSOSharp failed to decompress Bomberman.cso: CorruptIndex")]
    [InlineData("Failed to read hunk 0: Chderrdecompressionerror")]
    // A failed uncompressed recovery is still a genuine encoder failure and must be reported.
    [InlineData(
        " CHDSharp produced an unusable CHD for 'game.iso': Header/map read failed (Decompression failed); the compatible-codec retry also failed: Header/map read failed (Decompression failed)."
    )]
    // A recovered CHDSharp map failure is still a genuine CHDSharp defect and must reach the
    // library maintainer with its diagnostic context.
    [InlineData(
        " CHDSHARP: both compressed attempts produced an unreadable hunk map for 'Mahou Shoujo Lyrical Nanoha A's Portable - The Battle of Aces (Japan) [T-En by Vivid Translations v20180523].iso'; retrying without compression (the result will be much larger). [encoder diagnostics: encoder=CHDSharp 1.7.5.0; command=createdvd]"
    )]
    // A recovered verification failure from the compatible-codec retry is reported as well.
    [InlineData(
        " CHDSHARP: the CHD created for 'game.iso' failed verification (Header/map read failed (Decompression failed)); the compatible-codec retry produced a valid CHD. [encoder diagnostics: encoder=CHDSharp 1.7.5.0; command=createdvd]"
    )]
    [InlineData(
        " CHDSHARP: the CHD created for 'game.iso' failed verification (Invalid or corrupt data); the compatible-codec retry produced a valid CHD. [encoder diagnostics: encoder=CHDSharp 1.7.5.0; command=createdvd]"
    )]
    [InlineData(
        " CHDSHARP: the CHD created for 'game.iso' failed verification (Not a valid CHD file); the compatible-codec retry produced a valid CHD. [encoder diagnostics: encoder=CHDSharp 1.7.5.0; command=createdvd]"
    )]
    [InlineData(
        " CHDSharp produced an unusable CHD for 'game.iso': Invalid or corrupt data; the compatible-codec retry also failed: Cannot open file. [encoder diagnostics: encoder=CHDSharp 1.7.5.0; command=createdvd]"
    )]
    [InlineData("Unhandled Exception from AppDomain.UnhandledException")]
    [InlineData("Unhandled Exception from Dispatcher.UnhandledException")]
    [InlineData("Unhandled Exception from TaskScheduler.UnobservedTaskException")]
    public void IsExcludedFromBugReport_NormalMessages_ReturnsFalse(string message)
    {
        Assert.False(BugReportService.IsExcludedFromBugReport(message));
    }

    [Theory]
    [InlineData("AppDomain.UnhandledException")]
    [InlineData("Dispatcher.UnhandledException")]
    [InlineData("TaskScheduler.UnobservedTaskException")]
    [InlineData("dispatcher.unhandledexception")]
    public void IsDirectlyReportedByApp_UnhandledExceptionSources_ReturnsTrue(string message)
    {
        Assert.True(BugReportService.IsDirectlyReportedByApp(message));
    }

    [Theory]
    [InlineData("")]
    [InlineData("A real application error occurred")]
    [InlineData("Unhandled exception in conversion pipeline")]
    [InlineData("Failed to start CHDSharp")]
    public void IsDirectlyReportedByApp_OtherMessages_ReturnsFalse(string message)
    {
        Assert.False(BugReportService.IsDirectlyReportedByApp(message));
    }

    [Theory]
    [InlineData("CHDMAN.EXE NOT FOUND")]
    [InlineData("Archive Is Encrypted")]
    [InlineData("DISK FULL")]
    [InlineData("File Not Found, Skipping: some path")]
    public void IsExcludedFromBugReport_CaseInsensitive(string message)
    {
        Assert.True(BugReportService.IsExcludedFromBugReport(message));
    }

    [Fact]
    public void IsExcludedFromBugReport_SubstringMatchIsExcluded()
    {
        Assert.True(BugReportService.IsExcludedFromBugReport("disk space is critically low"));
        Assert.True(
            BugReportService.IsExcludedFromBugReport(
                "The archive file may be corrupted, please verify"
            )
        );
    }

    [Fact]
    public void IsExcludedFromBugReport_IgnoresExcludedTermsInsideDiagnosticsSuffix()
    {
        var message =
            " CHDSharp produced an unusable CHD for 'game.iso': Header/map read failed (Decompression failed); the compatible-codec retry also failed: Header/map read failed (Decompression failed). [encoder diagnostics: encoder=CHDSharp 1.7.5.0; previousChdman=Exit code 1; stderr=Error parsing input file (invalid data)]";

        Assert.False(BugReportService.IsExcludedFromBugReport(message));
    }

    [Fact]
    public void IsExcludedFromBugReport_StillExcludesExcludedBaseMessageWithDiagnosticsSuffix()
    {
        var message =
            @"CHDSharp encoding failed: Unexpected end of file [C:\games\game.bin] [encoder diagnostics: encoder=CHDSharp 1.7.5.0; command=createcd]";

        Assert.True(BugReportService.IsExcludedFromBugReport(message));
    }

    [Fact]
    public async Task SendBugReportAsync_ExcludedMessage_ReturnsFalseWithoutHttpCall()
    {
        var handler = new FakeHttpMessageHandler(_ =>
            throw new InvalidOperationException("Should not be called")
        );
        using var httpClient = new HttpClient(handler);
        var service = new BugReportService(TestApiUrl, TestApiKey, TestAppName, httpClient);

        var result = await service.SendBugReportAsync("disk space is running low");

        Assert.False(result);
    }

    [Fact]
    public void IsMissingNativeLibrary_DllNotFound_ReturnsTrue()
    {
        var ex = new DllNotFoundException(
            "Unable to load shared library 'libHarfBuzzSharp' or one of its dependencies."
        );

        Assert.True(BugReportService.IsMissingNativeLibrary(ex));
    }

    [Fact]
    public void IsMissingNativeLibrary_WrappedException_ReturnsTrue()
    {
        var inner = new DllNotFoundException("libSkiaSharp.so: cannot open shared object file");
        var outer = new TypeInitializationException("Avalonia.Skia", inner);

        Assert.True(BugReportService.IsMissingNativeLibrary(outer));
    }

    [Fact]
    public void IsMissingNativeLibrary_OtherException_ReturnsFalse()
    {
        Assert.False(
            BugReportService.IsMissingNativeLibrary(new InvalidOperationException("Encoder failed"))
        );
        Assert.False(BugReportService.IsMissingNativeLibrary(null));
    }

    [Fact]
    public async Task SendBugReportAsync_NativeLibraryFailure_ReturnsFalseWithoutHttpCall()
    {
        var handler = new FakeHttpMessageHandler(_ =>
            throw new InvalidOperationException("Should not be called")
        );
        using var httpClient = new HttpClient(handler);
        var service = new BugReportService(TestApiUrl, TestApiKey, TestAppName, httpClient);

        var result = await service.SendBugReportAsync(
            "Unhandled Exception from AppDomain.UnhandledException",
            new DllNotFoundException("libHarfBuzzSharp.so: cannot open shared object file")
        );

        Assert.False(result);
    }

    [Fact]
    public void IsMissingBundledAssembly_RecognizesLoaderFailure()
    {
        var failure = new FileNotFoundException(
            "Could not load file or assembly 'VideoGameFileSystemParser, Version=1.4.0.0, Culture=neutral, PublicKeyToken=null'. El sistema no puede encontrar el archivo especificado."
        );

        Assert.True(BugReportService.IsMissingBundledAssembly(failure));
        Assert.True(
            BugReportService.IsMissingBundledAssembly(
                new InvalidOperationException("outer", failure)
            )
        );
        Assert.False(
            BugReportService.IsMissingBundledAssembly(new InvalidOperationException("other"))
        );
    }

    [Fact]
    public void IsExcludedFromBugReport_ExcludesMissingBundledAssemblyMessage()
    {
        Assert.True(
            BugReportService.IsExcludedFromBugReport(
                StartupDiagnostics.MissingBundledAssemblyMessage
            )
        );
    }

    #endregion
}
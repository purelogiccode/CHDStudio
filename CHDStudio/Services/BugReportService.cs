using System.Globalization;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using Serilog;

namespace CHDStudio.Services;

/// <summary>
///     Service responsible for sending bug reports to the BugReport API
/// </summary>
internal class BugReportService
{
    private static readonly string[] ExcludedMessagePatterns =
    [
        "Failed to record usage statistics",
        "Temp drive (",
        "Output drive (",
        "drive has ",
        "drive (",
        "input files total",
        "CHD files total",
        "You may run out of disk space",
        "Temporary files are created during conversion",
        "CHD compression usually reduces",
        "Extracted files are typically larger",
        "disk space",
        "disk full",
        "free on",
        "No supported primary files found in archive",
        "chdman.exe not found",
        // Encoder-presence notices depend on the user's installation, not app logic.
        "chdman.exe was not found",
        "Partial extraction:",
        // chdman failing on a user file is routine and the built-in CHDSharp fallback usually
        // succeeds. When both encoders fail, the classified LogError below reports the real cause.
        "chdman failed for",
        // The chdman copy fallback runs after the built-in decoder failed on a source hunk; a
        // chdman failure there is the same damaged-file condition the caller already reports.
        "chdman copy failed",
        // Reading the source header to map the preset for the same fallback fails on the same
        // damaged file; the caller logs the classified failure.
        "Could not resolve the codec preset",
        "Falling back to the built-in CHDSharp",
        // chdman-side failures on user data: its exit summary and C++ runtime crashes.
        // CHDSharp and PBPSharp extraction failures are intentionally NOT excluded —
        // their maintainer wants extraction bugs (with debug details) in the bug API.
        "Fatal error occurred",
        "cannot create std::vector",
        // A C++ runtime abort inside the bundled chdman build (for example a pure virtual call)
        // is an installation/binary problem; the app logs an actionable crash notice and switches
        // to the built-in encoder. The runtime's raw message must not become a separate report.
        "libc++abi",
        "Pure virtual function called",
        "terminate called after throwing",
        "terminate called without an active exception",
        // chdman.cpp:1517 wraps every failure inside its compression phase ("Error during
        // compression: <OS error>"); the message is the user's storage failing, not app logic.
        "Error during compression",
        // A nonzero chdman exit that left a partial output: the output is validated, discarded
        // when unusable, and the encoder falls back. The classified final message reports the
        // real cause, so the intermediate validation notice is not a separate app defect.
        "its output is not a valid CHD",
        // chdman rejecting the user's cue/image with a parse error ("Error parsing input file
        // (...: Unsupported format / Invalid data)") and I/O failures on failing disks are
        // user-data/environment problems; the app already shows per-cause guidance.
        "Error parsing input file",
        "failed due to an I/O error",
        // A recompression source read failing at the storage layer (failing disk, disconnected
        // drive) is an environment condition; the message names the reconnect/local-copy remedy.
        "could not be read from storage",
        // Skip notices for files whose content does not match their extension (incomplete
        // downloads etc.); skipping is the intended behaviour.
        "and it is not a usable disc image",
        // A file that is already a CHD is skipped by design (the batch would otherwise feed its
        // own outputs back in); the user is told to copy it to the output folder instead.
        "this file is already a CHD",
        "CRITICAL ERROR: The following required component",
        "referenced files are missing",
        "could not be resolved",
        // A cue/toc without TRACK entries is a malformed user descriptor: chdman would read zero
        // tracks and loop forever, so the app skips it with an actionable message.
        "declares no TRACK entries",
        // A cue whose TRACK entry appears before any FILE line cannot resolve its track file;
        // the app rejects the malformed descriptor up front (and the built-in encoder reports the
        // same condition for callers that reach it directly).
        "with no preceding FILE line",
        "TRACK command without a preceding FILE",
        // A zero-byte image is a failed or incomplete download, not an encoder defect; the app
        // rejects it before either encoder can write an empty/corrupt CHD.
        "is empty (0 bytes)",
        "Input image contains no data",
        // An Alcohol descriptor without its data file (incomplete set, renamed file).
        "the .mdf data file was not found",
        "MP3 audio track could not be decoded",
        // A WAVE track the normalizer cannot convert (corrupt or an unsupported codec) is user
        // data; the message names the file and the decoder's reason.
        "Could not normalize",
        "is not divisible by",
        // A truncated ECM stream is a user-data problem; the decoder already tells the user to
        // re-download the file.
        "ends part way through a block",
        // Corrupt Alcohol descriptors (including MDS v2 files whose encrypted descriptor fails to
        // decipher or decompress) are user-data problems.
        "so it is corrupt or truncated",
        "could not be read as an Alcohol descriptor",
        // An MDS v2/MDX image whose track data is password-protected and the user supplied no
        // password (the app cannot prompt); the message is actionable.
        "track data is encrypted",
        // chdman reporting that a drive or device disappeared mid-conversion (unplugged USB drive,
        // dropped network share) is an environment problem, not an app bug. The classified message
        // logged by the conversion path uses this wording.
        "A device which does not exist was specified",
        "drive or device is no longer available",
        // The conversion-time counterpart of the startup probe: the bundled chdman build cannot run
        // on this CPU/Windows version, which is an installation problem.
        "may be incompatible with this computer's CPU",
        // An image recovered from ECM/ISZ/archive/parts whose size fits no sector layout chdman can
        // read is a user-data problem (truncated or damaged download), not an app bug. The same
        // wording covers an Alcohol .mdf that does not match its descriptor's track layout.
        "not a whole number of",
        // A GDI whose first line declares fewer tracks than the file lists (or more), or whose
        // track entries cannot be read as a consecutive 1..N list, is a malformed user descriptor;
        // the app now rejects it before either encoder sees it.
        "out of expected range of",
        "GDI's first line declares",
        "the GDI file is empty",
        "is not a track count",
        "the GDI lists no track entries",
        "the GDI's track entries are not numbered",
        "could not validate referenced files",
        "The file or directory is corrupted and unreadable",
        "Retry via temp failed",
        // The classified form of the retry-via-temp catch for a CRC/data error while copying the
        // source: a damaged file or failing disk. Every other outcome of that path logs "Retry
        // via temp failed", already excluded above; this branch must be silent too or the same
        // user-data condition files a bug report.
        "Source file appears to be corrupt",
        "archive file may be corrupted",
        "archive is invalid or corrupt",
        "archive file appears to be incomplete",
        "archive file may be corrupted or in an unsupported format",
        "archive file may be corrupted or unsupported",
        "multi-part RAR with a missing volume",
        "unavailable network location",
        "Archive is encrypted",
        "compression method that is not supported",
        // The bundled 7-Zip extractor was not found or could not be started (for example, CHD
        // Studio was launched directly from inside an archive manager's temporary folder, or the
        // release archive was not fully extracted). The message names the tool and the remedy.
        "the bundled 7-Zip extractor",
        // Split volume sets of 7z/zip are extracted in-app; these skips are user-data problems
        // (missing volumes, no convertible image inside, no 7za on disk).
        "the extracted set contained no supported disc image",
        "The split archive may be corrupted or incomplete",
        "the split archive cannot be extracted",
        "CCDSharp: Conversion error",
        "File not found, skipping:",
        // Choosing the wrong file-system parser in the CHD Explorer is a user action; the
        // message already tells the user to try another parser.
        "Try another file system parser",
        // Explorer cache and preload values are validated user input, not application defects.
        "Explorer: Cache size must be",
        "Explorer: Preload limit must be",
        // CHD open/read failures during extraction are user-data problems (corrupt CHD files).
        "Failed to open '",
        // File move failures after conversion are environment issues (locked files, permissions).
        "Failed to move temp output to destination",
        "Failed to move CHDSharp output to destination",
        // Moving failed inputs to the Failed folder is a user action; an already-moved file, a
        // set that references a file outside its folder or a locked destination is not an app bug.
        "Could not move '",
        "is already in the Failed folder",
        "is already in that folder",
        "failed file(s) could not be moved",
        "Could not move the failed files",
        // Best-effort temp sample ZIP cleanup and checksum report writes on a locked/read-only
        // destination are environment conditions, not application defects.
        "Could not delete the temporary sample ZIP",
        "Could not write the checksum report",
        // Two inputs in one batch can resolve to the same CHD when an archive's contents are not
        // known at the collision preflight. The batch keeps the first product and warns about the
        // duplicate, which is the intended behaviour, not an app bug.
        "was already produced earlier in this batch",
        // A .pbp whose magic is wrong and whose bytes are not a disc image is a renamed or
        // incomplete user file. Content inspection has already tried every format the app knows.
        "Failed to open PBP file: InvalidHeader",
        "is not a PBP (its header is missing)",
        // A .cso whose header is missing or damaged is an incomplete or renamed user file; a
        // CSO that is really another format is routed by content before extraction.
        "is not a valid CSO image",
        // A PBP whose PSAR block is short is damaged download data; the message tells the user
        // to re-download it. The decoder is not at fault.
        "the PBP's disc data is damaged",
        // The OS has no handler registered for the URL (a Windows install with no default
        // browser, or a headless Linux session). The app copies the URL and tells the user.
        "Failed to open browser",
        "Error opening URL",
        // A release bundle missing one of the app's own managed libraries cannot load optional
        // functionality. The size pre-flight degrades gracefully; this is an installation issue.
        "Could not load file or assembly 'MDSSharp",
        // A damaged single-file bundle (partial copy, interrupted download) fails the startup
        // probe before the main window is built; the app shows the extraction/reinstall remedy.
        "Could not load a bundled application library",
        // Windows privilege failures while opening the output file are storage/permission
        // conditions (for example a restricted root directory), not an encoder defect.
        "A required privilege is not held by the client",
        // CHDSharp hitting a device or permission error (drive unplugged, disk failing, full disk,
        // denied access) is an environment condition, not an encoder defect.
        "CHDSharp could not read or write",
        // Encoder start failures depend on the user's installation.
        "Failed to start chdman",
        "Failed to start CHDSharp",
        // The startup probe crashing with a negative exit code (0xC0000139 entry point not
        // found, illegal instruction, ...) means the bundled chdman build is incompatible with
        // the user's CPU/Windows version - an installation problem, not app logic. The same
        // crash can surface later on the first real conversion (the `help` probe does not
        // exercise the SIMD paths); the batch then switches to the built-in encoder, so the
        // per-file crash summary is the same installation problem.
        "terminated abnormally during the startup check",
        "chdman terminated abnormally",
        // The output folder's drive is gone (USB unplugged, network drive dropped).
        "output folder is not available",
        "temporary folder is not available",
        // The same condition reaching the generic conversion path: a removed, unready or
        // read-only drive while writing the output or a temporary file.
        "could not be read or written",
        "The device is not ready",
        "Could not find a part of the path",
        "The system cannot find the drive specified",
        // Windows reports a failing disk or bad sector as a device I/O error ("The request
        // failed due to a fatal device hardware error." / "The request could not be performed
        // because of an I/O device error."). It is always a storage environment condition.
        "fatal device hardware error",
        "I/O device error",
        // Writing into the output folder is denied (root of C:\, "Program Files", read-only
        // drive); the app already shows one actionable dialog per batch start.
        "output folder is not writable",
        // The output volume could not be written while extracting a CHD (full, disconnected,
        // read-only or access-denied). CHDSharp reports this as Chderrwriteerror; the app
        // classifies it as an environment condition.
        "Could not write the extracted files",
        // The staging directory for a CHD extraction could not be created in the chosen output
        // folder (permissions, read-only volume, Controlled folder access). The message names
        // the folder and the remedy, so it is an environment condition, not an app defect.
        "Could not create the extraction folder",
        // Explicit permission guidance for a conversion whose output folder rejects writes.
        "failed due to a permission error",
        // Direct-stream extraction over a network share can hit a transient SMB hiccup
        // ("An unexpected network error occurred." / French "Erreur réseau inattendue.");
        // the extractor retries via a local temp copy, so this intermediate notice is
        // not an app bug.
        "Direct extraction failed",
        "will fall back to temp-copy extraction",
        // Temp directories are removed best-effort. A file still held open by antivirus or
        // a search indexer leaves the folder behind; the OS reclaims it later, so this is
        // an environment condition rather than an app defect.
        "Could not delete temp dir",
        // A source file that another program still holds open (a mounted ISO, antivirus, an
        // editor) or a read-only/write-protected file cannot be deleted after a successful
        // conversion. The CHD is already valid, and the warning names the file and the remedy.
        // Incomplete/partial leftovers are the same environment condition.
        "Could not delete original",
        "Could not delete incomplete",
        "Could not delete partially",
        // A missing native rendering library means the release bundle was not extracted in
        // full (for example, only the executable was copied out of the zip). The startup
        // guard reports the missing files to the user; nothing in the app failed.
        "Unable to load shared library",
        "libHarfBuzzSharp",
        "libSkiaSharp",
        // A cue whose session layout cannot be laid out (an index layout both encoders reject)
        // is user data, and the message already tells the user what to fix.
        "session lead-out values leave a negative",
        // A cue that gives two tracks in one image the same start position cannot be laid out by
        // either encoder; the cue's INDEX data is unusable, not the app.
        "unable to determine size of track",
        // A cue/image that describes more data than its file holds (a truncated rip) makes
        // both encoders stop at EOF. The source is incomplete, not the app.
        "CHDSharp encoding failed: Unexpected end of file",
        // A cue/gdi descriptor whose referenced track file is missing or empty cannot be
        // encoded; chdman rejects it with "couldn't find bin file" and CHDSharp reports the
        // same user-data condition.
        "Couldn't find bin file",
        // A descriptor whose track files contain no complete CD sector produces a logical
        // image of size zero; CHDSharp rejects it instead of writing an unreadable map.
        "CD image contains no data",
        // The built-in encoder reports an ISO whose size is not a whole number of CD/DVD
        // sectors (a truncated or padded download). chdman refuses the same input, so this is
        // a user-data problem; the app already tells the user to re-download or pad the file.
        "Unrecognized ISO sector size",
        // A cue whose TRACK line uses a type neither encoder recognizes (often the literal
        // "UNKNOWN") is malformed user data. The app now normalizes inferable types and tells
        // the user which types are accepted when it cannot.
        "Unknown track type [",
        // A CHD's decompressed data not matching the SHA-1/MD5 stored in its header means the
        // file is corrupt or was modified after it was created. This is the user's file, not an
        // application defect; the verification view shows the hash detail.
        "does not match the hashes recorded in the CHD header",
        // The parent-resolution pre-flight cannot read a selected CHD's header (stale scan,
        // removed file, unreadable/corrupt file). Extraction is still attempted, and any real
        // failure is reported by the extraction path instead.
        "The CHD header could not be read",
        // A recompression source, extraction source or other stale list entry whose file was
        // deleted or moved after the folder scan. The app asks the user to rescan the folder.
        "no longer exists",
        // An Alcohol descriptor that mixes per-track sector sizes but records no track lengths:
        // the data file cannot be split without them, and the descriptor is user data.
        "cannot be split into tracks",
        // Choosing a child CHD without its parent, or selecting a parent that is missing, not
        // a CHD or not the matching parent, is a user action; the message explains what to select.
        "This is a child CHD",
        "The selected parent CHD does not exist",
        "The selected parent is not a readable CHD",
        "does not match the parent hash stored in the child header",
        // A CD CHD whose track metadata cannot be parsed is a damaged user file. A valid CHD
        // created from the same source extracts correctly; re-creating it is the fix.
        "CD track metadata is missing or damaged",
        // A damaged .ecm download: the decoder regenerates the stripped parity and validates the
        // whole restored image against the checksum stored in the file. A mismatch means the
        // file itself is corrupt, and the message already tells the user to re-download it.
        "checksum does not match the data it decoded to",
        // A laserdisc AVI whose video codec is not YUY2/VYUY/UYVY cannot be encoded by chdman
        // either - its avhuff codec has exactly the same restriction - so the source has to be
        // re-encoded. Filing a bug for a limitation of the input format is noise.
        "Unsupported AVI video format",
        "Unsupported AVI audio format",
        // A malformed, truncated or unsupported laserdisc AVI is rejected by chdman ("Error
        // opening AVI file ... invalid data") and by CHDSharp's AVI reader. Re-creating or
        // re-encoding the source capture is the remedy, not an application change.
        "Error opening AVI file",
        "Not an AVI file",
        "AVI file contains no ",
        "AVI file has no ",
        "AVI file has incompatible audio streams",
        "Unexpected end of AVI file",
        "AVI chunk at ",
        "Video geometry ",
        "Video width ",
        // Laserdisc output has no uncompressed codec; the app falls back to the compatible
        // AVHuff set as designed. This is a user choice, not an application defect.
        "Uncompressed output is not supported for laserdisc images"
    ];

    // Generic CHDSharp open/decode error texts used by corrupt-file paths. They must not suppress
    // a CHDSharp encoder defect report whose verification failure reason happens to use the same
    // wording, but they still exclude corrupt source files handled elsewhere in the app.
    private static readonly string[] ChdDataErrorPatterns =
    [
        "Not a valid CHD file",
        "Invalid or corrupt data",
        "Cannot open file"
    ];

    private static readonly string[] DirectlyReportedMessagePatterns =
    [
        "AppDomain.UnhandledException",
        "Dispatcher.UnhandledException",
        "TaskScheduler.UnobservedTaskException"
    ];

    private readonly HttpClient _httpClient;

    /// <summary>Gets the API endpoint URL. Exposed for diagnostics and tests.</summary>
    internal string ApiUrl { get; }

    /// <summary>Gets the API key used for authentication. Exposed for diagnostics and tests.</summary>
    internal string ApiKey { get; }

    /// <summary>Gets the application name sent with reports. Exposed for diagnostics and tests.</summary>
    internal string ApplicationName { get; }

    internal BugReportService(string apiUrl, string apiKey, string applicationName)
        : this(apiUrl, apiKey, applicationName, AppHttpClient.Client)
    {
    }

    internal BugReportService(
        string apiUrl,
        string apiKey,
        string applicationName,
        HttpClient httpClient
    )
    {
        ApiUrl = apiUrl ?? throw new ArgumentNullException(nameof(apiUrl));
        ApiKey = apiKey ?? throw new ArgumentNullException(nameof(apiKey));
        ApplicationName =
            applicationName ?? throw new ArgumentNullException(nameof(applicationName));
        _httpClient = httpClient ?? throw new ArgumentNullException(nameof(httpClient));
    }

    /// <summary>
    ///     Returns whether the message matches a known-noise pattern that must never be sent to the
    ///     bug-report API (user-data, environment and installation problems).
    /// </summary>
    /// <param name="message">The rendered log message to test.</param>
    /// <returns><see langword="true" /> when the message must not be reported.</returns>
    internal static bool IsExcludedFromBugReport(string message)
    {
        var diagnosticsStart = message.IndexOf(
            EncoderDiagnostics.DiagnosticsMarker,
            StringComparison.Ordinal
        );
        var baseMessage = diagnosticsStart >= 0 ? message[..diagnosticsStart] : message;

        // Reportable CHDSharp defects (including recovered ones) must always reach the bug API,
        // even when an interpolated input path or file name happens to contain an excluded word
        // such as "disk space" or "drive (".
        var isReportableChdSharpDefect =
            baseMessage.Contains("failed verification (", StringComparison.OrdinalIgnoreCase)
            || baseMessage.Contains(
                "produced an unusable CHD",
                StringComparison.OrdinalIgnoreCase
            )
            || baseMessage.Contains(
                "CHDSharp reported success",
                StringComparison.OrdinalIgnoreCase
            )
            || baseMessage.Contains(
                "CHDSharp output could not be validated",
                StringComparison.OrdinalIgnoreCase
            );
        if (isReportableChdSharpDefect) return false;

        // A .cso with a missing or damaged header is a user-data condition; every other
        // CSOSharp failure stays reportable so genuine decoder bugs still reach the API.
        if (
            baseMessage.Contains(
                "CSOSharp failed to decompress",
                StringComparison.OrdinalIgnoreCase
            )
            && baseMessage.Contains("InvalidHeader", StringComparison.OrdinalIgnoreCase)
        )
            return true;

        foreach (var pattern in ExcludedMessagePatterns)
        {
            if (baseMessage.Contains(pattern, StringComparison.OrdinalIgnoreCase))
                return true;
        }

        foreach (var pattern in ChdDataErrorPatterns)
        {
            if (baseMessage.Contains(pattern, StringComparison.OrdinalIgnoreCase))
                return true;
        }

        return false;
    }

    /// <summary>
    ///     Returns whether the message is an unhandled-exception log entry that the application
    ///     reports through its own exception handlers. Those handlers send the report directly
    ///     (synchronously for fatal AppDomain exceptions), so the Serilog sink must not forward the
    ///     same event as well or every crash lands in the bug tracker twice.
    /// </summary>
    /// <param name="message">The rendered log message to test.</param>
    /// <returns><see langword="true" /> when the sink must not forward the message.</returns>
    internal static bool IsDirectlyReportedByApp(string message)
    {
        foreach (var pattern in DirectlyReportedMessagePatterns)
        {
            if (message.Contains(pattern, StringComparison.OrdinalIgnoreCase))
                return true;
        }

        return false;
    }

    /// <summary>
    ///     Returns whether an exception was caused by a missing native rendering library
    ///     (HarfBuzz, Skia or the Avalonia native backend). The release zip ships these files
    ///     beside the executable, so this is an incomplete-extraction/installation problem,
    ///     not an application defect.
    /// </summary>
    /// <param name="exception">The exception to inspect, including its inner exceptions.</param>
    /// <returns>True when the failure is a missing native rendering library.</returns>
    internal static bool IsMissingNativeLibrary(Exception? exception)
    {
        for (var current = exception; current is not null; current = current.InnerException)
        {
            if (current is DllNotFoundException) return true;

            if (
                current.Message.Contains("libHarfBuzzSharp", StringComparison.OrdinalIgnoreCase)
                || current.Message.Contains("libSkiaSharp", StringComparison.OrdinalIgnoreCase)
                || current.Message.Contains(
                    "libAvaloniaNative",
                    StringComparison.OrdinalIgnoreCase
                )
                || current.Message.Contains(
                    "Unable to load shared library",
                    StringComparison.OrdinalIgnoreCase
                )
            )
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    ///     Returns whether an exception was caused by one of the app's own managed assemblies
    ///     failing to load. The primary bundles are single-file, so a missing managed library means
    ///     the installation is incomplete or damaged (a partial copy or an interrupted download),
    ///     not an application defect.
    /// </summary>
    /// <param name="exception">The exception to inspect, including its inner exceptions.</param>
    /// <returns>True when a managed dependency could not be loaded.</returns>
    internal static bool IsMissingBundledAssembly(Exception? exception)
    {
        for (var current = exception; current is not null; current = current.InnerException)
        {
            if (
                current
                is not (
                    FileNotFoundException
                    or FileLoadException
                    or BadImageFormatException
                    or TypeLoadException
                )
            )
            {
                continue;
            }

            var message = current.Message;
            if (
                message.Contains("Could not load file or assembly", StringComparison.OrdinalIgnoreCase)
                || message.Contains(
                    "Could not load the file or assembly",
                    StringComparison.OrdinalIgnoreCase
                )
                || message.Contains(
                    "The located assembly's manifest definition",
                    StringComparison.OrdinalIgnoreCase
                )
                || message.Contains("Could not load type", StringComparison.OrdinalIgnoreCase)
            )
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    ///     Sends a bug report to the API with full environment and exception details
    /// </summary>
    /// <param name="message">A summary of the error or bug report</param>
    /// <param name="ex">The exception object, if available</param>
    /// <param name="token">The cancellation token to observe</param>
    /// <returns>A task representing the asynchronous operation</returns>
    internal virtual async Task<bool> SendBugReportAsync(
        string message,
        Exception? ex = null,
        CancellationToken token = default
    )
    {
        token.ThrowIfCancellationRequested();

        if (
            IsExcludedFromBugReport(message)
            || IsMissingNativeLibrary(ex)
            || IsMissingBundledAssembly(ex)
        )
            return false;

        try
        {
            var formattedMessage = BuildFormattedReport(message, ex);

            var versionString = GetApplicationVersion();

            var stackTrace = GetExceptionStackTrace(ex);

            var requestPayload = new
            {
                message = formattedMessage,
                applicationName = ApplicationName,
                version = versionString,
                userInfo = Environment.UserName,
                environment = AppConfig.BugReportEnvironment,
                stackTrace
            };

            var content = JsonContent.Create(requestPayload);

            using var request = new HttpRequestMessage(HttpMethod.Post, ApiUrl);
            request.Headers.Add("X-API-KEY", ApiKey);
            request.Content = content;

            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(token);
            timeoutCts.CancelAfter(TimeSpan.FromSeconds(10));
            using var response = await _httpClient
                .SendAsync(request, timeoutCts.Token)
                .ConfigureAwait(false);

            return response.IsSuccessStatusCode;
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception sendEx)
        {
            Log.Debug(sendEx, "Failed to send bug report");
            return false;
        }
    }

    /// <summary>
    ///     Builds a formatted report string with all details for the message field
    /// </summary>
    internal string BuildFormattedReport(string message, Exception? ex)
    {
        var sb = new StringBuilder();

        // === Environment Details ===
        sb.AppendLine("=== Environment Details ===");
        sb.AppendLine(CultureInfo.InvariantCulture, $"Date: {DateTime.Now:yyyy-MM-dd HH:mm:ss}");
        sb.AppendLine(CultureInfo.InvariantCulture, $"Application Name: {ApplicationName}");
        sb.AppendLine(
            CultureInfo.InvariantCulture,
            $"Application Version: {Assembly.GetExecutingAssembly().GetName().Version}"
        );
        sb.AppendLine(CultureInfo.InvariantCulture, $"OS Version: {Environment.OSVersion}");
        sb.AppendLine(
            CultureInfo.InvariantCulture,
            $"Architecture: {RuntimeInformation.ProcessArchitecture}"
        );
        sb.AppendLine(
            CultureInfo.InvariantCulture,
            $"OS Architecture: {RuntimeInformation.OSArchitecture}"
        );
        sb.AppendLine(
            CultureInfo.InvariantCulture,
            $"Bitness: {(Environment.Is64BitProcess ? "64-bit" : "32-bit")}"
        );
        var osName = OperatingSystem.IsWindows()
            ? "Windows"
            : OperatingSystem.IsMacOS()
                ? "MacOsX"
                : "Linux";
        sb.AppendLine(
            CultureInfo.InvariantCulture,
            $"{osName} Version: {Environment.OSVersion.Version}"
        );
        sb.AppendLine(
            CultureInfo.InvariantCulture,
            $"Processor Count: {Environment.ProcessorCount}"
        );
        sb.AppendLine(
            CultureInfo.InvariantCulture,
            $"Base Directory: {AppDomain.CurrentDomain.BaseDirectory}"
        );
        sb.AppendLine(CultureInfo.InvariantCulture, $"Temp Path: {Path.GetTempPath()}");

        // === Error Details ===
        sb.AppendLine();
        sb.AppendLine("=== Error Details ===");
        sb.AppendLine(message);

        // === Exception Details ===
        if (ex != null)
        {
            sb.AppendLine();
            sb.AppendLine("=== Exception Details ===");
            AppendExceptionDetails(sb, ex);
        }

        return sb.ToString();
    }

    /// <summary>
    ///     Appends exception details to the StringBuilder
    /// </summary>
    internal static void AppendExceptionDetails(StringBuilder sb, Exception exception, int level = 0)
    {
        const int maxDepth = 5;
        while (level < maxDepth)
        {
            var indent = new string(' ', level * 2);

            sb.AppendLine(
                CultureInfo.InvariantCulture,
                $"{indent}Type: {exception.GetType().FullName}"
            );
            sb.AppendLine(CultureInfo.InvariantCulture, $"{indent}Message: {exception.Message}");
            sb.AppendLine(
                CultureInfo.InvariantCulture,
                $"{indent}Source: {exception.Source ?? "N/A"}"
            );
            sb.AppendLine(CultureInfo.InvariantCulture, $"{indent}StackTrace:");
            if (!string.IsNullOrEmpty(exception.StackTrace))
            {
                var lines = exception.StackTrace.Split(
                    ['\r', '\n'],
                    StringSplitOptions.RemoveEmptyEntries
                );
                foreach (var line in lines) sb.AppendLine(CultureInfo.InvariantCulture, $"{indent}  {line}");
            }
            else
            {
                sb.AppendLine(
                    CultureInfo.InvariantCulture,
                    $"{indent}  (No stack trace available)"
                );
            }

            // If there's an inner exception, include it too
            if (exception.InnerException != null)
            {
                sb.AppendLine();
                sb.AppendLine(CultureInfo.InvariantCulture, $"{indent}Inner Exception:");
                exception = exception.InnerException;
                level++;
                continue;
            }

            break;
        }
    }

    /// <summary>
    ///     Gets exception stack trace for structured API fields
    /// </summary>
    internal static string GetExceptionStackTrace(Exception? ex)
    {
        if (ex == null)
            return "N/A";

        var sb = new StringBuilder();
        AppendExceptionDetails(sb, ex);
        return sb.ToString();
    }

    /// <summary>
    ///     Gets environment details for structured API fields
    /// </summary>
    internal static string GetApplicationVersion()
    {
        return Assembly.GetExecutingAssembly().GetName().Version?.ToString() ?? "Unknown";
    }
}
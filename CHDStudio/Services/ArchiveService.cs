using System.ComponentModel;
using System.Diagnostics;
using System.IO.Compression;
using System.Security;
using System.Text;
using CHDStudio.Models;
using CHDStudio.Utilities;
using CSOSharp;
using CSOSharp.Models;
using Serilog;
using SharpCompress.Archives;
using SharpCompress.Archives.Rar;
using SharpCompress.Archives.SevenZip;
using SharpCompress.Common;

namespace CHDStudio.Services;

/// <summary>
///     Handles decompression and extraction of compressed disc image and archive files.
///     Supports CSO (via CSOSharp), ZIP (System.IO.Compression with 7za fallback),
///     7z and RAR (via SharpCompress with 7za fallback).
///     Implements <see cref="IDisposable" /> for deterministic cleanup.
/// </summary>
internal class ArchiveService
{
    private static readonly ILogger Logger = Log.ForContext<ArchiveService>();

    /// <summary>Phrase shared by the actionable bundled-extractor failure messages.</summary>
    private const string MissingSevenZipExtractorMarker = "the bundled 7-Zip extractor";

    private readonly bool _isSevenZipAvailable;
    private readonly string _sevenZipExePath;
    private readonly string _sevenZipName;

    /// <summary>
    ///     Initializes a new instance of the <see cref="ArchiveService" /> class.
    /// </summary>
    /// <param name="sevenZipExePath">The full path to the 7za executable.</param>
    /// <param name="isSevenZipAvailable">Whether the 7za executable was found on disk.</param>
    internal ArchiveService(string sevenZipExePath, bool isSevenZipAvailable)
    {
        _sevenZipExePath = sevenZipExePath;
        _isSevenZipAvailable = isSevenZipAvailable;
        _sevenZipName = Path.GetFileName(sevenZipExePath) is { Length: > 0 } name
            ? name
            : "7za.exe";
    }

    /// <summary>
    ///     Decompresses a CSO/CISO file to a temporary ISO file using CSOSharp.
    /// </summary>
    /// <param name="originalCsoPath">The full path to the source CSO file.</param>
    /// <param name="tempOutputIsoPath">The full path where the decompressed ISO should be written.</param>
    /// <param name="tempDirectoryRoot">The root temporary directory where the output will be placed.</param>
    /// <param name="onLog">Callback for logging progress messages.</param>
    /// <param name="token">Cancellation token to abort the operation.</param>
    /// <returns>
    ///     A tuple containing success status, the output ISO file path, the temp directory root,
    ///     and an error message string (empty on success).
    /// </returns>
    internal static async Task<(
        bool Success,
        string FilePath,
        string TempDir,
        string ErrorMessage
        )> ExtractCsoAsync(
        string originalCsoPath,
        string tempOutputIsoPath,
        string tempDirectoryRoot,
        Action<string> onLog,
        CancellationToken token
    )
    {
        var csoFileName = Path.GetFileName(originalCsoPath);

        try
        {
            token.ThrowIfCancellationRequested();
            onLog($"Decompressing {csoFileName} to temporary ISO: {tempOutputIsoPath}");

            var error = await Task.Run(
                    () =>
                    {
                        var result = CsoFile.Open(originalCsoPath, out var csoFile);
                        if (result != CsoError.None || csoFile == null)
                            return result;

                        using (csoFile)
                        {
                            return csoFile.ExtractToIso(tempOutputIsoPath, null, token);
                        }
                    },
                    token
                )
                .ConfigureAwait(false);

            if (error != CsoError.None)
            {
                return (
                    false,
                    string.Empty,
                    tempDirectoryRoot,
                    $"CSOSharp failed to decompress {csoFileName}: {error}"
                );
            }

            if (!File.Exists(tempOutputIsoPath))
            {
                return (
                    false,
                    string.Empty,
                    tempDirectoryRoot,
                    $"CSOSharp extraction produced no output file for {csoFileName}"
                );
            }

            onLog($"Successfully decompressed {csoFileName}");
            return (true, tempOutputIsoPath, tempDirectoryRoot, string.Empty);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            return (
                false,
                string.Empty,
                tempDirectoryRoot,
                $"Error decompressing CSO {csoFileName}: {ex.Message}"
            );
        }
    }

    /// <summary>
    ///     Extracts a compressed archive (ZIP, 7z, or RAR) to a temporary directory.
    ///     Uses System.IO.Compression for ZIP with 7za fallback, SharpCompress for 7z and RAR.
    /// </summary>
    /// <param name="originalArchivePath">The full path to the source archive file.</param>
    /// <param name="tempDirectoryRoot">The root directory where extracted files will be placed.</param>
    /// <param name="onLog">Callback for logging progress messages.</param>
    /// <param name="token">Cancellation token to abort the operation.</param>
    /// <param name="totalSetSize">
    ///     Total size in bytes of every volume of the set, for the disk-space check. Pass -1 for a
    ///     single file; the size of the volumes the input names is then measured.
    /// </param>
    /// <param name="progress">Optional extraction progress receiver.</param>
    /// <returns>
    ///     A tuple containing success status, the list of extracted primary file paths,
    ///     the temp directory root, and an error message string (empty on success).
    /// </returns>
    internal async Task<(
        bool Success,
        List<string> FilePaths,
        string TempDir,
        string ErrorMessage
        )> ExtractArchiveAsync(
        string originalArchivePath,
        string tempDirectoryRoot,
        Action<string> onLog,
        CancellationToken token,
        long totalSetSize = -1,
        IProgress<ArchiveProgress>? progress = null
    )
    {
        var extension = Path.GetExtension(originalArchivePath);
        var archiveFileName = Path.GetFileName(originalArchivePath);

        if (!File.Exists(originalArchivePath))
        {
            onLog($"File not found, skipping extraction: {originalArchivePath}");
            return (false, [], tempDirectoryRoot, $"File not found: {originalArchivePath}");
        }

        try
        {
            token.ThrowIfCancellationRequested();

            // A .rar file may be one volume of a multi-part set; the whole set has to fit on disk.
            if (
                totalSetSize < 0
                && extension.Equals(FileExtensions.Rar, StringComparison.OrdinalIgnoreCase)
            )
            {
                totalSetSize = RarVolumeSet.GetTotalBytes(originalArchivePath);
            }

            var spaceError = await CheckTempDiskSpaceAsync(
                    originalArchivePath,
                    tempDirectoryRoot,
                    archiveFileName,
                    totalSetSize,
                    token
                )
                .ConfigureAwait(false);
            if (spaceError != null)
            {
                onLog($"ERROR: {spaceError}");
                return (false, [], tempDirectoryRoot, spaceError);
            }

            await Task.Run(() => Directory.CreateDirectory(tempDirectoryRoot), token)
                .ConfigureAwait(false);
            onLog($"Extracting {archiveFileName} to: {tempDirectoryRoot}");
            progress?.Report(new ArchiveProgress(0, 0, 0, 0));

            if (extension.Equals(FileExtensions.Zip, StringComparison.OrdinalIgnoreCase))
            {
                await ExtractZipWith7ZaFallbackAsync(
                        originalArchivePath,
                        tempDirectoryRoot,
                        onLog,
                        token,
                        progress
                    )
                    .ConfigureAwait(false);
            }
            else if (extension.Equals(FileExtensions.SevenZip, StringComparison.OrdinalIgnoreCase))
            {
                await ExtractSevenZipArchiveAsync(
                        originalArchivePath,
                        tempDirectoryRoot,
                        onLog,
                        token
                    )
                    .ConfigureAwait(false);
            }
            else if (extension.Equals(FileExtensions.Rar, StringComparison.OrdinalIgnoreCase))
            {
                await Task.Run(
                        () =>
                            ExtractRarArchive(originalArchivePath, tempDirectoryRoot, onLog, token),
                        token
                    )
                    .ConfigureAwait(false);
            }
            else if (DiscImageSignature.Detect(originalArchivePath) is var detected
                     && detected is DiscImageKind.Zip or DiscImageKind.SevenZip or DiscImageKind.Rar)
            {
                // A renamed archive (a .001-named RAR first volume, or an archive wearing a
                // disc-image extension such as .pbp): the extension hides what the content
                // says, so extract by the format the bytes actually are.
                switch (detected)
                {
                    case DiscImageKind.Zip:
                        await ExtractZipWith7ZaFallbackAsync(
                                originalArchivePath,
                                tempDirectoryRoot,
                                onLog,
                                token,
                                progress
                            )
                            .ConfigureAwait(false);
                        break;
                    case DiscImageKind.SevenZip:
                        await ExtractSevenZipArchiveAsync(
                                originalArchivePath,
                                tempDirectoryRoot,
                                onLog,
                                token
                            )
                            .ConfigureAwait(false);
                        break;
                    default:
                        await Task.Run(
                                () =>
                                    ExtractRarArchive(
                                        originalArchivePath,
                                        tempDirectoryRoot,
                                        onLog,
                                        token
                                    ),
                                token
                            )
                            .ConfigureAwait(false);
                        break;
                }
            }
            else
            {
                return (false, [], tempDirectoryRoot, $"Unsupported archive type: {extension}");
            }

            // Archive extractors without byte-level progress (RAR/7z) report completion through
            // the entry count; using a fake 1/1 byte total printed "1 / 1 bytes".
            progress?.Report(new ArchiveProgress(0, 0, 1, 1));
            token.ThrowIfCancellationRequested();

            var collection = await CollectExtractedPrimaryFilesAsync(
                    tempDirectoryRoot,
                    onLog,
                    token
                )
                .ConfigureAwait(false);

            return collection.Success
                ? (true, collection.FilePaths, tempDirectoryRoot, string.Empty)
                : (false, [], tempDirectoryRoot, collection.ErrorMessage);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (InvalidDataException ex)
        {
            if (
                ex.Message.Contains(
                    "unsupported compression method",
                    StringComparison.OrdinalIgnoreCase
                )
            )
            {
                return (
                    false,
                    [],
                    tempDirectoryRoot,
                    "The archive file uses a compression method that is not supported by the built-in ZIP extractor (e.g., Deflate64, LZMA, PPMd). Try re-compressing the archive with standard Deflate compression, or extract it manually with 7-Zip or WinRAR and add the extracted files for conversion."
                );
            }

            return (
                false,
                [],
                tempDirectoryRoot,
                $"The archive file may be corrupted or incomplete and could not be extracted. Try re-downloading or re-copying the file, then attempt the conversion again. Details: {ex.Message}"
            );
        }
        catch (IncompleteArchiveException ex)
        {
            return (
                false,
                [],
                tempDirectoryRoot,
                $"The archive file appears to be incomplete and could not be fully extracted. Try re-downloading or re-copying the file, then attempt the conversion again. Details: {ex.Message}"
            );
        }
        catch (Exception ex)
            when (string.Equals(
                      ex.GetType().FullName,
                      "SharpCompress.Compressors.LZMA.DataErrorException",
                      StringComparison.Ordinal
                  )
                 )
        {
            return (
                false,
                [],
                tempDirectoryRoot,
                $"The archive file may be corrupted and could not be extracted. Try re-downloading or re-copying the file, then attempt the conversion again. Details: {ex.Message}"
            );
        }
        catch (CryptographicException ex)
        {
            return (
                false,
                [],
                tempDirectoryRoot,
                $"Archive is encrypted/password-protected and cannot be processed. Please extract it manually and add the extracted files. Details: {ex.Message}"
            );
        }
        catch (InvalidFormatException ex) when (IsMultiPartRarError(ex))
        {
            return (
                false,
                [],
                tempDirectoryRoot,
                $"The archive appears to be a multi-part RAR with a missing volume. Download ALL parts (e.g. .part01.rar, .r00, .r01 ...) into the same folder and try again. Details: {ex.Message}"
            );
        }
        catch (InvalidFormatException ex)
        {
            return (
                false,
                [],
                tempDirectoryRoot,
                $"The archive file may be corrupted or in an unsupported format and could not be extracted. Try re-downloading or re-copying the file, then attempt the conversion again. Details: {ex.Message}"
            );
        }
        catch (ArchiveOperationException ex)
        {
            return (
                false,
                [],
                tempDirectoryRoot,
                $"The archive file may be corrupted or unsupported and could not be extracted. Try re-downloading or re-copying the file, then attempt the conversion again. Details: {ex.Message}"
            );
        }
        catch (Exception ex)
            when (ex is IndexOutOfRangeException
                      or ArgumentOutOfRangeException
                      or NullReferenceException)
        {
            return (
                false,
                [],
                tempDirectoryRoot,
                "The archive file may be corrupted or incomplete and could not be extracted. Try re-downloading or re-copying the file, then attempt the conversion again."
            );
        }
        catch (IOException ex) when (IsDiskFullException(ex))
        {
            var driveRoot =
                Path.GetPathRoot(Path.GetFullPath(tempDirectoryRoot))
                    ?.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
                ?? "temp drive";
            long archiveSize;
            try
            {
                archiveSize = EstimateArchiveUncompressedSize(originalArchivePath);
            }
            catch
            {
                archiveSize = new FileInfo(originalArchivePath).Length;
            }

            var archiveSizeGb = archiveSize / (1024.0 * 1024.0 * 1024.0);
            return (
                false,
                [],
                tempDirectoryRoot,
                $"Not enough disk space on {driveRoot}. The archive ({archiveFileName}, {archiveSizeGb:F1} GB uncompressed) cannot be extracted. Free up space on {driveRoot} or change your system TEMP directory to a drive with more space."
            );
        }
        catch (IOException ex) when (!IsDiskFullException(ex))
        {
            var errorMsg =
                ex.Message.Contains(
                    "being used by another process",
                    StringComparison.OrdinalIgnoreCase
                )
                    ? $"The archive file '{archiveFileName}' is locked by another application. Close any programs that may be using the file (e.g., antivirus, file explorer, another instance) and try again. Details: {ex.Message}"
                    : IsNetworkUnavailableError(ex)
                        ? $"The source file '{archiveFileName}' is on an unavailable network location. Check that the drive or share is connected and accessible, then try again. Details: {ex.Message}"
                        : $"File access error while extracting '{archiveFileName}': {ex.Message}";
            return (false, [], tempDirectoryRoot, errorMsg);
        }
        catch (InvalidOperationException ex)
            when (ex.Message.Contains(
                MissingSevenZipExtractorMarker,
                StringComparison.OrdinalIgnoreCase
            ))
        {
            // The bundled extractor disappeared or never existed next to the app (for example,
            // CHD Studio was launched directly from an archive manager's temp folder). This is an
            // installation/environment condition with actionable guidance, not an app defect, so
            // do not log it at Error level or file a bug report.
            return (false, [], tempDirectoryRoot, ex.Message);
        }
        catch (Exception ex)
        {
            Logger.Error(ex, "Error extracting archive: {FileName}", archiveFileName);
            return (false, [], tempDirectoryRoot, $"Error extracting archive: {ex.Message}");
        }
    }

    /// <summary>
    ///     Picks the convertible files out of an extraction directory: every descriptor or image the
    ///     app recognises, or - when an archive holds a bare .bin with no descriptor - a generated
    ///     cue for it. Shared by <see cref="ExtractArchiveAsync" /> and the split volume-set path.
    /// </summary>
    /// <param name="tempDirectoryRoot">Directory the archive was extracted into.</param>
    /// <param name="onLog">Callback for logging progress messages.</param>
    /// <param name="token">Cancellation token to abort the operation.</param>
    internal static async Task<(
        bool Success,
        List<string> FilePaths,
        string ErrorMessage
        )> CollectExtractedPrimaryFilesAsync(
        string tempDirectoryRoot,
        Action<string> onLog,
        CancellationToken token
    )
    {
        var foundFiles = await Task.Run(
                () =>
                {
                    var options = new EnumerationOptions
                    {
                        RecurseSubdirectories = true,
                        IgnoreInaccessible = true
                    };
                    return Directory
                        .GetFiles(tempDirectoryRoot, "*.*", options)
                        .Where(static f =>
                            FileExtensions.PrimaryTargetExtensionsSet.Contains(Path.GetExtension(f))
                        )
                        .ToList();
                },
                token
            )
            .ConfigureAwait(false);

        if (foundFiles.Count == 0)
        {
            // No descriptor found: if the archive contains a bare .bin, generate a cue for it
            // (single data track) so the disc can still be converted.
            var binFiles = Directory
                .GetFiles(
                    tempDirectoryRoot,
                    "*.*",
                    new EnumerationOptions
                    {
                        RecurseSubdirectories = true,
                        IgnoreInaccessible = true
                    }
                )
                .Where(static f =>
                    Path.GetExtension(f).Equals(FileExtensions.Bin, StringComparison.OrdinalIgnoreCase)
                )
                .ToList();

            if (binFiles.Count > 0)
            {
                // A "(Track N)" set describes a whole disc across several files. Building a
                // multi-track cue keeps the CDDA audio, which converting one bin cannot. Sets are
                // grouped by directory first: same-stem bins from different folders must not be
                // merged into one cue whose FILE lines resolve in the wrong directory.
                var generatedCues = new List<string>();
                var directoryComparer = OperatingSystem.IsWindows()
                    ? StringComparer.OrdinalIgnoreCase
                    : StringComparer.Ordinal;
                var binGroups = binFiles
                    .GroupBy(static f => Path.GetDirectoryName(f) ?? string.Empty, directoryComparer)
                    .ToList();

                foreach (var group in binGroups)
                {
                    var trackSet = TrackBinCueBuilder.TryGetTrackSet([.. group]);
                    if (trackSet is null) continue;

                    var trackCuePath = await TrackBinCueBuilder
                        .WriteCueAsync(trackSet, BinCueGenerator.Mode2, token)
                        .ConfigureAwait(false);
                    onLog(
                        $"No descriptor found; generated a {trackSet.Count}-track cue for {Path.GetFileName(trackSet[0].Path)} (data track MODE2/2352, remaining tracks AUDIO)."
                    );
                    onLog(
                        "         Track pregaps are not recorded in the file names, so each track is taken to start at the beginning of its own file; audio track starts may be up to two seconds out."
                    );
                    generatedCues.Add(trackCuePath);
                }

                if (generatedCues.Count > 0)
                {
                    foundFiles = generatedCues;
                }
                else
                {
                    var largestBin = binFiles.OrderByDescending(f => new FileInfo(f).Length).First();
                    if (binFiles.Count > 1)
                    {
                        onLog(
                            $"WARNING: Archive contains {binFiles.Count} .bin files but no descriptor (.cue/.iso/.img) and no recognisable track numbering. Converting the largest one ({Path.GetFileName(largestBin)}) as a single data track; any other tracks will be missing."
                        );
                    }

                    var cuePath = BinCueGenerator.GetAutoCuePath(largestBin);
                    await File.WriteAllTextAsync(
                            cuePath,
                            BinCueGenerator.BuildCueContent(
                                Path.GetFileName(largestBin),
                                BinCueGenerator.Mode2
                            ),
                            token
                        )
                        .ConfigureAwait(false);
                    onLog(
                        $"No descriptor (.cue/.iso/.img) found; generated cue for {Path.GetFileName(largestBin)} (MODE2/2352)."
                    );
                    foundFiles = [cuePath];
                }
            }
        }

        return foundFiles.Count > 0
            ? (true, foundFiles, string.Empty)
            : (false, [], "No supported primary files found in archive.");
    }

    /// <summary>
    ///     Extracts a numbered archive volume set (e.g. "game.7z.001" with "game.7z.002" beside it)
    ///     using the bundled 7za. 7-Zip and ZIP volume sets are byte-splits of one archive stream,
    ///     which 7za reads directly from the first volume; SharpCompress cannot open them.
    /// </summary>
    /// <param name="firstVolumePath">The full path to the first volume (".001") of the set.</param>
    /// <param name="outputDirectory">The directory to extract into.</param>
    /// <param name="onLog">Callback for logging progress messages.</param>
    /// <param name="token">Cancellation token to abort the operation.</param>
    /// <param name="totalSetSize">
    ///     Total size in bytes of every volume in the set, for the disk-space check. Pass -1 when
    ///     unknown; the size of the first volume alone is then used, which underestimates.
    /// </param>
    /// <returns>A tuple containing success status and an error message string (empty on success).</returns>
    internal async Task<(bool Success, string ErrorMessage)> ExtractSplitArchiveWith7ZaAsync(
        string firstVolumePath,
        string outputDirectory,
        Action<string> onLog,
        CancellationToken token,
        long totalSetSize = -1
    )
    {
        var archiveFileName = Path.GetFileName(firstVolumePath);

        if (!_isSevenZipAvailable)
        {
            return (
                false,
                $"the bundled {_sevenZipName} is missing or not executable, so the split archive cannot be extracted. Extract the set manually and add the extracted image."
            );
        }

        try
        {
            token.ThrowIfCancellationRequested();

            var spaceError = await CheckTempDiskSpaceAsync(
                    firstVolumePath,
                    outputDirectory,
                    archiveFileName,
                    totalSetSize,
                    token
                )
                .ConfigureAwait(false);
            if (spaceError != null)
            {
                return (false, spaceError);
            }

            await Task.Run(() => Directory.CreateDirectory(outputDirectory), token)
                .ConfigureAwait(false);
            onLog($"Extracting split archive {archiveFileName} to: {outputDirectory}");

            await ExtractWith7ZaAsync(firstVolumePath, outputDirectory, onLog, token)
                .ConfigureAwait(false);
            return (true, string.Empty);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (InvalidDataException ex)
        {
            return (
                false,
                $"The split archive may be corrupted or incomplete and could not be extracted. Make sure every volume (.001, .002, ...) is in the same folder and try again. Details: {ex.Message}"
            );
        }
        catch (Exception ex)
        {
            return (false, $"Error extracting split archive {archiveFileName}: {ex.Message}");
        }
    }

    /// <summary>
    ///     Extracts a zip with the built-in extractor, falling back to the bundled 7za when that
    ///     fails and 7za is available.
    /// </summary>
    /// <param name="archivePath">Path of the zip file.</param>
    /// <param name="outputDirectory">Directory that receives the extracted files.</param>
    /// <param name="onLog">Log callback.</param>
    /// <param name="token">Cancellation token.</param>
    /// <param name="progress">Optional extraction progress receiver.</param>
    private async Task ExtractZipWith7ZaFallbackAsync(
        string archivePath,
        string outputDirectory,
        Action<string> onLog,
        CancellationToken token,
        IProgress<ArchiveProgress>? progress = null
    )
    {
        var archiveFileName = Path.GetFileName(archivePath);
        try
        {
            await Task.Run(
                    () => ExtractZipArchive(archivePath, outputDirectory, token, progress),
                    token
                )
                .ConfigureAwait(false);
        }
        catch (Exception ex) when (_isSevenZipAvailable && CanFallbackTo7Zip(ex))
        {
            onLog(
                $"Built-in zip extractor failed for {archiveFileName} ({ex.Message}). Falling back to {_sevenZipName}..."
            );
            progress?.Report(new ArchiveProgress(0, 0, 0, 0));
            await ExtractWith7ZaAsync(archivePath, outputDirectory, onLog, token)
                .ConfigureAwait(false);
        }
    }

    /// <summary>
    ///     True when a built-in ZIP extraction failure can be retried with 7-Zip. Disk-full,
    ///     permission and path-traversal (zip-slip) failures must keep their own classification and
    ///     must not be bypassed through an external extractor.
    /// </summary>
    /// <param name="ex">Failure raised by the built-in ZIP extractor.</param>
    /// <returns><see langword="true" /> when the 7-Zip fallback is appropriate.</returns>
    private static bool CanFallbackTo7Zip(Exception ex)
    {
        if (ex is OperationCanceledException or SecurityException or UnauthorizedAccessException)
            return false;

        if (ex is IOException io && IsDiskFullException(io)) return false;

        return true;
    }

    /// <summary>
    ///     Extracts a zip directly, retrying through a temp copy when direct extraction fails
    ///     (e.g. an SMB hiccup on a network share).
    /// </summary>
    /// <param name="archivePath">Path of the zip file.</param>
    /// <param name="outputDirectory">Directory that receives the extracted files.</param>
    /// <param name="token">Cancellation token.</param>
    /// <param name="progress">Optional extraction progress receiver.</param>
    private static void ExtractZipArchive(
        string archivePath,
        string outputDirectory,
        CancellationToken token,
        IProgress<ArchiveProgress>? progress = null
    )
    {
        var fullOutputDirectory =
            Path.GetFullPath(outputDirectory)
                .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
            + Path.DirectorySeparatorChar;
        var directExtractionSuccess = false;
        try
        {
            ExtractZipWithOpenRead(
                archivePath,
                outputDirectory,
                fullOutputDirectory,
                token,
                progress
            );
            directExtractionSuccess = true;
        }
        catch (IOException ex) when (!IsDiskFullException(ex))
        {
            Logger.Debug(
                ex,
                "Direct ZIP extraction failed, will fall back to temp-copy extraction"
            );
        }

        if (directExtractionSuccess)
            return;

        var tempCopyPath = Path.Combine(
            Path.GetTempPath(),
            $"{Guid.NewGuid():N}{FileExtensions.Zip}"
        );
        try
        {
            CopyFileWithRetry(archivePath, tempCopyPath);
            ExtractZipWithOpenRead(
                tempCopyPath,
                outputDirectory,
                fullOutputDirectory,
                token,
                progress
            );
        }
        finally
        {
            TryDeleteFile(tempCopyPath);
        }
    }

    /// <summary>
    ///     Extracts every entry of a zip with <see cref="ZipFile.OpenRead" />, retrying transient
    ///     I/O errors and rejecting entries that would escape the output directory.
    /// </summary>
    /// <param name="archivePath">Path of the zip file.</param>
    /// <param name="outputDirectory">Directory that receives the extracted files.</param>
    /// <param name="fullOutputDirectory">Normalized output directory with a trailing separator.</param>
    /// <param name="token">Cancellation token.</param>
    /// <param name="progress">Optional extraction progress receiver.</param>
    private static void ExtractZipWithOpenRead(
        string archivePath,
        string outputDirectory,
        string fullOutputDirectory,
        CancellationToken token,
        IProgress<ArchiveProgress>? progress = null
    )
    {
        const int maxRetries = 3;
        const int bufferSize = 1024 * 1024;

        for (var attempt = 1; attempt <= maxRetries; attempt++)
        {
            try
            {
                using var archive = ZipFile.OpenRead(archivePath);
                var entries = archive
                    .Entries.Where(static entry => !string.IsNullOrEmpty(entry.Name))
                    .ToList();
                var totalBytes = entries.Sum(static entry => entry.Length);
                var totalEntries = entries.Count;
                var processedBytes = 0L;
                var completedEntries = 0;
                var buffer = new byte[bufferSize];

                foreach (var entry in entries)
                {
                    token.ThrowIfCancellationRequested();

                    var destinationPath = Path.GetFullPath(
                        Path.Combine(outputDirectory, entry.FullName)
                    );
                    var comparison = OperatingSystem.IsWindows()
                        ? StringComparison.OrdinalIgnoreCase
                        : StringComparison.Ordinal;
                    if (!destinationPath.StartsWith(fullOutputDirectory, comparison))
                    {
                        throw new SecurityException(
                            "Attempted to extract file outside of the target directory."
                        );
                    }

                    var directory = Path.GetDirectoryName(destinationPath);
                    if (!string.IsNullOrEmpty(directory) && !Directory.Exists(directory))
                        Directory.CreateDirectory(directory);

                    using (var input = entry.Open())
                    using (var output = File.Create(destinationPath))
                    {
                        int read;
                        while ((read = input.Read(buffer, 0, buffer.Length)) > 0)
                        {
                            token.ThrowIfCancellationRequested();
                            output.Write(buffer, 0, read);
                            processedBytes += read;
                            progress?.Report(
                                new ArchiveProgress(
                                    processedBytes,
                                    totalBytes,
                                    completedEntries,
                                    totalEntries
                                )
                            );
                        }
                    }

                    completedEntries++;
                    progress?.Report(
                        new ArchiveProgress(
                            processedBytes,
                            totalBytes,
                            completedEntries,
                            totalEntries
                        )
                    );
                }

                return;
            }
            catch (Exception ex)
                when (ex is IOException or UnauthorizedAccessException && attempt < maxRetries)
            {
                Thread.Sleep(attempt * 1000);
            }
        }
    }

    /// <summary>
    ///     Extracts a 7z with SharpCompress, falling back to 7za when that fails and 7za is
    ///     available.
    /// </summary>
    /// <param name="archivePath">Path of the 7z file.</param>
    /// <param name="outputDirectory">Directory that receives the extracted files.</param>
    /// <param name="onLog">Log callback.</param>
    /// <param name="token">Cancellation token.</param>
    private async Task ExtractSevenZipArchiveAsync(
        string archivePath,
        string outputDirectory,
        Action<string> onLog,
        CancellationToken token
    )
    {
        try
        {
            ExtractArchiveWithFallback(
                archivePath,
                outputDirectory,
                onLog,
                FileExtensions.SevenZip,
                static stream => SevenZipArchive.OpenArchive(stream),
                token
            );
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            if (_isSevenZipAvailable)
            {
                onLog(
                    $"SharpCompress extraction failed ({ex.Message}). Trying {_sevenZipName} fallback..."
                );
                await ExtractWith7ZaAsync(archivePath, outputDirectory, onLog, token)
                    .ConfigureAwait(false);
            }
            else
            {
                throw;
            }
        }
    }

    /// <summary>
    ///     Extracts an archive with the bundled 7za executable.
    /// </summary>
    /// <param name="archivePath">Path of the archive file.</param>
    /// <param name="outputDirectory">Directory that receives the extracted files.</param>
    /// <param name="onLog">Log callback.</param>
    /// <param name="token">Cancellation token.</param>
    private async Task ExtractWith7ZaAsync(
        string archivePath,
        string outputDirectory,
        Action<string> onLog,
        CancellationToken token
    )
    {
        var archiveFileName = Path.GetFileName(archivePath);
        onLog($"Extracting with {_sevenZipName}: {archiveFileName}");

        if (!File.Exists(_sevenZipExePath))
        {
            throw new InvalidOperationException(
                $"Could not start {MissingSevenZipExtractorMarker} '{_sevenZipExePath}': the file is missing. "
                    + "The CHD Studio release archive was not extracted completely, or CHD Studio was started "
                    + "directly from inside an archive manager. Extract the complete release archive to a "
                    + $"permanent folder (keep {_sevenZipName} beside the CHDStudio executable) and try again, "
                    + $"or extract '{archiveFileName}' manually and add the extracted image."
            );
        }

        using var process = new Process();
        var outputBuilder = new StringBuilder();
        Lock outputLock = new();

        try
        {
            process.StartInfo = new ProcessStartInfo
            {
                FileName = _sevenZipExePath,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true,
                ErrorDialog = false
            };
            // ArgumentList quotes each argument, so a file name containing a quote cannot break out
            // of its argument and inject switches into the 7-Zip command line.
            process.StartInfo.ArgumentList.Add("x");
            process.StartInfo.ArgumentList.Add(archivePath);
            process.StartInfo.ArgumentList.Add($"-o{outputDirectory}");
            process.StartInfo.ArgumentList.Add("-y");
            process.OutputDataReceived += (_, args) =>
            {
                if (args.Data != null)
                {
                    lock (outputLock)
                    {
                        outputBuilder.AppendLine(args.Data);
                    }
                }
            };
            process.ErrorDataReceived += (_, args) =>
            {
                if (args.Data != null)
                {
                    lock (outputLock)
                    {
                        outputBuilder.AppendLine(args.Data);
                    }
                }
            };
            try
            {
                process.Start();
            }
            catch (Win32Exception ex)
            {
                // The common Unix failure is a bundled tool whose extractor dropped the execute
                // bit; without this translation the user only sees "Permission denied" with no
                // hint that one chmod fixes it.
                var hint =
                    !OperatingSystem.IsWindows() && ex.NativeErrorCode == 13
                        ? $" The file is not executable; run 'chmod +x \"{_sevenZipExePath}\"' or install 7-Zip."
                        : string.Empty;
                throw new InvalidOperationException(
                    $"Could not start {MissingSevenZipExtractorMarker} '{_sevenZipExePath}'.{hint} "
                        + "Make sure the complete CHD Studio release archive was extracted to a permanent "
                        + $"folder (keep {_sevenZipName} beside the CHDStudio executable), or extract "
                        + $"'{archiveFileName}' manually and add the extracted image. ({ex.Message})",
                    ex
                );
            }

            process.BeginOutputReadLine();
            process.BeginErrorReadLine();
            await process.WaitForExitAsync(token).ConfigureAwait(false);
            process.WaitForExit();

            string outputText;
            lock (outputLock)
            {
                outputText = outputBuilder.ToString();
            }

            if (process.ExitCode != 0)
            {
                if (
                    process.ExitCode == 2
                    || outputText.Contains("Is not archive", StringComparison.OrdinalIgnoreCase)
                    || outputText.Contains("Cannot open", StringComparison.OrdinalIgnoreCase)
                )
                {
                    throw new InvalidDataException(
                        $"{_sevenZipName}: archive is invalid or corrupt ({Path.GetFileName(archivePath)}). Output: {outputText}"
                    );
                }

                throw new InvalidOperationException(
                    DescribeSevenZipFailure(
                        process.ExitCode,
                        outputText,
                        _sevenZipName,
                        Path.GetFileName(archivePath)
                    )
                );
            }

            onLog($"Successfully extracted {Path.GetFileName(archivePath)} with {_sevenZipName}");
        }
        catch (OperationCanceledException)
        {
            try
            {
                if (!process.HasExited)
                    process.Kill(true);
            }
            catch (Exception ex)
                when (ex
                      is InvalidOperationException
                      or NotSupportedException
                      or Win32Exception
                      or AggregateException
                      or ObjectDisposedException
                )
            {
                // Best effort: the process already exited or cannot be killed.
            }

            throw;
        }
    }

    /// <summary>
    ///     Builds the message for a 7-Zip run that exited with a nonzero status. A signal exit
    ///     (128 + signal on Unix, for example 137 = SIGKILL) is reported explicitly: the tool
    ///     printed nothing, so the generic "exit code 137" text left users with no clue about what
    ///     happened or what to do.
    /// </summary>
    /// <param name="exitCode">The process exit code reported by the OS.</param>
    /// <param name="outputText">The combined standard output and error text.</param>
    /// <param name="sevenZipName">Name of the executable that ran (7zz, 7za, ...).</param>
    /// <param name="archiveFileName">File name of the archive being extracted.</param>
    /// <returns>A user-facing description of the failure.</returns>
    internal static string DescribeSevenZipFailure(
        int exitCode,
        string outputText,
        string sevenZipName,
        string archiveFileName
    )
    {
        return DescribeSevenZipFailure(
            exitCode,
            outputText,
            sevenZipName,
            archiveFileName,
            !OperatingSystem.IsWindows()
        );
    }

    /// <summary>
    ///     Signal-aware overload of <see cref="DescribeSevenZipFailure(int, string, string, string)" />.
    ///     The Unix flag is explicit so the message can be tested on any host.
    /// </summary>
    /// <param name="exitCode">The process exit code reported by the OS.</param>
    /// <param name="outputText">The combined standard output and error text.</param>
    /// <param name="sevenZipName">Name of the executable that ran (7zz, 7za, ...).</param>
    /// <param name="archiveFileName">File name of the archive being extracted.</param>
    /// <param name="isUnix">True to interpret codes above 128 as 128 + signal number.</param>
    /// <returns>A user-facing description of the failure.</returns>
    internal static string DescribeSevenZipFailure(
        int exitCode,
        string outputText,
        string sevenZipName,
        string archiveFileName,
        bool isUnix
    )
    {
        var suffix = string.IsNullOrWhiteSpace(outputText)
            ? string.Empty
            : $" Output: {outputText}";

        if (isUnix && exitCode is > 128 and < 160)
        {
            var signal = exitCode - 128;
            var reason = exitCode == 137
                ? " The system ran out of memory or a security tool stopped the process."
                : string.Empty;

            return $"{sevenZipName} was terminated by signal {signal} while extracting "
                + $"'{archiveFileName}' (exit code {exitCode}).{reason} "
                + "Close other applications and try again, or extract the archive manually with 7-Zip "
                + "and add the extracted image to the conversion list. On macOS, an unsigned bundled "
                + "7zz blocked by Gatekeeper can also be stopped this way; allowing the app in "
                + "System Settings > Privacy & Security clears it."
                + suffix;
        }

        return $"{sevenZipName} extraction failed with exit code {exitCode}. Output: {outputText}";
    }

    /// <summary>
    ///     Extracts a RAR archive, including multi-part sets. SharpCompress only decodes a
    ///     multi-volume RAR when it is opened from disk through the first volume, so a later part is
    ///     redirected to the first volume before extraction; opening an individual part as a stream
    ///     makes its decoder fail on data that begins in an earlier volume. When the direct read
    ///     fails for a non-archive reason (a transient network-share hiccup, typically) every volume
    ///     of the set is copied to a temp folder and the extraction is retried there.
    /// </summary>
    /// <param name="archivePath">Full path to any volume of the archive.</param>
    /// <param name="outputDirectory">Directory where extracted files will be written.</param>
    /// <param name="onLog">Callback for logging messages.</param>
    /// <param name="token">Cancellation token to abort the operation.</param>
    private static void ExtractRarArchive(
        string archivePath,
        string outputDirectory,
        Action<string> onLog,
        CancellationToken token
    )
    {
        var fullOutputDirectory =
            Path.GetFullPath(outputDirectory)
                .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
            + Path.DirectorySeparatorChar;
        var firstVolume =
            RarVolumeSet.FindFirstVolume(archivePath)
            ?? throw new InvalidFormatException(
                $"Multi-part rar file is incomplete. The first volume of '{Path.GetFileName(archivePath)}' was not found in its folder."
            );

        try
        {
            ExtractRarEntriesFromPath(firstVolume, outputDirectory, fullOutputDirectory, token);
            return;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            onLog(
                $"Direct extraction failed ({ex.Message}). Skipping fallback because source file is missing."
            );
            throw;
        }
        catch (Exception ex) when (IsArchiveDamageException(ex))
        {
            throw;
        }
        catch (Exception ex)
        {
            onLog(
                $"Direct extraction failed ({ex.Message}). Attempting fallback with local copy..."
            );
        }

        var tempRoot = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        var firstVolumeName = Path.GetFileName(firstVolume);
        Directory.CreateDirectory(tempRoot);
        try
        {
            foreach (var volume in RarVolumeSet.GetVolumePaths(firstVolume))
            {
                CopyFileWithRetry(volume, Path.Combine(tempRoot, Path.GetFileName(volume)));
            }

            ExtractRarEntriesFromPath(
                Path.Combine(tempRoot, firstVolumeName),
                outputDirectory,
                fullOutputDirectory,
                token
            );
        }
        finally
        {
            TryDeleteDirectory(tempRoot);
        }
    }

    /// <summary>
    ///     Opens a RAR set from disk through its first volume and writes every file entry.
    /// </summary>
    /// <param name="firstVolumePath">Full path to the first volume of the set.</param>
    /// <param name="outputDirectory">Directory where extracted files will be written.</param>
    /// <param name="fullOutputDirectory">Output directory with a trailing separator, for the escape check.</param>
    /// <param name="token">Cancellation token to abort the operation.</param>
    private static void ExtractRarEntriesFromPath(
        string firstVolumePath,
        string outputDirectory,
        string fullOutputDirectory,
        CancellationToken token
    )
    {
        using var archive = RarArchive.OpenArchive(new FileInfo(firstVolumePath));
        ExtractArchiveEntries(archive, outputDirectory, fullOutputDirectory, token);
    }

    /// <summary>
    ///     True for exceptions that mean the archive data itself is damaged, encrypted or
    ///     unsupported, so retrying through a local copy cannot help. SharpCompress throws
    ///     <see cref="NullReferenceException" />, <see cref="ArgumentOutOfRangeException" /> and
    ///     <see cref="IndexOutOfRangeException" /> from inside its RAR decoders on malformed data;
    ///     those are archive problems rather than app bugs and must not trigger a retry or a bug
    ///     report.
    /// </summary>
    /// <param name="ex">Exception to classify.</param>
    private static bool IsArchiveDamageException(Exception ex)
    {
        return ex is InvalidDataException
                   or IncompleteArchiveException
                   or CryptographicException
                   or ArchiveOperationException
                   or InvalidFormatException
                   or IndexOutOfRangeException
                   or ArgumentOutOfRangeException
                   or NullReferenceException
               || string.Equals(
                   ex.GetType().FullName,
                   "SharpCompress.Compressors.LZMA.DataErrorException",
                   StringComparison.Ordinal
               );
    }

    /// <summary>
    ///     Extracts archive entries using the specified archive opener function, with a fallback
    ///     strategy that copies the archive to a temp file before extraction if the direct
    ///     stream-based extraction fails.
    /// </summary>
    /// <typeparam name="TArchive">The SharpCompress archive type.</typeparam>
    /// <param name="archivePath">Full path to the archive file.</param>
    /// <param name="outputDirectory">Directory where extracted files will be written.</param>
    /// <param name="onLog">Callback for logging messages.</param>
    /// <param name="tempExtension">File extension to use for the temporary copy.</param>
    /// <param name="openArchive">Factory function that opens an archive from a stream.</param>
    /// <param name="token">Cancellation token to abort the operation.</param>
    internal static void ExtractArchiveWithFallback<TArchive>(
        string archivePath,
        string outputDirectory,
        Action<string> onLog,
        string tempExtension,
        Func<Stream, TArchive> openArchive,
        CancellationToken token
    )
        where TArchive : IArchive, IDisposable
    {
        var fullOutputDirectory =
            Path.GetFullPath(outputDirectory)
                .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
            + Path.DirectorySeparatorChar;
        var directExtractionSuccess = false;

        try
        {
            using var stream = File.OpenRead(archivePath);
            using var archive = openArchive(stream);
            ExtractArchiveEntries(archive, outputDirectory, fullOutputDirectory, token);
            directExtractionSuccess = true;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            onLog(
                $"Direct extraction failed ({ex.Message}). Skipping fallback because source file is missing."
            );
            throw;
        }
        catch (Exception ex)
        {
            onLog($"Direct extraction failed ({ex.Message}).");

            if (IsArchiveDamageException(ex))
            {
                throw;
            }

            onLog("Attempting fallback with local copy...");

            Logger.Debug(
                ex,
                "Direct extraction failed, will fall back to temp-copy extraction"
            );
        }

        if (directExtractionSuccess)
            return;

        var sanitizedArchivePath = Path.Combine(
            Path.GetTempPath(),
            $"{Guid.NewGuid():N}{tempExtension}"
        );
        try
        {
            // A transient SMB hiccup that broke direct streaming will likely also break
            // an immediate copy, so retry the copy before surfacing a network error.
            CopyFileWithRetry(archivePath, sanitizedArchivePath);
            using var stream = File.OpenRead(sanitizedArchivePath);
            using var archive = openArchive(stream);
            ExtractArchiveEntries(archive, outputDirectory, fullOutputDirectory, token);
        }
        finally
        {
            TryDeleteFile(sanitizedArchivePath);
        }
    }

    /// <summary>
    ///     Writes every file entry of an opened SharpCompress archive, rejecting entries that would
    ///     escape the output directory.
    /// </summary>
    /// <param name="archive">The opened archive.</param>
    /// <param name="outputDirectory">Directory that receives the extracted files.</param>
    /// <param name="fullOutputDirectory">Normalized output directory with a trailing separator.</param>
    /// <param name="token">Cancellation token.</param>
    private static void ExtractArchiveEntries(
        IArchive archive,
        string outputDirectory,
        string fullOutputDirectory,
        CancellationToken token
    )
    {
        foreach (var entry in archive.Entries.Where(static e => !e.IsDirectory))
        {
            token.ThrowIfCancellationRequested();
            if (entry.Key == null)
                continue;

            var destinationPath = Path.GetFullPath(Path.Combine(outputDirectory, entry.Key));
            var comparison = OperatingSystem.IsWindows()
                ? StringComparison.OrdinalIgnoreCase
                : StringComparison.Ordinal;
            if (!destinationPath.StartsWith(fullOutputDirectory, comparison))
            {
                throw new SecurityException(
                    "Attempted to extract file outside of the target directory."
                );
            }

            var directory = Path.GetDirectoryName(destinationPath);
            if (!string.IsNullOrEmpty(directory) && !Directory.Exists(directory))
                Directory.CreateDirectory(directory);

            WriteEntryWithRetry(entry, destinationPath);
        }
    }

    /// <summary>
    ///     Writes one archive entry to disk, retrying transient I/O failures.
    /// </summary>
    /// <param name="entry">The entry to write.</param>
    /// <param name="destinationPath">Destination path for the entry.</param>
    private static void WriteEntryWithRetry(IArchiveEntry entry, string destinationPath)
    {
        const int maxRetries = 3;
        for (var attempt = 1;; attempt++)
        {
            try
            {
                entry.WriteToFile(destinationPath);
                return;
            }
            catch (IOException) when (attempt < maxRetries)
            {
                Thread.Sleep(attempt * 1000);
            }
        }
    }

    /// <summary>
    ///     Deletes a file, ignoring any failure.
    /// </summary>
    /// <param name="filePath">Path of the file to delete.</param>
    private static void TryDeleteFile(string filePath)
    {
        try
        {
            File.Delete(filePath);
        }
        catch
        {
            /* ignore */
        }
    }

    /// <summary>
    ///     Recursively deletes a directory, ignoring any failure.
    /// </summary>
    /// <param name="directoryPath">Path of the directory to delete.</param>
    private static void TryDeleteDirectory(string directoryPath)
    {
        try
        {
            if (Directory.Exists(directoryPath))
                Directory.Delete(directoryPath, true);
        }
        catch
        {
            /* ignore */
        }
    }

    /// <summary>
    ///     Copies a file with retries for transient I/O failures (e.g. SMB hiccups when the
    ///     source lives on a NAS). Missing-source errors are not retried.
    /// </summary>
    private static void CopyFileWithRetry(
        string sourcePath,
        string destinationPath,
        int maxAttempts = 4
    )
    {
        for (var attempt = 1;; attempt++)
        {
            try
            {
                File.Copy(sourcePath, destinationPath, true);
                return;
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
                when (
                    ex is FileNotFoundException or DirectoryNotFoundException
                )
            {
                throw;
            }
            catch (IOException) when (attempt < maxAttempts)
            {
                TryDeleteFile(destinationPath);
                Thread.Sleep(attempt * 1000);
            }
            catch (UnauthorizedAccessException) when (attempt < maxAttempts)
            {
                TryDeleteFile(destinationPath);
                Thread.Sleep(attempt * 1000);
            }
        }
    }

    /// <summary>
    ///     Returns whether the exception is a "disk full" I/O error on Windows or Unix.
    /// </summary>
    /// <param name="ex">The exception to inspect.</param>
    /// <returns><see langword="true" /> for disk-full errors.</returns>
    private static bool IsDiskFullException(Exception ex)
    {
        if (ex is not IOException io) return false;
        if (io.HResult is -2147024784 or -2147024783) return true;
        if (!OperatingSystem.IsWindows())
        {
            // .NET exposes the Unix errno as HResult (ENOSPC = 28).
            return io.HResult == 28
                   || io.Message.Contains("No space left on device", StringComparison.OrdinalIgnoreCase);
        }

        return false;
    }

    /// <summary>
    ///     Detects the SharpCompress error thrown when a multi-part RAR is missing one of its volumes.
    /// </summary>
    internal static bool IsMultiPartRarError(Exception ex)
    {
        return ex is InvalidFormatException
               && ex.Message.Contains("Multi-part", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    ///     Detects I/O errors caused by an unavailable network location (disconnected drive/share).
    ///     Message matching is locale-independent: Win32 error codes are checked via HResult so
    ///     non-English Windows builds (e.g. French "Erreur réseau inattendue." for
    ///     ERROR_UNEXP_NET_ERR) are recognised, with message substrings as a fallback.
    /// </summary>
    internal static bool IsNetworkUnavailableError(Exception ex)
    {
        for (var current = ex; current != null; current = current.InnerException)
        {
            // HRESULT_FROM_WIN32(code) = 0x80070000 | code. Mask to the Win32 facility code.
            var win32 = current.HResult & 0xFFFF;
            switch (win32)
            {
                case 53: // ERROR_BAD_NETPATH ("The network path was not found.")
                case 59: // ERROR_UNEXP_NET_ERR ("An unexpected network error occurred.")
                case 64: // ERROR_NETNAME_DELETED ("The specified network name is no longer available.")
                case 67: // ERROR_BAD_NET_NAME ("The network name cannot be found.")
                case 1203: // ERROR_NO_NET_OR_BAD_PATH
                case 1222: // ERROR_NO_NETWORK ("The network is not present or not started.")
                case 1231: // ERROR_NETWORK_UNREACHABLE ("The network location cannot be reached.")
                    return true;
            }

            var message = current.Message;
            if (
                message.Contains("network path was not found", StringComparison.OrdinalIgnoreCase)
                || message.Contains(
                    "network location cannot be reached",
                    StringComparison.OrdinalIgnoreCase
                )
                || message.Contains(
                    "network name is no longer available",
                    StringComparison.OrdinalIgnoreCase
                )
                || message.Contains(
                    "The specified network name",
                    StringComparison.OrdinalIgnoreCase
                )
                || message.Contains(
                    "An unexpected network error occurred",
                    StringComparison.OrdinalIgnoreCase
                )
                // Locale fallback for non-English Windows builds: the Win32 message above
                // is localised (e.g. French "Erreur réseau inattendue." for
                // ERROR_UNEXP_NET_ERR, "Chemin réseau introuvable.", "Le nom réseau
                // spécifié n'est plus disponible."). HResult is the primary signal;
                // this covers cases where it was lost (wrapped/rethrown exceptions).
                // Note: no generic English "network" substring here — it would also
                // match a UNC path such as "\\NETWORK\share\..." embedded in an
                // unrelated message (e.g. access denied).
                || message.Contains("réseau", StringComparison.OrdinalIgnoreCase)
                || message.Contains("reseau", StringComparison.OrdinalIgnoreCase)
            )
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    ///     Checks the temp drive for enough free space to extract the archive, returning a
    ///     user-facing message when it is too small.
    /// </summary>
    /// <param name="originalArchivePath">Path of the archive being extracted.</param>
    /// <param name="tempDirectoryRoot">Directory whose drive is checked.</param>
    /// <param name="archiveFileName">Archive name used in the message.</param>
    /// <param name="totalSetSize">Pre-measured set size, or -1 to estimate per file.</param>
    /// <param name="token">Cancellation token.</param>
    /// <returns>The warning message, or null when there is enough space.</returns>
    private static async Task<string?> CheckTempDiskSpaceAsync(
        string originalArchivePath,
        string tempDirectoryRoot,
        string archiveFileName,
        long totalSetSize = -1,
        CancellationToken token = default
    )
    {
        try
        {
            var driveRoot = Path.GetPathRoot(Path.GetFullPath(tempDirectoryRoot));
            if (string.IsNullOrEmpty(driveRoot))
                return null;

            var drive = new DriveInfo(driveRoot);
            if (drive.DriveType == DriveType.Network || !drive.IsReady)
                return null;

            var availableSpace = drive.AvailableFreeSpace;

            long estimatedUncompressedSize;
            if (totalSetSize >= 0)
            {
                // The caller already measured the whole set (e.g. every volume of a split
                // archive); a per-file estimate would under-require by the volume count.
                estimatedUncompressedSize = totalSetSize;
            }
            else
            {
                try
                {
                    // Opening a ZIP reads its central directory; do that off the UI thread so a
                    // slow or sleeping drive cannot stall the window before extraction starts.
                    estimatedUncompressedSize = await Task.Run(
                            () => EstimateArchiveUncompressedSize(originalArchivePath),
                            token
                        )
                        .ConfigureAwait(false);
                }
                catch
                {
                    estimatedUncompressedSize = new FileInfo(originalArchivePath).Length;
                }
            }

            var safetyMargin = Math.Max(estimatedUncompressedSize / 10, 100L * 1024 * 1024);
            var requiredSpace = estimatedUncompressedSize + safetyMargin;

            if (availableSpace < requiredSpace)
            {
                var requiredGb = requiredSpace / (1024.0 * 1024.0 * 1024.0);
                var availableGb = availableSpace / (1024.0 * 1024.0 * 1024.0);
                return
                    $"Not enough disk space on {driveRoot.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)}. Need at least {requiredGb:F1} GB to extract {archiveFileName}, but only {availableGb:F1} GB available. Free up space or change your system TEMP directory to a drive with more space.";
            }
        }
        catch
        {
            // ignored
        }

        return null;
    }

    /// <summary>
    ///     Estimates the uncompressed size of an archive (exact for zips, compressed size
    ///     otherwise).
    /// </summary>
    /// <param name="archivePath">Path of the archive.</param>
    /// <returns>The estimated size in bytes.</returns>
    private static long EstimateArchiveUncompressedSize(string archivePath)
    {
        var extension = Path.GetExtension(archivePath);
        if (extension.Equals(FileExtensions.Zip, StringComparison.OrdinalIgnoreCase))
        {
            using var archive = ZipFile.OpenRead(archivePath);
            return archive.Entries.Sum(static e => e.Length);
        }

        return new FileInfo(archivePath).Length;
    }
}
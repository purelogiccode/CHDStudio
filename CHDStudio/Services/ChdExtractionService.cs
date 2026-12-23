using System.Diagnostics;
using System.Text;
using CHDSharp;
using CHDSharp.Models;
using CHDStudio.Models;
using CHDStudio.Utilities;

namespace CHDStudio.Services;

/// <summary>
///     Extracts CD, GD-ROM and TOC layouts with CHDSharp. Handles single-BIN CUE, split-BIN CUE,
///     GD-ROM Redump CUE/BIN, GDI and cdrdao TOC output, with optional raw 2448-byte frames.
/// </summary>
internal static class ChdExtractionService
{
    /// <summary>
    ///     Resolves the concrete CD extraction layout for a selected format and detected command.
    /// </summary>
    /// <param name="format">Selected extraction format.</param>
    /// <param name="extractCommand">Detected or forced chdman extraction command.</param>
    /// <param name="isGdRom">True when the CHD is a GD-ROM image.</param>
    /// <returns>The concrete layout.</returns>
    /// <exception cref="ArgumentException">The format is not a CD/GD-ROM extraction format.</exception>
    internal static ChdExtractionLayout ResolveLayout(
        ChdExtractionFormat format,
        string extractCommand,
        bool isGdRom
    )
    {
        return format switch
        {
            ChdExtractionFormat.Cd => isGdRom
                ? ChdExtractionLayout.GdRomCue
                : ChdExtractionLayout.SingleCd,
            ChdExtractionFormat.CdSplit => isGdRom
                ? ChdExtractionLayout.GdRomCue
                : ChdExtractionLayout.SplitCd,
            ChdExtractionFormat.Gdi => ChdExtractionLayout.Gdi,
            ChdExtractionFormat.Toc => ChdExtractionLayout.Toc,
            ChdExtractionFormat.Auto
                when string.Equals(extractCommand, "extractcd", StringComparison.Ordinal) =>
                isGdRom ? ChdExtractionLayout.Gdi : ChdExtractionLayout.SingleCd,
            _ => throw new ArgumentException(
                $"Format '{format}' is not a CD or GD-ROM extraction layout.",
                nameof(format)
            )
        };
    }

    /// <summary>
    ///     Extracts an opened CD/GD-ROM CHD into <paramref name="outputDir" /> using the supplied
    ///     concrete layout.
    /// </summary>
    /// <param name="chd">Opened CHD image.</param>
    /// <param name="layout">CD/GD-ROM extraction layout.</param>
    /// <param name="rawFrames">
    ///     True to write full 2448-byte raw frames (data plus subcode) where supported; false to
    ///     write cooked sectors like chdman.
    /// </param>
    /// <param name="outputDir">Destination directory.</param>
    /// <param name="baseFileName">Base file name for extracted tracks and descriptors.</param>
    /// <param name="progress">Optional progress reporter.</param>
    /// <param name="token">Cancellation token.</param>
    /// <param name="cueStyle">CUE sheet style for extracted CD/GD-ROM descriptors.</param>
    /// <returns>The paths of the created files.</returns>
    /// <exception cref="InvalidDataException">Extraction failed or the image type is unsupported.</exception>
    internal static IReadOnlyList<string> ExtractCdToDirectory(
        ChdFile chd,
        ChdExtractionLayout layout,
        bool rawFrames,
        string outputDir,
        string baseFileName,
        IProgress<ChdProgress>? progress,
        CancellationToken token,
        ChdCueStyle cueStyle = ChdCueStyle.Chdman
    )
    {
        ArgumentNullException.ThrowIfNull(chd);
        ArgumentException.ThrowIfNullOrEmpty(outputDir);
        ArgumentException.ThrowIfNullOrEmpty(baseFileName);

        return layout switch
        {
            ChdExtractionLayout.SingleCd => ExtractSingleCd(
                chd,
                rawFrames,
                outputDir,
                baseFileName,
                progress,
                token,
                cueStyle
            ),
            ChdExtractionLayout.SplitCd => ExtractSplitCd(
                chd,
                rawFrames,
                outputDir,
                baseFileName,
                progress,
                token,
                cueStyle
            ),
            ChdExtractionLayout.GdRomCue => ExtractGdRomCue(
                chd,
                rawFrames,
                outputDir,
                baseFileName,
                progress,
                token,
                cueStyle
            ),
            ChdExtractionLayout.Gdi when rawFrames => throw new InvalidDataException(
                "GDI extraction writes 2352-byte tracks, so raw 2448-byte frames are not supported for GDI output. Clear the raw-frame option or choose CD (.cue), Split BIN/CUE or TOC output."
            ),
            ChdExtractionLayout.Gdi => ExtractGdi(
                chd,
                outputDir,
                baseFileName,
                progress,
                token
            ),
            ChdExtractionLayout.Toc => ExtractToc(
                chd,
                outputDir,
                baseFileName,
                progress,
                token
            ),
            _ => throw new ArgumentOutOfRangeException(nameof(layout), layout, null)
        };
    }

    /// <summary>
    ///     Builds a multi-FILE CUE sheet for split-BIN CD output from the CHD track metadata.
    /// </summary>
    /// <param name="tracks">CD tracks in file order.</param>
    /// <param name="trackFiles">File name for each track, matching <paramref name="tracks" />.</param>
    /// <returns>The CUE sheet text.</returns>
    /// <exception cref="ArgumentException">The track and file lists differ in length.</exception>
    internal static string BuildSplitCueSheet(
        IReadOnlyList<ChdTrackInfo> tracks,
        IReadOnlyList<string> trackFiles
    )
    {
        ArgumentNullException.ThrowIfNull(tracks);
        ArgumentNullException.ThrowIfNull(trackFiles);
        if (tracks.Count != trackFiles.Count)
        {
            throw new ArgumentException(
                $"Expected {tracks.Count} track filenames, got {trackFiles.Count}.",
                nameof(trackFiles)
            );
        }

        var builder = new StringBuilder();
        for (var index = 0; index < tracks.Count; index++)
        {
            var track = tracks[index];
            if (index > 0)
                builder.AppendLine();

            builder
                .Append("FILE \"")
                .Append(trackFiles[index])
                .AppendLine("\" BINARY");
            builder.Append("  TRACK ")
                .Append((index + 1).ToString("D2", System.Globalization.CultureInfo.InvariantCulture))
                .Append(' ')
                .AppendLine(track.GetTypeString());

            switch (track.PreGap)
            {
                case > 0 when track.PreGapDataSize == 0:
                    builder.Append("    PREGAP ").AppendLine(FramesToMsf(track.PreGap));
                    builder.AppendLine("    INDEX 01 00:00:00");
                    break;
                case > 0:
                    builder.AppendLine("    INDEX 00 00:00:00");
                    builder.Append("    INDEX 01 ").AppendLine(FramesToMsf(track.PreGap));
                    break;
                default:
                    builder.AppendLine("    INDEX 01 00:00:00");
                    break;
            }

            if (track.PostGap > 0)
                builder.Append("    POSTGAP ").AppendLine(FramesToMsf(track.PostGap));
        }

        return builder.ToString();
    }

    /// <summary>Converts a generated CUE sheet to the selected output style.</summary>
    /// <param name="cueText">Generated CUE sheet text.</param>
    /// <param name="style">Selected CUE style.</param>
    /// <returns>The CUE sheet in the requested style.</returns>
    internal static string ApplyCueStyle(string cueText, ChdCueStyle style)
    {
        ArgumentNullException.ThrowIfNull(cueText);
        if (style == ChdCueStyle.Chdman && CountFileLines(cueText) <= 1)
            return cueText;

        return CueConverter.ConvertCue(cueText, MapCueStyle(style));
    }

    /// <summary>Maps the application CUE style to CHDSharp's <see cref="CueStyle" />.</summary>
    /// <param name="style">Application CUE style.</param>
    /// <returns>The matching CHDSharp CUE style.</returns>
    internal static CueStyle MapCueStyle(ChdCueStyle style)
    {
        return style switch
        {
            ChdCueStyle.Chdman => CueStyle.Chdman,
            ChdCueStyle.Redump => CueStyle.Redump,
            ChdCueStyle.RedumpCatalog => CueStyle.RedumpCatalog,
            _ => throw new ArgumentOutOfRangeException(nameof(style), style, null)
        };
    }

    /// <summary>Counts FILE lines in a CUE sheet.</summary>
    /// <param name="cueText">CUE sheet text.</param>
    /// <returns>The number of FILE lines.</returns>
    private static int CountFileLines(string cueText)
    {
        return cueText
            .Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries)
            .Count(static rawLine =>
                rawLine.TrimStart().StartsWith("FILE ", StringComparison.Ordinal)
            );
    }

    /// <summary>
    ///     Returns the binary files referenced by a CUE sheet's <c>FILE</c> lines, resolved against
    ///     the cue file's directory.
    /// </summary>
    /// <param name="cuePath">Path of the CUE sheet.</param>
    /// <returns>The referenced file paths, or an empty list when none can be parsed.</returns>
    internal static IReadOnlyList<string> GetCueReferencedFiles(string cuePath)
    {
        var files = new List<string>();
        string cueText;
        try
        {
            cueText = File.ReadAllText(cuePath);
        }
        catch (Exception ex)
            when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return files;
        }

        var directory = Path.GetDirectoryName(cuePath) ?? string.Empty;
        foreach (
            var rest in cueText
                .Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries)
                .Select(static rawLine => rawLine.Trim())
                .Where(static line =>
                    line.StartsWith("FILE ", StringComparison.OrdinalIgnoreCase)
                )
                .Select(static line => line[5..].TrimStart())
        )
        {
            string fileName;
            if (rest.StartsWith('"'))
            {
                var closing = rest.IndexOf('"', 1);
                if (closing <= 1)
                    continue;
                fileName = rest[1..closing];
            }
            else
            {
                var space = rest.IndexOf(' ');
                fileName = space >= 0 ? rest[..space] : rest;
            }

            if (fileName.Length == 0)
                continue;

            var fullPath = Path.IsPathRooted(fileName)
                ? fileName
                : Path.Join(directory, fileName);
            if (!files.Contains(fullPath, StringComparer.OrdinalIgnoreCase))
                files.Add(fullPath);
        }

        return files;
    }

    /// <summary>Extracts a plain CD image as a single BIN plus CUE.</summary>
    /// <param name="chd">Opened CHD image.</param>
    /// <param name="rawFrames">True to write raw 2448-byte frames.</param>
    /// <param name="outputDir">Destination directory.</param>
    /// <param name="baseFileName">Base output name.</param>
    /// <param name="progress">Optional progress reporter.</param>
    /// <param name="token">Cancellation token.</param>
    /// <param name="cueStyle">CUE sheet style.</param>
    /// <returns>The created file paths.</returns>
    private static IReadOnlyList<string> ExtractSingleCd(
        ChdFile chd,
        bool rawFrames,
        string outputDir,
        string baseFileName,
        IProgress<ChdProgress>? progress,
        CancellationToken token,
        ChdCueStyle cueStyle
    )
    {
        EnsureCdImage(chd);
        EnsureCdTracks(chd);
        var result = chd.ExtractToDirectoryWithReporting(
            outputDir,
            baseFileName,
            progress,
            token,
            cooked: !rawFrames
        );
        ThrowIfFailed(result);

        if (cueStyle != ChdCueStyle.Chdman)
        {
            var cuePath = Path.Join(outputDir, baseFileName + FileExtensions.Cue);
            var binName = Path.GetFileName(
                Path.Join(outputDir, baseFileName + FileExtensions.Bin)
            );
            File.WriteAllText(
                cuePath,
                chd.GenerateCueSheet(binName, MapCueStyle(cueStyle)),
                new UTF8Encoding(false)
            );
        }

        return result.CreatedFiles;
    }

    /// <summary>Extracts a plain CD image as one BIN per track plus a multi-FILE CUE.</summary>
    /// <param name="chd">Opened CHD image.</param>
    /// <param name="rawFrames">True to write raw 2448-byte frames.</param>
    /// <param name="outputDir">Destination directory.</param>
    /// <param name="baseFileName">Base output name.</param>
    /// <param name="progress">Optional progress reporter.</param>
    /// <param name="token">Cancellation token.</param>
    /// <param name="cueStyle">CUE sheet style.</param>
    /// <returns>The created file paths.</returns>
    private static IReadOnlyList<string> ExtractSplitCd(
        ChdFile chd,
        bool rawFrames,
        string outputDir,
        string baseFileName,
        IProgress<ChdProgress>? progress,
        CancellationToken token,
        ChdCueStyle cueStyle
    )
    {
        EnsureCdImage(chd);
        EnsureCdTracks(chd);
        if (chd.IsGdRom)
        {
            return ExtractGdRomCue(
                chd,
                rawFrames,
                outputDir,
                baseFileName,
                progress,
                token,
                cueStyle
            );
        }

        var tracks = chd.Tracks!;
        var created = new List<string>();
        var trackFiles = new List<string>();
        for (var index = 0; index < tracks.Count; index++)
        {
            var fileName = GetTrackFileName(baseFileName, index + 1);
            var filePath = Path.Join(outputDir, fileName);
            var error = chd.WriteTrackToFile(
                tracks[index],
                filePath,
                cooked: !rawFrames,
                progress,
                token
            );
            if (error != ChdError.Chderrnone)
            {
                throw new InvalidDataException(
                    $"Track {index + 1} extraction failed: {error.GetMessage()} ({error})"
                );
            }

            trackFiles.Add(fileName);
            created.Add(filePath);
        }

        var cuePath = Path.Join(outputDir, baseFileName + FileExtensions.Cue);
        File.WriteAllText(
            cuePath,
            ApplyCueStyle(BuildSplitCueSheet(tracks, trackFiles), cueStyle),
            new UTF8Encoding(false)
        );
        created.Add(cuePath);
        return created;
    }

    /// <summary>Extracts a GD-ROM image as a Redump split CUE/BIN set.</summary>
    /// <param name="chd">Opened CHD image.</param>
    /// <param name="rawFrames">True to write raw 2448-byte frames.</param>
    /// <param name="outputDir">Destination directory.</param>
    /// <param name="baseFileName">Base output name.</param>
    /// <param name="progress">Optional progress reporter.</param>
    /// <param name="token">Cancellation token.</param>
    /// <param name="cueStyle">CUE sheet style.</param>
    /// <returns>The created file paths.</returns>
    private static IReadOnlyList<string> ExtractGdRomCue(
        ChdFile chd,
        bool rawFrames,
        string outputDir,
        string baseFileName,
        IProgress<ChdProgress>? progress,
        CancellationToken token,
        ChdCueStyle cueStyle
    )
    {
        if (!chd.IsGdRom)
            throw new InvalidDataException("GD-ROM CUE extraction requires a GD-ROM image.");
        EnsureCdTracks(chd);

        var cueTracks = chd.GetTracksForCue();
        if (cueTracks.Count != chd.Tracks!.Count)
            throw new InvalidDataException("The GD-ROM track metadata could not be parsed consistently.");

        var created = new List<string>();
        var trackFiles = new List<string>();
        for (var index = 0; index < cueTracks.Count; index++)
        {
            var fileName = GetTrackFileName(baseFileName, index + 1);
            var filePath = Path.Join(outputDir, fileName);
            var error = rawFrames
                ? WriteGdRomRawTrack(
                    chd,
                    cueTracks,
                    index,
                    filePath,
                    progress,
                    token
                )
                : chd.WriteGdRomTrack(index, filePath, cooked: true, progress, token);
            if (error != ChdError.Chderrnone)
            {
                throw new InvalidDataException(
                    $"Track {index + 1} extraction failed: {error.GetMessage()} ({error})"
                );
            }

            trackFiles.Add(fileName);
            created.Add(filePath);
        }

        var cuePath = Path.Join(outputDir, baseFileName + FileExtensions.Cue);
        File.WriteAllText(
            cuePath,
            ApplyCueStyle(chd.GenerateGdRomCueSheet(trackFiles.ToArray()), cueStyle),
            new UTF8Encoding(false)
        );
        created.Add(cuePath);
        return created;
    }

    /// <summary>
    ///     Writes a GD-ROM track as raw 2448-byte frames using the Redump CUE track layout fixup,
    ///     including split pregap frames pulled from the previous track and padding exclusion.
    /// </summary>
    /// <param name="chd">Opened CHD image.</param>
    /// <param name="tracks">GD-ROM track list after the Redump CUE fixup.</param>
    /// <param name="trackIndex">Zero-based track index.</param>
    /// <param name="path">Output file path.</param>
    /// <param name="progress">Optional progress reporter.</param>
    /// <param name="token">Cancellation token.</param>
    /// <returns>The extraction error code, or none on success.</returns>
    private static ChdError WriteGdRomRawTrack(
        ChdFile chd,
        IReadOnlyList<ChdTrackInfo> tracks,
        int trackIndex,
        string path,
        IProgress<ChdProgress>? progress,
        CancellationToken token
    )
    {
        var track = tracks[trackIndex];
        var unitBytes = chd.UnitBytes;
        if (unitBytes == 0)
            return ChdError.Chderrinvalidparameter;

        var actualFrames = track.Frames - track.PadFrames + track.SplitFrames;
        if (actualFrames < 0)
            actualFrames = 0;

        var swapCdda = chd.IsLittleEndianAudio && unitBytes == 2448;
        const int framesPerChunk = 256;
        var buffer = new byte[(int)unitBytes * framesPerChunk];
        var stopwatch = progress is not null ? Stopwatch.StartNew() : null;
        var totalBytes = (ulong)actualFrames * unitBytes;
        var writtenBytes = 0UL;

        try
        {
            using var output = new FileStream(
                path,
                FileMode.Create,
                FileAccess.Write,
                FileShare.None,
                1024 * 1024
            );

            if (track.SplitFrames > 0 && trackIndex > 0)
            {
                var previous = tracks[trackIndex - 1];
                var splitStart = previous.StartFrame
                    + (ulong)Math.Max(previous.Frames - track.SplitFrames, 0);
                var error = WriteRawFrames(
                    chd,
                    output,
                    splitStart,
                    track.SplitFrames,
                    buffer,
                    unitBytes,
                    swapCdda && previous.TrackType == ChdTrackType.Audio,
                    progress,
                    stopwatch,
                    totalBytes,
                    ref writtenBytes,
                    token
                );
                if (error != ChdError.Chderrnone)
                    return error;
            }

            var currentFrames = track.Frames - track.PadFrames;
            if (currentFrames < 0)
                currentFrames = 0;
            return WriteRawFrames(
                chd,
                output,
                track.StartFrame,
                currentFrames,
                buffer,
                unitBytes,
                swapCdda && track.TrackType == ChdTrackType.Audio,
                progress,
                stopwatch,
                totalBytes,
                ref writtenBytes,
                token
            );
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            return ex is InvalidDataException
                ? ChdError.Chderrdecompressionerror
                : ChdError.Chderrwriteerror;
        }
    }

    /// <summary>Copies a contiguous range of raw frames from the CHD to an output stream.</summary>
    /// <param name="chd">Opened CHD image.</param>
    /// <param name="output">Destination stream.</param>
    /// <param name="startFrame">First CHD frame to copy.</param>
    /// <param name="frameCount">Number of frames to copy.</param>
    /// <param name="buffer">Reusable read buffer.</param>
    /// <param name="unitBytes">Frame size in bytes.</param>
    /// <param name="swapCdda">True to byte-swap legacy little-endian GD-ROM CDDA frames in this range.</param>
    /// <param name="progress">Optional progress reporter.</param>
    /// <param name="stopwatch">Elapsed timer for progress reports, or null.</param>
    /// <param name="totalBytes">Total output bytes for progress.</param>
    /// <param name="writtenBytes">Running output byte count.</param>
    /// <param name="token">Cancellation token.</param>
    /// <returns>The extraction error code, or none on success.</returns>
    private static ChdError WriteRawFrames(
        ChdFile chd,
        Stream output,
        ulong startFrame,
        int frameCount,
        byte[] buffer,
        uint unitBytes,
        bool swapCdda,
        IProgress<ChdProgress>? progress,
        Stopwatch? stopwatch,
        ulong totalBytes,
        ref ulong writtenBytes,
        CancellationToken token
    )
    {
        var framesPerChunk = buffer.Length / (int)unitBytes;
        var remaining = frameCount;
        var frame = startFrame;
        while (remaining > 0)
        {
            token.ThrowIfCancellationRequested();
            var chunkFrames = Math.Min(remaining, framesPerChunk);
            var chunkBytes = chunkFrames * (int)unitBytes;
            var error = chd.Read(frame * unitBytes, buffer, 0, chunkBytes, token);
            if (error != ChdError.Chderrnone)
                return error;

            if (swapCdda)
            {
                for (var index = 0; index < chunkFrames; index++)
                {
                    var offset = index * (int)unitBytes;
                    for (var sample = 0; sample < 2352; sample += 2)
                        (buffer[offset + sample], buffer[offset + sample + 1]) = (
                            buffer[offset + sample + 1],
                            buffer[offset + sample]
                        );
                }
            }

            output.Write(buffer, 0, chunkBytes);
            writtenBytes += (ulong)chunkBytes;
            frame += (ulong)chunkFrames;
            remaining -= chunkFrames;
            progress?.Report(
                new ChdProgress(
                    0,
                    0,
                    (long)Math.Min(writtenBytes, totalBytes),
                    (long)totalBytes,
                    stopwatch?.Elapsed ?? TimeSpan.Zero
                )
            );
        }

        return ChdError.Chderrnone;
    }

    /// <summary>Extracts a GD-ROM image as per-track binary files plus a GDI descriptor.</summary>
    /// <param name="chd">Opened CHD image.</param>
    /// <param name="outputDir">Destination directory.</param>
    /// <param name="baseFileName">Base output name.</param>
    /// <param name="progress">Optional progress reporter.</param>
    /// <param name="token">Cancellation token.</param>
    /// <returns>The created file paths.</returns>
    private static IReadOnlyList<string> ExtractGdi(
        ChdFile chd,
        string outputDir,
        string baseFileName,
        IProgress<ChdProgress>? progress,
        CancellationToken token
    )
    {
        if (!chd.IsGdRom)
        {
            throw new InvalidDataException(
                "GDI extraction requires a GD-ROM image; choose CD (.cue) or Split BIN/CUE for a regular CD."
            );
        }

        EnsureCdTracks(chd);
        var result = chd.ExtractToDirectoryWithReporting(
            outputDir,
            baseFileName,
            progress,
            token,
            cooked: true
        );
        ThrowIfFailed(result);
        return result.CreatedFiles;
    }

    /// <summary>Extracts a CD/GD-ROM image as a single BIN plus cdrdao TOC descriptor.</summary>
    /// <param name="chd">Opened CHD image.</param>
    /// <param name="outputDir">Destination directory.</param>
    /// <param name="baseFileName">Base output name.</param>
    /// <param name="progress">Optional progress reporter.</param>
    /// <param name="token">Cancellation token.</param>
    /// <returns>The created file paths.</returns>
    private static IReadOnlyList<string> ExtractToc(
        ChdFile chd,
        string outputDir,
        string baseFileName,
        IProgress<ChdProgress>? progress,
        CancellationToken token
    )
    {
        EnsureCdImage(chd);
        EnsureCdTracks(chd);
        var tocPath = Path.Join(outputDir, baseFileName + FileExtensions.Toc);
        var binPath = Path.Join(outputDir, baseFileName + FileExtensions.Bin);
        var error = chd.ExtractToc(tocPath, binPath, progress, token);
        if (error != ChdError.Chderrnone)
        {
            throw new InvalidDataException(
                $"TOC extraction failed: {error.GetMessage()} ({error})"
            );
        }

        return [tocPath, binPath];
    }

    /// <summary>Rejects non-CD images for CD layouts.</summary>
    /// <param name="chd">Opened CHD image.</param>
    private static void EnsureCdImage(ChdFile chd)
    {
        if (!chd.IsCd && !chd.IsGdRom)
        {
            throw new InvalidDataException(
                "The CHD is not a CD or GD-ROM image; choose an extraction format that matches the image."
            );
        }
    }

    /// <summary>Rejects CD images whose track metadata could not be parsed.</summary>
    /// <param name="chd">Opened CHD image.</param>
    private static void EnsureCdTracks(ChdFile chd)
    {
        if (chd.Tracks is not { Count: > 0 })
        {
            throw new InvalidDataException(
                "The CHD's CD track metadata is missing or damaged (no tracks could be read)."
            );
        }
    }

    /// <summary>Converts an extraction result into a descriptive exception when it failed.</summary>
    /// <param name="result">Result returned by CHDSharp's extraction helper.</param>
    private static void ThrowIfFailed(ExtractResult result)
    {
        if (result.IsCompleteSuccess)
            return;

        var builder = new StringBuilder("Extraction failed");
        if (result.Error != ChdError.Chderrnone)
            builder.Append(": ").Append(result.Error);
        foreach (var track in result.TrackResults.Where(static track => !track.IsSuccess))
        {
            builder
                .Append("; track ")
                .Append(track.TrackNumber)
                .Append(": ")
                .Append(track.Error);
        }

        throw new InvalidDataException(builder.ToString());
    }

    /// <summary>Builds the sequential track file name for split output.</summary>
    /// <param name="baseFileName">Base output file name.</param>
    /// <param name="trackNumber">One-based track sequence number.</param>
    /// <returns>The track file name.</returns>
    private static string GetTrackFileName(string baseFileName, int trackNumber)
    {
        return string.Create(
            System.Globalization.CultureInfo.InvariantCulture,
            $"{baseFileName}{trackNumber:D2}{FileExtensions.Bin}"
        );
    }

    /// <summary>Formats a frame count as mm:ss:ff.</summary>
    /// <param name="frames">Frame count.</param>
    /// <returns>The MSF string.</returns>
    private static string FramesToMsf(int frames)
    {
        var totalSeconds = frames / 75;
        var minutes = totalSeconds / 60;
        var seconds = totalSeconds % 60;
        var frame = frames % 75;
        return string.Create(
            System.Globalization.CultureInfo.InvariantCulture,
            $"{minutes:D2}:{seconds:D2}:{frame:D2}"
        );
    }
}

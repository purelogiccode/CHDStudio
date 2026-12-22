using CHDSharp;
using CHDSharp.Encoder;
using CHDSharp.Encoder.Models;
using CHDSharp.Models;
using CHDStudio.Models;
using CHDStudio.Utilities;

namespace CHDStudio.Services;

/// <summary>
///     Recompresses an existing CHD with a selected codec preset. A differential child source is
///     resolved against its parent and written as a standalone CHD, which also makes it usable by
///     tools that do not understand parent/child chains.
/// </summary>
internal static class ChdRecompressService
{
    /// <summary>
    ///     Recompresses <paramref name="sourcePath" /> into <paramref name="outputPath" />.
    /// </summary>
    /// <param name="sourcePath">Source CHD path (standalone or child).</param>
    /// <param name="outputPath">Destination CHD path.</param>
    /// <param name="preset">Codec preset for the output.</param>
    /// <param name="parentPath">Optional parent of a child source.</param>
    /// <param name="upgradeMetadata">True to upgrade legacy CD/GD metadata tags.</param>
    /// <param name="taskCount">Parallel compression workers.</param>
    /// <param name="token">Cancellation token.</param>
    /// <param name="onHunkCompleted">Optional per-hunk progress callback.</param>
    /// <param name="outputParentPath">
    ///     Optional parent CHD for delta (child) output (<c>copy -op</c>). Null writes a standalone
    ///     CHD.
    /// </param>
    /// <param name="hunkBytes">
    ///     Optional output hunk size override (<c>copy -hs</c>). Null keeps the source hunk size.
    /// </param>
    /// <param name="inputStartBytes">
    ///     Starting byte offset into the source CHD (<c>copy -isb</c>). Default 0 starts at the
    ///     beginning.
    /// </param>
    /// <param name="inputLengthBytes">
    ///     Number of source bytes to recompress (<c>copy -ib</c>). Null encodes through the end of
    ///     the source.
    /// </param>
    /// <exception cref="InvalidDataException">The source cannot be opened or is not a CHD.</exception>
    internal static void Recompress(
        string sourcePath,
        string outputPath,
        ChdCompressionPreset preset,
        string? parentPath,
        bool upgradeMetadata,
        int taskCount,
        CancellationToken token,
        Action<HunkProgress>? onHunkCompleted = null,
        string? outputParentPath = null,
        uint? hunkBytes = null,
        long inputStartBytes = 0,
        long? inputLengthBytes = null
    )
    {
        var openError = ChdFile.Open(sourcePath, parentPath, out var source, token);
        if (openError != ChdError.Chderrnone || source is null)
        {
            // A source deleted or moved after the folder scan is a stale list entry, not an encoder
            // defect. Say so with the rescan remedy so it is not filed as a bug report.
            if (openError == ChdError.Chderrfilenotfound)
            {
                throw new InvalidDataException(
                    $"The CHD no longer exists: '{sourcePath}'. It may have been deleted or moved after the folder was scanned; rescan the folder and try again."
                );
            }

            throw new InvalidDataException(
                $"Cannot open CHD '{sourcePath}' ({openError.GetMessage()})."
            );
        }

        DiscPlatform? platform = null;
        string command;
        using (source)
        {
            command = DetectCommand(source);
            if (
                preset == ChdCompressionPreset.Auto
                && command is "createcd" or "createdvd"
            )
            {
                platform = DiscDetector.Detect(source).Platform;
            }
        }

        if (preset == ChdCompressionPreset.Uncompressed && command is "createld")
        {
            // Laserdisc output requires AVHuff; there is no uncompressed A/V codec. CD images
            // support -c none in both chdman and the built-in encoder, so they keep the preset.
            preset = ChdCompressionPreset.Compatible;
        }

        var codecTags = ChdCompressionPresets.GetCodecTags(preset, command, platform);
        var options = new ChdEncodeOptions
        {
            TaskCount = Math.Clamp(taskCount, 1, 64),
            HunkCompleted = onHunkCompleted,
            SourceParentPath = parentPath,
            ParentPath = outputParentPath,
            HunkBytes = hunkBytes,
            InputStartBytes = inputStartBytes,
            InputLengthBytes = inputLengthBytes,
            NoMetadataUpgrade = !upgradeMetadata
        };

        try
        {
            ChdEncoder.Copy(sourcePath, outputPath, codecTags, options, token);
        }
        catch (FileNotFoundException ex)
        {
            // The source (or a child's parent) vanished mid-copy: a stale list entry, not an
            // encoder defect.
            throw new InvalidDataException(
                $"The CHD no longer exists: '{sourcePath}'. It may have been deleted or moved after the folder was scanned; rescan the folder and try again.",
                ex
            );
        }
        catch (Exception ex)
            when (ex is not OperationCanceledException and not OutOfMemoryException
                && IsSourceReadFailure(ex)
            )
        {
            throw new InvalidDataException(
                DescribeSourceReadFailure(sourcePath, parentPath, ex),
                ex
            );
        }
    }

    /// <summary>
    ///     Returns the chdman <c>-c</c> codec argument for recompressing a source with the given
    ///     preset, or <see langword="null" /> when chdman should keep the source's codecs. Used by
    ///     the chdman fallback when the built-in decoder cannot read a hunk of the source.
    /// </summary>
    /// <param name="sourcePath">Source CHD path (standalone or child).</param>
    /// <param name="parentPath">Optional parent of a child source.</param>
    /// <param name="preset">Codec preset selected for the output.</param>
    /// <param name="token">Cancellation token.</param>
    /// <returns>The codec list for chdman, or null to use chdman's default.</returns>
    internal static string? GetChdmanCodecArgument(
        string sourcePath,
        string? parentPath,
        ChdCompressionPreset preset,
        CancellationToken token
    )
    {
        var openError = ChdFile.Open(sourcePath, parentPath, out var source, token);
        if (openError != ChdError.Chderrnone || source is null)
            return null;

        using (source)
        {
            var command = DetectCommand(source);
            if (!ChdCompressionPresets.IsSupported(preset, command))
                preset = ChdCompressionPreset.Compatible;

            DiscPlatform? platform = null;
            if (
                preset == ChdCompressionPreset.Auto
                && command is "createcd" or "createdvd"
            )
            {
                platform = DiscDetector.Detect(source).Platform;
            }

            return ChdCompressionPresets.GetChdmanCodecArgument(preset, command, platform);
        }
    }

    /// <summary>
    ///     Returns whether a copy failure came from reading the source CHD, as opposed to
    ///     compressing or writing the output. Both a damaged hunk (decompression error) and a
    ///     storage read failure qualify: chdman's read path propagates both, and both can be
    ///     retried through the chdman copy fallback.
    /// </summary>
    /// <param name="exception">The failure raised by the encoder.</param>
    /// <returns>True when the source data could not be read.</returns>
    internal static bool IsSourceReadFailure(Exception? exception)
    {
        for (var current = exception; current is not null; current = current.InnerException)
        {
            if (current is not InvalidDataException)
                continue;

            if (
                current.Message.Contains("Chderrdecompressionerror", StringComparison.Ordinal)
                || current.Message.Contains("Decompression failed", StringComparison.Ordinal)
                || current.Message.Contains("Chderrreaderror", StringComparison.Ordinal)
                || current.Message.Contains("Read failed", StringComparison.Ordinal)
            )
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    ///     Builds the explanation for a recompression whose source data could not be decoded. The
    ///     library message names the hunk; the rest tells the user whether the file (or a child's
    ///     parent) is the problem and how to confirm it, instead of surfacing a bare
    ///     "Decompression failed".
    /// </summary>
    /// <param name="sourcePath">Source CHD that could not be read.</param>
    /// <param name="parentPath">Parent selected for a child source, or null.</param>
    /// <param name="exception">The encoder's failure.</param>
    /// <returns>A user-facing failure description.</returns>
    internal static string DescribeSourceReadFailure(
        string sourcePath,
        string? parentPath,
        Exception exception
    )
    {
        var fileName = Path.GetFileName(sourcePath);
        if (IsStorageReadFailure(exception))
        {
            return $"The source CHD could not be read from storage: {exception.Message} "
                   + $"'{fileName}' may be on a failing or disconnected drive. Reconnect it and try again; "
                   + "if the read keeps failing, copy the file to a local disk and verify it on the Verify tab before recompressing.";
        }

        var parentHint = string.IsNullOrWhiteSpace(parentPath)
            ? "If this is a child CHD, select its correct parent on the Recompress tab."
            : $"This is a child CHD; check that the selected parent ('{Path.GetFileName(parentPath)}') is the one it was created against.";

        return $"The source CHD's data could not be read: {exception.Message} "
               + $"'{fileName}' is damaged or truncated, or it references hunks its parent does not contain. "
               + "Verify the file on the Verify tab (or with chdman verify), or re-create/re-download it, before recompressing. "
               + parentHint;
    }

    /// <summary>Returns whether the failure is a storage read error rather than a damaged hunk.</summary>
    /// <param name="exception">The encoder's failure.</param>
    /// <returns>True for a file-level read failure.</returns>
    private static bool IsStorageReadFailure(Exception exception)
    {
        for (var current = exception; current is not null; current = current.InnerException)
        {
            if (
                current.Message.Contains("Chderrreaderror", StringComparison.Ordinal)
                || current.Message.Contains("I/O error reading", StringComparison.Ordinal)
            )
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>Selects the creation command that matches the source media type.</summary>
    /// <param name="chd">The opened source CHD.</param>
    /// <returns>The command name used for codec-preset selection.</returns>
    private static string DetectCommand(ChdFile chd)
    {
        if (chd.IsCd || chd.IsGdRom)
            return "createcd";
        if (chd.IsDvd)
            return "createdvd";
        if (chd.IsHdd)
            return "createhd";

        foreach (var metadata in chd.Metadata)
        {
            if (string.Equals(metadata.Tag, "AVAV", StringComparison.Ordinal))
                return "createld";
        }

        return "createraw";
    }
}

using System.Globalization;
using CHDSharp.Encoder;
using CHDSharp.Encoder.Models;

namespace CHDStudio.Services;

/// <summary>
///     In-process CHD encoder backed by the CHDSharp library. Replaces the bundled CHDSharp
///     command-line tool so every platform has an encoder without shipping a native executable;
///     on Windows it is the automatic fallback behind chdman.
/// </summary>
internal static class ChdSharpEncoderService
{
    /// <summary>CD hunk size: 8 frames (chdman's <c>createcd</c> default).</summary>
    private const uint CdHunkBytes = 19584;

    /// <summary>CD frame size with subcode (chdman's <c>createcd</c> unit size).</summary>
    private const uint CdUnitBytes = 2448;

    /// <summary>Default hunk size for raw images (chdman's raw/DVD/HDD default).</summary>
    private const uint RawHunkBytes = 4096;

    /// <summary>DVD sector size (chdman's <c>createdvd</c> unit size).</summary>
    private const uint DvdUnitBytes = 2048;

    /// <summary>Hard-disk sector size (chdman's <c>createhd</c> default).</summary>
    private const uint HardDiskUnitBytes = 512;

    /// <summary>Raw CD sector size used by <c>createraw -us 2352</c>.</summary>
    private const uint RawCdUnitBytes = 2352;

    /// <summary>Default CD codecs (chdman's <c>createcd</c> defaults).</summary>
    private static readonly uint[] CdCodecs = ChdCodecs.ParseCodecTags("cdlz,cdzl,cdfl");

    /// <summary>
    ///     Fallback CD codec used when the default set produced an output that failed its own
    ///     verification: zlib is the simplest and most widely compatible CD codec.
    /// </summary>
    private static readonly uint[] CdCodecsCompatible = ChdCodecs.ParseCodecTags("cdzl");

    /// <summary>Default raw/DVD/HDD codecs (chdman's defaults for those commands).</summary>
    private static readonly uint[] RawCodecs = ChdCodecs.ParseCodecTags("lzma,zlib,huff,flac");

    /// <summary>
    ///     Fallback raw/DVD/HDD codec used when the default set produced an output that failed
    ///     its own verification.
    /// </summary>
    private static readonly uint[] RawCodecsCompatible = ChdCodecs.ParseCodecTags("zlib");

    /// <summary>Laserdisc codec (chdman's <c>createld</c> default).</summary>
    private static readonly uint[] AvhuCodecs = ChdCodecs.ParseCodecTags("avhu");

    /// <summary>
    ///     Encodes <paramref name="inputPath" /> into <paramref name="outputPath" /> using the same
    ///     commands and defaults as chdman: <c>createcd</c>, <c>createdvd</c>, <c>createhd</c> and
    ///     <c>createraw</c>. The output is written to a temporary staging path by the caller and
    ///     moved into place on success.
    /// </summary>
    /// <param name="command">The chdman-compatible command selecting the encoding mode.</param>
    /// <param name="inputPath">Path of the prepared source (cue/gdi/toc/iso/img/raw).</param>
    /// <param name="outputPath">Path of the CHD file to create (created/overwritten).</param>
    /// <param name="rawUnits2352">
    ///     True when the source is a raw 2352-byte-sector image (<c>createraw -us 2352</c>).
    /// </param>
    /// <param name="taskCount">Parallel compression workers (chdman's <c>-np</c>).</param>
    /// <param name="token">Cancels the encode; throws <see cref="OperationCanceledException" />.</param>
    /// <param name="onHunkCompleted">
    ///     Optional per-hunk progress callback (invoked in hunk order while compressing), or
    ///     <c>null</c> for no reporting.
    /// </param>
    /// <param name="conservativeCodecs">
    ///     True to use the smallest, most widely compatible codec set (zlib only) instead of the
    ///     chdman defaults. Used for the automatic retry when the first output fails verification.
    /// </param>
    /// <param name="codecTags">
    ///     Optional codec tags for the output; when <c>null</c> the command's chdman-default list is
    ///     used. Ignored by the conservative retry and by <c>createld</c> (which always uses avhu).
    /// </param>
    /// <param name="parentPath">
    ///     Optional parent CHD for delta (child) output. The parent's hunk and unit sizes must
    ///     match the command's; the library throws when they do not.
    /// </param>
    /// <param name="hunkBytesOverride">
    ///     Optional hunk size for the output. Used for the PSP/PPSSPP-compatible
    ///     <c>createdvd -hs 2048</c> mode; the value must be a whole multiple of the command's unit
    ///     size. When null the command's chdman-compatible default is used.
    /// </param>
    /// <param name="inputStartBytes">
    ///     Starting byte offset into a raw/HDD/DVD source (<c>-isb</c>). Must be 0 for CD and AVI
    ///     inputs.
    /// </param>
    /// <param name="inputLengthBytes">
    ///     Number of source bytes to encode for raw/HDD/DVD inputs (<c>-ib</c>); null encodes through
    ///     the end of the source.
    /// </param>
    /// <param name="inputStartFrame">
    ///     First source frame to encode for AVI laserdisc input (<c>-isf</c>).
    /// </param>
    /// <param name="inputLengthFrames">
    ///     Number of source frames to encode for AVI laserdisc input (<c>-if</c>); null encodes
    ///     through the last frame.
    /// </param>
    /// <param name="unitBytesOverride">
    ///     Optional unit (sector/frame) size override for raw/HDD/DVD output. Must be a whole
    ///     divisor of the hunk size; CD keeps its fixed 2448-byte unit and laserdisc geometry is
    ///     derived from the AVI.
    /// </param>
    /// <param name="onLaserDiscEncoded">
    ///     Optional callback receiving the derived laserdisc encoding properties after a successful
    ///     <c>createld</c> encode.
    /// </param>
    /// <exception cref="ArgumentException">The command, hunk size, unit size or slice option is not supported.</exception>
    internal static void Encode(
        string command,
        string inputPath,
        string outputPath,
        bool rawUnits2352,
        int taskCount,
        CancellationToken token,
        Action<HunkProgress>? onHunkCompleted = null,
        bool conservativeCodecs = false,
        IReadOnlyList<uint>? codecTags = null,
        string? parentPath = null,
        uint? hunkBytesOverride = null,
        long inputStartBytes = 0,
        long? inputLengthBytes = null,
        long inputStartFrame = 0,
        long? inputLengthFrames = null,
        uint? unitBytesOverride = null,
        Action<LaserDiscEncodingInfo>? onLaserDiscEncoded = null
    )
    {
        if (inputStartBytes < 0)
            throw new ArgumentOutOfRangeException(
                nameof(inputStartBytes),
                "Input start byte must not be negative."
            );
        if (inputLengthBytes is < 0)
            throw new ArgumentOutOfRangeException(
                nameof(inputLengthBytes),
                "Input length in bytes must not be negative."
            );
        if (inputStartFrame < 0)
            throw new ArgumentOutOfRangeException(
                nameof(inputStartFrame),
                "Input start frame must not be negative."
            );
        if (inputLengthFrames is < 0)
            throw new ArgumentOutOfRangeException(
                nameof(inputLengthFrames),
                "Input length in frames must not be negative."
            );

        var supportsByteSlice = command is "createdvd" or "createhd" or "createraw";
        if (!supportsByteSlice && (inputStartBytes != 0 || inputLengthBytes.HasValue))
        {
            throw new ArgumentException(
                $"Input byte slicing is not supported for '{command}'.",
                nameof(command)
            );
        }

        if (
            !string.Equals(command, "createld", StringComparison.Ordinal)
            && (inputStartFrame != 0 || inputLengthFrames.HasValue)
        )
        {
            throw new ArgumentException(
                $"Input frame slicing is not supported for '{command}'.",
                nameof(command)
            );
        }

        var options = new ChdEncodeOptions
        {
            TaskCount = Math.Clamp(taskCount, 1, 64),
            HunkCompleted = onHunkCompleted,
            ParentPath = parentPath
        };
        if (supportsByteSlice)
        {
            options.InputStartBytes = inputStartBytes;
            options.InputLengthBytes = inputLengthBytes;
        }

        var cdCodecs = conservativeCodecs ? CdCodecsCompatible : codecTags ?? CdCodecs;
        var rawCodecs = conservativeCodecs ? RawCodecsCompatible : codecTags ?? RawCodecs;
        var effectiveUnitBytes = ResolveUnitBytes(command, rawUnits2352, unitBytesOverride);

        if (hunkBytesOverride is { } requestedHunk)
            ValidateHunkSize(command, requestedHunk, effectiveUnitBytes);

        // chdman refuses inputs whose size is not a whole number of units for the raw commands.
        // The built-in encoder has to reject them too: encoding a partial trailing unit would drop
        // the tail and still report success, after which the source could be deleted.
        long effectiveSize = 0;
        if (supportsByteSlice)
        {
            var unitBytes = effectiveUnitBytes;
            var fileSize = new FileInfo(inputPath).Length;
            if (inputStartBytes >= fileSize)
            {
                throw new InvalidDataException(
                    inputStartBytes == fileSize
                        ? $"Input start offset {inputStartBytes:N0} is at end of input ({fileSize:N0} bytes); there is no data to encode."
                        : $"Input start offset {inputStartBytes:N0} is beyond end of input ({fileSize:N0} bytes)."
                );
            }

            var available = fileSize - inputStartBytes;
            if (inputLengthBytes is { } requestedLength)
            {
                if (requestedLength == 0)
                    throw new InvalidDataException("Input length must be greater than zero.");
                if (requestedLength > available)
                {
                    throw new InvalidDataException(
                        $"Input length {requestedLength:N0} is larger than available input from start offset ({available:N0} bytes)."
                    );
                }

                effectiveSize = requestedLength;
            }
            else
            {
                effectiveSize = available;
            }

            if (effectiveSize % unitBytes != 0)
            {
                throw new InvalidDataException(
                    $"Data size {effectiveSize:N0} is not divisible by sector size {unitBytes}."
                );
            }
        }

        switch (command)
        {
            case "createcd":
            {
                // EncodeCd parses CUE/GDI/TOC/ISO descriptors and writes standard 2448-byte CD
                // frames; a 2352-byte source has its 96-byte subcode portion zero-filled by the
                // reader, so the raw-units flag is not needed here.
                var hunkBytes = hunkBytesOverride ?? CdHunkBytes;
                ValidateHunkSize(command, hunkBytes, effectiveUnitBytes);
                ChdEncoder.EncodeCd(
                    inputPath,
                    outputPath,
                    hunkBytes,
                    CdUnitBytes,
                    cdCodecs,
                    options,
                    token
                );
                break;
            }

            case "createdvd":
            {
                // createdvd always stamps the 'DVD ' metadata tag (that is what makes it a DVD).
                var hunkBytes = hunkBytesOverride ?? RawHunkBytes;
                ValidateHunkSize(command, hunkBytes, effectiveUnitBytes);
                options.Metadata = [MetadataWriter.BuildDvdMetadata()];
                ChdEncoder.EncodeRaw(
                    inputPath,
                    outputPath,
                    hunkBytes,
                    effectiveUnitBytes,
                    rawCodecs,
                    options,
                    token
                );
                break;
            }

            case "createhd":
            {
                // chdman createhd guesses CHS geometry from the image size, writes 'GDDD' metadata
                // and makes the logical size the geometry product (which rounds sub-geometry
                // inputs up past the actual file length).
                var hunkBytes = hunkBytesOverride ?? RawHunkBytes;
                ValidateHunkSize(command, hunkBytes, effectiveUnitBytes);
                var geometry = MetadataWriter.GuessChs(
                    (ulong)effectiveSize,
                    effectiveUnitBytes
                );
                options.Metadata =
                [
                    MetadataWriter.BuildHardDiskMetadata(
                        geometry.Cylinders,
                        geometry.Heads,
                        geometry.Sectors,
                        effectiveUnitBytes
                    )
                ];
                options.LogicalLengthBytes = (long)(
                    (ulong)geometry.Cylinders
                    * geometry.Heads
                    * geometry.Sectors
                    * effectiveUnitBytes
                );

                ChdEncoder.EncodeRaw(
                    inputPath,
                    outputPath,
                    hunkBytes,
                    effectiveUnitBytes,
                    rawCodecs,
                    options,
                    token
                );
                break;
            }

            case "createraw":
            {
                var unitBytes = effectiveUnitBytes;
                var hunkBytes =
                    hunkBytesOverride ?? Math.Max(RawHunkBytes / unitBytes * unitBytes, unitBytes);
                ValidateHunkSize(command, hunkBytes, unitBytes);
                ChdEncoder.EncodeRaw(
                    inputPath,
                    outputPath,
                    hunkBytes,
                    unitBytes,
                    rawCodecs,
                    options,
                    token
                );
                break;
            }

            case "createld":
            {
                // AVI laserdisc input; a hunk size of 0 selects one raw frame per hunk, matching
                // chdman's createld default.
                var laserDiscInfo = ChdEncoder.EncodeLaserDisc(
                    inputPath,
                    outputPath,
                    0,
                    AvhuCodecs,
                    options,
                    inputStartFrame,
                    inputLengthFrames,
                    token
                );
                onLaserDiscEncoded?.Invoke(laserDiscInfo);
                break;
            }

            default:
                throw new ArgumentException(
                    $"Unsupported encoder command '{command}'.",
                    nameof(command)
                );
        }
    }

    /// <summary>
    ///     Returns the codec names the encoder uses for a call, for failure diagnostics.
    /// </summary>
    /// <param name="command">The chdman-compatible creation command.</param>
    /// <param name="conservativeCodecs">Whether the zlib-only compatibility retry is selected.</param>
    /// <param name="codecTags">Optional codec tags from the selected compression preset.</param>
    /// <returns>A comma-separated codec list such as <c>lzma,zlib,huff,flac</c> or <c>none</c>.</returns>
    internal static string DescribeCodecs(
        string command,
        bool conservativeCodecs,
        IReadOnlyList<uint>? codecTags
    )
    {
        IReadOnlyList<uint> tags = command switch
        {
            "createld" => AvhuCodecs,
            "createcd" => conservativeCodecs ? CdCodecsCompatible : codecTags ?? CdCodecs,
            _ => conservativeCodecs ? RawCodecsCompatible : codecTags ?? RawCodecs,
        };

        return string.Join(
            ",",
            tags.Select(static tag => tag == CodecTags.None ? "none" : CodecTags.ToString(tag))
        );
    }

    /// <summary>
    ///     Returns the codec names used by the uncompressed raw-map retry, for failure diagnostics.
    /// </summary>
    /// <param name="command">The chdman-compatible creation command.</param>
    /// <returns><c>none</c>, or the laserdisc codec when no uncompressed mode exists.</returns>
    internal static string DescribeUncompressedCodecs(string command)
    {
        return string.Equals(command, "createld", StringComparison.Ordinal)
            ? DescribeCodecs(command, false, null)
            : "none";
    }

    /// <summary>
    ///     Describes the derived laserdisc properties returned by CHDSharp's
    ///     <see cref="ChdEncoder.EncodeLaserDisc" /> for conversion logs.
    /// </summary>
    /// <param name="info">Laserdisc encoding properties.</param>
    /// <returns>A one-line description of FPS, resolution, interlacing, audio and frame geometry.</returns>
    internal static string DescribeLaserDiscEncoding(LaserDiscEncodingInfo info)
    {
        ArgumentNullException.ThrowIfNull(info);
        var fps = info.FpsTimes1Million / 1_000_000d;
        var frameRange = info.Frames == 0
            ? $"none (start {info.FirstFrame})"
            : $"{info.FirstFrame}..{info.FirstFrame + info.Frames - 1} ({info.Frames} frames)";
        return string.Create(
            CultureInfo.InvariantCulture,
            $"Laserdisc: {fps:0.000} fps, {info.Width}x{info.Height}, {(info.Interlaced ? "interlaced" : "progressive")}, {info.Channels} channel(s), {info.SampleRate} Hz, frames {frameRange}, hunk {info.HunkBytes:N0} bytes"
        );
    }

    /// <summary>
    ///     Resolves the effective hunk and unit sizes for a call, for failure diagnostics. Returns
    ///     zeroes for the frame-dynamic laserdisc command.
    /// </summary>
    /// <param name="command">The chdman-compatible creation command.</param>
    /// <param name="rawUnits2352">Whether a raw source uses 2352-byte units.</param>
    /// <param name="hunkBytesOverride">Optional hunk size override.</param>
    /// <param name="unitBytesOverride">Optional unit size override.</param>
    /// <returns>The resolved hunk and unit sizes in bytes.</returns>
    internal static (uint HunkBytes, uint UnitBytes) ResolveGeometry(
        string command,
        bool rawUnits2352,
        uint? hunkBytesOverride,
        uint? unitBytesOverride = null
    )
    {
        if (
            command
            is not ("createcd" or "createdvd" or "createhd" or "createraw" or "createld")
        )
        {
            return (0u, 0u);
        }

        var unitBytes = ResolveUnitBytes(command, rawUnits2352, unitBytesOverride);
        return command switch
        {
            "createcd" => (hunkBytesOverride ?? CdHunkBytes, unitBytes),
            "createdvd" => (hunkBytesOverride ?? RawHunkBytes, unitBytes),
            "createhd" => (hunkBytesOverride ?? RawHunkBytes, unitBytes),
            "createraw" => ResolveRawGeometry(hunkBytesOverride, unitBytes),
            _ => (0u, 0u),
        };
    }

    /// <summary>Resolves hunk/unit geometry for <c>createraw</c>.</summary>
    /// <param name="hunkBytesOverride">Optional hunk size override.</param>
    /// <param name="unitBytes">Effective unit size.</param>
    /// <returns>The resolved hunk and unit sizes in bytes.</returns>
    private static (uint HunkBytes, uint UnitBytes) ResolveRawGeometry(
        uint? hunkBytesOverride,
        uint unitBytes
    )
    {
        var hunkBytes =
            hunkBytesOverride ?? Math.Max(RawHunkBytes / unitBytes * unitBytes, unitBytes);
        return (hunkBytes, unitBytes);
    }

    /// <summary>
    ///     Validates custom hunk/unit geometry for a creation command before encoding starts.
    /// </summary>
    /// <param name="command">The chdman-compatible creation command.</param>
    /// <param name="rawUnits2352">Whether a raw source uses 2352-byte units.</param>
    /// <param name="hunkBytesOverride">Optional hunk size override.</param>
    /// <param name="unitBytesOverride">Optional unit size override.</param>
    /// <exception cref="ArgumentException">The command or geometry override is not supported.</exception>
    internal static void ValidateGeometry(
        string command,
        bool rawUnits2352,
        uint? hunkBytesOverride,
        uint? unitBytesOverride
    )
    {
        var unitBytes = ResolveUnitBytes(command, rawUnits2352, unitBytesOverride);
        if (string.Equals(command, "createld", StringComparison.Ordinal))
        {
            if (hunkBytesOverride.HasValue)
            {
                throw new ArgumentException(
                    "A custom hunk size is not supported for 'createld'.",
                    nameof(hunkBytesOverride)
                );
            }

            return;
        }

        uint effectiveHunk;
        if (hunkBytesOverride is { } requestedHunk)
        {
            effectiveHunk = requestedHunk;
        }
        else if (string.Equals(command, "createraw", StringComparison.Ordinal))
        {
            effectiveHunk = Math.Max(RawHunkBytes / unitBytes * unitBytes, unitBytes);
        }
        else
        {
            effectiveHunk = string.Equals(command, "createcd", StringComparison.Ordinal)
                ? CdHunkBytes
                : RawHunkBytes;
        }

        ValidateHunkSize(command, effectiveHunk, unitBytes);
    }

    /// <summary>Resolves and validates the effective unit size for a creation command.</summary>
    /// <param name="command">The chdman-compatible creation command.</param>
    /// <param name="rawUnits2352">Whether a raw source uses 2352-byte units.</param>
    /// <param name="unitBytesOverride">Optional unit size override.</param>
    /// <returns>The effective unit size in bytes, or 0 for laserdisc.</returns>
    /// <exception cref="ArgumentException">The command or unit size override is not supported.</exception>
    private static uint ResolveUnitBytes(
        string command,
        bool rawUnits2352,
        uint? unitBytesOverride
    )
    {
        if (string.Equals(command, "createld", StringComparison.Ordinal))
        {
            if (unitBytesOverride.HasValue)
            {
                throw new ArgumentException(
                    "A custom unit size is not supported for 'createld'.",
                    nameof(unitBytesOverride)
                );
            }

            return 0;
        }

        var defaultUnitBytes = command switch
        {
            "createcd" => CdUnitBytes,
            "createdvd" => DvdUnitBytes,
            "createhd" => HardDiskUnitBytes,
            "createraw" => rawUnits2352 ? RawCdUnitBytes : HardDiskUnitBytes,
            _ => 0u,
        };

        if (defaultUnitBytes == 0)
        {
            throw new ArgumentException(
                $"Unsupported encoder command '{command}'.",
                nameof(command)
            );
        }

        if (unitBytesOverride is not { } requestedUnit)
            return defaultUnitBytes;

        if (string.Equals(command, "createcd", StringComparison.Ordinal))
        {
            throw new ArgumentException(
                $"The CD unit size is fixed at {CdUnitBytes:N0} bytes.",
                nameof(unitBytesOverride)
            );
        }

        if (requestedUnit is < 16 or > 1024 * 1024)
        {
            throw new ArgumentException(
                $"Unit size {requestedUnit:N0} must be between 16 and 1,048,576 bytes.",
                nameof(unitBytesOverride)
            );
        }

        return requestedUnit;
    }

    /// <summary>
    ///     Rejects a requested hunk size that cannot be represented for the selected command.
    ///     chdman requires the hunk size to be a whole multiple of the unit size; the built-in
    ///     encoder enforces the same rule instead of writing a file it cannot describe correctly.
    /// </summary>
    /// <param name="command">The chdman-compatible creation command.</param>
    /// <param name="hunkBytes">The requested hunk size in bytes.</param>
    /// <param name="unitBytes">The effective unit size in bytes.</param>
    private static void ValidateHunkSize(string command, uint hunkBytes, uint unitBytes)
    {
        if (unitBytes == 0)
        {
            throw new ArgumentException(
                $"A custom hunk size is not supported for '{command}'.",
                nameof(hunkBytes)
            );
        }

        if (hunkBytes is < 16 or > 1024 * 1024 || hunkBytes % unitBytes != 0)
        {
            throw new ArgumentException(
                $"Hunk size {hunkBytes:N0} must be a multiple of the {unitBytes:N0}-byte unit size and between 16 and 1,048,576 bytes.",
                nameof(hunkBytes)
            );
        }
    }
}


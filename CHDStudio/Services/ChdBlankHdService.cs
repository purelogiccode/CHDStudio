using System.Globalization;
using CHDSharp.Encoder;
using CHDSharp.Encoder.Models;
using CHDStudio.Models;
using CHDStudio.Utilities;

namespace CHDStudio.Services;

/// <summary>
///     Creates blank, zero-filled hard-disk CHD files through CHDSharp's <c>CreateBlank</c> /
///     <c>CreateBlankWithChs</c> APIs, including CHS geometry selection, hunk/sector validation,
///     built-in disk templates and optional ATA IDENTIFY DEVICE metadata.
/// </summary>
internal static class ChdBlankHdService
{
    /// <summary>Default sector size in bytes.</summary>
    internal const uint DefaultSectorSize = 512;

    /// <summary>Default hunk size in bytes.</summary>
    internal const uint DefaultHunkBytes = 4096;

    /// <summary>Minimum supported hunk size in bytes.</summary>
    internal const uint MinHunkBytes = 16;

    /// <summary>Maximum supported hunk size in bytes.</summary>
    internal const uint MaxHunkBytes = 1024 * 1024;

    /// <summary>Required size of an ATA IDENTIFY DEVICE payload.</summary>
    internal const int IdentDataLength = 512;

    /// <summary>
    ///     Parses a disk size entered as plain bytes or with a K/M/G/T suffix (for example
    ///     <c>100M</c> or <c>104857600</c>).
    /// </summary>
    /// <param name="text">Size text to parse.</param>
    /// <param name="bytes">Receives the parsed byte count.</param>
    /// <param name="error">Receives a user-facing error, or null when valid.</param>
    /// <returns>True when the size is valid.</returns>
    internal static bool TryParseSize(string? text, out ulong bytes, out string? error)
    {
        bytes = 0;
        if (string.IsNullOrWhiteSpace(text))
        {
            error = "Enter a disk size (for example 100M or 104857600).";
            return false;
        }

        var trimmed = text.Trim();
        var digitCount = 0;
        while (digitCount < trimmed.Length && trimmed[digitCount] is >= '0' and <= '9')
            digitCount++;

        if (digitCount == 0)
        {
            error =
                $"Invalid disk size '{trimmed}'. Use bytes or a K/M/G/T suffix (for example 100M or 104857600).";
            return false;
        }

        var numberPart = trimmed[..digitCount];
        var suffix = trimmed[digitCount..].Trim().ToUpperInvariant();
        var multiplier = suffix switch
        {
            "" or "B" => 1UL,
            "K" or "KB" => 1024UL,
            "M" or "MB" => 1024UL * 1024UL,
            "G" or "GB" => 1024UL * 1024UL * 1024UL,
            "T" or "TB" => 1024UL * 1024UL * 1024UL * 1024UL,
            _ => 0UL
        };
        if (multiplier == 0)
        {
            error =
                $"Invalid disk size suffix '{suffix}'. Use bytes or K/M/G/T (for example 100M).";
            return false;
        }

        if (
            !ulong.TryParse(
                numberPart,
                NumberStyles.None,
                CultureInfo.InvariantCulture,
                out var value
            )
        )
        {
            error = $"Disk size '{trimmed}' is too large.";
            return false;
        }

        if (value == 0)
        {
            error = "Disk size must be greater than zero.";
            return false;
        }

        if (value > ulong.MaxValue / multiplier)
        {
            error = $"Disk size '{trimmed}' is too large.";
            return false;
        }

        bytes = value * multiplier;
        error = null;
        return true;
    }

    /// <summary>
    ///     Returns the codec tags used for a blank-disk preset. <see cref="ChdCompressionPreset.Default" />
    ///     maps to <see cref="CodecTags.None" />, matching chdman's blank <c>createhd</c> default.
    /// </summary>
    /// <param name="preset">Selected compression preset.</param>
    /// <returns>The codec tags.</returns>
    internal static uint[] GetCodecTags(ChdCompressionPreset preset)
    {
        var tags = ChdCompressionPresets.GetCodecTags(preset, "createhd");
        return tags is { Length: > 0 } ? tags : [CodecTags.None];
    }

    /// <summary>Returns the comma-separated codec names used for a blank-disk preset.</summary>
    /// <param name="preset">Selected compression preset.</param>
    /// <returns>The codec names (for example <c>none</c> or <c>zlib</c>).</returns>
    internal static string DescribeCodecs(ChdCompressionPreset preset)
    {
        return string.Join(
            ",",
            GetCodecTags(preset).Select(static tag =>
                tag == CodecTags.None ? "none" : CodecTags.ToString(tag)
            )
        );
    }

    /// <summary>
    ///     Validates a blank-disk request and throws an <see cref="ArgumentException" /> with a
    ///     user-facing message when a field is invalid.
    /// </summary>
    /// <param name="request">Request to validate.</param>
    /// <exception cref="ArgumentException">A field is missing or out of range.</exception>
    internal static void Validate(BlankHdCreateRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);

        if (string.IsNullOrWhiteSpace(request.OutputPath))
            throw new ArgumentException("Choose an output .chd file path.");

        if (request.HunkBytes is < MinHunkBytes or > MaxHunkBytes)
        {
            throw new ArgumentException(
                $"Hunk size must be between {MinHunkBytes.ToString("N0", CultureInfo.InvariantCulture)} and {MaxHunkBytes.ToString("N0", CultureInfo.InvariantCulture)} bytes (got {request.HunkBytes.ToString("N0", CultureInfo.InvariantCulture)})."
            );
        }

        if (
            request.IdentData is { Length: > 0 } identData
            && identData.Length != IdentDataLength
        )
        {
            throw new ArgumentException(
                $"ATA IDENTIFY DEVICE data must be exactly {IdentDataLength.ToString("N0", CultureInfo.InvariantCulture)} bytes (got {identData.Length.ToString("N0", CultureInfo.InvariantCulture)})."
            );
        }

        switch (request.GeometryMode)
        {
            case BlankHdGeometryMode.Size:
            {
                if (request.SizeBytes == 0)
                    throw new ArgumentException("Disk size must be greater than zero.");
                ValidateSectorSize(request.SectorSize);
                if (request.SizeBytes % request.SectorSize != 0)
                {
                    throw new ArgumentException(
                        $"Disk size {request.SizeBytes.ToString("N0", CultureInfo.InvariantCulture)} bytes is not divisible by the sector size {request.SectorSize.ToString("N0", CultureInfo.InvariantCulture)} bytes."
                    );
                }

                ValidateHunkMultiple(request.HunkBytes, request.SectorSize);
                if (
                    MetadataWriter.GuessChs(request.SizeBytes, request.SectorSize).Cylinders
                    == 0
                )
                {
                    throw new ArgumentException(
                        "No CHS geometry could be derived for that size; use an explicit CHS geometry instead."
                    );
                }

                break;
            }
            case BlankHdGeometryMode.Chs:
            {
                if (request.Cylinders == 0 || request.Heads == 0 || request.Sectors == 0)
                    throw new ArgumentException(
                        "Cylinders, heads and sectors must all be greater than zero."
                    );
                ValidateSectorSize(request.SectorSize);
                ValidateHunkMultiple(request.HunkBytes, request.SectorSize);
                _ = ComputeChsBytes(
                    request.Cylinders,
                    request.Heads,
                    request.Sectors,
                    request.SectorSize
                );
                break;
            }
            case BlankHdGeometryMode.Template:
            {
                if (
                    request.TemplateId is not { } templateId
                    || templateId < 0
                    || templateId >= HardDiskTemplates.Templates.Length
                )
                {
                    throw new ArgumentException("Select a valid hard disk template.");
                }

                var template = HardDiskTemplates.GetTemplate(templateId);
                ValidateHunkMultiple(request.HunkBytes, template.SectorSize);
                break;
            }
            default:
                throw new ArgumentException("Unknown hard disk geometry mode.");
        }
    }

    /// <summary>
    ///     Creates a blank hard-disk CHD at <see cref="BlankHdCreateRequest.OutputPath" />.
    /// </summary>
    /// <param name="request">Creation settings.</param>
    /// <param name="taskCount">Parallel compression worker count (clamped to 1-64).</param>
    /// <param name="onHunkCompleted">Optional per-hunk progress callback.</param>
    /// <param name="token">Cancellation token.</param>
    /// <returns>The resolved geometry and codec description.</returns>
    /// <exception cref="ArgumentException">The request is invalid.</exception>
    /// <exception cref="InvalidDataException">CHDSharp rejected the geometry or metadata.</exception>
    /// <exception cref="IOException">The output file could not be written.</exception>
    internal static BlankHdCreateResult Create(
        BlankHdCreateRequest request,
        int taskCount,
        Action<HunkProgress>? onHunkCompleted,
        CancellationToken token
    )
    {
        Validate(request);

        var codecTags = GetCodecTags(request.Compression);
        var codecDescription = DescribeCodecs(request.Compression);
        var options = new ChdEncodeOptions
        {
            TaskCount = Math.Clamp(taskCount, 1, 64),
            HunkCompleted = onHunkCompleted
        };
        if (request.IdentData is { Length: > 0 } identData)
            options.Metadata = [MetadataWriter.BuildIdentMetadata(identData)];

        switch (request.GeometryMode)
        {
            case BlankHdGeometryMode.Template:
            {
                var template = HardDiskTemplates.GetTemplate(request.TemplateId!.Value);
                ChdEncoder.CreateBlankWithChs(
                    request.OutputPath,
                    template.Cylinders,
                    template.Heads,
                    template.Sectors,
                    template.SectorSize,
                    request.HunkBytes,
                    codecTags,
                    options,
                    token
                );
                return new BlankHdCreateResult(
                    template.TotalBytes,
                    template.Cylinders,
                    template.Heads,
                    template.Sectors,
                    template.SectorSize,
                    request.HunkBytes,
                    codecDescription
                );
            }
            case BlankHdGeometryMode.Chs:
            {
                var totalBytes = ComputeChsBytes(
                    request.Cylinders,
                    request.Heads,
                    request.Sectors,
                    request.SectorSize
                );
                ChdEncoder.CreateBlankWithChs(
                    request.OutputPath,
                    request.Cylinders,
                    request.Heads,
                    request.Sectors,
                    request.SectorSize,
                    request.HunkBytes,
                    codecTags,
                    options,
                    token
                );
                return new BlankHdCreateResult(
                    totalBytes,
                    request.Cylinders,
                    request.Heads,
                    request.Sectors,
                    request.SectorSize,
                    request.HunkBytes,
                    codecDescription
                );
            }
            case BlankHdGeometryMode.Size:
            {
                var geometry = MetadataWriter.GuessChs(request.SizeBytes, request.SectorSize);
                var totalBytes = ComputeChsBytes(
                    geometry.Cylinders,
                    geometry.Heads,
                    geometry.Sectors,
                    request.SectorSize
                );
                ChdEncoder.CreateBlank(
                    request.OutputPath,
                    totalBytes,
                    request.HunkBytes,
                    request.SectorSize,
                    codecTags,
                    options,
                    token
                );
                return new BlankHdCreateResult(
                    totalBytes,
                    geometry.Cylinders,
                    geometry.Heads,
                    geometry.Sectors,
                    request.SectorSize,
                    request.HunkBytes,
                    codecDescription
                );
            }
            default:
                throw new ArgumentException("Unknown hard disk geometry mode.");
        }
    }

    /// <summary>Validates the sector size.</summary>
    /// <param name="sectorSize">Sector size in bytes.</param>
    private static void ValidateSectorSize(uint sectorSize)
    {
        if (sectorSize == 0)
            throw new ArgumentException("Sector size must be greater than zero.");
    }

    /// <summary>Validates that the hunk size is a whole multiple of the sector size.</summary>
    /// <param name="hunkBytes">Hunk size in bytes.</param>
    /// <param name="sectorSize">Sector size in bytes.</param>
    private static void ValidateHunkMultiple(uint hunkBytes, uint sectorSize)
    {
        if (hunkBytes % sectorSize != 0)
        {
            throw new ArgumentException(
                $"Hunk size {hunkBytes.ToString("N0", CultureInfo.InvariantCulture)} bytes must be a whole multiple of the sector size {sectorSize.ToString("N0", CultureInfo.InvariantCulture)} bytes."
            );
        }
    }

    /// <summary>Computes the CHS byte product with overflow protection.</summary>
    /// <param name="cylinders">Cylinders.</param>
    /// <param name="heads">Heads.</param>
    /// <param name="sectors">Sectors per track.</param>
    /// <param name="sectorSize">Sector size in bytes.</param>
    /// <returns>The total byte size.</returns>
    private static ulong ComputeChsBytes(
        uint cylinders,
        uint heads,
        uint sectors,
        uint sectorSize
    )
    {
        try
        {
            checked
            {
                return (ulong)cylinders * heads * sectors * sectorSize;
            }
        }
        catch (OverflowException ex)
        {
            throw new ArgumentException(
                "The CHS geometry produces a disk size that is too large.",
                ex
            );
        }
    }
}

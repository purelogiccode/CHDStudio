using System.Globalization;
using System.Reflection;
using System.Text;
using CHDSharp;
using CHDSharp.Encoder;

namespace CHDStudio.Services;

/// <summary>
///     Builds compact, consistent diagnostic context for encoder failures. The context is appended
///     to the messages that reach the bug-report API, so a CHDSharp encoder/recovery report carries
///     the library version, request parameters, both attempt errors, and the raw header/map header
///     of the staged CHD needed to reproduce and fix the library defect.
/// </summary>
internal static class EncoderDiagnostics
{
    /// <summary>Marker separating a user-facing message from its appended diagnostic context.</summary>
    internal const string DiagnosticsMarker = " [encoder diagnostics: ";

    /// <summary>Maximum characters kept for a regular detail field.</summary>
    private const int MaxFieldLength = 320;

    /// <summary>Maximum characters kept for a parsed CHD header/map diagnostic.</summary>
    private const int MaxChdFieldLength = 460;

    /// <summary>Maximum characters kept for the preceding chdman failure context.</summary>
    private const int MaxChdmanFieldLength = 700;

    /// <summary>
    ///     Maximum total characters of a message with appended diagnostics. The bug-report API
    ///     truncates the combined environment + error message at 4000 characters, so the suffix
    ///     keeps the diagnostic content inside that limit.
    /// </summary>
    private const int MaxMessageLength = 3300;

    /// <summary>Gets the loaded CHDSharp library version for diagnostics.</summary>
    internal static string ChdSharpVersion { get; } = ResolveChdSharpVersion();

    /// <summary>
    ///     Appends encoder diagnostics to a log message that is reported to the bug-report API.
    /// </summary>
    /// <param name="message">The user-facing failure or recovery message.</param>
    /// <param name="context">The compact diagnostic context, or null/empty when none is available.</param>
    /// <returns>The message with the diagnostic suffix appended.</returns>
    internal static string Append(string message, string? context)
    {
        if (string.IsNullOrWhiteSpace(context)) return message;

        var maxSuffix = MaxMessageLength - message.Length - DiagnosticsMarker.Length;
        if (maxSuffix < 5) return TruncateMessage(message);

        var suffix = context + "]";
        if (suffix.Length > maxSuffix)
            suffix = suffix[..(maxSuffix - 4)] + "...]";

        return message + DiagnosticsMarker + suffix;
    }

    /// <summary>Truncates a message that leaves no room for a diagnostic suffix.</summary>
    /// <param name="message">Message to cap.</param>
    /// <returns>A message no longer than <see cref="MaxMessageLength" /> characters.</returns>
    private static string TruncateMessage(string message)
    {
        if (message.Length <= MaxMessageLength) return message;

        return message[..(MaxMessageLength - 3)] + "...";
    }

    /// <summary>Describes an input file by name and size for diagnostics.</summary>
    /// <param name="path">Input path, or null.</param>
    /// <returns>A compact description such as <c>game.iso (1,200 bytes)</c>.</returns>
    internal static string DescribeInput(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return "(none)";

        var name = Path.GetFileName(path);
        try
        {
            var info = new FileInfo(path);
            return info.Exists
                ? string.Create(
                    CultureInfo.InvariantCulture,
                    $"{name} ({info.Length:N0} bytes)"
                )
                : $"{name} (missing)";
        }
        catch (Exception ex)
            when (ex is IOException or UnauthorizedAccessException or ArgumentException
                or NotSupportedException
            )
        {
            return $"{name} (unreadable)";
        }
    }

    /// <summary>
    ///     Reads the raw V5 CHD header and compressed hunk-map header of a staged output without
    ///     using CHDSharp's parser, so it still works when that parser rejected the map. Never
    ///     throws; missing or unreadable files produce a short diagnostic string instead.
    /// </summary>
    /// <param name="path">Path of the staged CHD, or null.</param>
    /// <returns>A compact description of the CHD header and hunk-map header.</returns>
    internal static string DescribeChdFile(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return "(none)";

        try
        {
            using var stream = new FileStream(
                path,
                FileMode.Open,
                FileAccess.Read,
                FileShare.ReadWrite
            );
            var length = stream.Length;
            if (length < 124)
                return string.Create(
                    CultureInfo.InvariantCulture,
                    $"size={length}; header=too-short"
                );

            Span<byte> header = stackalloc byte[124];
            stream.ReadExactly(header);
            if (!header[..8].SequenceEqual("MComprHD"u8))
                return string.Create(
                    CultureInfo.InvariantCulture,
                    $"size={length}; header=bad-magic"
                );

            var version = ReadU32Be(header, 12);
            var compressors = new string[4];
            for (var index = 0; index < 4; index++)
            {
                var tag = ReadU32Be(header, 16 + index * 4);
                compressors[index] = tag == 0 ? "none" : CodecTags.ToString(tag);
            }

            var logical = ReadU64Be(header, 32);
            var mapOffset = ReadU64Be(header, 40);
            var metaOffset = ReadU64Be(header, 48);
            var hunkBytes = ReadU32Be(header, 56);
            var unitBytes = ReadU32Be(header, 60);

            var builder = new StringBuilder();
            builder.Append(
                CultureInfo.InvariantCulture,
                $"size={length}; version={version}; compressors={string.Join(",", compressors)}; "
                    + $"logical={logical}; hunk={hunkBytes}; unit={unitBytes}; "
                    + $"mapOffset={mapOffset}; metaOffset={metaOffset}"
            );

            if (version != 5)
            {
                builder.Append("; mapHeader=(not-v5)");
                return builder.ToString();
            }

            if (mapOffset > (ulong)length || mapOffset + 16 > (ulong)length)
            {
                builder.Append("; mapHeader=(out-of-range)");
                return builder.ToString();
            }

            Span<byte> mapHeader = stackalloc byte[16];
            stream.Position = (long)mapOffset;
            stream.ReadExactly(mapHeader);
            var compressedLength = ReadU32Be(mapHeader, 0);
            var firstOffset = ReadU48Be(mapHeader, 4);
            var mapCrc = ReadU16Be(mapHeader, 10);
            var payloadAvailable = (ulong)length - mapOffset - 16;
            var payloadFits = compressedLength <= payloadAvailable;
            builder.Append(
                CultureInfo.InvariantCulture,
                $"; mapHeader=complen={compressedLength}, firstoffs={firstOffset}, "
                    + $"mapcrc=0x{mapCrc:X4}, lengthbits={mapHeader[12]}, "
                    + $"selfbits={mapHeader[13]}, parentbits={mapHeader[14]}, "
                    + $"reserved={mapHeader[15]}, payloadFits={payloadFits}, "
                    + $"payloadAvailable={payloadAvailable}"
            );
            return builder.ToString();
        }
        catch (Exception ex)
            when (ex is IOException or UnauthorizedAccessException or ArgumentException
                or NotSupportedException
            )
        {
            return $"unreadable ({ex.GetType().Name}: {Clean(ex.Message, 140)})";
        }
    }

    /// <summary>Builds the diagnostic context for a failed chdman run.</summary>
    /// <param name="resolvedName">The resolved chdman executable name.</param>
    /// <param name="command">The chdman creation command.</param>
    /// <param name="originalInputFile">Original input path.</param>
    /// <param name="effectiveInputFile">Prepared input path passed to the encoder, if different.</param>
    /// <param name="workers">Worker count passed with <c>-np</c>.</param>
    /// <param name="codecArgument">The <c>-c</c> codec argument, or null for defaults.</param>
    /// <param name="forceCd">Whether Force CD was selected.</param>
    /// <param name="forceDvd">Whether Force DVD was selected.</param>
    /// <param name="pspHunk">Whether the PSP 2048-byte hunk option was selected.</param>
    /// <param name="delta">Whether delta CHD creation was selected.</param>
    /// <param name="exitCode">Process exit code, or null when the process did not start.</param>
    /// <param name="errorOutput">Captured chdman standard error/output.</param>
    /// <param name="stagedChd">Raw header/map description of a failed staged CHD, if any.</param>
    /// <returns>A compact semicolon-separated diagnostic context.</returns>
    internal static string BuildChdmanContext(
        string resolvedName,
        string command,
        string originalInputFile,
        string? effectiveInputFile,
        int workers,
        string? codecArgument,
        bool forceCd,
        bool forceDvd,
        bool pspHunk,
        bool delta,
        int? exitCode,
        string? errorOutput,
        string? stagedChd = null
    )
    {
        var parts = new List<string>
        {
            $"encoder=chdman({resolvedName})",
            $"command={command}",
            $"input={DescribeInput(originalInputFile)}",
        };
        if (
            !string.IsNullOrWhiteSpace(effectiveInputFile)
            && !string.Equals(effectiveInputFile, originalInputFile, StringComparison.OrdinalIgnoreCase)
        )
        {
            parts.Add($"effectiveInput={DescribeInput(effectiveInputFile)}");
        }

        if (exitCode is { } code) parts.Add($"exitCode={code}");
        if (!string.IsNullOrWhiteSpace(errorOutput))
            parts.Add($"stderr={Clean(errorOutput, 360, keepTail: true)}");
        parts.Add($"codecs={codecArgument ?? "default"}");
        parts.Add($"workers={workers}");
        parts.Add(
            $"flags=forceCd:{forceCd},forceDvd:{forceDvd},pspHunk:{pspHunk},delta:{delta}"
        );
        AddPart(parts, "stagedChd", stagedChd, MaxChdFieldLength);
        return string.Join("; ", parts);
    }

    /// <summary>Builds the diagnostic context for a CHDSharp encode/validation failure.</summary>
    /// <param name="command">The chdman-compatible creation command.</param>
    /// <param name="originalInputFile">Original input path.</param>
    /// <param name="effectiveInputFile">Prepared input path passed to the encoder, if different.</param>
    /// <param name="workers">Worker count passed to the encoder.</param>
    /// <param name="firstCodecs">Codecs used by the first attempt.</param>
    /// <param name="retryCodecs">Codecs used by the compatible-codec retry.</param>
    /// <param name="uncompressedCodecs">Codecs used by the uncompressed retry.</param>
    /// <param name="hunkBytes">Effective hunk size, or 0 when frame-dynamic.</param>
    /// <param name="unitBytes">Effective unit size, or 0 when frame-dynamic.</param>
    /// <param name="delta">Whether delta CHD creation was selected.</param>
    /// <param name="chdmanFailure">Preceding chdman failure context, when chdman ran first.</param>
    /// <param name="firstFailure">First attempt failure reason, if any.</param>
    /// <param name="retryFailure">Compatible-codec retry failure reason, if any.</param>
    /// <param name="uncompressedFailure">Uncompressed retry failure reason, if any.</param>
    /// <param name="firstChd">Raw header/map description of the first staged output, if any.</param>
    /// <param name="retryChd">Raw header/map description of the retry staged output, if any.</param>
    /// <param name="uncompressedChd">Raw header/map description of the uncompressed output, if any.</param>
    /// <returns>A compact semicolon-separated diagnostic context.</returns>
    internal static string BuildChdSharpContext(
        string command,
        string originalInputFile,
        string? effectiveInputFile,
        int workers,
        string firstCodecs,
        string retryCodecs,
        string uncompressedCodecs,
        uint hunkBytes,
        uint unitBytes,
        bool delta,
        string? chdmanFailure,
        string? firstFailure,
        string? retryFailure,
        string? uncompressedFailure,
        string? firstChd,
        string? retryChd,
        string? uncompressedChd
    )
    {
        var parts = new List<string>
        {
            $"encoder=CHDSharp {ChdSharpVersion}",
            $"command={command}",
            $"input={DescribeInput(originalInputFile)}",
        };
        if (
            !string.IsNullOrWhiteSpace(effectiveInputFile)
            && !string.Equals(effectiveInputFile, originalInputFile, StringComparison.OrdinalIgnoreCase)
        )
        {
            parts.Add($"effectiveInput={DescribeInput(effectiveInputFile)}");
        }

        parts.Add(hunkBytes == 0 ? "hunk=frame-dynamic" : $"hunk={hunkBytes}");
        parts.Add(unitBytes == 0 ? "unit=frame-dynamic" : $"unit={unitBytes}");
        parts.Add(
            $"codecs=default:{Clean(firstCodecs, MaxFieldLength)}, compatible:{Clean(retryCodecs, MaxFieldLength)}, uncompressed:{Clean(uncompressedCodecs, MaxFieldLength)}"
        );
        parts.Add($"workers={workers}");
        parts.Add($"delta={delta}");
        AddPart(parts, "previousChdman", chdmanFailure, MaxChdmanFieldLength);
        AddPart(parts, "attempt1Failure", firstFailure, MaxFieldLength);
        AddPart(parts, "attempt1Chd", firstChd, MaxChdFieldLength);
        AddPart(parts, "attempt2Failure", retryFailure, MaxFieldLength);
        AddPart(parts, "attempt2Chd", retryChd, MaxChdFieldLength);
        AddPart(parts, "attempt3Failure", uncompressedFailure, MaxFieldLength);
        AddPart(parts, "attempt3Chd", uncompressedChd, MaxChdFieldLength);
        return string.Join("; ", parts);
    }

    /// <summary>Adds a cleaned field to the context when it has content.</summary>
    /// <param name="parts">Context parts being built.</param>
    /// <param name="name">Field name.</param>
    /// <param name="value">Raw field value.</param>
    /// <param name="maxLength">Maximum field length.</param>
    private static void AddPart(List<string> parts, string name, string? value, int maxLength)
    {
        if (!string.IsNullOrWhiteSpace(value))
            parts.Add($"{name}={Clean(value, maxLength)}");
    }

    /// <summary>Resolves the loaded CHDSharp library informational or assembly version.</summary>
    /// <returns>A version string, or <c>unknown</c>.</returns>
    private static string ResolveChdSharpVersion()
    {
        var assembly = typeof(ChdFile).Assembly;
        var informational = assembly
            .GetCustomAttribute<AssemblyInformationalVersionAttribute>()
            ?.InformationalVersion;
        if (!string.IsNullOrWhiteSpace(informational))
        {
            var plus = informational.IndexOf('+');
            if (plus >= 0) informational = informational[..plus];
            if (!string.IsNullOrWhiteSpace(informational)) return Clean(informational, 80);
        }

        return assembly.GetName().Version?.ToString() ?? "unknown";
    }

    /// <summary>Collapses whitespace and truncates a detail field.</summary>
    /// <param name="value">Raw value.</param>
    /// <param name="maxLength">Maximum length of the result.</param>
    /// <param name="keepTail">True to preserve the end of a long value instead of the start.</param>
    /// <returns>A single-line bounded string.</returns>
    private static string Clean(string? value, int maxLength, bool keepTail = false)
    {
        if (string.IsNullOrWhiteSpace(value)) return string.Empty;

        var builder = new StringBuilder(value.Length);
        var pendingSpace = false;
        foreach (var ch in value.Trim())
        {
            if (char.IsWhiteSpace(ch))
            {
                pendingSpace = builder.Length > 0;
                continue;
            }

            if (pendingSpace)
            {
                builder.Append(' ');
                pendingSpace = false;
            }

            builder.Append(ch);
        }

        var text = builder.ToString();
        if (text.Length <= maxLength) return text;
        return maxLength <= 3
            ? text[..maxLength]
            : keepTail
                ? "..." + text[^(maxLength - 3)..]
                : text[..(maxLength - 3)] + "...";
    }

    /// <summary>Reads a big-endian 16-bit value.</summary>
    /// <param name="data">Source bytes.</param>
    /// <param name="offset">Start offset.</param>
    /// <returns>The decoded value.</returns>
    private static ushort ReadU16Be(ReadOnlySpan<byte> data, int offset)
    {
        return (ushort)((data[offset] << 8) | data[offset + 1]);
    }

    /// <summary>Reads a big-endian 32-bit value.</summary>
    /// <param name="data">Source bytes.</param>
    /// <param name="offset">Start offset.</param>
    /// <returns>The decoded value.</returns>
    private static uint ReadU32Be(ReadOnlySpan<byte> data, int offset)
    {
        return ((uint)data[offset] << 24)
               | ((uint)data[offset + 1] << 16)
               | ((uint)data[offset + 2] << 8)
               | data[offset + 3];
    }

    /// <summary>Reads a big-endian 48-bit value.</summary>
    /// <param name="data">Source bytes.</param>
    /// <param name="offset">Start offset.</param>
    /// <returns>The decoded value.</returns>
    private static ulong ReadU48Be(ReadOnlySpan<byte> data, int offset)
    {
        return ((ulong)data[offset] << 40)
               | ((ulong)data[offset + 1] << 32)
               | ((ulong)data[offset + 2] << 24)
               | ((ulong)data[offset + 3] << 16)
               | ((ulong)data[offset + 4] << 8)
               | data[offset + 5];
    }

    /// <summary>Reads a big-endian 64-bit value.</summary>
    /// <param name="data">Source bytes.</param>
    /// <param name="offset">Start offset.</param>
    /// <returns>The decoded value.</returns>
    private static ulong ReadU64Be(ReadOnlySpan<byte> data, int offset)
    {
        return ((ulong)ReadU32Be(data, offset) << 32) | ReadU32Be(data, offset + 4);
    }
}

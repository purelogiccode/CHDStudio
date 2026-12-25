using System.Globalization;
using System.Text;

namespace CHDStudio.Utilities;

/// <summary>
///     Provides methods for parsing game file formats (CUE, GDI, TOC) to extract referenced files.
/// </summary>
internal static class GameFileParser
{
    private static readonly char[] Separator = [' ', '\t'];

    /// <summary>
    ///     Code pages tried when a file is not valid UTF-8. Ordered by likelihood for game rips.
    /// </summary>
    internal static readonly int[] FallbackCodePages = [932, 949, 936, 1251, 866, 1252];

    /// <summary>
    ///     Extracts referenced file paths from a CUE sheet file.
    /// </summary>
    /// <param name="cuePath">Path to the CUE file to parse.</param>
    /// <param name="onLog">Callback for logging messages.</param>
    /// <param name="token">Cancellation token to cancel the operation.</param>
    /// <returns>A list of file paths referenced by the CUE sheet.</returns>
    internal static Task<List<string>> GetReferencedFilesFromCueAsync(
        string cuePath,
        Action<string> onLog,
        CancellationToken token
    )
    {
        return ParseFileReferenceLinesAsync(cuePath, onLog, "CUE", token);
    }

    /// <summary>
    ///     Checks that a GDI descriptor's first line (its track count) agrees with the track entries
    ///     that follow. A GDI whose count is lower than a listed track number is rejected by both
    ///     encoders ("Track 3 is out of expected range of 1 to 2"), so the conversion path checks it
    ///     up front and tells the user exactly which number to correct.
    /// </summary>
    /// <param name="gdiPath">Path of the .gdi descriptor.</param>
    /// <param name="token">Cancellation token.</param>
    /// <returns>A user-facing reason when the count and entries disagree, or null when consistent.</returns>
    internal static async Task<string?> GetGdiTrackCountProblemAsync(
        string gdiPath,
        CancellationToken token
    )
    {
        var (lines, _, _) = await ReadLinesWithDetectedEncodingAsync(gdiPath, token)
            .ConfigureAwait(false);
        token.ThrowIfCancellationRequested();

        if (lines.Length == 0) return "the GDI file is empty";

        var header = lines[0].Trim();
        if (
            !int.TryParse(
                header,
                NumberStyles.Integer,
                CultureInfo.InvariantCulture,
                out var declared
            )
            || declared <= 0
        )
        {
            return $"the GDI's first line ('{header}') is not a track count";
        }

        var numbers = new List<int>();
        for (var i = 1; i < lines.Length; i++)
        {
            var trimmed = lines[i].Trim();
            if (trimmed.Length == 0) continue;

            var firstToken = trimmed.Split(Separator, 2, StringSplitOptions.RemoveEmptyEntries);
            if (firstToken.Length == 0) continue;
            if (
                int.TryParse(
                    firstToken[0],
                    NumberStyles.Integer,
                    CultureInfo.InvariantCulture,
                    out var number
                )
            )
            {
                numbers.Add(number);
            }
        }

        if (numbers.Count == 0) return "the GDI lists no track entries";

        var ordered = numbers.Order().ToArray();
        var sequential = true;
        for (var i = 0; i < ordered.Length; i++)
        {
            if (ordered[i] != i + 1)
            {
                sequential = false;
                break;
            }
        }

        if (!sequential)
        {
            return $"the GDI's track entries are not numbered 1 to N consecutively (listed: {string.Join(", ", numbers)}). Re-create the GDI descriptor; the track numbers and the first line must agree";
        }

        var listed = ordered.Length;
        if (declared == listed) return null;

        if (declared < listed)
        {
            return $"the GDI's first line declares {declared} track(s), but it lists {listed} track entries (1 to {listed}). Correct the first line to {listed} and try again";
        }

        return $"the GDI's first line declares {declared} track(s), but it lists only the {listed} track entries 1 to {listed}. The descriptor is incomplete or the first line is wrong; re-create the GDI descriptor";
    }

    /// <summary>
    ///     Returns whether a cue or toc descriptor declares at least one TRACK entry. chdman does not
    ///     reject a descriptor without tracks: it reads zero tracks and then loops on an empty disc
    ///     forever, so the caller has to reject such a file before starting the encoder.
    /// </summary>
    /// <param name="descriptorPath">Path of the .cue or .toc file.</param>
    /// <param name="token">Cancellation token to cancel the operation.</param>
    /// <returns>True when a TRACK line is present; false when the descriptor has none.</returns>
    internal static async Task<bool> CueDeclaresTracksAsync(
        string descriptorPath,
        CancellationToken token
    )
    {
        var (lines, _, _) = await ReadLinesWithDetectedEncodingAsync(descriptorPath, token)
            .ConfigureAwait(false);

        foreach (var line in lines)
        {
            if (line.TrimStart().StartsWith("TRACK ", StringComparison.OrdinalIgnoreCase))
                return true;
        }

        return false;
    }

    /// <summary>
    ///     Checks a CUE sheet's line structure for a TRACK entry with no preceding FILE line.
    ///     CHDSharp's cue parser requires the FILE line first; without it a track has an empty
    ///     file name and the encoder cannot resolve its length, so the app rejects the malformed
    ///     descriptor up front with an actionable correction.
    /// </summary>
    /// <param name="cuePath">Path of the .cue descriptor.</param>
    /// <param name="token">Cancellation token.</param>
    /// <returns>A user-facing reason when malformed, or null when every TRACK follows a FILE line.</returns>
    internal static async Task<string?> GetCueStructureProblemAsync(
        string cuePath,
        CancellationToken token
    )
    {
        var (lines, _, _) = await ReadLinesWithDetectedEncodingAsync(cuePath, token)
            .ConfigureAwait(false);
        token.ThrowIfCancellationRequested();

        var sawFile = false;
        foreach (
            var trimmed in lines
                .Select(static line => line.Trim())
                .Where(static line => line.Length > 0)
        )
        {
            if (
                trimmed.StartsWith("FILE ", StringComparison.OrdinalIgnoreCase)
                && TryGetFileNameFromFileLine(trimmed, out var fileName)
                && !string.IsNullOrWhiteSpace(fileName)
            )
            {
                sawFile = true;
                continue;
            }

            if (
                !sawFile
                && trimmed.StartsWith("TRACK ", StringComparison.OrdinalIgnoreCase)
            )
            {
                return $"the cue has a TRACK entry ('{trimmed}') with no preceding FILE line; put the FILE line above the first TRACK and try again";
            }
        }

        return null;
    }

    /// <summary>
    ///     Extracts referenced file paths from a GDI (Dreamcast GD-ROM) file.
    /// </summary>
    /// <param name="gdiPath">Path to the GDI file to parse.</param>
    /// <param name="onLog">Callback for logging messages.</param>
    /// <param name="token">Cancellation token to cancel the operation.</param>
    /// <returns>A list of file paths referenced by the GDI file.</returns>
    internal static async Task<List<string>> GetReferencedFilesFromGdiAsync(
        string gdiPath,
        Action<string> onLog,
        CancellationToken token
    )
    {
        var referencedFiles = new List<string>();
        var gdiDir = Path.GetDirectoryName(gdiPath) ?? string.Empty;
        try
        {
            var (lines, _, _) = await ReadLinesWithDetectedEncodingAsync(gdiPath, token)
                .ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            for (var i = 1; i < lines.Length; i++)
            {
                var trimmedLine = lines[i].Trim();
                if (string.IsNullOrWhiteSpace(trimmedLine)) continue;

                var firstQuote = trimmedLine.IndexOf('"');
                var lastQuote = trimmedLine.LastIndexOf('"');

                if (firstQuote != -1 && lastQuote > firstQuote)
                {
                    var fileName = PathUtils.TrimAtNullCharacter(
                        trimmedLine.Substring(firstQuote + 1, lastQuote - firstQuote - 1)
                    );
                    if (fileName.Length > 0)
                        referencedFiles.Add(ResolveReferencedPath(gdiDir, fileName));
                }
                else
                {
                    var parts = trimmedLine.Split(Separator, StringSplitOptions.RemoveEmptyEntries);
                    if (parts.Length < 5) continue;

                    string fileName;
                    if (parts.Length > 6)
                    {
                        var fileNameParts = parts[4..^1];
                        fileName = string.Join(' ', fileNameParts);
                    }
                    else
                    {
                        fileName = parts[4];
                    }

                    fileName = PathUtils.TrimAtNullCharacter(fileName);
                    if (fileName.Length > 0)
                        referencedFiles.Add(ResolveReferencedPath(gdiDir, fileName));
                }
            }
        }
        catch (IOException ex)
        {
            onLog(
                $"[WARNING] Could not parse GDI file: {Path.GetFileName(gdiPath)}. Error: {ex.Message}"
            );
        }
        catch (UnauthorizedAccessException ex)
        {
            onLog(
                $"[WARNING] Could not access GDI file: {Path.GetFileName(gdiPath)}. Error: {ex.Message}"
            );
        }

        return referencedFiles;
    }

    /// <summary>
    ///     Extracts referenced file paths from a TOC (Table of Contents) file. Handles both
    ///     cdrdao keywords (DATAFILE/AUDIOFILE) and the FILE form; in cdrdao files the tokens
    ///     after the name are an optional SWAP flag and decimal/MSF offsets and lengths.
    /// </summary>
    /// <param name="tocPath">Path to the TOC file to parse.</param>
    /// <param name="onLog">Callback for logging messages.</param>
    /// <param name="token">Cancellation token to cancel the operation.</param>
    /// <returns>A list of file paths referenced by the TOC file.</returns>
    internal static async Task<List<string>> GetReferencedFilesFromTocAsync(
        string tocPath,
        Action<string> onLog,
        CancellationToken token
    )
    {
        var referencedFiles = new List<string>();
        var directory = Path.GetDirectoryName(tocPath) ?? string.Empty;
        try
        {
            var (lines, _, _) = await ReadLinesWithDetectedEncodingAsync(tocPath, token)
                .ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            foreach (var line in lines)
            {
                var trimmedLine = line.Trim();
                if (!IsTocReferenceLine(trimmedLine)) continue;

                if (!TryGetTocFileNameAndTail(trimmedLine, out var fileName, out _) || fileName is null)
                    continue;

                referencedFiles.Add(ResolveReferencedPath(directory, fileName));
            }
        }
        catch (IOException ex)
        {
            onLog(
                $"[WARNING] Could not parse TOC file: {Path.GetFileName(tocPath)}. Error: {ex.Message}"
            );
        }
        catch (UnauthorizedAccessException ex)
        {
            onLog(
                $"[WARNING] Could not access TOC file: {Path.GetFileName(tocPath)}. Error: {ex.Message}"
            );
        }

        return referencedFiles;
    }

    /// <summary>Returns whether a trimmed TOC line starts a file reference (FILE/DATAFILE/AUDIOFILE).</summary>
    /// <param name="trimmedLine">The trimmed line to test.</param>
    /// <returns><see langword="true" /> for FILE, DATAFILE and AUDIOFILE lines.</returns>
    internal static bool IsTocReferenceLine(string trimmedLine)
    {
        var keywordEnd = trimmedLine.IndexOfAny(Separator);
        var keyword = keywordEnd < 0 ? trimmedLine : trimmedLine[..keywordEnd];
        return keyword.Equals("FILE", StringComparison.OrdinalIgnoreCase)
               || keyword.Equals("DATAFILE", StringComparison.OrdinalIgnoreCase)
               || keyword.Equals("AUDIOFILE", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    ///     Extracts the referenced file name and the trailing argument tokens from a cdrdao TOC
    ///     reference line (FILE/DATAFILE/AUDIOFILE). Unlike cue lines, the tokens after the name
    ///     are optional SWAP/offset/length arguments, not a track type: unquoted names are a single
    ///     token ("DATAFILE data.bin 0 1000"), quoted names run to the closing quote
    ///     ("AUDIOFILE \"track 2.wav\" 0").
    /// </summary>
    /// <param name="trimmedLine">The trimmed reference line.</param>
    /// <param name="fileName">The extracted referenced file name, or null when the line is unusable.</param>
    /// <param name="tail">The argument tokens after the name (possibly empty), without the name.</param>
    /// <returns><see langword="true" /> when a usable file name was extracted.</returns>
    internal static bool TryGetTocFileNameAndTail(
        string trimmedLine,
        out string? fileName,
        out string tail
    )
    {
        fileName = null;
        tail = string.Empty;

        var firstQuote = trimmedLine.IndexOf('"');
        var lastQuote = trimmedLine.LastIndexOf('"');
        if (firstQuote != -1 && lastQuote > firstQuote)
        {
            fileName = trimmedLine.Substring(firstQuote + 1, lastQuote - firstQuote - 1);
            StripEscapedQuoteBackslash(trimmedLine, lastQuote, ref fileName);
            tail = trimmedLine[(lastQuote + 1)..].Trim();
        }
        else
        {
            var keywordEnd = trimmedLine.IndexOfAny(Separator);
            if (keywordEnd < 0) return false;

            var rest = trimmedLine[(keywordEnd + 1)..].TrimStart();
            var nameEnd = rest.IndexOfAny(Separator);
            if (nameEnd < 0)
            {
                fileName = rest;
            }
            else
            {
                fileName = rest[..nameEnd];
                tail = rest[(nameEnd + 1)..].Trim();
            }
        }

        fileName = PathUtils.TrimAtNullCharacter(fileName);
        tail = PathUtils.TrimAtNullCharacter(tail);

        return !string.IsNullOrWhiteSpace(fileName);
    }

    /// <summary>
    ///     Reads a CUE/TOC file and returns its lines together with the encoding that was detected
    ///     as the most plausible one, and whether the file started with an explicit BOM.
    ///     Detection order: BOM, strict UTF-8, then <see cref="FallbackCodePages" />
    ///     filtered to losslessly decodable code pages and scored by how many referenced file names
    ///     actually resolve to files in the same directory (ties broken by declared order).
    /// </summary>
    /// <remarks>
    ///     The returned <c>HasBom</c> flag matters because chdman's cue parser does not skip a
    ///     UTF-8 BOM: the first token becomes "\uFEFFFILE" and the FILE directive is never parsed,
    ///     which makes chdman report "couldn't find bin file []" even when every bin exists.
    /// </remarks>
    internal static async Task<(
        string[] Lines,
        Encoding Encoding,
        bool HasBom
        )> ReadLinesWithDetectedEncodingAsync(string filePath, CancellationToken token)
    {
        var (lines, encoding, hasBom, _) = await ReadLinesWithDetectedEncodingCoreAsync(
                filePath,
                token
            )
            .ConfigureAwait(false);
        return (lines, encoding, hasBom);
    }

    /// <summary>
    ///     Reads a CUE/TOC file and returns its decoded lines together with the detected encoding,
    ///     BOM flag and whether a wrapped FILE line had to be joined.
    /// </summary>
    /// <param name="filePath">Path of the descriptor file.</param>
    /// <param name="token">Cancellation token.</param>
    /// <returns>The decoded lines, detected encoding, BOM flag and line-healing flag.</returns>
    internal static async Task<(
        string[] Lines,
        Encoding Encoding,
        bool HasBom,
        bool LinesHealed
        )> ReadLinesWithDetectedEncodingCoreAsync(string filePath, CancellationToken token)
    {
        var bytes = await File.ReadAllBytesAsync(filePath, token).ConfigureAwait(false);

        switch (bytes.Length)
        {
            // 1) Explicit BOM
            case >= 3 when bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF:
            {
                var bomUtf8 = new UTF8Encoding(false);
                var (lines, healed) = DecodeLines(bytes[3..], bomUtf8);
                return (lines, bomUtf8, true, healed);
            }
            case >= 4
                when bytes[0] == 0xFF && bytes[1] == 0xFE && bytes[2] == 0x00 && bytes[3] == 0x00:
            {
                // UTF-32LE BOM (FF FE 00 00) — must be checked before the UTF-16LE BOM.
                var bomUtf32 = new UTF32Encoding(false, false);
                var (lines, healed) = DecodeLines(bytes[4..], bomUtf32);
                return (lines, bomUtf32, true, healed);
            }
            case >= 2 when bytes[0] == 0xFF && bytes[1] == 0xFE:
            {
                var (lines, healed) = DecodeLines(bytes[2..], Encoding.Unicode);
                return (lines, Encoding.Unicode, true, healed);
            }
            case >= 2 when bytes[0] == 0xFE && bytes[1] == 0xFF:
            {
                var (lines, healed) = DecodeLines(bytes[2..], Encoding.BigEndianUnicode);
                return (lines, Encoding.BigEndianUnicode, true, healed);
            }
        }

        // 2) Strict UTF-8 (throws on invalid byte sequences)
        try
        {
            var (lines, healed) = DecodeLines(bytes, new UTF8Encoding(false, true));
            return (lines, new UTF8Encoding(false), false, healed);
        }
        catch (DecoderFallbackException)
        {
            // not valid UTF-8, try legacy code pages below
        }

        // 3) Legacy code pages, scored by filesystem resolution. A code page is only eligible
        // when it can decode the whole file losslessly (strict decoder); ties are broken by the
        // declared order (most likely first).
        var directory = Path.GetDirectoryName(filePath) ?? string.Empty;
        string[]? onDiskFiles = null;
        if (Directory.Exists(directory)) onDiskFiles = Directory.GetFiles(directory);

        string[]? bestLines = null;
        Encoding? bestEncoding = null;
        var bestHealed = false;
        var bestScore = int.MinValue;
        foreach (var codePage in FallbackCodePages)
        {
            Encoding encoding;
            try
            {
                encoding = Encoding.GetEncoding(
                    codePage,
                    EncoderFallback.ExceptionFallback,
                    DecoderFallback.ExceptionFallback
                );
            }
            catch (Exception)
            {
                continue;
            }

            string[] decoded;
            bool healed;
            try
            {
                (decoded, healed) = DecodeLines(bytes, encoding);
            }
            catch (DecoderFallbackException)
            {
                // bytes are not representable in this code page
                continue;
            }

            var score = 0;
            if (onDiskFiles is { Length: > 0 })
            {
                score +=
                    decoded
                        .Select(TryGetReferencedBaseName)
                        .OfType<string>()
                        .Count(baseName =>
                            onDiskFiles.Any(f =>
                                string.Equals(
                                    Path.GetFileName(f),
                                    baseName,
                                    StringComparison.OrdinalIgnoreCase
                                )
                            )
                        ) * 10;
            }

            if (score > bestScore)
            {
                bestScore = score;
                bestEncoding = encoding;
                bestLines = decoded;
                bestHealed = healed;
            }
        }

        if (bestLines is not null && bestEncoding is not null)
            return (bestLines, bestEncoding, false, bestHealed);

        // 4) Last resort
        var (fallbackLines, fallbackHealed) = DecodeLines(bytes, Encoding.Default);
        return (fallbackLines, Encoding.Default, false, fallbackHealed);
    }

    /// <summary>
    ///     Extracts the referenced file's base name from a FILE or TOC datafile line, or returns
    ///     null when the line does not reference a file.
    /// </summary>
    /// <param name="line">A decoded cue or TOC line.</param>
    /// <returns>The referenced file's base name, or null.</returns>
    private static string? TryGetReferencedBaseName(string line)
    {
        var trimmedLine = line.Trim();
        string? referencedName = null;
        if (TryGetFileNameFromFileLine(trimmedLine, out var fileName) && fileName is not null)
            referencedName = fileName;
        else if (
            TryGetTocFileNameAndTail(trimmedLine, out var tocFileName, out _)
            && tocFileName is not null
        )
            referencedName = tocFileName;

        if (referencedName is null) return null;

        var normalizedName = OperatingSystem.IsWindows()
            ? referencedName
            : referencedName.Replace('\\', '/');
        return Path.GetFileName(normalizedName);
    }

    /// <summary>
    ///     Extracts the referenced file name from a single "FILE ..." line (quoted or unquoted form).
    ///     Returns false when the line is not a usable FILE line.
    /// </summary>
    /// <param name="trimmedLine">The trimmed FILE line to parse.</param>
    /// <param name="fileName">The extracted referenced file name, or null when the line is unusable.</param>
    internal static bool TryGetFileNameFromFileLine(string trimmedLine, out string? fileName)
    {
        fileName = null;
        var firstQuote = trimmedLine.IndexOf('"');
        var lastQuote = trimmedLine.LastIndexOf('"');

        if (firstQuote != -1 && lastQuote > firstQuote)
        {
            fileName = trimmedLine.Substring(firstQuote + 1, lastQuote - firstQuote - 1);
            StripEscapedQuoteBackslash(trimmedLine, lastQuote, ref fileName);
        }
        else
        {
            var parts = trimmedLine.Split(Separator, 2, StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length < 2) return false;

            var rest = parts[1].TrimEnd();
            var lastSpace = rest.LastIndexOf(' ');
            if (lastSpace > 0)
            {
                var afterFilename = rest[(lastSpace + 1)..];
                if (
                    afterFilename.Equals("BINARY", StringComparison.OrdinalIgnoreCase)
                    || afterFilename.Equals("WAVE", StringComparison.OrdinalIgnoreCase)
                    || afterFilename.Equals("MP3", StringComparison.OrdinalIgnoreCase)
                    || afterFilename.Equals("AIFF", StringComparison.OrdinalIgnoreCase)
                    || afterFilename.Equals("MOTOROLA", StringComparison.OrdinalIgnoreCase)
                    || afterFilename.Equals("AUDIO", StringComparison.OrdinalIgnoreCase)
                )
                {
                    fileName = rest[..lastSpace];
                }
                else
                {
                    fileName = rest;
                }
            }
            else
            {
                fileName = rest;
            }
        }

        fileName = PathUtils.TrimAtNullCharacter(fileName);

        return !string.IsNullOrWhiteSpace(fileName);
    }

    /// <summary>
    ///     Removes the backslash of a backslash-escaped closing quote from an extracted file name.
    ///     Some cue writers escape the quotes around the name (FILE \"track01.bin\"); with the
    ///     quotes stripped by the extraction the escape backslash would otherwise become a bogus
    ///     trailing character of the name, and the reference would never resolve. Only a backslash
    ///     that directly precedes the closing quote is an escape; a backslash anywhere else stays.
    /// </summary>
    /// <param name="line">The line the name was extracted from.</param>
    /// <param name="closingQuoteIndex">Index of the closing quote in the line.</param>
    /// <param name="fileName">The extracted name; updated in place when it ends with an escape.</param>
    private static void StripEscapedQuoteBackslash(
        string line,
        int closingQuoteIndex,
        ref string fileName
    )
    {
        if (
            closingQuoteIndex > 0
            && line[closingQuoteIndex - 1] == '\\'
            && fileName.EndsWith('\\')
        )
        {
            fileName = fileName[..^1];
        }
    }

    /// <summary>
    ///     Parses FILE lines from a cue/gdi/toc file and returns the referenced full paths.
    /// </summary>
    /// <param name="filePath">Path of the descriptor file.</param>
    /// <param name="onLog">Log callback for unreadable descriptors.</param>
    /// <param name="fileType">Descriptor type name used in log messages.</param>
    /// <param name="token">Cancellation token.</param>
    /// <returns>The referenced file paths that could be parsed.</returns>
    private static async Task<List<string>> ParseFileReferenceLinesAsync(
        string filePath,
        Action<string> onLog,
        string fileType,
        CancellationToken token
    )
    {
        var referencedFiles = new List<string>();
        var directory = Path.GetDirectoryName(filePath) ?? string.Empty;
        try
        {
            var (lines, _, _) = await ReadLinesWithDetectedEncodingAsync(filePath, token)
                .ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            foreach (var line in lines)
            {
                var trimmedLine = line.Trim();
                if (!trimmedLine.StartsWith("FILE ", StringComparison.OrdinalIgnoreCase)) continue;

                if (!TryGetFileNameFromFileLine(trimmedLine, out var fileName) || fileName is null) continue;

                referencedFiles.Add(ResolveReferencedPath(directory, fileName));
            }
        }
        catch (IOException ex)
        {
            onLog(
                $"[WARNING] Could not parse {fileType} file: {Path.GetFileName(filePath)}. Error: {ex.Message}"
            );
        }
        catch (UnauthorizedAccessException ex)
        {
            onLog(
                $"[WARNING] Could not access {fileType} file: {Path.GetFileName(filePath)}. Error: {ex.Message}"
            );
        }

        return referencedFiles;
    }

    /// <summary>
    ///     Resolves a file name read from a cue/gdi/toc descriptor against the descriptor's
    ///     directory. A rooted name is kept as written because descriptors can carry an absolute
    ///     path from the machine that wrote them; a relative name is joined without letting a
    ///     rooted later argument replace the directory.
    /// </summary>
    /// <param name="directory">Directory containing the descriptor.</param>
    /// <param name="fileName">Referenced file name read from the descriptor.</param>
    /// <returns>The resolved path.</returns>
    private static string ResolveReferencedPath(string directory, string fileName)
    {
        var normalized =
            OperatingSystem.IsWindows() ? fileName : fileName.Replace('\\', '/');
        return Path.IsPathRooted(normalized) ? normalized : Path.Join(directory, normalized);
    }

    /// <summary>
    ///     Decodes bytes with the given encoding, splits them on any line ending, and joins FILE
    ///     lines whose quoted file name was wrapped across physical lines.
    /// </summary>
    /// <param name="bytes">Raw file bytes.</param>
    /// <param name="encoding">Encoding to decode with.</param>
    /// <returns>The decoded lines.</returns>
    private static (string[] Lines, bool Healed) DecodeLines(byte[] bytes, Encoding encoding)
    {
        var text = encoding.GetString(bytes);
        var lines = text.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
        var merged = MergeWrappedFileLines(lines, out var healed);
        return (merged, healed);
    }

    /// <summary>
    ///     Joins a FILE line whose opening quote is never closed on the same physical line with
    ///     continuation lines until the closing quote appears. Wrapped quoted names cannot be
    ///     resolved against the filesystem and both chdman and CHDSharp reject the split FILE
    ///     command, so the logical line is restored before any parsing or encoding detection.
    /// </summary>
    /// <param name="lines">Decoded physical lines.</param>
    /// <param name="healed">True when at least one wrapped FILE line was joined.</param>
    /// <returns>The lines with wrapped quoted FILE lines joined.</returns>
    private static string[] MergeWrappedFileLines(string[] lines, out bool healed)
    {
        healed = false;
        List<string>? result = null;
        for (var i = 0; i < lines.Length; i++)
        {
            var line = lines[i];
            var trimmed = line.TrimStart();
            var quotes = CountQuotes(trimmed);
            if (
                (quotes & 1) != 0
                && trimmed.StartsWith("FILE ", StringComparison.OrdinalIgnoreCase)
            )
            {
                var builder = new StringBuilder(line);
                var next = i + 1;
                while (next < lines.Length && (quotes & 1) != 0)
                {
                    var continuation = lines[next];
                    var continuationTrimmed = continuation.TrimStart();
                    if (
                        continuationTrimmed.Length == 0
                        || StartsWithCueDirective(continuationTrimmed)
                    )
                    {
                        break;
                    }

                    builder.Append(continuation);
                    quotes += CountQuotes(continuation);
                    next++;
                }

                if (next > i + 1 && (quotes & 1) == 0)
                {
                    if (result is null)
                    {
                        result = new List<string>(lines.Length);
                        for (var j = 0; j < i; j++) result.Add(lines[j]);
                    }

                    result.Add(builder.ToString());
                    healed = true;
                    i = next - 1;
                    continue;
                }
            }

            result?.Add(line);
        }

        return result?.ToArray() ?? lines;
    }

    /// <summary>Counts double-quote characters in a line.</summary>
    /// <param name="line">Line to scan.</param>
    /// <returns>The number of quote characters.</returns>
    private static int CountQuotes(string line)
    {
        var count = 0;
        foreach (var c in line)
        {
            if (c == '"') count++;
        }

        return count;
    }

    /// <summary>Returns whether a trimmed CUE line starts with a descriptor directive keyword.</summary>
    /// <param name="trimmedLine">The trimmed line to inspect.</param>
    /// <returns><see langword="true" /> when the first token is a CUE directive.</returns>
    private static bool StartsWithCueDirective(string trimmedLine)
    {
        var end = trimmedLine.IndexOfAny(Separator);
        var keyword = end < 0 ? trimmedLine : trimmedLine[..end];
        return keyword.Equals("FILE", StringComparison.OrdinalIgnoreCase)
            || keyword.Equals("TRACK", StringComparison.OrdinalIgnoreCase)
            || keyword.Equals("INDEX", StringComparison.OrdinalIgnoreCase)
            || keyword.Equals("REM", StringComparison.OrdinalIgnoreCase)
            || keyword.Equals("TITLE", StringComparison.OrdinalIgnoreCase)
            || keyword.Equals("PERFORMER", StringComparison.OrdinalIgnoreCase)
            || keyword.Equals("SONGWRITER", StringComparison.OrdinalIgnoreCase)
            || keyword.Equals("CATALOG", StringComparison.OrdinalIgnoreCase)
            || keyword.Equals("PREGAP", StringComparison.OrdinalIgnoreCase)
            || keyword.Equals("POSTGAP", StringComparison.OrdinalIgnoreCase)
            || keyword.Equals("FLAGS", StringComparison.OrdinalIgnoreCase)
            || keyword.Equals("SESSION", StringComparison.OrdinalIgnoreCase)
            || keyword.Equals("ISRC", StringComparison.OrdinalIgnoreCase)
            || keyword.Equals("CDTEXTFILE", StringComparison.OrdinalIgnoreCase);
    }
}
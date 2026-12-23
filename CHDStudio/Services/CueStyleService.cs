using System.Security.Cryptography;
using System.Text;
using CHDSharp;
using CHDSharp.Models;

namespace CHDStudio.Services;

/// <summary>
///     CUE style detection and conversion helpers built on CHDSharp's <see cref="CueConverter" />.
/// </summary>
internal static class CueStyleService
{
    /// <summary>Display name for a CUE style.</summary>
    /// <param name="style">CHDSharp CUE style.</param>
    /// <returns>The user-facing style name.</returns>
    internal static string DescribeStyle(CueStyle style)
    {
        return style switch
        {
            CueStyle.Chdman => "chdman",
            CueStyle.Redump => "Redump",
            CueStyle.RedumpCatalog => "Redump + CATALOG",
            _ => style.ToString(),
        };
    }

    /// <summary>
    ///     Detects which CUE style normalizes to the supplied SHA-1 hash.
    /// </summary>
    /// <param name="cueText">CUE sheet text to inspect.</param>
    /// <param name="expectedHash">Reference SHA-1 hash as hex text.</param>
    /// <returns>The matching style and normalized CUE, or no match.</returns>
    internal static CueMatchResult Match(string cueText, string expectedHash)
    {
        ArgumentNullException.ThrowIfNull(cueText);
        ArgumentNullException.ThrowIfNull(expectedHash);
        return CueConverter.MatchCue(cueText, expectedHash.Trim());
    }

    /// <summary>
    ///     Describes a CUE style match result for the UI.
    /// </summary>
    /// <param name="result">Match result returned by <see cref="Match" />.</param>
    /// <param name="expectedHash">The hash that was checked.</param>
    /// <returns>A concise human-readable description.</returns>
    internal static string DescribeMatch(CueMatchResult result, string expectedHash)
    {
        ArgumentNullException.ThrowIfNull(result);
        return result.Style is { } style
            ? $"Matched {DescribeStyle(style)} style (SHA-1 {result.Hash})."
            : $"No style matched SHA-1 {expectedHash.Trim()}.";
    }

    /// <summary>Converts CUE text to the requested style.</summary>
    /// <param name="cueText">CUE sheet text.</param>
    /// <param name="style">Target style.</param>
    /// <returns>The converted CUE sheet text.</returns>
    internal static string Convert(string cueText, CueStyle style)
    {
        ArgumentNullException.ThrowIfNull(cueText);
        return CueConverter.ConvertCue(cueText, style);
    }

    /// <summary>Computes the SHA-1 hash of CUE text normalized to a style.</summary>
    /// <param name="cueText">CUE sheet text.</param>
    /// <param name="style">Style used for normalization.</param>
    /// <returns>Lowercase hex SHA-1 of the normalized CUE.</returns>
    internal static string ComputeHash(string cueText, CueStyle style)
    {
        var converted = Convert(cueText, style);
        var hash = SHA1.HashData(Encoding.ASCII.GetBytes(converted));
        return System.Convert.ToHexString(hash).ToLowerInvariant();
    }

    /// <summary>
    ///     Converts CUE text for saving to <paramref name="outputPath" />. When the target style
    ///     renames the single-track BIN (for example Redump to chdman) and the renamed file does
    ///     not exist next to the saved CUE, the original FILE reference is kept so the saved CUE
    ///     still points at the untouched BIN file.
    /// </summary>
    /// <param name="cueText">Source CUE text.</param>
    /// <param name="outputPath">Path where the converted CUE will be saved.</param>
    /// <param name="style">Target style.</param>
    /// <param name="preservedReference">
    ///     Receives the original FILE reference when it was kept, or null when the converted
    ///     reference was used unchanged.
    /// </param>
    /// <returns>The converted CUE text.</returns>
    internal static string ConvertForSave(
        string cueText,
        string outputPath,
        CueStyle style,
        out string? preservedReference
    )
    {
        ArgumentNullException.ThrowIfNull(cueText);
        ArgumentException.ThrowIfNullOrWhiteSpace(outputPath);

        preservedReference = null;
        var converted = Convert(cueText, style);
        var sourceFiles = GetFileReferences(cueText);
        var convertedFiles = GetFileReferences(converted);
        if (
            sourceFiles.Count != 1
            || convertedFiles.Count != 1
            || string.Equals(sourceFiles[0], convertedFiles[0], StringComparison.OrdinalIgnoreCase)
        )
        {
            return converted;
        }

        var outputDirectory = Path.GetDirectoryName(outputPath) ?? string.Empty;
        var convertedPath = Path.IsPathRooted(convertedFiles[0])
            ? convertedFiles[0]
            : Path.Join(outputDirectory, convertedFiles[0]);
        if (File.Exists(convertedPath))
            return converted;

        preservedReference = sourceFiles[0];
        return ReplaceSingleFileReference(converted, sourceFiles[0]);
    }

    /// <summary>Returns the FILE entries in CUE text in order.</summary>
    /// <param name="cueText">CUE sheet text.</param>
    /// <returns>The referenced file names.</returns>
    private static List<string> GetFileReferences(string cueText)
    {
        var files = new List<string>();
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

            if (fileName.Length > 0)
                files.Add(fileName);
        }

        return files;
    }

    /// <summary>Replaces the quoted file name in the single FILE line of CUE text.</summary>
    /// <param name="cueText">CUE sheet text.</param>
    /// <param name="fileName">Replacement file name.</param>
    /// <returns>The updated CUE sheet text.</returns>
    private static string ReplaceSingleFileReference(string cueText, string fileName)
    {
        var lines = cueText.Split("\r\n");
        for (var index = 0; index < lines.Length; index++)
        {
            var line = lines[index];
            if (!line.StartsWith("FILE ", StringComparison.Ordinal))
                continue;

            var opening = line.IndexOf('"');
            var closing = line.LastIndexOf('"');
            if (opening >= 0 && closing > opening)
                lines[index] = $"{line[..(opening + 1)]}{fileName}{line[closing..]}";
            break;
        }

        return string.Join("\r\n", lines);
    }

    /// <summary>Reads a CUE file and converts it to the requested style.</summary>
    /// <param name="cuePath">Path of the existing CUE file.</param>
    /// <param name="style">Target style.</param>
    /// <returns>The converted CUE sheet text.</returns>
    internal static string ConvertFile(string cuePath, CueStyle style)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(cuePath);
        return Convert(File.ReadAllText(cuePath), style);
    }

    /// <summary>Converts an existing CUE file and writes it to an output path.</summary>
    /// <param name="cuePath">Path of the existing CUE file.</param>
    /// <param name="style">Target style.</param>
    /// <param name="outputPath">Destination path for the converted CUE.</param>
    internal static void SaveConvertedFile(string cuePath, CueStyle style, string outputPath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(outputPath);
        File.WriteAllText(outputPath, ConvertFile(cuePath, style), new UTF8Encoding(false));
    }
}

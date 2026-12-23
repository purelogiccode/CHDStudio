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

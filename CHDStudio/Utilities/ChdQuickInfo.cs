using System.Globalization;
using System.Text;
using CHDSharp;
using CHDSharp.Models;
using CHDStudio.Models;

namespace CHDStudio.Utilities;

/// <summary>
///     Header-only CHD summary for file lists: type, version, hunk and logical sizes, codecs and
///     parent linkage, without decompressing the image or resolving a child's parent.
/// </summary>
/// <param name="Type">Short CHD type label (CD, DVD, HDD, GD-ROM, A/V or Child).</param>
/// <param name="Details">Compact one-line summary for a file list column.</param>
/// <param name="ToolTip">Detailed multi-line tooltip for the file list row.</param>
internal sealed record ChdQuickInfo(string Type, string Details, string ToolTip)
{
    /// <summary>Gets an empty quick-info summary for non-CHD or unreadable files.</summary>
    internal static ChdQuickInfo Empty { get; } = new(string.Empty, string.Empty, string.Empty);

    /// <summary>
    ///     Reads the CHD header and classification for <paramref name="path" />.
    /// </summary>
    /// <param name="path">Path of the file to inspect.</param>
    /// <returns>The quick-info summary; never throws.</returns>
    internal static ChdQuickInfo Describe(string path)
    {
        if (string.IsNullOrWhiteSpace(path))
            return Empty;

        ChdHeaderInfo? header;
        ChdError headerError;
        try
        {
            headerError = Chd.ReadHeader(path, out header);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            return new ChdQuickInfo(
                string.Empty,
                "Unreadable CHD",
                $"CHD header could not be read: {ex.Message}"
            );
        }

        if (headerError != ChdError.Chderrnone || header is null)
        {
            return new ChdQuickInfo(
                string.Empty,
                "Unreadable CHD",
                $"CHD header could not be read: {headerError.GetMessage()} ({headerError})"
            );
        }

        string? classification;
        try
        {
            _ = Chd.Classify(path, out classification);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            classification = null;
        }

        var baseType = classification switch
        {
            "cd" => "CD",
            "dvd" => "DVD",
            "hdd" => "HDD",
            "gd-rom" => "GD-ROM",
            null => header.HasParent ? "Child" : "A/V (laserdisc)",
            _ => classification.ToUpperInvariant(),
        };
        var type =
            header.HasParent && !string.Equals(baseType, "Child", StringComparison.Ordinal)
                ? $"Child ({baseType})"
                : baseType;

        var codecNames = header
            .Compression.Where(static codec => codec != ChdCodec.None)
            .Select(ChdFile.GetHunkCodecNameForCodec)
            .ToList();
        var codecSummary = codecNames.Count == 0 ? "uncompressed" : string.Join(", ", codecNames);

        var detailsBuilder = new StringBuilder();
        detailsBuilder
            .Append(type)
            .Append(" · V")
            .Append(header.Version.ToString(CultureInfo.InvariantCulture))
            .Append(" · hunk ")
            .Append(ChdExplorerItem.FormatSize(header.HunkBytes))
            .Append(" · ")
            .Append(ChdExplorerItem.FormatSize(header.TotalBytes))
            .Append(" · ")
            .Append(codecSummary);
        if (header.HasParent)
            detailsBuilder.Append(" · parent required");

        var tooltip = new StringBuilder();
        tooltip.Append("Type: ").AppendLine(type);
        tooltip
            .Append("Version: V")
            .AppendLine(header.Version.ToString(CultureInfo.InvariantCulture));
        tooltip
            .Append("Hunk size: ")
            .Append(header.HunkBytes.ToString("N0", CultureInfo.InvariantCulture))
            .Append(" bytes (")
            .Append(ChdExplorerItem.FormatSize(header.HunkBytes))
            .AppendLine(")");
        tooltip
            .Append("Total size: ")
            .Append(header.TotalBytes.ToString("N0", CultureInfo.InvariantCulture))
            .Append(" bytes (")
            .Append(ChdExplorerItem.FormatSize(header.TotalBytes))
            .AppendLine(")");
        tooltip.Append("Codecs: ").AppendLine(codecSummary);
        if (header.HasParent)
        {
            tooltip.AppendLine("Parent: required (child CHD; parent not opened)");
            tooltip.Append("Parent SHA-1: ").AppendLine(HexOrUnavailable(header.ParentSha1));
            tooltip.Append("Parent MD5:   ").AppendLine(HexOrUnavailable(header.ParentMd5));
        }

        return new ChdQuickInfo(type, detailsBuilder.ToString(), tooltip.ToString().TrimEnd());
    }

    /// <summary>Formats a hash as lowercase hex, or a placeholder when absent.</summary>
    /// <param name="hash">Hash bytes, or null.</param>
    /// <returns>The hex string or <c>"(not available)"</c>.</returns>
    private static string HexOrUnavailable(byte[]? hash)
    {
        return hash is { Length: > 0 } && hash.Any(static value => value != 0)
            ? Convert.ToHexString(hash).ToLowerInvariant()
            : "(not available)";
    }
}

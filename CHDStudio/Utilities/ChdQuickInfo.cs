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

        var baseType = header.HasParent ? "Child" : DescribeImageType(path);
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

    /// <summary>
    ///     Determines the image type from the CHD flags and metadata. Laserdisc A/V images are
    ///     recognized by their AVAV/AVLD metadata; other images without CD/DVD/HDD metadata are raw.
    /// </summary>
    /// <param name="path">Path of the CHD image.</param>
    /// <returns>The short type label.</returns>
    private static string DescribeImageType(string path)
    {
        try
        {
            var error = ChdFile.Open(path, out var chd);
            if (error != ChdError.Chderrnone || chd is null)
                return "Raw";

            using (chd)
            {
                if (chd.IsGdRom)
                    return "GD-ROM";
                if (chd.IsCd)
                    return "CD";
                if (chd.IsDvd)
                    return "DVD";
                if (chd.IsHdd)
                    return "HDD";
                return HasAvMetadata(chd) ? "A/V (laserdisc)" : "Raw";
            }
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            return "Raw";
        }
    }

    /// <summary>Returns whether the CHD carries laserdisc A/V metadata.</summary>
    /// <param name="chd">The opened CHD.</param>
    /// <returns>True when AVAV or AVLD metadata is present.</returns>
    private static bool HasAvMetadata(ChdFile chd)
    {
        foreach (var entry in chd.Metadata)
        {
            if (
                string.Equals(entry.Tag, "AVAV", StringComparison.Ordinal)
                || string.Equals(entry.Tag, "AVLD", StringComparison.Ordinal)
            )
            {
                return true;
            }
        }

        return false;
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

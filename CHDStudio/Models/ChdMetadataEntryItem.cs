using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Text;
using CHDSharp;
using CHDSharp.Models;

namespace CHDStudio.Models;

/// <summary>
///     Represents one CHD metadata entry shown in the metadata editor.
/// </summary>
internal sealed class ChdMetadataEntryItem
{
    /// <summary>Maximum raw bytes shown in a binary preview.</summary>
    private const int PreviewByteCount = 24;

    /// <summary>Maximum characters shown in a text preview.</summary>
    private const int PreviewTextLength = 120;

    /// <summary>Gets the four-character metadata tag.</summary>
    public string Tag { get; init; } = string.Empty;

    /// <summary>Gets the zero-based occurrence index of this tag among entries with the same tag.</summary>
    public uint Index { get; init; }

    /// <summary>Gets the raw metadata payload.</summary>
    public byte[] Data { get; init; } = [];

    /// <summary>Gets a value indicating whether the payload looks like printable ASCII text.</summary>
    public bool IsText { get; init; }

    /// <summary>Gets a value indicating whether the entry is covered by the combined SHA-1.</summary>
    public bool Checksummed { get; init; }

    /// <summary>Gets the payload size in bytes.</summary>
    public int Length => Data.Length;

    /// <summary>Gets a short single-line preview of the payload.</summary>
    [SuppressMessage(
        "ReSharper",
        "UnusedAutoPropertyAccessor.Global",
        Justification = "Bound from the metadata editor DataGrid."
    )]
    public string Preview { get; init; } = string.Empty;

    /// <summary>
    ///     Creates a metadata editor item from a CHDSharp metadata entry.
    /// </summary>
    /// <param name="entry">Metadata entry returned by CHDSharp.</param>
    /// <param name="index">Zero-based occurrence index of the tag.</param>
    /// <returns>The editor item.</returns>
    internal static ChdMetadataEntryItem FromEntry(ChdMetadataEntry entry, uint index)
    {
        return new ChdMetadataEntryItem
        {
            Tag = entry.Tag,
            Index = index,
            Data = entry.Data,
            IsText = entry.IsText,
            Checksummed = (entry.Flags & ChdFile.MetadataChecksumFlag) != 0,
            Preview = BuildPreview(entry.Data, entry.IsText)
        };
    }

    /// <summary>
    ///     Returns the text form used to prefill the editor for a text entry (trailing NULs
    ///     stripped).
    /// </summary>
    /// <returns>The editable ASCII text, or an empty string for a binary entry.</returns>
    internal string GetEditableText()
    {
        return IsText ? Encoding.ASCII.GetString(Data).TrimEnd('\0') : string.Empty;
    }

    /// <summary>Builds a compact preview for a text or binary payload.</summary>
    /// <param name="data">Raw metadata bytes.</param>
    /// <param name="isText">True when the bytes are printable ASCII text.</param>
    /// <returns>The preview text.</returns>
    private static string BuildPreview(byte[] data, bool isText)
    {
        if (!isText)
        {
            if (data.Length == 0)
                return "binary (empty)";

            var count = Math.Min(data.Length, PreviewByteCount);
            var hex = Convert.ToHexString(data, 0, count).ToLowerInvariant();
            var suffix = data.Length > count ? "..." : string.Empty;
            return $"binary {data.Length.ToString("N0", CultureInfo.InvariantCulture)} bytes: {hex}{suffix}";
        }

        var text = Encoding.ASCII.GetString(data);
        var builder = new StringBuilder(text.Length);
        foreach (var ch in text)
        {
            if (ch == '\0')
                continue;

            builder.Append(ch is '\r' or '\n' or '\t' ? ' ' : ch);
        }

        var singleLine = builder.ToString().Trim();
        return singleLine.Length <= PreviewTextLength
            ? singleLine
            : string.Concat(singleLine.AsSpan(0, PreviewTextLength), "...");
    }
}

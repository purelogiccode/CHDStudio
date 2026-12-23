using CHDSharp.Models;

namespace CHDStudio.Models;

/// <summary>
///     Describes one hunk in the CHD block map for the hunk inspector.
/// </summary>
/// <param name="Index">Zero-based hunk index.</param>
/// <param name="MapType">Raw map entry compression type.</param>
/// <param name="CodecName">Human-readable codec or pseudo-codec name.</param>
/// <param name="RawLength">Decompressed hunk length in bytes.</param>
/// <param name="CompressedLength">Stored on-disk length in bytes.</param>
internal sealed record ChdHunkDetails(
    uint Index,
    CompressionType MapType,
    string CodecName,
    uint RawLength,
    uint CompressedLength
)
{
    /// <summary>Gets the map type display name.</summary>
    public string MapTypeName => MapType.ToString();
}

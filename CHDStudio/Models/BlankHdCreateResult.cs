namespace CHDStudio.Models;

/// <summary>
///     Resolved geometry and metadata for a created blank hard-disk CHD.
/// </summary>
/// <param name="TotalBytes">Logical image size in bytes (the CHS product).</param>
/// <param name="Cylinders">Number of cylinders.</param>
/// <param name="Heads">Number of heads.</param>
/// <param name="Sectors">Sectors per track.</param>
/// <param name="SectorSize">Sector size in bytes.</param>
/// <param name="HunkBytes">Hunk size in bytes.</param>
/// <param name="Codecs">Comma-separated codec names used for the output.</param>
internal sealed record BlankHdCreateResult(
    ulong TotalBytes,
    uint Cylinders,
    uint Heads,
    uint Sectors,
    uint SectorSize,
    uint HunkBytes,
    string Codecs
);

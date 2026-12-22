namespace CHDStudio.Models;

/// <summary>
///     Settings for creating a blank, zero-filled hard-disk CHD with CHDSharp.
/// </summary>
/// <param name="OutputPath">Destination CHD path (or a staging path during creation).</param>
/// <param name="GeometryMode">How the CHS geometry is selected.</param>
/// <param name="SizeBytes">Requested size for <see cref="BlankHdGeometryMode.Size" />.</param>
/// <param name="Cylinders">Cylinders for <see cref="BlankHdGeometryMode.Chs" />.</param>
/// <param name="Heads">Heads for <see cref="BlankHdGeometryMode.Chs" />.</param>
/// <param name="Sectors">Sectors per track for <see cref="BlankHdGeometryMode.Chs" />.</param>
/// <param name="SectorSize">Sector size in bytes for size/CHS modes.</param>
/// <param name="HunkBytes">Hunk size in bytes.</param>
/// <param name="TemplateId">Zero-based template index for <see cref="BlankHdGeometryMode.Template" />.</param>
/// <param name="IdentData">Optional 512-byte ATA IDENTIFY DEVICE data for the <c>IDNT</c> metadata entry.</param>
/// <param name="Compression">Codec preset for the blank output.</param>
internal sealed record BlankHdCreateRequest(
    string OutputPath,
    BlankHdGeometryMode GeometryMode,
    ulong SizeBytes,
    uint Cylinders,
    uint Heads,
    uint Sectors,
    uint SectorSize,
    uint HunkBytes,
    int? TemplateId,
    byte[]? IdentData,
    ChdCompressionPreset Compression
);

namespace CHDStudio.Models;

/// <summary>
///     Snapshot of one CHD's metadata entries for the metadata editor.
/// </summary>
/// <param name="Version">CHD format version.</param>
/// <param name="CanEdit">True when the CHD format supports metadata editing (V3-V5).</param>
/// <param name="Entries">Metadata entries in file order.</param>
internal sealed record ChdMetadataSnapshot(
    uint Version,
    bool CanEdit,
    IReadOnlyList<ChdMetadataEntryItem> Entries
);

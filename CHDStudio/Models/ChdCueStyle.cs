using System.Diagnostics.CodeAnalysis;

namespace CHDStudio.Models;

/// <summary>CUE sheet output style used when extracting CD images.</summary>
internal enum ChdCueStyle
{
    /// <summary>chdman-style CUE sheet.</summary>
    Chdman = 0,

    /// <summary>Redump-style CUE sheet without a CATALOG line.</summary>
    Redump = 1,

    /// <summary>Redump-style CUE sheet with a CATALOG line.</summary>
    RedumpCatalog = 2
}

/// <summary>Display metadata for a <see cref="ChdCueStyle" />.</summary>
/// <param name="Style">The CUE output style.</param>
/// <param name="Name">Short name shown in the UI.</param>
[SuppressMessage("ReSharper", "UnusedMember.Global")]
internal sealed record ChdCueStyleInfo(ChdCueStyle Style, string Name)
{
    /// <summary>All CUE styles in display order.</summary>
    internal static IReadOnlyList<ChdCueStyleInfo> All { get; } =
    [
        new(ChdCueStyle.Chdman, "chdman (default)"),
        new(ChdCueStyle.Redump, "Redump (no CATALOG)"),
        new(ChdCueStyle.RedumpCatalog, "Redump + CATALOG")
    ];

    /// <inheritdoc />
    public override string ToString()
    {
        return Name;
    }
}

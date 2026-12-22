namespace CHDStudio.Models;

/// <summary>Concrete on-disk layout used when extracting a CD or GD-ROM CHD.</summary>
internal enum ChdExtractionLayout
{
    /// <summary>Single <c>.bin</c> and <c>.cue</c>.</summary>
    SingleCd = 0,

    /// <summary>One <c>.bin</c> per track plus a multi-FILE <c>.cue</c>.</summary>
    SplitCd = 1,

    /// <summary>GD-ROM Redump split CUE/BIN with density markers and pregap fixup.</summary>
    GdRomCue = 2,

    /// <summary>Dreamcast GDI descriptor with per-track binary files.</summary>
    Gdi = 3,

    /// <summary>cdrdao TOC descriptor plus a single binary file.</summary>
    Toc = 4
}

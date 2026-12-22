namespace CHDStudio.Models;

/// <summary>Output format selected for CHD extraction.</summary>
internal enum ChdExtractionFormat
{
    /// <summary>Detect the best format from the CHD image.</summary>
    Auto = 0,

    /// <summary>CD image (<c>.cue</c>/<c>.bin</c>).</summary>
    Cd = 1,

    /// <summary>DVD image (<c>.iso</c>).</summary>
    Dvd = 2,

    /// <summary>Dreamcast GDI image (<c>.gdi</c>).</summary>
    Gdi = 3,

    /// <summary>Hard disk image (<c>.img</c>).</summary>
    Hd = 4,

    /// <summary>Laserdisc A/V image (<c>.avi</c>).</summary>
    Avi = 5,

    /// <summary>CD image with one BIN file per track (<c>.cue</c> + track files).</summary>
    CdSplit = 6,

    /// <summary>CD/GD-ROM image in cdrdao TOC format (<c>.toc</c> + <c>.bin</c>).</summary>
    Toc = 7
}

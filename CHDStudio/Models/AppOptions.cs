namespace CHDStudio.Models;

/// <summary>
///     Operation options saved when the application closes and restored on the next launch. The
///     defaults match the XAML defaults shown on a fresh installation.
/// </summary>
internal sealed class AppOptions
{
    /// <summary>Gets or sets a value indicating whether conversion searches subfolders.</summary>
    public bool ConversionSearchSubfolders { get; set; }

    /// <summary>Gets or sets a value indicating whether originals are deleted after conversion.</summary>
    public bool ConversionDeleteOriginals { get; set; }

    /// <summary>Gets or sets a value indicating whether smaller conversion inputs are processed first.</summary>
    public bool ConversionProcessSmallerFirst { get; set; }

    /// <summary>Gets or sets a value indicating whether the per-file conversion timeout is enabled.</summary>
    public bool ConversionTimeoutEnabled { get; set; }

    /// <summary>Gets or sets the per-file conversion timeout in minutes, as entered by the user.</summary>
    public string ConversionTimeoutMinutes { get; set; } = "15";

    /// <summary>Gets or sets a value indicating whether conversion forces the CD command.</summary>
    public bool ConversionForceCd { get; set; }

    /// <summary>Gets or sets a value indicating whether conversion forces the DVD command.</summary>
    public bool ConversionForceDvd { get; set; }

    /// <summary>Gets or sets a value indicating whether conversion uses the PSP 2048-byte hunk size.</summary>
    public bool ConversionPspHunkSize { get; set; }

    /// <summary>Gets or sets the compression preset used for new conversions.</summary>
    public ChdCompressionPreset ConversionCompression { get; set; } = ChdCompressionPreset.Default;

    /// <summary>Gets or sets a value indicating whether conversion creates a delta (child) CHD.</summary>
    public bool ConversionCreateDelta { get; set; }

    /// <summary>Gets or sets the conversion slice start (bytes, or frames for AVI laserdisc inputs).</summary>
    public string ConversionSliceStart { get; set; } = "0";

    /// <summary>Gets or sets the conversion slice length (bytes, or frames for AVI laserdisc inputs); empty encodes to the end.</summary>
    public string ConversionSliceLength { get; set; } = string.Empty;

    /// <summary>Gets or sets the optional custom hunk size in bytes for raw/HDD/DVD creation.</summary>
    public string ConversionCustomHunkSize { get; set; } = string.Empty;

    /// <summary>Gets or sets the optional custom unit size in bytes for raw/HDD/DVD creation.</summary>
    public string ConversionCustomUnitSize { get; set; } = string.Empty;

    /// <summary>Gets or sets a value indicating whether verification searches subfolders.</summary>
    public bool VerificationSearchSubfolders { get; set; }

    /// <summary>Gets or sets a value indicating whether verified files are moved to a Success folder.</summary>
    public bool VerificationMoveSuccessFiles { get; set; }

    /// <summary>Gets or sets a value indicating whether failed files are moved to a Failed folder.</summary>
    public bool VerificationMoveFailedFiles { get; set; }

    /// <summary>Gets or sets a value indicating whether checksum reports are written.</summary>
    public bool VerificationExportChecksums { get; set; }

    /// <summary>Gets or sets a value indicating whether mismatched header hashes are repaired.</summary>
    public bool VerificationRepairHeaderHashes { get; set; }

    /// <summary>Gets or sets a value indicating whether verification finds a child's parent automatically.</summary>
    public bool VerificationAutoDetectParent { get; set; } = true;

    /// <summary>Gets or sets the output format used for extraction.</summary>
    public ChdExtractionFormat ExtractionFormat { get; set; } = ChdExtractionFormat.Auto;

    /// <summary>Gets or sets a value indicating whether extraction searches subfolders.</summary>
    public bool ExtractionSearchSubfolders { get; set; }

    /// <summary>Gets or sets a value indicating whether the source CHD is deleted after extraction.</summary>
    public bool ExtractionDeleteOriginal { get; set; }

    /// <summary>Gets or sets a value indicating whether raw 2448-byte CD frames are written.</summary>
    public bool ExtractionRawFrames { get; set; }

    /// <summary>Gets or sets the CUE sheet style used for extracted CD images.</summary>
    public ChdCueStyle ExtractionCueStyle { get; set; } = ChdCueStyle.Chdman;

    /// <summary>Gets or sets the extraction slice start (bytes for raw/HDD/DVD, or frames for AVI laserdisc).</summary>
    public string ExtractionSliceStart { get; set; } = "0";

    /// <summary>Gets or sets the extraction slice length (bytes or frames); empty extracts to the end.</summary>
    public string ExtractionSliceLength { get; set; } = string.Empty;

    /// <summary>Gets or sets a value indicating whether extraction finds a child's parent automatically.</summary>
    public bool ExtractionAutoDetectParent { get; set; } = true;

    /// <summary>Gets or sets the compression preset used for recompression.</summary>
    public ChdCompressionPreset RecompressCompression { get; set; } = ChdCompressionPreset.Default;

    /// <summary>Gets or sets a value indicating whether recompressed CHDs are deep-verified.</summary>
    public bool RecompressVerify { get; set; } = true;

    /// <summary>Gets or sets a value indicating whether the source CHD is deleted after recompression.</summary>
    public bool RecompressDeleteOriginal { get; set; }

    /// <summary>Gets or sets a value indicating whether legacy CD/GD metadata is upgraded.</summary>
    public bool RecompressUpgradeMetadata { get; set; } = true;

    /// <summary>Gets or sets a value indicating whether recompression finds a child's parent automatically.</summary>
    public bool RecompressAutoDetectParent { get; set; } = true;

    /// <summary>Gets or sets the optional recompression hunk size override, as entered by the user.</summary>
    public string RecompressHunkSize { get; set; } = string.Empty;

    /// <summary>Gets or sets a value indicating whether recompression writes a delta (child) CHD.</summary>
    public bool RecompressCreateDelta { get; set; }

    /// <summary>Gets or sets the recompression slice start offset in bytes.</summary>
    public string RecompressSliceStart { get; set; } = "0";

    /// <summary>Gets or sets the recompression slice length in bytes; empty copies to the end.</summary>
    public string RecompressSliceLength { get; set; } = string.Empty;

    /// <summary>Gets or sets the Explorer inspection cache size in hunks, as entered by the user.</summary>
    public string ExplorerCacheHunks { get; set; } = "16";

    /// <summary>Gets or sets a value indicating whether Explorer inspection preloads the image into memory.</summary>
    public bool ExplorerPreloadInMemory { get; set; }

    /// <summary>Gets or sets the Explorer preload memory limit in megabytes, as entered by the user.</summary>
    public string ExplorerPreloadLimitMb { get; set; } = "256";
}

using Avalonia.Controls;
using CHDStudio.Models;
using CHDStudio.Services;

namespace CHDStudio;

/// <summary>
///     Persists the operation options shown on each tab so they are restored on the next launch.
/// </summary>
internal partial class MainWindow
{
    private const string DefaultConversionTimeoutMinutes = "15";

    /// <summary>Options file to write on close, or <see langword="null" /> to keep options in memory.</summary>
    private readonly string? _appOptionsPath;

    /// <summary>Applies saved options to the controls on every tab.</summary>
    /// <param name="options">Options loaded from the options file.</param>
    internal void ApplyAppOptions(AppOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);

        SearchSubfoldersConversionCheckBox.IsChecked = options.ConversionSearchSubfolders;
        DeleteOriginalsCheckBox.IsChecked = options.ConversionDeleteOriginals;
        ProcessSmallerFirstCheckBox.IsChecked = options.ConversionProcessSmallerFirst;
        EnableConversionTimeoutCheckBox.IsChecked = options.ConversionTimeoutEnabled;
        ConversionTimeoutTextBox.Text = string.IsNullOrWhiteSpace(options.ConversionTimeoutMinutes)
            ? DefaultConversionTimeoutMinutes
            : options.ConversionTimeoutMinutes;
        ForceCreateCdCheckBox.IsChecked = options.ConversionForceCd;
        ForceCreateDvdCheckBox.IsChecked = options.ConversionForceDvd;
        PspHunkSizeCheckBox.IsChecked = options.ConversionPspHunkSize;
        CreateDeltaChdCheckBox.IsChecked = options.ConversionCreateDelta;
        ConversionSliceStartTextBox.Text = string.IsNullOrWhiteSpace(options.ConversionSliceStart)
            ? "0"
            : options.ConversionSliceStart;
        ConversionSliceLengthTextBox.Text = options.ConversionSliceLength;
        ConversionCustomHunkSizeTextBox.Text = options.ConversionCustomHunkSize;
        ConversionCustomUnitSizeTextBox.Text = options.ConversionCustomUnitSize;
        SelectCompressionPreset(ConversionCompressionComboBox, options.ConversionCompression);

        SearchSubfoldersVerificationCheckBox.IsChecked = options.VerificationSearchSubfolders;
        MoveSuccessFilesCheckBox.IsChecked = options.VerificationMoveSuccessFiles;
        MoveFailedFilesCheckBox.IsChecked = options.VerificationMoveFailedFiles;
        ExportChecksumsCheckBox.IsChecked = options.VerificationExportChecksums;
        RepairHeaderHashesCheckBox.IsChecked = options.VerificationRepairHeaderHashes;
        AutoDetectVerificationParentCheckBox.IsChecked = options.VerificationAutoDetectParent;

        ApplyExtractionFormat(options.ExtractionFormat);
        SearchSubfoldersExtractionCheckBox.IsChecked = options.ExtractionSearchSubfolders;
        DeleteOriginalChdCheckBox.IsChecked = options.ExtractionDeleteOriginal;
        ExtractRawFramesCheckBox.IsChecked = options.ExtractionRawFrames;
        SelectCueStyle(ExtractCueStyleComboBox, options.ExtractionCueStyle);
        ExtractSliceStartTextBox.Text = string.IsNullOrWhiteSpace(options.ExtractionSliceStart)
            ? "0"
            : options.ExtractionSliceStart;
        ExtractSliceLengthTextBox.Text = options.ExtractionSliceLength;
        AutoDetectExtractionParentCheckBox.IsChecked = options.ExtractionAutoDetectParent;

        SelectCompressionPreset(RecompressCompressionComboBox, options.RecompressCompression);
        RecompressVerifyCheckBox.IsChecked = options.RecompressVerify;
        RecompressDeleteOriginalCheckBox.IsChecked = options.RecompressDeleteOriginal;
        RecompressUpgradeMetadataCheckBox.IsChecked = options.RecompressUpgradeMetadata;
        RecompressHunkSizeTextBox.Text = options.RecompressHunkSize;
        RecompressCreateDeltaCheckBox.IsChecked = options.RecompressCreateDelta;
        RecompressSliceStartTextBox.Text = string.IsNullOrWhiteSpace(options.RecompressSliceStart)
            ? "0"
            : options.RecompressSliceStart;
        RecompressSliceLengthTextBox.Text = options.RecompressSliceLength;
        AutoDetectRecompressParentCheckBox.IsChecked = options.RecompressAutoDetectParent;

        ExplorerCacheHunksTextBox.Text = string.IsNullOrWhiteSpace(options.ExplorerCacheHunks)
            ? ChdInspectionOptions.DefaultCacheHunks.ToString(
                System.Globalization.CultureInfo.InvariantCulture
            )
            : options.ExplorerCacheHunks;
        ExplorerPreloadCheckBox.IsChecked = options.ExplorerPreloadInMemory;
        ExplorerPreloadLimitMbTextBox.Text = string.IsNullOrWhiteSpace(
            options.ExplorerPreloadLimitMb
        )
            ? ChdInspectionOptions.DefaultPreloadLimitMb.ToString(
                System.Globalization.CultureInfo.InvariantCulture
            )
            : options.ExplorerPreloadLimitMb;
    }

    /// <summary>Captures the current option controls into a persistable model.</summary>
    /// <returns>The options currently shown on every tab.</returns>
    internal AppOptions CaptureAppOptions()
    {
        return new AppOptions
        {
            ConversionSearchSubfolders = SearchSubfoldersConversionCheckBox.IsChecked == true,
            ConversionDeleteOriginals = DeleteOriginalsCheckBox.IsChecked == true,
            ConversionProcessSmallerFirst = ProcessSmallerFirstCheckBox.IsChecked == true,
            ConversionTimeoutEnabled = EnableConversionTimeoutCheckBox.IsChecked == true,
            ConversionTimeoutMinutes =
                ConversionTimeoutTextBox.Text ?? DefaultConversionTimeoutMinutes,
            ConversionForceCd = ForceCreateCdCheckBox.IsChecked == true,
            ConversionForceDvd = ForceCreateDvdCheckBox.IsChecked == true,
            ConversionPspHunkSize = PspHunkSizeCheckBox.IsChecked == true,
            ConversionCreateDelta = CreateDeltaChdCheckBox.IsChecked == true,
            ConversionSliceStart = ConversionSliceStartTextBox.Text ?? "0",
            ConversionSliceLength = ConversionSliceLengthTextBox.Text ?? string.Empty,
            ConversionCustomHunkSize = ConversionCustomHunkSizeTextBox.Text ?? string.Empty,
            ConversionCustomUnitSize = ConversionCustomUnitSizeTextBox.Text ?? string.Empty,
            ConversionCompression = GetSelectedCompressionPreset(ConversionCompressionComboBox),
            VerificationSearchSubfolders = SearchSubfoldersVerificationCheckBox.IsChecked == true,
            VerificationMoveSuccessFiles = MoveSuccessFilesCheckBox.IsChecked == true,
            VerificationMoveFailedFiles = MoveFailedFilesCheckBox.IsChecked == true,
            VerificationExportChecksums = ExportChecksumsCheckBox.IsChecked == true,
            VerificationRepairHeaderHashes = RepairHeaderHashesCheckBox.IsChecked == true,
            VerificationAutoDetectParent = AutoDetectVerificationParentCheckBox.IsChecked == true,
            ExtractionFormat = GetSelectedExtractionFormat(),
            ExtractionSearchSubfolders = SearchSubfoldersExtractionCheckBox.IsChecked == true,
            ExtractionDeleteOriginal = DeleteOriginalChdCheckBox.IsChecked == true,
            ExtractionRawFrames = ExtractRawFramesCheckBox.IsChecked == true,
            ExtractionCueStyle = GetSelectedCueStyle(ExtractCueStyleComboBox),
            ExtractionSliceStart = ExtractSliceStartTextBox.Text ?? "0",
            ExtractionSliceLength = ExtractSliceLengthTextBox.Text ?? string.Empty,
            ExtractionAutoDetectParent = AutoDetectExtractionParentCheckBox.IsChecked == true,
            RecompressCompression = GetSelectedCompressionPreset(RecompressCompressionComboBox),
            RecompressVerify = RecompressVerifyCheckBox.IsChecked == true,
            RecompressDeleteOriginal = RecompressDeleteOriginalCheckBox.IsChecked == true,
            RecompressUpgradeMetadata = RecompressUpgradeMetadataCheckBox.IsChecked == true,
            RecompressAutoDetectParent = AutoDetectRecompressParentCheckBox.IsChecked == true,
            RecompressHunkSize = RecompressHunkSizeTextBox.Text ?? string.Empty,
            RecompressCreateDelta = RecompressCreateDeltaCheckBox.IsChecked == true,
            RecompressSliceStart = RecompressSliceStartTextBox.Text ?? "0",
            RecompressSliceLength = RecompressSliceLengthTextBox.Text ?? string.Empty,
            ExplorerCacheHunks = ExplorerCacheHunksTextBox.Text ?? string.Empty,
            ExplorerPreloadInMemory = ExplorerPreloadCheckBox.IsChecked == true,
            ExplorerPreloadLimitMb = ExplorerPreloadLimitMbTextBox.Text ?? string.Empty
        };
    }

    /// <summary>Writes the current options to the saved options file on close.</summary>
    private void SaveAppOptions()
    {
        if (_appOptionsPath is null) return;

        AppOptionsStore.Save(CaptureAppOptions(), _appOptionsPath);
    }

    /// <summary>Selects a compression preset in a combo box, falling back to the first preset.</summary>
    /// <param name="comboBox">Compression combo box to update.</param>
    /// <param name="preset">Preset to select.</param>
    private static void SelectCompressionPreset(ComboBox comboBox, ChdCompressionPreset preset)
    {
        comboBox.SelectedItem =
            ChdCompressionPresetInfo.All.FirstOrDefault(info => info.Preset == preset)
            ?? ChdCompressionPresetInfo.All[0];
    }

    /// <summary>Returns the preset selected in a compression combo box.</summary>
    /// <param name="comboBox">Compression combo box to read.</param>
    /// <returns>The selected preset, or the default preset when nothing is selected.</returns>
    private static ChdCompressionPreset GetSelectedCompressionPreset(ComboBox comboBox)
    {
        return (comboBox.SelectedItem as ChdCompressionPresetInfo)?.Preset
               ?? ChdCompressionPreset.Default;
    }

    /// <summary>Checks the extraction format radio button that matches a saved format.</summary>
    /// <param name="format">Saved extraction format.</param>
    private void ApplyExtractionFormat(ChdExtractionFormat format)
    {
        switch (format)
        {
            case ChdExtractionFormat.Cd:
                ExtractCdRadioButton.IsChecked = true;
                break;
            case ChdExtractionFormat.CdSplit:
                ExtractCdSplitRadioButton.IsChecked = true;
                break;
            case ChdExtractionFormat.Toc:
                ExtractTocRadioButton.IsChecked = true;
                break;
            case ChdExtractionFormat.Dvd:
                ExtractDvdRadioButton.IsChecked = true;
                break;
            case ChdExtractionFormat.Gdi:
                ExtractGdiRadioButton.IsChecked = true;
                break;
            case ChdExtractionFormat.Hd:
                ExtractHdRadioButton.IsChecked = true;
                break;
            case ChdExtractionFormat.Avi:
                ExtractAviRadioButton.IsChecked = true;
                break;
            default:
                ExtractAutoRadioButton.IsChecked = true;
                break;
        }
    }

    /// <summary>Selects a CUE style in a combo box, falling back to the chdman style.</summary>
    /// <param name="comboBox">CUE style combo box to update.</param>
    /// <param name="style">Style to select.</param>
    private static void SelectCueStyle(ComboBox comboBox, ChdCueStyle style)
    {
        comboBox.SelectedItem =
            ChdCueStyleInfo.All.FirstOrDefault(info => info.Style == style)
            ?? ChdCueStyleInfo.All[0];
    }

    /// <summary>Returns the CUE style selected in a combo box.</summary>
    /// <param name="comboBox">Combo box to read.</param>
    /// <returns>The selected style, or <see cref="ChdCueStyle.Chdman" /> when nothing is selected.</returns>
    private static ChdCueStyle GetSelectedCueStyle(ComboBox comboBox)
    {
        return (comboBox.SelectedItem as ChdCueStyleInfo)?.Style ?? ChdCueStyle.Chdman;
    }

    /// <summary>Returns the extraction format selected by the radio buttons.</summary>
    /// <returns>The selected extraction format, or <see cref="ChdExtractionFormat.Auto" />.</returns>
    private ChdExtractionFormat GetSelectedExtractionFormat()
    {
        if (ExtractCdRadioButton.IsChecked == true) return ChdExtractionFormat.Cd;
        if (ExtractCdSplitRadioButton.IsChecked == true) return ChdExtractionFormat.CdSplit;
        if (ExtractTocRadioButton.IsChecked == true) return ChdExtractionFormat.Toc;
        if (ExtractDvdRadioButton.IsChecked == true) return ChdExtractionFormat.Dvd;
        if (ExtractGdiRadioButton.IsChecked == true) return ChdExtractionFormat.Gdi;
        if (ExtractHdRadioButton.IsChecked == true) return ChdExtractionFormat.Hd;
        if (ExtractAviRadioButton.IsChecked == true) return ChdExtractionFormat.Avi;
        return ChdExtractionFormat.Auto;
    }
}

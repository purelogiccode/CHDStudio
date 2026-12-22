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
        AutoDetectExtractionParentCheckBox.IsChecked = options.ExtractionAutoDetectParent;

        SelectCompressionPreset(RecompressCompressionComboBox, options.RecompressCompression);
        RecompressVerifyCheckBox.IsChecked = options.RecompressVerify;
        RecompressDeleteOriginalCheckBox.IsChecked = options.RecompressDeleteOriginal;
        RecompressUpgradeMetadataCheckBox.IsChecked = options.RecompressUpgradeMetadata;
        AutoDetectRecompressParentCheckBox.IsChecked = options.RecompressAutoDetectParent;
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
            ExtractionAutoDetectParent = AutoDetectExtractionParentCheckBox.IsChecked == true,
            RecompressCompression = GetSelectedCompressionPreset(RecompressCompressionComboBox),
            RecompressVerify = RecompressVerifyCheckBox.IsChecked == true,
            RecompressDeleteOriginal = RecompressDeleteOriginalCheckBox.IsChecked == true,
            RecompressUpgradeMetadata = RecompressUpgradeMetadataCheckBox.IsChecked == true,
            RecompressAutoDetectParent = AutoDetectRecompressParentCheckBox.IsChecked == true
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

using Avalonia.Controls;
using CHDStudio.Models;

namespace CHDStudio.Tests;

/// <summary>Headless UI tests for the operation options restored on startup.</summary>
[Collection("Avalonia UI")]
public class AppOptionsUiTests
{
    [Fact]
    public void MainWindow_AppliesSavedOptionsToEveryTab()
    {
        UiTestSession.Run(() =>
        {
            var options = new AppOptions
            {
                ConversionSearchSubfolders = true,
                ConversionDeleteOriginals = true,
                ConversionProcessSmallerFirst = true,
                ConversionTimeoutEnabled = true,
                ConversionTimeoutMinutes = "42",
                ConversionForceDvd = true,
                ConversionPspHunkSize = true,
                ConversionCompression = ChdCompressionPreset.Smallest,
                ConversionCreateDelta = true,
                ConversionSliceStart = "4096",
                ConversionSliceLength = "8192",
                VerificationSearchSubfolders = true,
                VerificationMoveSuccessFiles = true,
                VerificationMoveFailedFiles = true,
                VerificationExportChecksums = true,
                VerificationRepairHeaderHashes = true,
                VerificationAutoDetectParent = false,
                ExtractionFormat = ChdExtractionFormat.Gdi,
                ExtractionSearchSubfolders = true,
                ExtractionDeleteOriginal = true,
                ExtractionRawFrames = true,
                ExtractionCueStyle = ChdCueStyle.RedumpCatalog,
                ExtractionSliceStart = "1024",
                ExtractionSliceLength = "2048",
                ExtractionAutoDetectParent = false,
                RecompressCompression = ChdCompressionPreset.Uncompressed,
                RecompressVerify = false,
                RecompressDeleteOriginal = true,
                RecompressUpgradeMetadata = false,
                RecompressAutoDetectParent = false,
                RecompressHunkSize = "8192",
                RecompressCreateDelta = true,
                RecompressSliceStart = "4096",
                RecompressSliceLength = "16384"
            };

            using var window = new MainWindow(new DonationState(), options, null);

            Assert.True(Find<CheckBox>(window, "SearchSubfoldersConversionCheckBox").IsChecked);
            Assert.True(Find<CheckBox>(window, "DeleteOriginalsCheckBox").IsChecked);
            Assert.True(Find<CheckBox>(window, "ProcessSmallerFirstCheckBox").IsChecked);
            Assert.True(Find<CheckBox>(window, "EnableConversionTimeoutCheckBox").IsChecked);
            Assert.Equal("42", Find<TextBox>(window, "ConversionTimeoutTextBox").Text);
            Assert.True(Find<CheckBox>(window, "ForceCreateDvdCheckBox").IsChecked);
            Assert.False(Find<CheckBox>(window, "ForceCreateCdCheckBox").IsChecked);
            Assert.True(Find<CheckBox>(window, "PspHunkSizeCheckBox").IsChecked);
            Assert.True(Find<CheckBox>(window, "CreateDeltaChdCheckBox").IsChecked);
            Assert.Equal("4096", Find<TextBox>(window, "ConversionSliceStartTextBox").Text);
            Assert.Equal("8192", Find<TextBox>(window, "ConversionSliceLengthTextBox").Text);
            Assert.Equal(
                ChdCompressionPreset.Smallest,
                GetSelectedPreset(window, "ConversionCompressionComboBox")
            );

            Assert.True(Find<CheckBox>(window, "SearchSubfoldersVerificationCheckBox").IsChecked);
            Assert.True(Find<CheckBox>(window, "MoveSuccessFilesCheckBox").IsChecked);
            Assert.True(Find<CheckBox>(window, "MoveFailedFilesCheckBox").IsChecked);
            Assert.True(Find<CheckBox>(window, "ExportChecksumsCheckBox").IsChecked);
            Assert.True(Find<CheckBox>(window, "RepairHeaderHashesCheckBox").IsChecked);
            Assert.False(Find<CheckBox>(window, "AutoDetectVerificationParentCheckBox").IsChecked);

            Assert.True(Find<RadioButton>(window, "ExtractGdiRadioButton").IsChecked);
            Assert.False(Find<RadioButton>(window, "ExtractAutoRadioButton").IsChecked);
            Assert.True(Find<CheckBox>(window, "SearchSubfoldersExtractionCheckBox").IsChecked);
            Assert.True(Find<CheckBox>(window, "DeleteOriginalChdCheckBox").IsChecked);
            Assert.True(Find<CheckBox>(window, "ExtractRawFramesCheckBox").IsChecked);
            Assert.Equal(
                ChdCueStyle.RedumpCatalog,
                GetSelectedCueStyle(window, "ExtractCueStyleComboBox")
            );
            Assert.Equal("1024", Find<TextBox>(window, "ExtractSliceStartTextBox").Text);
            Assert.Equal("2048", Find<TextBox>(window, "ExtractSliceLengthTextBox").Text);
            Assert.False(Find<CheckBox>(window, "AutoDetectExtractionParentCheckBox").IsChecked);

            Assert.Equal(
                ChdCompressionPreset.Uncompressed,
                GetSelectedPreset(window, "RecompressCompressionComboBox")
            );
            Assert.False(Find<CheckBox>(window, "RecompressVerifyCheckBox").IsChecked);
            Assert.True(Find<CheckBox>(window, "RecompressDeleteOriginalCheckBox").IsChecked);
            Assert.False(Find<CheckBox>(window, "RecompressUpgradeMetadataCheckBox").IsChecked);
            Assert.False(Find<CheckBox>(window, "AutoDetectRecompressParentCheckBox").IsChecked);
            Assert.Equal("8192", Find<TextBox>(window, "RecompressHunkSizeTextBox").Text);
            Assert.True(Find<CheckBox>(window, "RecompressCreateDeltaCheckBox").IsChecked);
            Assert.Equal("4096", Find<TextBox>(window, "RecompressSliceStartTextBox").Text);
            Assert.Equal("16384", Find<TextBox>(window, "RecompressSliceLengthTextBox").Text);
        });
    }

    [Fact]
    public void CaptureAppOptions_ReadsTheControlsOnEveryTab()
    {
        UiTestSession.Run(() =>
        {
            using var window = new MainWindow(new DonationState(), new AppOptions(), null);

            Find<CheckBox>(window, "SearchSubfoldersConversionCheckBox").IsChecked = true;
            Find<CheckBox>(window, "DeleteOriginalsCheckBox").IsChecked = true;
            Find<CheckBox>(window, "ProcessSmallerFirstCheckBox").IsChecked = true;
            Find<CheckBox>(window, "EnableConversionTimeoutCheckBox").IsChecked = true;
            Find<TextBox>(window, "ConversionTimeoutTextBox").Text = "30";
            Find<CheckBox>(window, "ForceCreateCdCheckBox").IsChecked = true;
            Find<CheckBox>(window, "CreateDeltaChdCheckBox").IsChecked = true;
            Find<TextBox>(window, "ConversionSliceStartTextBox").Text = "1024";
            Find<TextBox>(window, "ConversionSliceLengthTextBox").Text = "2048";
            Find<ComboBox>(window, "ConversionCompressionComboBox").SelectedItem =
                FindPresetInfo(ChdCompressionPreset.Compatible);

            Find<CheckBox>(window, "SearchSubfoldersVerificationCheckBox").IsChecked = true;
            Find<CheckBox>(window, "MoveSuccessFilesCheckBox").IsChecked = true;
            Find<CheckBox>(window, "MoveFailedFilesCheckBox").IsChecked = true;
            Find<CheckBox>(window, "ExportChecksumsCheckBox").IsChecked = true;
            Find<CheckBox>(window, "RepairHeaderHashesCheckBox").IsChecked = true;
            Find<CheckBox>(window, "AutoDetectVerificationParentCheckBox").IsChecked = false;

            Find<RadioButton>(window, "ExtractDvdRadioButton").IsChecked = true;
            Find<CheckBox>(window, "SearchSubfoldersExtractionCheckBox").IsChecked = true;
            Find<CheckBox>(window, "DeleteOriginalChdCheckBox").IsChecked = true;
            Find<CheckBox>(window, "ExtractRawFramesCheckBox").IsChecked = true;
            Find<ComboBox>(window, "ExtractCueStyleComboBox").SelectedItem =
                FindCueStyleInfo(ChdCueStyle.Redump);
            Find<TextBox>(window, "ExtractSliceStartTextBox").Text = "512";
            Find<TextBox>(window, "ExtractSliceLengthTextBox").Text = "4096";
            Find<CheckBox>(window, "AutoDetectExtractionParentCheckBox").IsChecked = false;

            Find<ComboBox>(window, "RecompressCompressionComboBox").SelectedItem =
                FindPresetInfo(ChdCompressionPreset.Smallest);
            Find<TextBox>(window, "RecompressHunkSizeTextBox").Text = "16384";
            Find<CheckBox>(window, "RecompressCreateDeltaCheckBox").IsChecked = true;
            Find<TextBox>(window, "RecompressSliceStartTextBox").Text = "1024";
            Find<TextBox>(window, "RecompressSliceLengthTextBox").Text = "32768";
            Find<CheckBox>(window, "RecompressVerifyCheckBox").IsChecked = false;
            Find<CheckBox>(window, "RecompressDeleteOriginalCheckBox").IsChecked = true;
            Find<CheckBox>(window, "RecompressUpgradeMetadataCheckBox").IsChecked = false;
            Find<CheckBox>(window, "AutoDetectRecompressParentCheckBox").IsChecked = false;

            var captured = window.CaptureAppOptions();

            Assert.True(captured.ConversionSearchSubfolders);
            Assert.True(captured.ConversionDeleteOriginals);
            Assert.True(captured.ConversionProcessSmallerFirst);
            Assert.True(captured.ConversionTimeoutEnabled);
            Assert.Equal("30", captured.ConversionTimeoutMinutes);
            Assert.True(captured.ConversionForceCd);
            Assert.False(captured.ConversionForceDvd);
            Assert.False(captured.ConversionPspHunkSize);
            Assert.True(captured.ConversionCreateDelta);
            Assert.Equal("1024", captured.ConversionSliceStart);
            Assert.Equal("2048", captured.ConversionSliceLength);
            Assert.Equal(ChdCompressionPreset.Compatible, captured.ConversionCompression);

            Assert.True(captured.VerificationSearchSubfolders);
            Assert.True(captured.VerificationMoveSuccessFiles);
            Assert.True(captured.VerificationMoveFailedFiles);
            Assert.True(captured.VerificationExportChecksums);
            Assert.True(captured.VerificationRepairHeaderHashes);
            Assert.False(captured.VerificationAutoDetectParent);

            Assert.Equal(ChdExtractionFormat.Dvd, captured.ExtractionFormat);
            Assert.True(captured.ExtractionSearchSubfolders);
            Assert.True(captured.ExtractionDeleteOriginal);
            Assert.True(captured.ExtractionRawFrames);
            Assert.Equal(ChdCueStyle.Redump, captured.ExtractionCueStyle);
            Assert.Equal("512", captured.ExtractionSliceStart);
            Assert.Equal("4096", captured.ExtractionSliceLength);
            Assert.False(captured.ExtractionAutoDetectParent);

            Assert.Equal(ChdCompressionPreset.Smallest, captured.RecompressCompression);
            Assert.False(captured.RecompressVerify);
            Assert.True(captured.RecompressDeleteOriginal);
            Assert.False(captured.RecompressUpgradeMetadata);
            Assert.False(captured.RecompressAutoDetectParent);
            Assert.Equal("16384", captured.RecompressHunkSize);
            Assert.True(captured.RecompressCreateDelta);
            Assert.Equal("1024", captured.RecompressSliceStart);
            Assert.Equal("32768", captured.RecompressSliceLength);
        });
    }

    [Fact]
    public void MainWindow_NewExtractionFormatsAndRawFramesRoundTrip()
    {
        UiTestSession.Run(() =>
        {
            var options = new AppOptions
            {
                ExtractionFormat = ChdExtractionFormat.CdSplit,
                ExtractionRawFrames = true
            };
            using var window = new MainWindow(new DonationState(), options, null);

            Assert.True(Find<RadioButton>(window, "ExtractCdSplitRadioButton").IsChecked);
            Assert.True(Find<CheckBox>(window, "ExtractRawFramesCheckBox").IsChecked);
            Assert.False(Find<RadioButton>(window, "ExtractAutoRadioButton").IsChecked);

            Find<RadioButton>(window, "ExtractTocRadioButton").IsChecked = true;
            Find<CheckBox>(window, "ExtractRawFramesCheckBox").IsChecked = false;
            var captured = window.CaptureAppOptions();

            Assert.Equal(ChdExtractionFormat.Toc, captured.ExtractionFormat);
            Assert.False(captured.ExtractionRawFrames);
        });
    }

    private static T Find<T>(MainWindow window, string name)
        where T : Control
    {
        var control = window.FindControl<T>(name);
        Assert.NotNull(control);
        return control;
    }

    private static ChdCueStyle GetSelectedCueStyle(MainWindow window, string name)
    {
        var selected = Find<ComboBox>(window, name).SelectedItem;
        Assert.NotNull(selected);
        return Assert.IsType<ChdCueStyleInfo>(selected).Style;
    }

    private static ChdCueStyleInfo FindCueStyleInfo(ChdCueStyle style)
    {
        return Assert.Single(ChdCueStyleInfo.All, info => info.Style == style);
    }

    private static ChdCompressionPreset GetSelectedPreset(MainWindow window, string name)
    {
        var selected = Find<ComboBox>(window, name).SelectedItem;
        Assert.NotNull(selected);
        return Assert.IsType<ChdCompressionPresetInfo>(selected).Preset;
    }

    private static ChdCompressionPresetInfo FindPresetInfo(ChdCompressionPreset preset)
    {
        return Assert.Single(
            ChdCompressionPresetInfo.All,
            info => info.Preset == preset
        );
    }
}

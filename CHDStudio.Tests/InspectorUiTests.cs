using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Threading;
using CHDSharp.Models;
using CHDStudio.Dialogs;
using CHDStudio.Models;
using CHDStudio.Services;

namespace CHDStudio.Tests;

/// <summary>
///     Headless UI tests for the Explorer inspection controls, sector inspector, hunk viewer and
///     CUE style tools dialog.
/// </summary>
[Collection("Avalonia UI")]
public class InspectorUiTests : IDisposable
{
    private readonly string _tempDir;

    public InspectorUiTests()
    {
        _tempDir = Path.Join(Path.GetTempPath(), $"InspectorUiTests_{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempDir);
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_tempDir))
                Directory.Delete(_tempDir, true);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            /* ignore */
        }

        GC.SuppressFinalize(this);
    }

    private string PathFor(string name)
    {
        return Path.Join(_tempDir, name);
    }

    private static T Find<T>(Control root, string name)
        where T : Control
    {
        var control = root.FindControl<T>(name);
        Assert.NotNull(control);
        return control;
    }

    private static void Click(Control root, string buttonName)
    {
        Find<Button>(root, buttonName).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    }

    private static async Task WaitForAsync(Func<bool> condition, string failureMessage)
    {
        for (var attempt = 0; attempt < 100 && !condition(); attempt++)
        {
            Dispatcher.UIThread.RunJobs();
            await Task.Delay(20);
        }

        Assert.True(condition(), failureMessage);
    }

    private string CreateCdChd()
    {
        var data = new byte[2352 * 4];
        for (var i = 0; i < data.Length; i++)
            data[i] = (byte)((i * 5) % 251);
        File.WriteAllBytes(PathFor("disc.bin"), data);
        var cuePath = PathFor("disc.cue");
        File.WriteAllText(
            cuePath,
            "FILE \"disc.bin\" BINARY\n  TRACK 01 MODE1/2352\n    INDEX 01 00:00:00\n"
        );
        var chdPath = PathFor("disc.chd");
        ChdSharpEncoderService.Encode(
            "createcd",
            cuePath,
            chdPath,
            false,
            2,
            CancellationToken.None
        );
        return chdPath;
    }

    private string CreateRawChd()
    {
        var data = new byte[4096 * 4];
        for (var i = 0; i < data.Length; i++)
            data[i] = (byte)((i * 11) % 251);
        var inputPath = PathFor("raw.bin");
        File.WriteAllBytes(inputPath, data);
        var chdPath = PathFor("raw.chd");
        ChdSharpEncoderService.Encode(
            "createraw",
            inputPath,
            chdPath,
            false,
            2,
            CancellationToken.None
        );
        return chdPath;
    }

    [Fact]
    public void MainWindow_ExplorerInspectionControlsStartDisabledAndCacheControlsExist()
    {
        UiTestSession.Run(() =>
        {
            using var window = new MainWindow(new DonationState());

            foreach (
                var name in new[]
                {
                    "ExplorerSectorInspectorButton",
                    "ExplorerHunkViewerButton",
                    "ExplorerCopyTocButton",
                    "ExplorerExportTocButton",
                    "ExplorerApplyCacheButton",
                }
            )
            {
                var button = Find<Button>(window, name);
                Assert.False(button.IsEnabled, $"{name} should start disabled.");
            }

            Assert.Equal("16", Find<TextBox>(window, "ExplorerCacheHunksTextBox").Text);
            Assert.Equal("256", Find<TextBox>(window, "ExplorerPreloadLimitMbTextBox").Text);
            Assert.NotNull(Find<CheckBox>(window, "ExplorerPreloadCheckBox"));
            Assert.NotNull(Find<Expander>(window, "ExplorerCacheExpander"));
            Assert.NotNull(Find<Button>(window, "ExtractCueToolsButton"));
        });
    }

    [Fact]
    public void SectorInspectorWindow_ReadsNavigatesTogglesRawFrameAndSaves()
    {
        var chdPath = CreateCdChd();
        var source = File.ReadAllBytes(PathFor("disc.bin"));
        var sectorSavePath = PathFor("saved-sector.bin");
        var frameSavePath = PathFor("saved-frame.bin");

        UiTestSession.RunAsync(async () =>
        {
            using var inspection = ChdInspectionService.TryOpen(chdPath, null, null, out var error);
            Assert.NotNull(inspection);
            Assert.Null(error);
            var dialog = new SectorInspectorWindow(inspection);
            try
            {
                dialog.Show();

                Assert.Equal("0", Find<TextBox>(dialog, "LbaTextBox").Text);
                Assert.Equal("00:02:00", Find<TextBox>(dialog, "MsfTextBox").Text);
                Assert.Contains(
                    "Track 01",
                    Find<TextBlock>(dialog, "TrackTextBlock").Text,
                    StringComparison.Ordinal
                );
                Assert.Contains(
                    "00000000:",
                    Find<TextBox>(dialog, "HexTextBox").Text,
                    StringComparison.Ordinal
                );

                Find<TextBox>(dialog, "LbaTextBox").Text = "1";
                Click(dialog, "GoLbaButton");
                Assert.Equal(1, dialog.CurrentLba);
                Assert.Equal("00:02:01", Find<TextBox>(dialog, "MsfTextBox").Text);

                Find<TextBox>(dialog, "MsfTextBox").Text = "00:02:02";
                Click(dialog, "GoMsfButton");
                Assert.Equal(2, dialog.CurrentLba);

                Find<CheckBox>(dialog, "RawFrameCheckBox").IsChecked = true;
                Assert.Contains(
                    "raw 2448-byte frame",
                    Find<TextBlock>(dialog, "StatusTextBlock").Text,
                    StringComparison.Ordinal
                );
                Assert.Contains(
                    "00000980:",
                    Find<TextBox>(dialog, "HexTextBox").Text,
                    StringComparison.Ordinal
                );

                dialog.PickSavePathAsync = () => Task.FromResult<string?>(sectorSavePath);
                Click(dialog, "SaveSectorButton");
                await WaitForAsync(
                    () => File.Exists(sectorSavePath),
                    "Save Sector did not write the file."
                );
                Assert.Equal(2352, new FileInfo(sectorSavePath).Length);
                Assert.Equal(
                    source.AsSpan(2 * 2352, 2352).ToArray(),
                    File.ReadAllBytes(sectorSavePath)
                );

                dialog.PickSavePathAsync = () => Task.FromResult<string?>(frameSavePath);
                Click(dialog, "SaveFrameButton");
                await WaitForAsync(
                    () => File.Exists(frameSavePath),
                    "Save Frame did not write the file."
                );
                Assert.Equal(2448, new FileInfo(frameSavePath).Length);

                Find<TextBox>(dialog, "LbaTextBox").Text = "9999";
                Click(dialog, "GoLbaButton");
                Assert.Contains(
                    "outside the image",
                    Find<TextBlock>(dialog, "StatusTextBlock").Text,
                    StringComparison.Ordinal
                );
            }
            finally
            {
                dialog.Close();
            }
        });
    }

    [Fact]
    public void HunkInspectorWindow_ShowsHunkDetailsAndSavesRawBytes()
    {
        var chdPath = CreateRawChd();
        var savePath = PathFor("hunk0.bin");

        UiTestSession.RunAsync(async () =>
        {
            using var inspection = ChdInspectionService.TryOpen(chdPath, null, null, out var error);
            Assert.NotNull(inspection);
            Assert.Null(error);
            var dialog = new HunkInspectorWindow(inspection);
            try
            {
                dialog.Show();

                Assert.Equal("Hunk 0 of 3", Find<TextBlock>(dialog, "HunkIndexTextBlock").Text);
                Assert.Contains(
                    "Map type:",
                    Find<TextBlock>(dialog, "MapTypeTextBlock").Text,
                    StringComparison.Ordinal
                );
                Assert.Contains(
                    "Codec:",
                    Find<TextBlock>(dialog, "CodecTextBlock").Text,
                    StringComparison.Ordinal
                );
                Assert.Contains(
                    "4,096",
                    Find<TextBlock>(dialog, "RawLengthTextBlock").Text,
                    StringComparison.Ordinal
                );
                Assert.False(
                    string.IsNullOrWhiteSpace(Find<TextBox>(dialog, "RawHunkHexTextBox").Text)
                );

                dialog.PickSavePathAsync = () => Task.FromResult<string?>(savePath);
                Click(dialog, "SaveRawHunkButton");
                await WaitForAsync(
                    () => File.Exists(savePath),
                    "Save Raw Hunk did not write the file."
                );
                var details = inspection.GetHunkDetails(0);
                Assert.Equal(details.CompressedLength, (uint)new FileInfo(savePath).Length);

                Click(dialog, "NextButton");
                Assert.Equal(1u, dialog.CurrentHunk);
                Find<TextBox>(dialog, "HunkIndexTextBox").Text = "999";
                Click(dialog, "GoButton");
                Assert.Contains(
                    "outside the image",
                    Find<TextBlock>(dialog, "StatusTextBlock").Text,
                    StringComparison.Ordinal
                );
            }
            finally
            {
                dialog.Close();
            }
        });
    }

    [Fact]
    public void CueStyleWindow_DetectsStyleAndConvertsToCatalogStyle()
    {
        var cuePath = PathFor("disc.cue");
        const string cueText =
            "FILE \"disc.bin\" BINARY\r\n  TRACK 01 MODE1/2352\r\n    INDEX 01 00:00:00\r\n";
        File.WriteAllText(cuePath, cueText);
        var outputPath = PathFor("converted.cue");
        var chdmanHash = CueStyleService.ComputeHash(cueText, CueStyle.Chdman);

        UiTestSession.RunAsync(async () =>
        {
            var dialog = new CueStyleWindow();
            try
            {
                dialog.Show();
                dialog.PickCueFileAsync = () => Task.FromResult<string?>(cuePath);
                Click(dialog, "BrowseCueButton");
                await WaitForAsync(
                    () =>
                        string.Equals(
                            Find<TextBox>(dialog, "CuePathTextBox").Text,
                            cuePath,
                            StringComparison.Ordinal
                        ),
                    "Browse did not select the CUE file."
                );
                Find<TextBox>(dialog, "ExpectedHashTextBox").Text = chdmanHash;
                Click(dialog, "DetectButton");
                Assert.Contains(
                    "Matched chdman style",
                    Find<TextBlock>(dialog, "DetectionTextBlock").Text,
                    StringComparison.Ordinal
                );
                Assert.Contains(
                    "FILE \"disc (Track 1).bin\" BINARY",
                    Find<TextBox>(dialog, "CuePreviewTextBox").Text,
                    StringComparison.Ordinal
                );

                Find<ComboBox>(dialog, "TargetStyleComboBox").SelectedItem =
                    ChdCueStyleInfo.All.First(info => info.Style == ChdCueStyle.RedumpCatalog);
                dialog.PickSavePathAsync = () => Task.FromResult<string?>(outputPath);
                Click(dialog, "ConvertButton");
                await WaitForAsync(
                    () =>
                        File.Exists(outputPath)
                        && Find<TextBlock>(dialog, "StatusTextBlock")
                            .Text!.Contains("Saved converted CUE", StringComparison.Ordinal),
                    "Convert did not write the converted CUE."
                );
                Assert.StartsWith(
                    "CATALOG 0000000000000",
                    File.ReadAllText(outputPath),
                    StringComparison.Ordinal
                );
            }
            finally
            {
                dialog.Close();
            }
        });
    }
}

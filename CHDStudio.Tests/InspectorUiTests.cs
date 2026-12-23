using System.Buffers.Binary;
using System.Text;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Threading;
using CHDSharp.Models;
using CHDStudio.Dialogs;
using CHDStudio.Models;
using CHDStudio.Services;
using VideoGameFileSystemParser.Models;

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

    private string CreateIsoChd()
    {
        const int sectorSize = 2048;
        var image = new byte[sectorSize * 20];
        var pvd = image.AsSpan(16 * sectorSize);
        pvd[0] = 1;
        "CD001"u8.CopyTo(pvd[1..]);
        pvd[6] = 1;
        FillAscii(pvd[8..40], "CHDSTUDIO");
        FillAscii(pvd[40..72], "TESTDISC");
        BinaryPrimitives.WriteUInt32LittleEndian(pvd[80..], 20);
        BinaryPrimitives.WriteUInt32BigEndian(pvd[84..], 20);
        BinaryPrimitives.WriteUInt16LittleEndian(pvd[120..], 1);
        BinaryPrimitives.WriteUInt16BigEndian(pvd[122..], 1);
        BinaryPrimitives.WriteUInt16LittleEndian(pvd[124..], 1);
        BinaryPrimitives.WriteUInt16BigEndian(pvd[126..], 1);
        BinaryPrimitives.WriteUInt16LittleEndian(pvd[128..], sectorSize);
        BinaryPrimitives.WriteUInt16BigEndian(pvd[130..], sectorSize);
        WriteDirectoryRecord(pvd[156..], 18, 2048, isDirectory: true, [0]);
        pvd[879] = 1;

        var terminator = image.AsSpan(17 * sectorSize);
        terminator[0] = 255;
        "CD001"u8.CopyTo(terminator[1..]);
        terminator[6] = 1;

        var root = image.AsSpan(18 * sectorSize);
        var offset = 0;
        offset += WriteDirectoryRecord(root[offset..], 18, 2048, isDirectory: true, [0]);
        offset += WriteDirectoryRecord(root[offset..], 18, 2048, isDirectory: true, [1]);
        WriteDirectoryRecord(
            root[offset..],
            19,
            5,
            isDirectory: false,
            "HELLO.TXT;1"u8.ToArray()
        );
        "HELLO"u8.CopyTo(image.AsSpan(19 * sectorSize));

        var isoPath = PathFor("explorer-test.bin");
        File.WriteAllBytes(isoPath, image);
        var cuePath = PathFor("explorer-test.cue");
        File.WriteAllText(
            cuePath,
            "FILE \"explorer-test.bin\" BINARY\n"
                + "  TRACK 01 MODE1/2048\n"
                + "    INDEX 01 00:00:00\n"
        );
        var chdPath = PathFor("explorer-test.chd");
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

    private static void FillAscii(Span<byte> destination, string value)
    {
        destination.Fill((byte)' ');
        Encoding.ASCII.GetBytes(value, destination);
    }

    private static int WriteDirectoryRecord(
        Span<byte> destination,
        uint lba,
        uint length,
        bool isDirectory,
        byte[] identifier
    )
    {
        var recordLength = 33 + identifier.Length;
        if (recordLength % 2 != 0)
            recordLength++;
        destination[..recordLength].Clear();
        destination[0] = (byte)recordLength;
        BinaryPrimitives.WriteUInt32LittleEndian(destination[2..], lba);
        BinaryPrimitives.WriteUInt32BigEndian(destination[6..], lba);
        BinaryPrimitives.WriteUInt32LittleEndian(destination[10..], length);
        BinaryPrimitives.WriteUInt32BigEndian(destination[14..], length);
        destination[25] = isDirectory ? (byte)2 : (byte)0;
        BinaryPrimitives.WriteUInt16LittleEndian(destination[28..], 1);
        BinaryPrimitives.WriteUInt16BigEndian(destination[30..], 1);
        destination[32] = (byte)identifier.Length;
        identifier.CopyTo(destination[33..]);
        return recordLength;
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
    public void MainWindow_InvalidExplorerCacheOptionsKeepTheOpenImage()
    {
        var chdPath = CreateIsoChd();

        UiTestSession.RunAsync(async () =>
        {
            using var window = new MainWindow(new DonationState());
            var pathBox = Find<TextBox>(window, "ExplorerChdPathTextBox");
            pathBox.Text = chdPath;
            var parserBox = Find<ComboBox>(window, "ExplorerParserComboBox");
            var parserItems = parserBox.ItemsSource!.Cast<ConsoleTypeInfo>().ToList();
            parserBox.SelectedItem = parserItems.First(entry =>
                entry.Type == ConsoleType.GenericIso9660
            );
            var grid = Find<DataGrid>(window, "ExplorerEntriesDataGrid");
            await WaitForAsync(
                () =>
                    (Find<TextBox>(window, "ExplorerInfoTextBox").Text ?? string.Empty).Contains(
                        "File:",
                        StringComparison.Ordinal
                    )
                    && grid.ItemsSource is IEnumerable<ChdExplorerItem> items
                    && items.Any(static item =>
                        string.Equals(item.Name, "HELLO.TXT", StringComparison.OrdinalIgnoreCase)
                    ),
                "Explorer did not open the CHD image."
            );

            var info = Find<TextBox>(window, "ExplorerInfoTextBox").Text;
            var entries = grid.ItemsSource;
            Assert.NotNull(entries);
            Assert.Contains(
                entries.Cast<ChdExplorerItem>().Select(static item => item.Name),
                static name => string.Equals(name, "HELLO.TXT", StringComparison.OrdinalIgnoreCase)
            );

            Find<TextBox>(window, "ExplorerCacheHunksTextBox").Text = "0";
            parserBox.SelectedItem = parserItems.First(entry =>
                entry.Type == ConsoleType.PlayStation
            );
            await WaitForAsync(
                () =>
                    (Find<TextBlock>(window, "ExplorerStatusTextBlock").Text ?? string.Empty)
                        .Contains("Cache size must be", StringComparison.Ordinal),
                "Invalid cache settings were not reported."
            );

            Assert.Equal(info, Find<TextBox>(window, "ExplorerInfoTextBox").Text);
            Assert.Same(entries, grid.ItemsSource);
            Assert.True(Find<Button>(window, "ExplorerHunkViewerButton").IsEnabled);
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
    public void CueStyleWindow_ConvertingToChdmanKeepsExistingBinReference()
    {
        var cuePath = PathFor("chdman-convert.cue");
        const string cueText =
            "FILE \"chdman-convert.bin\" BINARY\r\n  TRACK 01 MODE1/2352\r\n    INDEX 01 00:00:00\r\n";
        File.WriteAllText(cuePath, cueText);
        File.WriteAllBytes(PathFor("chdman-convert.bin"), [1, 2, 3, 4]);
        var outputPath = PathFor("converted-chdman.cue");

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

                Find<ComboBox>(dialog, "TargetStyleComboBox").SelectedItem =
                    ChdCueStyleInfo.All.First(info => info.Style == ChdCueStyle.Chdman);
                dialog.PickSavePathAsync = () => Task.FromResult<string?>(outputPath);
                Click(dialog, "ConvertButton");
                await WaitForAsync(
                    () =>
                        File.Exists(outputPath)
                        && Find<TextBlock>(dialog, "StatusTextBlock")
                            .Text!.Contains("Saved converted CUE", StringComparison.Ordinal),
                    "Convert did not write the converted CUE."
                );

                var converted = File.ReadAllText(outputPath);
                Assert.Contains(
                    "FILE \"chdman-convert.bin\" BINARY",
                    converted,
                    StringComparison.Ordinal
                );
                Assert.DoesNotContain("(Track 1)", converted, StringComparison.Ordinal);
                Assert.Contains(
                    "kept FILE reference 'chdman-convert.bin'",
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

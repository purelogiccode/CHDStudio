using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Threading;
using CHDSharp;
using CHDStudio.Dialogs;
using CHDStudio.Models;
using CHDStudio.Services;

namespace CHDStudio.Tests;

/// <summary>
///     Headless UI tests for the Explorer metadata button and the metadata editor dialog.
/// </summary>
[Collection("Avalonia UI")]
public class MetadataEditorUiTests : IDisposable
{
    private readonly string _tempDir;

    public MetadataEditorUiTests()
    {
        _tempDir = Path.Join(
            Path.GetTempPath(),
            $"MetadataEditorUiTests_{Guid.NewGuid():N}"
        );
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

    private string CreateRawChd()
    {
        var input = PathFor("source.bin");
        var data = new byte[8192];
        for (var i = 0; i < data.Length; i++)
            data[i] = (byte)(i % 251);
        File.WriteAllBytes(input, data);
        var chdPath = PathFor("game.chd");
        ChdSharpEncoderService.Encode(
            "createraw",
            input,
            chdPath,
            false,
            2,
            CancellationToken.None
        );
        return chdPath;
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

    [Fact]
    public void MainWindow_ExplorerHasMetadataButtonThatStartsDisabled()
    {
        UiTestSession.Run(() =>
        {
            using var window = new MainWindow(new DonationState());
            var button = window.FindControl<Button>("ExplorerMetadataButton");

            Assert.NotNull(button);
            Assert.False(button.IsEnabled);
            Assert.Contains(
                "metadata",
                ToolTip.GetTip(button) as string,
                StringComparison.OrdinalIgnoreCase
            );
        });
    }

    [Fact]
    public void MetadataEditorWindow_ShowsEntriesAndSwitchesBetweenEditAndNewModes()
    {
        var chdPath = CreateRawChd();
        ChdMetadataService.SetEntry(chdPath, "GAME", "gauntlet\0"u8.ToArray(), 0, true);
        ChdMetadataService.SetEntry(chdPath, "BIN ", [0, 1, 2, 255], 0, true);
        var snapshot = ChdMetadataService.Load(chdPath);

        UiTestSession.Run(() =>
        {
            var dialog = new MetadataEditorWindow(chdPath, snapshot);
            try
            {
                dialog.Show();

                var grid = Find<DataGrid>(dialog, "MetadataGrid");
                var tagBox = Find<TextBox>(dialog, "TagTextBox");
                var valueBox = Find<TextBox>(dialog, "ValueTextBox");
                var apply = Find<Button>(dialog, "ApplyEntryButton");

                Assert.Equal(2, dialog.Entries.Count);
                Assert.Equal("GAME", tagBox.Text);
                Assert.Equal("gauntlet", valueBox.Text);
                Assert.False(tagBox.IsEnabled);
                Assert.Equal("_Replace Entry", apply.Content as string);
                Assert.True(Find<Button>(dialog, "DeleteEntryButton").IsEnabled);
                Assert.True(Find<Button>(dialog, "ExportEntryButton").IsEnabled);

                grid.SelectedItem = dialog.Entries[1];

                Assert.True(Find<RadioButton>(dialog, "FileValueRadioButton").IsChecked);
                Assert.False(valueBox.IsEnabled);
                Assert.Contains(
                    "Current binary payload: 4 bytes",
                    Find<TextBlock>(dialog, "FileValueHintText").Text,
                    StringComparison.Ordinal
                );
                Assert.Equal("BIN ", tagBox.Text);

                Click(dialog, "NewEntryButton");

                Assert.True(tagBox.IsEnabled);
                Assert.Equal(string.Empty, tagBox.Text);
                Assert.True(Find<RadioButton>(dialog, "TextValueRadioButton").IsChecked);
                Assert.True(valueBox.IsEnabled);
                Assert.Equal("_Add Entry", apply.Content as string);
                Assert.False(Find<Button>(dialog, "DeleteEntryButton").IsEnabled);
                Assert.False(Find<Button>(dialog, "ExportEntryButton").IsEnabled);
            }
            finally
            {
                dialog.Close();
            }
        });
    }

    [Fact]
    public void MetadataEditorWindow_ReadOnlySnapshotDisablesEditing()
    {
        var snapshot = new ChdMetadataSnapshot(
            2,
            false,
            [
                new ChdMetadataEntryItem
                {
                    Tag = "GDDD",
                    Index = 0,
                    Data = "CYLS:1,HEADS:1,SECS:1,BPS:512\0"u8.ToArray(),
                    IsText = true,
                    Checksummed = false,
                    Preview = "CYLS:1,HEADS:1,SECS:1,BPS:512"
                }
            ]
        );

        UiTestSession.Run(() =>
        {
            var dialog = new MetadataEditorWindow(PathFor("legacy.chd"), snapshot);
            try
            {
                dialog.Show();

                Assert.True(Find<TextBlock>(dialog, "ReadOnlyNoticeText").IsVisible);
                Assert.False(Find<Button>(dialog, "NewEntryButton").IsEnabled);
                Assert.False(Find<Button>(dialog, "ApplyEntryButton").IsEnabled);
                Assert.False(Find<Button>(dialog, "DeleteEntryButton").IsEnabled);
                Assert.False(Find<Button>(dialog, "ExportEntryButton").IsEnabled);
                Assert.False(Find<TextBox>(dialog, "TagTextBox").IsEnabled);
                Assert.False(Find<TextBox>(dialog, "ValueTextBox").IsEnabled);
                Assert.Equal("GDDD", Find<TextBox>(dialog, "TagTextBox").Text);
            }
            finally
            {
                dialog.Close();
            }
        });
    }

    [Fact]
    public void MetadataEditorWindow_AddsTextEntryThroughApplyButton()
    {
        var chdPath = CreateRawChd();
        var snapshot = ChdMetadataService.Load(chdPath);

        UiTestSession.RunAsync(async () =>
        {
            var dialog = new MetadataEditorWindow(chdPath, snapshot);
            try
            {
                dialog.Show();

                Find<TextBox>(dialog, "TagTextBox").Text = "GAME";
                Find<TextBox>(dialog, "ValueTextBox").Text = "gauntlet";
                Click(dialog, "ApplyEntryButton");

                for (
                    var attempt = 0;
                    attempt < 100 && (dialog.ChangeCount == 0 || dialog.Entries.Count == 0);
                    attempt++
                )
                    await Task.Delay(50);

                Assert.Equal(1, dialog.ChangeCount);
                Assert.True(dialog.Changed);
                var entry = Assert.Single(dialog.Entries);
                Assert.Equal("GAME", entry.Tag);
                Assert.Equal("gauntlet", entry.Preview);
                Assert.True(entry.Checksummed);
                Assert.Contains(
                    "Saved GAME",
                    Find<TextBlock>(dialog, "MetadataStatusText").Text,
                    StringComparison.Ordinal
                );
                Assert.False(Find<TextBox>(dialog, "TagTextBox").IsEnabled);
                Assert.Equal(
                    "_Replace Entry",
                    Find<Button>(dialog, "ApplyEntryButton").Content as string
                );
            }
            finally
            {
                dialog.Close();
            }
        });

        using var stream = File.OpenRead(chdPath);
        var verification = Chd.CheckFile(stream, Path.GetFileName(chdPath), true);
        Assert.True(
            verification.IsSuccess,
            $"CHD verification failed: {verification.Error.GetMessage()}"
        );
        var added = Assert.Single(ChdMetadataService.Load(chdPath).Entries);
        Assert.Equal("gauntlet", added.GetEditableText());
        Assert.Equal("gauntlet\0"u8.ToArray(), added.Data);
    }

    [Fact]
    public void MetadataEditorWindow_DeleteRequiresConfirmationAndDeletesOnYes()
    {
        var chdPath = CreateRawChd();
        ChdMetadataService.SetEntry(chdPath, "GAME", "gauntlet\0"u8.ToArray(), 0, true);
        var snapshot = ChdMetadataService.Load(chdPath);

        UiTestSession.RunAsync(async () =>
        {
            var dialog = new MetadataEditorWindow(chdPath, snapshot);
            try
            {
                dialog.Show();
                var prompts = new List<string>();
                dialog.ConfirmDeleteAsync = message =>
                {
                    prompts.Add(message);
                    return Task.FromResult(MessageBoxResult.No);
                };

                Click(dialog, "DeleteEntryButton");
                for (var attempt = 0; attempt < 100 && prompts.Count == 0; attempt++)
                {
                    Dispatcher.UIThread.RunJobs();
                    await Task.Delay(20);
                }

                Assert.Single(prompts);
                Assert.Contains("GAME", prompts[0], StringComparison.Ordinal);
                Assert.Contains("index 0", prompts[0], StringComparison.Ordinal);
                for (var attempt = 0; attempt < 100 && prompts.Count < 2; attempt++)
                {
                    Dispatcher.UIThread.RunJobs();
                    await Task.Delay(20);
                }

                Assert.Equal(0, dialog.ChangeCount);
                Assert.Single(dialog.Entries);

                dialog.ConfirmDeleteAsync = message =>
                {
                    prompts.Add(message);
                    return Task.FromResult(MessageBoxResult.Yes);
                };
                Click(dialog, "DeleteEntryButton");
                for (var attempt = 0; attempt < 100 && dialog.ChangeCount == 0; attempt++)
                {
                    Dispatcher.UIThread.RunJobs();
                    await Task.Delay(20);
                }

                Assert.Equal(1, dialog.ChangeCount);
                Assert.True(dialog.Changed);
                Assert.Empty(dialog.Entries);
                Assert.Contains(
                    "Deleted GAME",
                    Find<TextBlock>(dialog, "MetadataStatusText").Text,
                    StringComparison.Ordinal
                );
            }
            finally
            {
                dialog.Close();
            }
        });

        Assert.Empty(ChdMetadataService.Load(chdPath).Entries);
        using var stream = File.OpenRead(chdPath);
        var verification = Chd.CheckFile(stream, Path.GetFileName(chdPath), true);
        Assert.True(
            verification.IsSuccess,
            $"CHD verification failed: {verification.Error.GetMessage()}"
        );
    }

    [Fact]
    public void MetadataEditorWindow_AddsBinaryFromFileAndExportsPayload()
    {
        var chdPath = CreateRawChd();
        var snapshot = ChdMetadataService.Load(chdPath);
        var sourcePath = PathFor("value.bin");
        var exportPath = PathFor("exported.bin");
        var payload = new byte[] { 0, 1, 2, 255 };
        File.WriteAllBytes(sourcePath, payload);

        UiTestSession.RunAsync(async () =>
        {
            var dialog = new MetadataEditorWindow(chdPath, snapshot);
            try
            {
                dialog.Show();
                var pickerCalled = false;
                dialog.PickValueFileAsync = () =>
                {
                    pickerCalled = true;
                    return Task.FromResult<string?>(sourcePath);
                };
                dialog.PickExportPathAsync = () => Task.FromResult<string?>(exportPath);

                Click(dialog, "NewEntryButton");
                Find<TextBox>(dialog, "TagTextBox").Text = "BIN ";
                Find<RadioButton>(dialog, "FileValueRadioButton").IsChecked = true;
                Assert.True(
                    Find<Button>(dialog, "BrowseValueFileButton").IsEnabled,
                    "Browse button should be enabled in binary mode."
                );
                Click(dialog, "BrowseValueFileButton");
                Assert.True(pickerCalled, "Binary file picker hook should run.");
                for (
                    var attempt = 0;
                    attempt < 100
                    && !Find<TextBlock>(dialog, "MetadataStatusText")
                        .Text!.Contains("Selected value.bin", StringComparison.Ordinal);
                    attempt++
                )
                {
                    Dispatcher.UIThread.RunJobs();
                    await Task.Delay(20);
                }

                Assert.Contains(
                    "value.bin (4 bytes) will be stored.",
                    Find<TextBlock>(dialog, "FileValueHintText").Text,
                    StringComparison.Ordinal
                );
                Assert.Contains(
                    "Selected value.bin (4 bytes).",
                    Find<TextBlock>(dialog, "MetadataStatusText").Text,
                    StringComparison.Ordinal
                );

                Click(dialog, "ApplyEntryButton");
                for (
                    var attempt = 0;
                    attempt < 100 && (dialog.ChangeCount == 0 || dialog.Entries.Count == 0);
                    attempt++
                )
                {
                    Dispatcher.UIThread.RunJobs();
                    await Task.Delay(20);
                }

                Assert.Equal(1, dialog.ChangeCount);
                var entry = Assert.Single(dialog.Entries);
                Assert.Equal("BIN ", entry.Tag);
                Assert.False(entry.IsText);
                Assert.Contains(
                    "Current binary payload: 4 bytes",
                    Find<TextBlock>(dialog, "FileValueHintText").Text,
                    StringComparison.Ordinal
                );

                Click(dialog, "ExportEntryButton");
                for (var attempt = 0; attempt < 100 && !File.Exists(exportPath); attempt++)
                {
                    Dispatcher.UIThread.RunJobs();
                    await Task.Delay(20);
                }

                Assert.True(File.Exists(exportPath));
                Assert.Equal(payload, File.ReadAllBytes(exportPath));
                Assert.Contains(
                    "Exported BIN ",
                    Find<TextBlock>(dialog, "MetadataStatusText").Text,
                    StringComparison.Ordinal
                );
            }
            finally
            {
                dialog.Close();
            }
        });

        var stored = Assert.Single(ChdMetadataService.Load(chdPath).Entries);
        Assert.Equal(payload, stored.Data);
    }
}

using Avalonia.Controls;
using Avalonia.Interactivity;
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
        _tempDir = Path.Combine(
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
        catch
        {
            /* ignore */
        }

        GC.SuppressFinalize(this);
    }

    private string PathFor(string name)
    {
        return Path.Combine(_tempDir, name);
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
}

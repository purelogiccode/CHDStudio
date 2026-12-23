using Avalonia.Controls;
using Avalonia.Interactivity;
using CHDStudio.Dialogs;
using CHDStudio.Models;

namespace CHDStudio.Tests;

/// <summary>Headless UI tests for the blank hard-disk CHD dialog and Convert-tab action.</summary>
[Collection("Avalonia UI")]
public class BlankHdUiTests : IDisposable
{
    private readonly string _tempDir;

    public BlankHdUiTests()
    {
        _tempDir = Path.Join(
            Path.GetTempPath(),
            $"BlankHdUiTests_{Guid.NewGuid():N}"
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
    public void MainWindow_ConvertTabHasBlankHdButton()
    {
        UiTestSession.Run(() =>
        {
            using var window = new MainWindow(new DonationState());
            var button = window.FindControl<Button>("CreateBlankHdButton");

            Assert.NotNull(button);
            Assert.True(button.IsEnabled);
            Assert.Contains(
                "blank",
                ToolTip.GetTip(button) as string,
                StringComparison.OrdinalIgnoreCase
            );
        });
    }

    [Fact]
    public void BlankHdWindow_DefaultSizeModeBuildsSizeRequest()
    {
        UiTestSession.Run(() =>
        {
            var dialog = new BlankHdWindow();
            try
            {
                dialog.Show();

                Assert.True(Find<RadioButton>(dialog, "SizeModeRadioButton").IsChecked);
                Assert.True(Find<StackPanel>(dialog, "SizePanel").IsVisible);
                Assert.False(Find<StackPanel>(dialog, "ChsPanel").IsVisible);
                Assert.False(Find<StackPanel>(dialog, "TemplatePanel").IsVisible);
                Assert.Equal("100M", Find<TextBox>(dialog, "SizeTextBox").Text);
                Assert.Equal("512", Find<TextBox>(dialog, "SectorSizeTextBox").Text);
                Assert.Equal("4096", Find<TextBox>(dialog, "HunkSizeTextBox").Text);
                Assert.Equal(0, Find<ComboBox>(dialog, "CompressionComboBox").SelectedIndex);

                Find<TextBox>(dialog, "OutputPathTextBox").Text = PathFor("blank.chd");
                Find<TextBox>(dialog, "SizeTextBox").Text = "1M";
                Click(dialog, "CreateButton");

                var request = dialog.Request;
                Assert.NotNull(request);
                Assert.Equal(BlankHdGeometryMode.Size, request.GeometryMode);
                Assert.Equal(1024UL * 1024UL, request.SizeBytes);
                Assert.Equal(512u, request.SectorSize);
                Assert.Equal(4096u, request.HunkBytes);
                Assert.Equal(ChdCompressionPreset.Default, request.Compression);
                Assert.Equal(PathFor("blank.chd"), request.OutputPath);
            }
            finally
            {
                if (dialog.Request is null)
                    dialog.Close();
            }
        });
    }

    [Fact]
    public void BlankHdWindow_ChsModeBuildsChsRequest()
    {
        UiTestSession.Run(() =>
        {
            var dialog = new BlankHdWindow();
            try
            {
                dialog.Show();
                Find<RadioButton>(dialog, "ChsModeRadioButton").IsChecked = true;
                Assert.True(Find<StackPanel>(dialog, "ChsPanel").IsVisible);
                Assert.False(Find<StackPanel>(dialog, "SizePanel").IsVisible);

                Find<TextBox>(dialog, "OutputPathTextBox").Text = PathFor("chs.chd");
                Find<TextBox>(dialog, "CylindersTextBox").Text = "10";
                Find<TextBox>(dialog, "HeadsTextBox").Text = "2";
                Find<TextBox>(dialog, "SectorsTextBox").Text = "17";
                Find<TextBox>(dialog, "SectorSizeTextBox").Text = "1024";
                Find<TextBox>(dialog, "HunkSizeTextBox").Text = "4096";
                Click(dialog, "CreateButton");

                var request = dialog.Request;
                Assert.NotNull(request);
                Assert.Equal(BlankHdGeometryMode.Chs, request.GeometryMode);
                Assert.Equal(10u, request.Cylinders);
                Assert.Equal(2u, request.Heads);
                Assert.Equal(17u, request.Sectors);
                Assert.Equal(1024u, request.SectorSize);
                Assert.Equal(4096u, request.HunkBytes);
            }
            finally
            {
                if (dialog.Request is null)
                    dialog.Close();
            }
        });
    }

    [Fact]
    public void BlankHdWindow_TemplateModeShowsTemplatesAndUsesTemplateGeometry()
    {
        UiTestSession.Run(() =>
        {
            var dialog = new BlankHdWindow();
            try
            {
                dialog.Show();
                var templateCombo = Find<ComboBox>(dialog, "TemplateComboBox");
                Assert.Equal(17, templateCombo.ItemCount);

                Find<RadioButton>(dialog, "TemplateRadioButton").IsChecked = true;
                Assert.True(Find<StackPanel>(dialog, "TemplatePanel").IsVisible);
                Assert.False(Find<TextBox>(dialog, "SectorSizeTextBox").IsEnabled);
                Assert.Contains(
                    "Conner",
                    Find<TextBlock>(dialog, "TemplateHintText").Text,
                    StringComparison.Ordinal
                );

                templateCombo.SelectedIndex = 1;
                Assert.Equal("512", Find<TextBox>(dialog, "SectorSizeTextBox").Text);
                Assert.Contains(
                    "Rodime",
                    Find<TextBlock>(dialog, "TemplateHintText").Text,
                    StringComparison.Ordinal
                );
                Assert.Contains(
                    "R0201",
                    Find<TextBlock>(dialog, "TemplateHintText").Text,
                    StringComparison.Ordinal
                );

                Find<TextBox>(dialog, "OutputPathTextBox").Text = PathFor("template.chd");
                Find<ComboBox>(dialog, "CompressionComboBox").SelectedIndex = 2;
                Click(dialog, "CreateButton");

                var request = dialog.Request;
                Assert.NotNull(request);
                Assert.Equal(BlankHdGeometryMode.Template, request.GeometryMode);
                Assert.Equal(1, request.TemplateId);
                Assert.Equal(4096u, request.HunkBytes);
                Assert.Equal(ChdCompressionPreset.Compatible, request.Compression);
            }
            finally
            {
                if (dialog.Request is null)
                    dialog.Close();
            }
        });
    }

    [Fact]
    public void BlankHdWindow_InvalidInputShowsValidationAndKeepsDialogOpen()
    {
        UiTestSession.Run(() =>
        {
            var dialog = new BlankHdWindow();
            try
            {
                dialog.Show();
                var validation = Find<TextBlock>(dialog, "ValidationText");

                Click(dialog, "CreateButton");
                Assert.True(validation.IsVisible);
                Assert.Contains("output", validation.Text, StringComparison.OrdinalIgnoreCase);
                Assert.Null(dialog.Request);

                Find<TextBox>(dialog, "OutputPathTextBox").Text = PathFor("invalid.chd");
                Find<TextBox>(dialog, "SizeTextBox").Text = "0";
                Click(dialog, "CreateButton");
                Assert.True(validation.IsVisible);
                Assert.Contains("zero", validation.Text, StringComparison.OrdinalIgnoreCase);
                Assert.Null(dialog.Request);

                Find<TextBox>(dialog, "SizeTextBox").Text = "513";
                Click(dialog, "CreateButton");
                Assert.True(validation.IsVisible);
                Assert.Contains("divisible", validation.Text, StringComparison.OrdinalIgnoreCase);
                Assert.Null(dialog.Request);
            }
            finally
            {
                dialog.Close();
            }
        });
    }
}

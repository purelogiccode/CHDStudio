using System.Diagnostics.CodeAnalysis;
using System.Text;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using CHDSharp;
using CHDSharp.Models;
using CHDStudio.Models;
using CHDStudio.Services;
using CHDStudio.Utilities;

namespace CHDStudio.Dialogs;

/// <summary>
///     CUE style detector and converter using CHDSharp's <see cref="CueConverter" /> helpers.
/// </summary>
[SuppressMessage("ReSharper", "AsyncVoidEventHandlerMethod")]
[SuppressMessage("ReSharper", "UnusedMember.Local")]
internal partial class CueStyleWindow : Window
{
    /// <summary>
    ///     Initializes a new instance of the <see cref="CueStyleWindow" /> class.
    /// </summary>
    internal CueStyleWindow()
    {
        InitializeComponent();
        TargetStyleComboBox.ItemsSource = ChdCueStyleInfo.All;
        TargetStyleComboBox.SelectedIndex = 0;
    }

    /// <summary>Optional test hook replacing the CUE file picker.</summary>
    internal Func<Task<string?>>? PickCueFileAsync { get; set; }

    /// <summary>Optional test hook replacing the converted CUE save picker.</summary>
    internal Func<Task<string?>>? PickSavePathAsync { get; set; }

    /// <summary>Reads the CUE text from the selected file.</summary>
    /// <param name="cueText">Receives the CUE text on success.</param>
    /// <returns>True when the file was read.</returns>
    internal bool TryReadCueText(out string cueText)
    {
        cueText = string.Empty;
        var path = CuePathTextBox.Text?.Trim() ?? string.Empty;
        if (path.Length == 0)
        {
            ShowStatus("Select a .cue file first.", isError: true);
            return false;
        }

        if (!File.Exists(path))
        {
            ShowStatus($"The CUE file does not exist: '{path}'.", isError: true);
            return false;
        }

        try
        {
            cueText = File.ReadAllText(path);
            return true;
        }
        catch (Exception ex)
            when (ex
                    is IOException
                        or UnauthorizedAccessException
                        or ArgumentException
                        or NotSupportedException
            )
        {
            ShowStatus($"Could not read the CUE file: {ex.Message}", isError: true);
            return false;
        }
    }

    /// <summary>Runs style detection against the hash entered in the dialog.</summary>
    /// <returns>True when the CUE was read and matched.</returns>
    internal bool DetectStyle()
    {
        if (!TryReadCueText(out var cueText))
            return false;

        var hash = ExpectedHashTextBox.Text?.Trim() ?? string.Empty;
        if (hash.Length == 0)
        {
            ShowStatus("Enter the known SHA-1 hash to compare against.", isError: true);
            return false;
        }

        var result = CueStyleService.Match(cueText, hash);
        var message = CueStyleService.DescribeMatch(result, hash);
        DetectionTextBlock.Text = message;
        if (result.Style is not null && result.CueData is not null)
        {
            CuePreviewTextBox.Text = result.CueData;
            ShowStatus(message, isError: false);
            return true;
        }

        var builder = new StringBuilder();
        builder.AppendLine("Computed style hashes:");
        foreach (var style in new[] { CueStyle.Chdman, CueStyle.Redump, CueStyle.RedumpCatalog })
        {
            builder
                .Append(CueStyleService.DescribeStyle(style))
                .Append(": ")
                .AppendLine(CueStyleService.ComputeHash(cueText, style));
        }

        CuePreviewTextBox.Text = builder.ToString().TrimEnd();
        ShowStatus(message, isError: true);
        return false;
    }

    /// <summary>Converts the selected CUE to the target style and saves it to a chosen path.</summary>
    /// <returns>A task that completes when the conversion finishes or is cancelled.</returns>
    internal async Task<bool> ConvertAndSaveAsync()
    {
        if (!TryReadCueText(out var cueText))
            return false;

        var style =
            (TargetStyleComboBox.SelectedItem as ChdCueStyleInfo)?.Style ?? ChdCueStyle.Chdman;

        var sourcePath = CuePathTextBox.Text?.Trim() ?? string.Empty;
        var baseName = Path.GetFileNameWithoutExtension(sourcePath);
        var suggestedName = $"{baseName}_{style.ToString().ToLowerInvariant()}{FileExtensions.Cue}";
        try
        {
            string? outputPath;
            if (PickSavePathAsync is not null)
            {
                outputPath = await PickSavePathAsync();
            }
            else
            {
                var storage = TopLevel.GetTopLevel(this)?.StorageProvider;
                if (storage is null)
                {
                    ShowStatus("The file picker is not available.", isError: true);
                    return false;
                }

                var file = await storage.SaveFilePickerAsync(
                    new FilePickerSaveOptions
                    {
                        Title = "Save converted CUE",
                        SuggestedFileName = suggestedName,
                        DefaultExtension = "cue",
                        FileTypeChoices =
                        [
                            new FilePickerFileType("CUE sheet") { Patterns = ["*.cue"] },
                            FilePickerFileTypes.All,
                        ],
                        ShowOverwritePrompt = true,
                    }
                );
                outputPath = file?.TryGetLocalPath();
            }

            if (string.IsNullOrEmpty(outputPath))
                return false;

            if (string.IsNullOrEmpty(Path.GetExtension(outputPath)))
                outputPath += FileExtensions.Cue;

            var converted = CueStyleService.ConvertForSave(
                cueText,
                outputPath,
                ChdExtractionService.MapCueStyle(style),
                out var preservedReference
            );
            await File.WriteAllTextAsync(outputPath, converted, new UTF8Encoding(false));
            CuePreviewTextBox.Text = converted;
            DetectionTextBlock.Text =
                $"Converted to {ChdCueStyleInfo.All.First(info => info.Style == style).Name} style.";
            ShowStatus(
                preservedReference is null
                    ? $"Saved converted CUE to '{outputPath}'."
                    : $"Saved converted CUE to '{outputPath}' (kept FILE reference '{preservedReference}' because the renamed file does not exist).",
                isError: false
            );
            return true;
        }
        catch (Exception ex)
            when (ex
                    is IOException
                        or UnauthorizedAccessException
                        or ArgumentException
                        or NotSupportedException
            )
        {
            ShowStatus($"Could not save the converted CUE: {ex.Message}", isError: true);
            return false;
        }
    }

    /// <summary>Shows a status message with the requested severity colour.</summary>
    /// <param name="message">Status message.</param>
    /// <param name="isError">True for an error colour.</param>
    private void ShowStatus(string message, bool isError)
    {
        StatusTextBlock.Text = message;
        StatusTextBlock.Foreground = isError
            ? Avalonia.Media.Brush.Parse("#F85149")
            : Avalonia.Media.Brush.Parse("#8b949e");
    }

    /// <summary>Handles the browse CUE file button.</summary>
    /// <param name="sender">Event sender.</param>
    /// <param name="e">Click event arguments.</param>
    private async void BrowseCueButton_ClickAsync(object? sender, RoutedEventArgs e)
    {
        try
        {
            string? path;
            if (PickCueFileAsync is not null)
            {
                path = await PickCueFileAsync();
            }
            else
            {
                var storage = TopLevel.GetTopLevel(this)?.StorageProvider;
                if (storage is null)
                {
                    ShowStatus("The file picker is not available.", isError: true);
                    return;
                }

                var files = await storage.OpenFilePickerAsync(
                    new FilePickerOpenOptions
                    {
                        Title = "Select a CUE sheet",
                        AllowMultiple = false,
                        FileTypeFilter =
                        [
                            new FilePickerFileType("CUE sheet") { Patterns = ["*.cue"] },
                            FilePickerFileTypes.All,
                        ],
                    }
                );
                path = files.Count > 0 ? files[0].TryGetLocalPath() : null;
            }

            if (string.IsNullOrEmpty(path))
                return;

            CuePathTextBox.Text = path;
            ShowStatus($"Selected {Path.GetFileName(path)}.", isError: false);
        }
        catch (Exception ex)
            when (ex
                    is IOException
                        or UnauthorizedAccessException
                        or ArgumentException
                        or NotSupportedException
            )
        {
            ShowStatus($"Could not open the CUE file picker: {ex.Message}", isError: true);
        }
    }

    /// <summary>Handles the detect style button.</summary>
    /// <param name="sender">Event sender.</param>
    /// <param name="e">Click event arguments.</param>
    private void DetectButton_Click(object? sender, RoutedEventArgs e)
    {
        DetectStyle();
    }

    /// <summary>Handles the convert and save button.</summary>
    /// <param name="sender">Event sender.</param>
    /// <param name="e">Click event arguments.</param>
    private async void ConvertButton_ClickAsync(object? sender, RoutedEventArgs e)
    {
        await ConvertAndSaveAsync();
    }

    /// <summary>Closes the dialog.</summary>
    /// <param name="sender">Event sender.</param>
    /// <param name="e">Click event arguments.</param>
    private void CloseButton_Click(object? sender, RoutedEventArgs e)
    {
        Close();
    }
}

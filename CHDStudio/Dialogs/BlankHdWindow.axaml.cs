using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using CHDSharp.Encoder.Models;
using CHDStudio.Models;
using CHDStudio.Services;
using CHDStudio.Utilities;

namespace CHDStudio.Dialogs;

/// <summary>
///     Collects the settings for creating a blank hard-disk CHD and returns a validated
///     <see cref="BlankHdCreateRequest" /> to the caller.
/// </summary>
[SuppressMessage(
    "ReSharper",
    "AsyncVoidEventHandlerMethod",
    Justification = "Event handler signatures are fixed by Avalonia."
)]
internal partial class BlankHdWindow : Window
{
    /// <summary>Default disk size shown for new blank images.</summary>
    private const string DefaultSizeText = "100M";

    /// <summary>Stored non-template sector size so switching modes preserves the user's value.</summary>
    private string _nonTemplateSectorSize;

    /// <summary>True after initialization so XAML selection events can be ignored while loading.</summary>
    private readonly bool _initialized;

    /// <summary>True while template mode is active.</summary>
    private bool _templateMode;

    /// <summary>Selected IDENT data, or null when no IDENT file is selected.</summary>
    private byte[]? _identData;

    /// <summary>Initializes a new instance of the <see cref="BlankHdWindow" /> class.</summary>
    internal BlankHdWindow()
    {
        InitializeComponent();
        KeyDown += BlankHdWindow_KeyDown;
        SizeTextBox.Text = DefaultSizeText;

        TemplateComboBox.ItemsSource = Enumerable
            .Range(0, HardDiskTemplates.Templates.Length)
            .Select(static index =>
            {
                var template = HardDiskTemplates.GetTemplate(index);
                return string.Create(
                    CultureInfo.InvariantCulture,
                    $"{index}: {template.Manufacturer} {template.Model} ({template.Cylinders}C/{template.Heads}H/{template.Sectors}S, {template.SectorSize} B/sector, {template.TotalMb} MB)"
                );
            })
            .ToList();
        TemplateComboBox.SelectedIndex = 0;
        CompressionComboBox.ItemsSource = ChdCompressionPresetInfo.All;
        CompressionComboBox.SelectedIndex = 0;
        _nonTemplateSectorSize = DefaultSectorSizeText();
        _initialized = true;
        UpdateGeometryMode();
    }

    /// <summary>Gets the validated request when the user confirms the dialog, or null.</summary>
    internal BlankHdCreateRequest? Request { get; private set; }

    /// <summary>Returns the default sector-size text in the invariant culture.</summary>
    /// <returns>The default sector size text.</returns>
    private static string DefaultSectorSizeText()
    {
        return ChdBlankHdService.DefaultSectorSize.ToString(CultureInfo.InvariantCulture);
    }

    /// <summary>Shows the validation error text and hides it again when cleared.</summary>
    /// <param name="message">Message to display, or null/empty to hide the error.</param>
    private void ShowValidation(string? message)
    {
        if (string.IsNullOrWhiteSpace(message))
        {
            ValidationText.Text = string.Empty;
            ValidationText.IsVisible = false;
            return;
        }

        ValidationText.Text = message;
        ValidationText.IsVisible = true;
    }

    /// <summary>Opens the save picker for the output CHD path.</summary>
    /// <param name="sender">Event sender.</param>
    /// <param name="e">Click event arguments.</param>
    private async void BrowseOutputButton_ClickAsync(object? sender, RoutedEventArgs e)
    {
        var storage = TopLevel.GetTopLevel(this)?.StorageProvider;
        if (storage is null)
        {
            ShowValidation("The file picker is not available.");
            return;
        }

        try
        {
            var file = await storage.SaveFilePickerAsync(
                new FilePickerSaveOptions
                {
                    Title = "Create blank HD CHD",
                    SuggestedFileName = "blank.chd",
                    DefaultExtension = "chd",
                    FileTypeChoices =
                    [
                        new FilePickerFileType("CHD image") { Patterns = ["*.chd"] },
                        FilePickerFileTypes.All
                    ],
                    ShowOverwritePrompt = true
                }
            );
            if (file is null)
                return;

            var path = file.TryGetLocalPath();
            if (string.IsNullOrEmpty(path))
            {
                ShowValidation(
                    "The selected destination is not available on the local file system."
                );
                return;
            }

            if (string.IsNullOrEmpty(Path.GetExtension(path)))
                path += FileExtensions.Chd;

            OutputPathTextBox.Text = path;
            ShowValidation(null);
        }
        catch (Exception ex)
            when (ex is IOException or UnauthorizedAccessException or ArgumentException
                or NotSupportedException
            )
        {
            ShowValidation($"Could not open the save dialog: {ex.Message}");
        }
    }

    /// <summary>Opens the picker for the optional 512-byte IDENT file.</summary>
    /// <param name="sender">Event sender.</param>
    /// <param name="e">Click event arguments.</param>
    private async void BrowseIdentButton_ClickAsync(object? sender, RoutedEventArgs e)
    {
        var storage = TopLevel.GetTopLevel(this)?.StorageProvider;
        if (storage is null)
        {
            ShowValidation("The file picker is not available.");
            return;
        }

        try
        {
            var files = await storage.OpenFilePickerAsync(
                new FilePickerOpenOptions
                {
                    Title = "Select a 512-byte ATA IDENTIFY DEVICE file",
                    AllowMultiple = false,
                    FileTypeFilter = [FilePickerFileTypes.All]
                }
            );
            if (files.Count == 0)
                return;

            var path = files[0].TryGetLocalPath();
            if (string.IsNullOrEmpty(path))
            {
                ShowValidation(
                    "The selected file is not available on the local file system."
                );
                return;
            }

            var info = new FileInfo(path);
            if (!info.Exists)
            {
                ShowValidation("The selected IDENT file no longer exists.");
                return;
            }

            if (info.Length != ChdBlankHdService.IdentDataLength)
            {
                ShowValidation(
                    $"The IDENT file must be exactly {ChdBlankHdService.IdentDataLength.ToString("N0", CultureInfo.InvariantCulture)} bytes (got {info.Length.ToString("N0", CultureInfo.InvariantCulture)})."
                );
                return;
            }

            var data = await File.ReadAllBytesAsync(path);
            if (data.Length != ChdBlankHdService.IdentDataLength)
            {
                ShowValidation(
                    $"The IDENT file must be exactly {ChdBlankHdService.IdentDataLength.ToString("N0", CultureInfo.InvariantCulture)} bytes (got {data.Length.ToString("N0", CultureInfo.InvariantCulture)})."
                );
                return;
            }

            _identData = data;
            IdentFileTextBox.Text = path;
            IdentHintText.Text =
                $"IDENT: {Path.GetFileName(path)} (512 bytes) will be stored as the IDNT metadata entry.";
            ShowValidation(null);
        }
        catch (Exception ex)
            when (ex is IOException or UnauthorizedAccessException or ArgumentException
                or NotSupportedException
            )
        {
            ShowValidation($"Could not read the IDENT file: {ex.Message}");
        }
    }

    /// <summary>Clears the selected optional IDENT file.</summary>
    /// <param name="sender">Event sender.</param>
    /// <param name="e">Click event arguments.</param>
    private void ClearIdentButton_Click(object? sender, RoutedEventArgs e)
    {
        _identData = null;
        IdentFileTextBox.Text = string.Empty;
        IdentHintText.Text = "Adds the IDNT metadata entry (must be exactly 512 bytes).";
        ShowValidation(null);
    }

    /// <summary>Updates the visible geometry fields when a geometry radio button changes.</summary>
    /// <param name="sender">Event sender.</param>
    /// <param name="e">Routed event arguments.</param>
    private void GeometryMode_Changed(object? sender, RoutedEventArgs e)
    {
        if (!_initialized)
            return;
        UpdateGeometryMode();
    }

    /// <summary>Updates the template hint and sector size when the template selection changes.</summary>
    /// <param name="sender">Event sender.</param>
    /// <param name="e">Selection changed event arguments.</param>
    private void TemplateComboBox_SelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (!_initialized)
            return;

        UpdateTemplateHint();
        if (TemplateRadioButton.IsChecked == true && GetSelectedTemplate() is { } template)
            SectorSizeTextBox.Text = template.SectorSize.ToString(CultureInfo.InvariantCulture);
    }

    /// <summary>Shows the fields for the selected geometry mode.</summary>
    private void UpdateGeometryMode()
    {
        var template = TemplateRadioButton.IsChecked == true;
        if (template && !_templateMode)
            _nonTemplateSectorSize = SectorSizeTextBox.Text ?? DefaultSectorSizeText();
        else if (!template && _templateMode)
            SectorSizeTextBox.Text = _nonTemplateSectorSize;
        _templateMode = template;

        SizePanel.IsVisible = SizeModeRadioButton.IsChecked == true;
        ChsPanel.IsVisible = ChsModeRadioButton.IsChecked == true;
        TemplatePanel.IsVisible = template;
        SectorSizeTextBox.IsEnabled = !template;
        if (template && GetSelectedTemplate() is { } selected)
            SectorSizeTextBox.Text = selected.SectorSize.ToString(CultureInfo.InvariantCulture);
        UpdateTemplateHint();
        ShowValidation(null);
    }

    /// <summary>Returns the currently selected hard-disk template, or null.</summary>
    /// <returns>The selected template.</returns>
    private HardDiskTemplates.HardDiskTemplate? GetSelectedTemplate()
    {
        var index = TemplateComboBox.SelectedIndex;
        if (index < 0 || index >= HardDiskTemplates.Templates.Length)
            return null;
        return HardDiskTemplates.GetTemplate(index);
    }

    /// <summary>Updates the selected template's description text.</summary>
    private void UpdateTemplateHint()
    {
        if (GetSelectedTemplate() is not { } template)
        {
            TemplateHintText.Text = string.Empty;
            return;
        }

        TemplateHintText.Text = string.Create(
            CultureInfo.InvariantCulture,
            $"{template.Manufacturer} {template.Model}: {template.Cylinders} cylinders, {template.Heads} heads, {template.Sectors} sectors/track, {template.SectorSize} bytes/sector, about {template.TotalMb} MB."
        );
    }

    /// <summary>Validates the form, stores the request and closes the dialog.</summary>
    /// <param name="sender">Event sender.</param>
    /// <param name="e">Click event arguments.</param>
    private void CreateButton_Click(object? sender, RoutedEventArgs e)
    {
        var outputPath = OutputPathTextBox.Text?.Trim() ?? string.Empty;
        if (outputPath.Length == 0)
        {
            ShowValidation("Choose an output CHD file path.");
            return;
        }

        if (!TryParseUInt(HunkSizeTextBox.Text, "Hunk size", out var hunkBytes, out var hunkError))
        {
            ShowValidation(hunkError);
            return;
        }

        var compression =
            (CompressionComboBox.SelectedItem as ChdCompressionPresetInfo)?.Preset
            ?? ChdCompressionPreset.Default;

        BlankHdCreateRequest request;
        try
        {
            if (SizeModeRadioButton.IsChecked == true)
            {
                if (
                    !ChdBlankHdService.TryParseSize(
                        SizeTextBox.Text,
                        out var sizeBytes,
                        out var sizeError
                    )
                )
                {
                    ShowValidation(sizeError);
                    return;
                }

                if (
                    !TryParseUInt(
                        SectorSizeTextBox.Text,
                        "Sector size",
                        out var sectorSize,
                        out var sectorError
                    )
                )
                {
                    ShowValidation(sectorError);
                    return;
                }

                request = new BlankHdCreateRequest(
                    outputPath,
                    BlankHdGeometryMode.Size,
                    sizeBytes,
                    0,
                    0,
                    0,
                    sectorSize,
                    hunkBytes,
                    null,
                    _identData,
                    compression
                );
            }
            else if (ChsModeRadioButton.IsChecked == true)
            {
                if (
                    !TryParseUInt(
                        CylindersTextBox.Text,
                        "Cylinders",
                        out var cylinders,
                        out var cylindersError
                    )
                )
                {
                    ShowValidation(cylindersError);
                    return;
                }

                if (
                    !TryParseUInt(
                        HeadsTextBox.Text,
                        "Heads",
                        out var heads,
                        out var headsError
                    )
                )
                {
                    ShowValidation(headsError);
                    return;
                }

                if (
                    !TryParseUInt(
                        SectorsTextBox.Text,
                        "Sectors",
                        out var sectors,
                        out var sectorsError
                    )
                )
                {
                    ShowValidation(sectorsError);
                    return;
                }

                if (
                    !TryParseUInt(
                        SectorSizeTextBox.Text,
                        "Sector size",
                        out var sectorSize,
                        out var sectorError
                    )
                )
                {
                    ShowValidation(sectorError);
                    return;
                }

                request = new BlankHdCreateRequest(
                    outputPath,
                    BlankHdGeometryMode.Chs,
                    0,
                    cylinders,
                    heads,
                    sectors,
                    sectorSize,
                    hunkBytes,
                    null,
                    _identData,
                    compression
                );
            }
            else if (TemplateRadioButton.IsChecked == true)
            {
                var templateIndex = TemplateComboBox.SelectedIndex;
                if (templateIndex < 0)
                {
                    ShowValidation("Select a hard-disk template.");
                    return;
                }

                request = new BlankHdCreateRequest(
                    outputPath,
                    BlankHdGeometryMode.Template,
                    0,
                    0,
                    0,
                    0,
                    0,
                    hunkBytes,
                    templateIndex,
                    _identData,
                    compression
                );
            }
            else
            {
                ShowValidation("Choose a geometry mode.");
                return;
            }

            ChdBlankHdService.Validate(request);
        }
        catch (ArgumentException ex)
        {
            ShowValidation(ex.Message);
            return;
        }

        Request = request;
        Close();
    }

    /// <summary>Parses a positive-or-zero unsigned integer form field.</summary>
    /// <param name="text">Text to parse.</param>
    /// <param name="fieldName">Field name used in the error message.</param>
    /// <param name="value">Receives the parsed value.</param>
    /// <param name="error">Receives the error message, or null when valid.</param>
    /// <returns>True when parsing succeeded.</returns>
    private static bool TryParseUInt(
        string? text,
        string fieldName,
        out uint value,
        out string? error
    )
    {
        if (
            uint.TryParse(
                text?.Trim(),
                NumberStyles.None,
                CultureInfo.InvariantCulture,
                out value
            )
        )
        {
            error = null;
            return true;
        }

        error = $"{fieldName} must be a whole number of bytes.";
        return false;
    }

    /// <summary>Closes the dialog without creating a CHD.</summary>
    /// <param name="sender">Event sender.</param>
    /// <param name="e">Click event arguments.</param>
    private void CancelButton_Click(object? sender, RoutedEventArgs e)
    {
        Close();
    }

    /// <summary>Handles Escape and the F8 screenshot hotkey.</summary>
    /// <param name="sender">Event sender.</param>
    /// <param name="e">Key event arguments.</param>
    private void BlankHdWindow_KeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.F8)
        {
            ScreenshotService.CaptureAndLog(this);
            e.Handled = true;
            return;
        }

        if (e.Key == Key.Escape)
        {
            Close();
            e.Handled = true;
        }
    }
}

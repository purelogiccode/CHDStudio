using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using CHDStudio.Services;

namespace CHDStudio.Dialogs;

/// <summary>
///     Developer-oriented hunk inspector backed by <see cref="ChdInspectionService" />.
/// </summary>
[SuppressMessage("ReSharper", "AsyncVoidEventHandlerMethod")]
[SuppressMessage("ReSharper", "UnusedMember.Local")]
internal partial class HunkInspectorWindow : Window
{
    /// <summary>Maximum stored hunk bytes shown in the hex preview.</summary>
    private const int PreviewBytes = 4096;

    /// <summary>Normal status colour.</summary>
    private static readonly IBrush NormalBrush = Brush.Parse("#8b949e");

    /// <summary>Error status colour.</summary>
    private static readonly IBrush ErrorBrush = Brush.Parse("#F85149");

    /// <summary>Inspection session used for block-map and raw hunk reads.</summary>
    private readonly ChdInspectionService _inspection;

    /// <summary>Current hunk index.</summary>
    private uint _currentHunk;

    /// <summary>Raw stored bytes of the current hunk, or null when it has none.</summary>
    private byte[]? _currentRawBytes;

    /// <summary>
    ///     Initializes a new instance of the <see cref="HunkInspectorWindow" /> class.
    /// </summary>
    /// <param name="inspection">Inspection session for the open CHD.</param>
    internal HunkInspectorWindow(ChdInspectionService inspection)
    {
        ArgumentNullException.ThrowIfNull(inspection);
        _inspection = inspection;
        InitializeComponent();
        HeaderText.Text = $"Hunk Inspector - {Path.GetFileName(inspection.Path)}";
        RangeTextBlock.Text =
            $"Hunks 0..{Math.Max((long)inspection.HunkCount - 1, 0).ToString(CultureInfo.InvariantCulture)} ({inspection.HunkCount.ToString("N0", CultureInfo.InvariantCulture)} total, {inspection.HunkBytes.ToString("N0", CultureInfo.InvariantCulture)} bytes each)";

        if (inspection.HunkCount == 0)
        {
            ShowStatus("The image contains no hunks.", isError: true);
            SetControlsEnabled(false);
            return;
        }

        LoadHunk(0);
    }

    /// <summary>Gets the hunk index currently displayed.</summary>
    internal uint CurrentHunk => _currentHunk;

    /// <summary>Optional test hook replacing the save destination file picker.</summary>
    internal Func<Task<string?>>? PickSavePathAsync { get; set; }

    /// <summary>Loads and displays one hunk.</summary>
    /// <param name="index">Zero-based hunk index.</param>
    /// <returns>True when the hunk was loaded.</returns>
    internal bool LoadHunk(uint index)
    {
        if (index >= _inspection.HunkCount)
        {
            ShowStatus(
                $"Hunk {index.ToString(CultureInfo.InvariantCulture)} is outside the image (valid range 0..{(Math.Max((long)_inspection.HunkCount - 1, 0)).ToString(CultureInfo.InvariantCulture)}).",
                isError: true
            );
            return false;
        }

        try
        {
            var details = _inspection.GetHunkDetails(index);
            var raw = _inspection.ReadRawHunk(index);
            _currentHunk = index;
            _currentRawBytes = raw;
            HunkIndexTextBox.Text = index.ToString(CultureInfo.InvariantCulture);
            HunkIndexTextBlock.Text =
                $"Hunk {index.ToString(CultureInfo.InvariantCulture)} of {(_inspection.HunkCount - 1).ToString(CultureInfo.InvariantCulture)}";
            MapTypeTextBlock.Text = $"Map type: {details.MapTypeName} ({(int)details.MapType})";
            CodecTextBlock.Text = $"Codec: {details.CodecName}";
            RawLengthTextBlock.Text =
                $"Raw (decompressed) length: {details.RawLength.ToString("N0", CultureInfo.InvariantCulture)} bytes";
            CompressedLengthTextBlock.Text =
                $"Compressed (stored) length: {details.CompressedLength.ToString("N0", CultureInfo.InvariantCulture)} bytes";
            if (raw is null)
            {
                RawHunkHexTextBox.Text = "(no on-disk stored bytes for this map type)";
                ShowStatus(
                    $"Hunk {index.ToString(CultureInfo.InvariantCulture)} has no stored bytes to read.",
                    isError: false
                );
            }
            else
            {
                var previewLength = Math.Min(raw.Length, PreviewBytes);
                var preview = raw.AsSpan(0, previewLength).ToArray();
                var hex = SectorInspectorWindow.FormatHex(preview);
                if (raw.Length > PreviewBytes)
                {
                    hex += string.Create(
                        CultureInfo.InvariantCulture,
                        $"... ({raw.Length - PreviewBytes:N0} more stored bytes)"
                    );
                }

                RawHunkHexTextBox.Text = hex;
                ShowStatus(
                    $"Read {raw.Length.ToString("N0", CultureInfo.InvariantCulture)} stored bytes for hunk {index.ToString(CultureInfo.InvariantCulture)}.",
                    isError: false
                );
            }

            SaveRawHunkButton.IsEnabled = raw is not null;
            return true;
        }
        catch (Exception ex)
            when (ex
                    is ArgumentOutOfRangeException
                        or InvalidOperationException
                        or IOException
                        or NotSupportedException
            )
        {
            ShowStatus(
                $"Could not inspect hunk {index.ToString(CultureInfo.InvariantCulture)}: {ex.Message}",
                isError: true
            );
            return false;
        }
    }

    /// <summary>Enables or disables hunk navigation controls.</summary>
    /// <param name="enabled">Whether controls should be enabled.</param>
    private void SetControlsEnabled(bool enabled)
    {
        HunkIndexTextBox.IsEnabled = enabled;
        GoButton.IsEnabled = enabled;
        PrevButton.IsEnabled = enabled;
        NextButton.IsEnabled = enabled;
        SaveRawHunkButton.IsEnabled = enabled && _currentRawBytes is not null;
    }

    /// <summary>Shows a status message with the requested severity colour.</summary>
    /// <param name="message">Status message.</param>
    /// <param name="isError">True for an error colour.</param>
    private void ShowStatus(string message, bool isError)
    {
        StatusTextBlock.Text = message;
        StatusTextBlock.Foreground = isError ? ErrorBrush : NormalBrush;
    }

    /// <summary>Handles the Go button.</summary>
    /// <param name="sender">Event sender.</param>
    /// <param name="e">Click event arguments.</param>
    private void GoButton_Click(object? sender, RoutedEventArgs e)
    {
        if (
            !uint.TryParse(
                HunkIndexTextBox.Text?.Trim(),
                NumberStyles.None,
                CultureInfo.InvariantCulture,
                out var index
            )
        )
        {
            ShowStatus("Enter a whole-number hunk index.", isError: true);
            return;
        }

        LoadHunk(index);
    }

    /// <summary>Moves to the previous hunk.</summary>
    /// <param name="sender">Event sender.</param>
    /// <param name="e">Click event arguments.</param>
    private void PrevButton_Click(object? sender, RoutedEventArgs e)
    {
        if (_currentHunk == 0)
        {
            ShowStatus("Already at hunk 0.", isError: false);
            return;
        }

        LoadHunk(_currentHunk - 1);
    }

    /// <summary>Moves to the next hunk.</summary>
    /// <param name="sender">Event sender.</param>
    /// <param name="e">Click event arguments.</param>
    private void NextButton_Click(object? sender, RoutedEventArgs e)
    {
        if (_currentHunk + 1 >= _inspection.HunkCount)
        {
            ShowStatus("Already at the last hunk.", isError: false);
            return;
        }

        LoadHunk(_currentHunk + 1);
    }

    /// <summary>Saves the current hunk's raw stored bytes to a file.</summary>
    /// <param name="sender">Event sender.</param>
    /// <param name="e">Click event arguments.</param>
    private async void SaveRawHunkButton_ClickAsync(object? sender, RoutedEventArgs e)
    {
        if (_currentRawBytes is not { } raw)
        {
            ShowStatus("The current hunk has no stored bytes to save.", isError: true);
            return;
        }

        try
        {
            string? path;
            if (PickSavePathAsync is not null)
            {
                path = await PickSavePathAsync();
            }
            else
            {
                var storage = TopLevel.GetTopLevel(this)?.StorageProvider;
                if (storage is null)
                {
                    ShowStatus("The file picker is not available.", isError: true);
                    return;
                }

                var file = await storage.SaveFilePickerAsync(
                    new FilePickerSaveOptions
                    {
                        Title = "Save raw hunk bytes",
                        SuggestedFileName = $"hunk_{_currentHunk:D6}.bin",
                        DefaultExtension = "bin",
                        FileTypeChoices =
                        [
                            new FilePickerFileType("Raw hunk bytes") { Patterns = ["*.bin"] },
                            FilePickerFileTypes.All,
                        ],
                        ShowOverwritePrompt = true,
                    }
                );
                path = file?.TryGetLocalPath();
            }

            if (string.IsNullOrEmpty(path))
                return;

            await File.WriteAllBytesAsync(path, raw);
            ShowStatus(
                $"Saved {raw.Length.ToString("N0", CultureInfo.InvariantCulture)} raw hunk bytes to '{path}'.",
                isError: false
            );
        }
        catch (Exception ex)
            when (ex
                    is IOException
                        or UnauthorizedAccessException
                        or ArgumentException
                        or NotSupportedException
            )
        {
            ShowStatus($"Could not save the raw hunk: {ex.Message}", isError: true);
        }
    }

    /// <summary>Closes the dialog.</summary>
    /// <param name="sender">Event sender.</param>
    /// <param name="e">Click event arguments.</param>
    private void CloseButton_Click(object? sender, RoutedEventArgs e)
    {
        Close();
    }
}

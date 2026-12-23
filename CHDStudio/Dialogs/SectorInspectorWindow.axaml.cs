using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Text;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using CHDStudio.Services;
using CHDStudio.Utilities;

namespace CHDStudio.Dialogs;

/// <summary>
///     CD/GD-ROM sector and raw frame inspector backed by <see cref="ChdInspectionService" />.
/// </summary>
[SuppressMessage("ReSharper", "AsyncVoidEventHandlerMethod")]
[SuppressMessage("ReSharper", "UnusedMember.Local")]
internal partial class SectorInspectorWindow : Window
{
    /// <summary>Normal status colour.</summary>
    private static readonly IBrush NormalBrush = Brush.Parse("#8b949e");

    /// <summary>Error status colour.</summary>
    private static readonly IBrush ErrorBrush = Brush.Parse("#F85149");

    /// <summary>Inspection session used for track, sector and frame reads.</summary>
    private readonly ChdInspectionService _inspection;

    /// <summary>True after initialization so control events can be ignored while loading.</summary>
    private readonly bool _initialized;

    /// <summary>True while controls are being populated programmatically.</summary>
    private bool _updating;

    /// <summary>Current logical block address.</summary>
    private long _currentLba;

    /// <summary>
    ///     Initializes a new instance of the <see cref="SectorInspectorWindow" /> class.
    /// </summary>
    /// <param name="inspection">Inspection session for the open CHD.</param>
    internal SectorInspectorWindow(ChdInspectionService inspection)
    {
        ArgumentNullException.ThrowIfNull(inspection);
        _inspection = inspection;
        InitializeComponent();
        HeaderText.Text = $"Sector Inspector - {Path.GetFileName(inspection.Path)}";
        _initialized = true;

        if (!inspection.IsCd && !inspection.IsGdRom)
        {
            RangeTextBlock.Text = "No CD/GD-ROM track table is available for this image.";
            TrackTextBlock.Text = string.Empty;
            ShowStatus("Sector and frame reads require a CD or GD-ROM image.", isError: true);
            SetNavigationEnabled(false);
            return;
        }

        var maxLba = inspection.MaxLba;
        RangeTextBlock.Text =
            $"Valid LBA: 0..{maxLba.ToString(CultureInfo.InvariantCulture)} (MSF {ChdTrackAddressing.FormatMsf(0)}..{ChdTrackAddressing.FormatMsf(maxLba)})";
        LoadLba(0);
    }

    /// <summary>Gets the LBA currently displayed in the inspector.</summary>
    internal long CurrentLba => _currentLba;

    /// <summary>Optional test hook replacing the save destination file picker.</summary>
    internal Func<Task<string?>>? PickSavePathAsync { get; set; }

    /// <summary>Loads and displays the sector or frame at an LBA.</summary>
    /// <param name="lba">Logical block address to display.</param>
    /// <returns>True when the address was valid and read successfully.</returns>
    internal bool LoadLba(long lba)
    {
        if (!_inspection.TryValidateLba(lba, out var track, out var error))
        {
            ShowStatus(error ?? "The LBA is not valid.", isError: true);
            return false;
        }

        var rawFrame = RawFrameCheckBox.IsChecked == true;
        if (!_inspection.TryReadDisc((uint)lba, rawFrame, out var data, out error))
        {
            ShowStatus(error ?? "The sector could not be read.", isError: true);
            return false;
        }

        _currentLba = lba;
        _updating = true;
        try
        {
            LbaTextBox.Text = lba.ToString(CultureInfo.InvariantCulture);
            MsfTextBox.Text = ChdTrackAddressing.FormatMsf(lba);
        }
        finally
        {
            _updating = false;
        }

        if (track is not null && _inspection.Tracks is { Count: > 0 } tracks)
        {
            var startLba = ChdTrackAddressing.GetTrackStartLba(track, tracks[0]);
            TrackTextBlock.Text =
                $"Track {track.TrackNumber:D2} {track.GetTypeString()} - starts at LBA {startLba.ToString(CultureInfo.InvariantCulture)} ({ChdTrackAddressing.FormatMsf(startLba)}), {track.Frames.ToString("N0", CultureInfo.InvariantCulture)} frames";
        }

        HexTextBox.Text = FormatHex(data);
        TextTextBox.Text = FormatText(data);
        var msf = ChdTrackAddressing.FormatMsf(lba);
        ShowStatus(
            $"Read {data.Length.ToString("N0", CultureInfo.InvariantCulture)} bytes ({(rawFrame ? "raw 2448-byte frame" : "2352-byte sector")}) at LBA {lba.ToString(CultureInfo.InvariantCulture)} ({msf}).",
            isError: false
        );
        return true;
    }

    /// <summary>Enables or disables navigation and save controls.</summary>
    /// <param name="enabled">Whether the controls should be enabled.</param>
    private void SetNavigationEnabled(bool enabled)
    {
        LbaTextBox.IsEnabled = enabled;
        GoLbaButton.IsEnabled = enabled;
        MsfTextBox.IsEnabled = enabled;
        GoMsfButton.IsEnabled = enabled;
        PrevButton.IsEnabled = enabled;
        NextButton.IsEnabled = enabled;
        RawFrameCheckBox.IsEnabled = enabled;
        SaveSectorButton.IsEnabled = enabled;
        SaveFrameButton.IsEnabled = enabled;
    }

    /// <summary>Shows a status message with the requested severity colour.</summary>
    /// <param name="message">Status message.</param>
    /// <param name="isError">True for an error colour.</param>
    private void ShowStatus(string message, bool isError)
    {
        StatusTextBlock.Text = message;
        StatusTextBlock.Foreground = isError ? ErrorBrush : NormalBrush;
    }

    /// <summary>Handles the Go LBA button.</summary>
    /// <param name="sender">Event sender.</param>
    /// <param name="e">Click event arguments.</param>
    private void GoLbaButton_Click(object? sender, RoutedEventArgs e)
    {
        if (_updating)
            return;
        if (
            !long.TryParse(
                LbaTextBox.Text?.Trim(),
                NumberStyles.None,
                CultureInfo.InvariantCulture,
                out var lba
            )
        )
        {
            ShowStatus("Enter a whole-number LBA (0 or greater).", isError: true);
            return;
        }

        LoadLba(lba);
    }

    /// <summary>Handles the Go MSF button.</summary>
    /// <param name="sender">Event sender.</param>
    /// <param name="e">Click event arguments.</param>
    private void GoMsfButton_Click(object? sender, RoutedEventArgs e)
    {
        if (_updating)
            return;
        if (!ChdTrackAddressing.TryParseMsf(MsfTextBox.Text, out var lba, out var error))
        {
            ShowStatus(error ?? "The MSF address is not valid.", isError: true);
            return;
        }

        LoadLba(lba);
    }

    /// <summary>Moves to the previous LBA.</summary>
    /// <param name="sender">Event sender.</param>
    /// <param name="e">Click event arguments.</param>
    private void PrevButton_Click(object? sender, RoutedEventArgs e)
    {
        if (_currentLba <= 0)
        {
            ShowStatus("Already at LBA 0.", isError: false);
            return;
        }

        LoadLba(_currentLba - 1);
    }

    /// <summary>Moves to the next LBA.</summary>
    /// <param name="sender">Event sender.</param>
    /// <param name="e">Click event arguments.</param>
    private void NextButton_Click(object? sender, RoutedEventArgs e)
    {
        if (_currentLba >= _inspection.MaxLba)
        {
            ShowStatus("Already at the last LBA.", isError: false);
            return;
        }

        LoadLba(_currentLba + 1);
    }

    /// <summary>Reloads the current LBA when the raw-frame toggle changes.</summary>
    /// <param name="sender">Event sender.</param>
    /// <param name="e">Check state event arguments.</param>
    private void RawFrameCheckBox_IsCheckedChanged(object? sender, RoutedEventArgs e)
    {
        if (!_initialized || _updating)
            return;
        LoadLba(_currentLba);
    }

    /// <summary>Saves the current 2352-byte sector to a file.</summary>
    /// <param name="sender">Event sender.</param>
    /// <param name="e">Click event arguments.</param>
    private async void SaveSectorButton_ClickAsync(object? sender, RoutedEventArgs e)
    {
        if (!_inspection.TryReadSector((uint)_currentLba, out var data, out var error))
        {
            ShowStatus(error ?? "The sector could not be read.", isError: true);
            return;
        }

        await SaveBytesAsync(data, $"sector_{_currentLba:D6}.bin", "Sector file", "bin", "sector");
    }

    /// <summary>Saves the current 2448-byte raw frame to a file.</summary>
    /// <param name="sender">Event sender.</param>
    /// <param name="e">Click event arguments.</param>
    private async void SaveFrameButton_ClickAsync(object? sender, RoutedEventArgs e)
    {
        if (!_inspection.TryReadFrame((uint)_currentLba, out var data, out var error))
        {
            ShowStatus(error ?? "The frame could not be read.", isError: true);
            return;
        }

        await SaveBytesAsync(data, $"frame_{_currentLba:D6}.bin", "Raw frame file", "bin", "frame");
    }

    /// <summary>Prompts for a destination path and writes the supplied bytes.</summary>
    /// <param name="data">Bytes to save.</param>
    /// <param name="suggestedName">Suggested output file name.</param>
    /// <param name="fileTypeName">File type label shown by the picker.</param>
    /// <param name="defaultExtension">Default extension without the dot.</param>
    /// <param name="description">Short description used in the status message.</param>
    private async Task SaveBytesAsync(
        byte[] data,
        string suggestedName,
        string fileTypeName,
        string defaultExtension,
        string description
    )
    {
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
                        Title = $"Save {description}",
                        SuggestedFileName = suggestedName,
                        DefaultExtension = defaultExtension,
                        FileTypeChoices =
                        [
                            new FilePickerFileType(fileTypeName)
                            {
                                Patterns = [$"*.{defaultExtension}"],
                            },
                            FilePickerFileTypes.All,
                        ],
                        ShowOverwritePrompt = true,
                    }
                );
                path = file?.TryGetLocalPath();
            }

            if (string.IsNullOrEmpty(path))
                return;

            await File.WriteAllBytesAsync(path, data);
            ShowStatus(
                $"Saved {data.Length.ToString("N0", CultureInfo.InvariantCulture)}-byte {description} to '{path}'.",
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
            ShowStatus($"Could not save the {description}: {ex.Message}", isError: true);
        }
    }

    /// <summary>Closes the dialog.</summary>
    /// <param name="sender">Event sender.</param>
    /// <param name="e">Click event arguments.</param>
    private void CloseButton_Click(object? sender, RoutedEventArgs e)
    {
        Close();
    }

    /// <summary>Formats bytes as a hexadecimal dump with 16 bytes per line.</summary>
    /// <param name="data">Bytes to format.</param>
    /// <returns>The formatted hex dump.</returns>
    internal static string FormatHex(byte[] data)
    {
        ArgumentNullException.ThrowIfNull(data);
        var builder = new StringBuilder(data.Length * 4);
        for (var offset = 0; offset < data.Length; offset += 16)
        {
            builder.Append(offset.ToString("X8", CultureInfo.InvariantCulture)).Append(": ");
            var count = Math.Min(16, data.Length - offset);
            for (var i = 0; i < count; i++)
            {
                if (i > 0)
                    builder.Append(' ');
                builder.Append(data[offset + i].ToString("X2", CultureInfo.InvariantCulture));
            }

            builder.AppendLine();
        }

        return builder.ToString();
    }

    /// <summary>Formats bytes as a printable ASCII dump with 16 bytes per line.</summary>
    /// <param name="data">Bytes to format.</param>
    /// <returns>The formatted text dump.</returns>
    internal static string FormatText(byte[] data)
    {
        ArgumentNullException.ThrowIfNull(data);
        var builder = new StringBuilder(data.Length + (data.Length / 16) + 1);
        for (var offset = 0; offset < data.Length; offset += 16)
        {
            var count = Math.Min(16, data.Length - offset);
            for (var i = 0; i < count; i++)
            {
                var value = data[offset + i];
                builder.Append(value is >= 32 and <= 126 ? (char)value : '.');
            }

            builder.AppendLine();
        }

        return builder.ToString();
    }
}

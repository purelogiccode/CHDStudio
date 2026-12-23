using System.Collections.ObjectModel;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Text;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using CHDStudio.Models;
using CHDStudio.Services;

namespace CHDStudio.Dialogs;

/// <summary>
///     Lists, adds, replaces, deletes and exports CHD metadata entries through
///     <see cref="ChdMetadataService" />. Every edit rewrites the CHD's metadata chain in place
///     while keeping the image data and compression map unchanged.
/// </summary>
[SuppressMessage("ReSharper", "AsyncVoidEventHandlerMethod")]
internal partial class MetadataEditorWindow : Window
{
    /// <summary>Initial and idle status message.</summary>
    private const string DefaultStatus =
        "Select an entry to edit it, or choose New Entry to add one.";

    /// <summary>Status message shown for CHD versions without a metadata section.</summary>
    private const string ReadOnlyStatus =
        "This CHD version has no metadata section; metadata is read-only.";

    /// <summary>Status colour for errors.</summary>
    private static readonly IBrush ErrorBrush = Brush.Parse("#F85149");

    /// <summary>Normal status colour.</summary>
    private static readonly IBrush NormalBrush = Brush.Parse("#8b949e");

    /// <summary>Metadata entries currently displayed in the grid.</summary>
    private readonly ObservableCollection<ChdMetadataEntryItem> _entries = [];

    /// <summary>Path of the CHD being edited.</summary>
    private readonly string _chdPath;

    /// <summary>The entry selected for replacement, or null while adding a new entry.</summary>
    private ChdMetadataEntryItem? _selectedEntry;

    /// <summary>Pending binary payload for the file mode, or null when none is selected.</summary>
    private byte[]? _pendingBinaryData;

    /// <summary>Display name of the file backing <see cref="_pendingBinaryData" />, or null for an existing payload.</summary>
    private string? _pendingBinaryFileName;

    /// <summary>True when the open CHD format supports metadata editing (V3-V5).</summary>
    private bool _canEdit;

    /// <summary>True while a metadata write or load is running.</summary>
    private bool _busy;

    /// <summary>Gets whether a metadata write or load is running.</summary>
    private bool IsBusy => _busy;

    /// <summary>True while the list is being repopulated so selection events are ignored.</summary>
    private bool _reloading;

    /// <summary>True while editor controls are being populated programmatically.</summary>
    private bool _updatingEditor;

    /// <summary>
    ///     Initializes a new instance of the <see cref="MetadataEditorWindow" /> class.
    /// </summary>
    /// <param name="chdPath">Path of the CHD file to edit.</param>
    /// <param name="snapshot">Metadata snapshot loaded for the file.</param>
    internal MetadataEditorWindow(string chdPath, ChdMetadataSnapshot snapshot)
    {
        ArgumentException.ThrowIfNullOrEmpty(chdPath);
        ArgumentNullException.ThrowIfNull(snapshot);

        _chdPath = chdPath;
        InitializeComponent();
        MetadataGrid.ItemsSource = _entries;
        KeyDown += MetadataEditorWindow_KeyDown;
        Closing += MetadataEditorWindow_Closing;
        HeaderText.Text =
            $"Metadata for {Path.GetFileName(chdPath)} (CHD V{snapshot.Version})";
        ApplySnapshot(snapshot, null, null);
    }

    /// <summary>Gets the metadata entries currently displayed in the editor.</summary>
    internal IReadOnlyList<ChdMetadataEntryItem> Entries => _entries;

    /// <summary>Gets the number of successful metadata edits made in this dialog.</summary>
    internal int ChangeCount { get; private set; }

    /// <summary>Gets a value indicating whether any metadata edit was applied.</summary>
    internal bool Changed => ChangeCount > 0;

    /// <summary>Optional test hook replacing the delete confirmation dialog.</summary>
    internal Func<string, Task<MessageBoxResult>>? ConfirmDeleteAsync { get; set; }

    /// <summary>Optional test hook replacing the binary value file picker.</summary>
    internal Func<Task<string?>>? PickValueFileAsync { get; set; }

    /// <summary>Optional test hook replacing the export destination file picker.</summary>
    internal Func<Task<string?>>? PickExportPathAsync { get; set; }

    /// <summary>
    ///     Replaces the displayed entries with <paramref name="snapshot" /> and selects the
    ///     requested tag/index when present.
    /// </summary>
    /// <param name="snapshot">Fresh metadata snapshot.</param>
    /// <param name="selectTag">Tag to select after reloading, or null to select the first entry.</param>
    /// <param name="selectIndex">Occurrence index of <paramref name="selectTag" />.</param>
    private void ApplySnapshot(
        ChdMetadataSnapshot snapshot,
        string? selectTag,
        uint? selectIndex
    )
    {
        _canEdit = snapshot.CanEdit;
        _reloading = true;
        try
        {
            ReadOnlyNoticeText.IsVisible = !_canEdit;
            _entries.Clear();
            foreach (var item in snapshot.Entries)
                _entries.Add(item);

            MetadataGrid.SelectedItem = null;
            var target = selectTag is not null && selectIndex is { } index
                ? snapshot.Entries.FirstOrDefault(entry =>
                    string.Equals(entry.Tag, selectTag, StringComparison.Ordinal)
                    && entry.Index == index
                )
                : null;
            target ??= snapshot.Entries.Count > 0 ? snapshot.Entries[0] : null;
            MetadataGrid.SelectedItem = target;
            if (target is null)
                ClearEditorForNewEntry();
            else
                LoadEntryIntoEditor(target);
        }
        finally
        {
            _reloading = false;
        }

        UpdateEditorState();
    }

    /// <summary>Populates the editor controls from <paramref name="entry" />.</summary>
    /// <param name="entry">Entry selected in the grid.</param>
    private void LoadEntryIntoEditor(ChdMetadataEntryItem entry)
    {
        _selectedEntry = entry;
        _updatingEditor = true;
        try
        {
            TagTextBox.Text = entry.Tag;
            ChecksummedCheckBox.IsChecked = entry.Checksummed;
            if (entry.IsText)
            {
                TextValueRadioButton.IsChecked = true;
                ValueTextBox.Text = entry.GetEditableText();
                _pendingBinaryData = null;
                _pendingBinaryFileName = null;
                ValueFileTextBox.Text = string.Empty;
            }
            else
            {
                FileValueRadioButton.IsChecked = true;
                ValueTextBox.Text = string.Empty;
                _pendingBinaryData = entry.Data;
                _pendingBinaryFileName = null;
                ValueFileTextBox.Text = string.Empty;
            }

            UpdateFileValueHint();
            ShowStatus(_canEdit ? DefaultStatus : ReadOnlyStatus);
        }
        finally
        {
            _updatingEditor = false;
        }

        UpdateEditorState();
    }

    /// <summary>Clears the editor controls for adding a new entry.</summary>
    private void ClearEditorForNewEntry()
    {
        _selectedEntry = null;
        _updatingEditor = true;
        try
        {
            TagTextBox.Text = string.Empty;
            ChecksummedCheckBox.IsChecked = true;
            TextValueRadioButton.IsChecked = true;
            ValueTextBox.Text = string.Empty;
            _pendingBinaryData = null;
            _pendingBinaryFileName = null;
            ValueFileTextBox.Text = string.Empty;
            UpdateFileValueHint();
            ShowStatus(_canEdit ? DefaultStatus : ReadOnlyStatus);
        }
        finally
        {
            _updatingEditor = false;
        }

        UpdateEditorState();
    }

    /// <summary>Updates the binary-value hint for the current mode and pending payload.</summary>
    private void UpdateFileValueHint()
    {
        if (FileValueRadioButton.IsChecked != true)
        {
            FileValueHintText.Text = string.Empty;
            return;
        }

        if (_pendingBinaryData is null)
        {
            FileValueHintText.Text = "Choose a file whose raw bytes will be stored (maximum 64 KiB).";
            return;
        }

        var length = _pendingBinaryData.Length.ToString("N0", CultureInfo.InvariantCulture);
        if (!string.IsNullOrEmpty(_pendingBinaryFileName))
        {
            FileValueHintText.Text =
                $"{_pendingBinaryFileName} ({length} bytes) will be stored.";
        }
        else if (_selectedEntry is { IsText: false })
        {
            FileValueHintText.Text =
                $"Current binary payload: {length} bytes. Choose a file to replace it, or keep it by applying unchanged.";
        }
        else
        {
            FileValueHintText.Text = $"{length} bytes ready.";
        }
    }

    /// <summary>Enables or disables the editor controls for the current state.</summary>
    private void UpdateEditorState()
    {
        var editable = _canEdit && !_busy;
        var editing = _selectedEntry is not null;
        EditorTitleText.Text = editing
            ? $"Replace {_selectedEntry!.Tag} #{_selectedEntry.Index}"
            : "New Metadata Entry";
        ApplyEntryButton.Content = editing ? "_Replace Entry" : "_Add Entry";
        TagTextBox.IsEnabled = editable && !editing;
        TagHintText.Text = editing
            ? "Existing entries keep their tag; delete and add a new entry to rename it."
            : "Exactly 4 printable ASCII characters (for example GAME).";
        ChecksummedCheckBox.IsEnabled = editable;
        TextValueRadioButton.IsEnabled = editable;
        FileValueRadioButton.IsEnabled = editable;
        ValueTextBox.IsEnabled = editable && TextValueRadioButton.IsChecked == true;
        FileValuePanel.IsVisible = FileValueRadioButton.IsChecked == true;
        BrowseValueFileButton.IsEnabled = editable && FileValueRadioButton.IsChecked == true;
        ApplyEntryButton.IsEnabled = editable;
        NewEntryButton.IsEnabled = editable;
        DeleteEntryButton.IsEnabled = editable && editing;
        ExportEntryButton.IsEnabled = editable && editing;
        MetadataGrid.IsEnabled = !_busy;
        CloseButton.IsEnabled = !_busy;
    }

    /// <summary>Shows a status message in the dialog footer.</summary>
    /// <param name="message">Message text.</param>
    /// <param name="error">True to show the message in the error colour.</param>
    private void ShowStatus(string message, bool error = false)
    {
        MetadataStatusText.Text = message;
        MetadataStatusText.Foreground = error ? ErrorBrush : NormalBrush;
    }

    /// <summary>Sets the busy state while a metadata operation runs.</summary>
    /// <param name="busy">True while an operation is running.</param>
    private void SetBusy(bool busy)
    {
        _busy = busy;
        MetadataProgressBar.IsVisible = busy;
        UpdateEditorState();
    }

    /// <summary>Handles list selection changes.</summary>
    /// <param name="sender">Event sender.</param>
    /// <param name="e">Selection event arguments.</param>
    private void MetadataGrid_SelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (_reloading)
            return;

        if (MetadataGrid.SelectedItem is ChdMetadataEntryItem item)
            LoadEntryIntoEditor(item);
        else
            ClearEditorForNewEntry();
    }

    /// <summary>Clears the editor and enters add-entry mode.</summary>
    /// <param name="sender">Event sender.</param>
    /// <param name="e">Click event arguments.</param>
    private void NewEntryButton_Click(object? sender, RoutedEventArgs e)
    {
        if (_busy || !_canEdit)
            return;

        _reloading = true;
        try
        {
            MetadataGrid.SelectedItem = null;
        }
        finally
        {
            _reloading = false;
        }

        ClearEditorForNewEntry();
        TagTextBox.Focus();
    }

    /// <summary>Updates the editor when the value kind switches between text and file.</summary>
    /// <param name="sender">Event sender.</param>
    /// <param name="e">Routed event arguments.</param>
    private void ValueMode_Changed(object? sender, RoutedEventArgs e)
    {
        if (_updatingEditor)
            return;

        UpdateFileValueHint();
        UpdateEditorState();
    }

    /// <summary>Opens a file picker and loads the binary value payload.</summary>
    /// <param name="sender">Event sender.</param>
    /// <param name="e">Click event arguments.</param>
    private async void BrowseValueFileButton_ClickAsync(object? sender, RoutedEventArgs e)
    {
        if (_busy || !_canEdit)
            return;

        string? path;
        if (PickValueFileAsync is { } pickValueFile)
        {
            path = await pickValueFile();
            if (string.IsNullOrEmpty(path))
                return;
        }
        else
        {
            var storage = TopLevel.GetTopLevel(this)?.StorageProvider;
            if (storage is null)
            {
                ShowStatus("The file picker is not available.", true);
                return;
            }

            try
            {
                var files = await storage.OpenFilePickerAsync(
                    new FilePickerOpenOptions
                    {
                        Title = "Select a metadata value file",
                        AllowMultiple = false,
                        FileTypeFilter = [FilePickerFileTypes.All]
                    }
                );
                if (files.Count == 0)
                    return;

                path = files[0].TryGetLocalPath();
            }
            catch (Exception ex)
                when (ex is IOException or UnauthorizedAccessException or ArgumentException
                    or NotSupportedException
                )
            {
                ShowStatus($"Could not read the file: {ex.Message}", true);
                return;
            }

            if (string.IsNullOrEmpty(path))
            {
                ShowStatus(
                    "The selected file is not available on the local file system.",
                    true
                );
                return;
            }
        }

        try
        {
            var info = new FileInfo(path);
            if (!info.Exists)
            {
                ShowStatus("The selected file no longer exists.", true);
                return;
            }

            if (info.Length > ChdMetadataService.MaxEntryBytes)
            {
                ShowStatus(
                    $"The selected file is too large ({info.Length.ToString("N0", CultureInfo.InvariantCulture)} bytes; the maximum is {ChdMetadataService.MaxEntryBytes.ToString("N0", CultureInfo.InvariantCulture)} bytes).",
                    true
                );
                return;
            }

            var data = await File.ReadAllBytesAsync(path);
            if (!ChdMetadataService.TryValidateData(data, out var dataError))
            {
                ShowStatus(dataError ?? "The selected file could not be used.", true);
                return;
            }

            _pendingBinaryData = data;
            _pendingBinaryFileName = Path.GetFileName(path);
            ValueFileTextBox.Text = path;
            UpdateFileValueHint();
            ShowStatus(
                $"Selected {_pendingBinaryFileName} ({data.Length.ToString("N0", CultureInfo.InvariantCulture)} bytes)."
            );
        }
        catch (Exception ex)
            when (ex is IOException or UnauthorizedAccessException or ArgumentException
                or NotSupportedException
            )
        {
            ShowStatus($"Could not read the file: {ex.Message}", true);
        }
    }

    /// <summary>Adds a new entry or replaces the selected entry.</summary>
    /// <param name="sender">Event sender.</param>
    /// <param name="e">Click event arguments.</param>
    private async void ApplyEntryButton_ClickAsync(object? sender, RoutedEventArgs e)
    {
        if (_busy || !_canEdit)
            return;

        var editing = _selectedEntry;
        var tag = editing?.Tag ?? TagTextBox.Text ?? string.Empty;
        if (!ChdMetadataService.TryValidateTag(tag, out var tagError))
        {
            ShowStatus(tagError ?? "The metadata tag is invalid.", true);
            if (editing is null)
                TagTextBox.Focus();
            return;
        }

        byte[] data;
        if (TextValueRadioButton.IsChecked == true)
        {
            if (
                !ChdMetadataService.TryEncodeText(
                    ValueTextBox.Text,
                    out data,
                    out var textError
                )
            )
            {
                ShowStatus(textError ?? "The metadata text is invalid.", true);
                ValueTextBox.Focus();
                return;
            }
        }
        else
        {
            if (_pendingBinaryData is null)
            {
                ShowStatus(
                    "Choose a file whose raw bytes will be stored as the metadata value.",
                    true
                );
                return;
            }

            data = _pendingBinaryData;
        }

        var index =
            editing?.Index
            ?? (uint)
                _entries.Count(entry =>
                    string.Equals(entry.Tag, tag, StringComparison.Ordinal)
                );
        var checksummed = ChecksummedCheckBox.IsChecked == true;
        SetBusy(true);
        ShowStatus(
            editing is null
                ? $"Adding metadata entry {tag}..."
                : $"Replacing metadata entry {tag} (index {index})..."
        );

        try
        {
            var chdPath = _chdPath;
            await Task.Run(() =>
                ChdMetadataService.SetEntry(chdPath, tag, data, index, checksummed)
            );
            ChangeCount++;
            var snapshot = await Task.Run(() => ChdMetadataService.Load(chdPath));
            ApplySnapshot(snapshot, tag, index);
            ShowStatus(
                $"Saved {tag} (index {index}, {data.Length.ToString("N0", CultureInfo.InvariantCulture)} bytes)."
            );
        }
        catch (Exception ex)
            when (ex is InvalidDataException or ArgumentException or IOException
                or UnauthorizedAccessException
            )
        {
            ShowStatus(ex.Message, true);
        }
        finally
        {
            SetBusy(false);
        }
    }

    /// <summary>Deletes the selected metadata entry after confirmation.</summary>
    /// <param name="sender">Event sender.</param>
    /// <param name="e">Click event arguments.</param>
    private async void DeleteEntryButton_ClickAsync(object? sender, RoutedEventArgs e)
    {
        if (_busy || !_canEdit || _selectedEntry is not { } entry)
            return;

        var confirmationMessage =
            $"Delete metadata entry '{entry.Tag}' (index {entry.Index}, {entry.Length.ToString("N0", CultureInfo.InvariantCulture)} bytes)?\n\nThe CHD file will be rewritten with its metadata chain updated.";
        var confirmation =
            ConfirmDeleteAsync is { } confirmDelete
                ? await confirmDelete(confirmationMessage)
                : await MessageBox.ShowAsync(
                    this,
                    confirmationMessage,
                    "Delete metadata",
                    MessageBoxButton.YesNo,
                    MessageBoxImage.Warning
                );
        if (confirmation != MessageBoxResult.Yes || IsBusy)
            return;

        SetBusy(true);
        ShowStatus($"Deleting metadata entry {entry.Tag} (index {entry.Index})...");
        try
        {
            var chdPath = _chdPath;
            await Task.Run(() =>
                ChdMetadataService.DeleteEntry(chdPath, entry.Tag, entry.Index)
            );
            ChangeCount++;
            var snapshot = await Task.Run(() => ChdMetadataService.Load(chdPath));
            ApplySnapshot(snapshot, null, null);
            ShowStatus($"Deleted {entry.Tag} (index {entry.Index}).");
        }
        catch (Exception ex)
            when (ex is InvalidDataException or ArgumentException or IOException
                or UnauthorizedAccessException
            )
        {
            ShowStatus(ex.Message, true);
        }
        finally
        {
            SetBusy(false);
        }
    }

    /// <summary>Exports the selected entry's raw payload to a file.</summary>
    /// <param name="sender">Event sender.</param>
    /// <param name="e">Click event arguments.</param>
    private async void ExportEntryButton_ClickAsync(object? sender, RoutedEventArgs e)
    {
        if (_busy || _selectedEntry is not { } entry)
            return;

        string? path;
        if (PickExportPathAsync is { } pickExportPath)
        {
            path = await pickExportPath();
            if (string.IsNullOrEmpty(path))
                return;
        }
        else
        {
            var storage = TopLevel.GetTopLevel(this)?.StorageProvider;
            if (storage is null)
            {
                ShowStatus("The file picker is not available.", true);
                return;
            }

            try
            {
                var file = await storage.SaveFilePickerAsync(
                    new FilePickerSaveOptions
                    {
                        Title = "Export metadata entry",
                        SuggestedFileName = BuildExportFileName(entry),
                        DefaultExtension = "bin",
                        FileTypeChoices =
                        [
                            new FilePickerFileType("Binary file") { Patterns = ["*.bin"] },
                            FilePickerFileTypes.All
                        ],
                        ShowOverwritePrompt = true
                    }
                );
                if (file is null)
                    return;

                path = file.TryGetLocalPath();
            }
            catch (Exception ex)
                when (ex is IOException or UnauthorizedAccessException or ArgumentException
                    or NotSupportedException
                )
            {
                ShowStatus($"Could not open the save dialog: {ex.Message}", true);
                return;
            }

            if (string.IsNullOrEmpty(path))
            {
                ShowStatus(
                    "The selected destination is not available on the local file system.",
                    true
                );
                return;
            }
        }

        try
        {
            SetBusy(true);
            ShowStatus($"Exporting {entry.Tag} (index {entry.Index})...");
            try
            {
                var chdPath = _chdPath;
                var data = await Task.Run(() =>
                    ChdMetadataService.ReadEntry(chdPath, entry.Tag, entry.Index)
                );
                await File.WriteAllBytesAsync(path, data);
                ShowStatus(
                    $"Exported {entry.Tag} (index {entry.Index}, {data.Length.ToString("N0", CultureInfo.InvariantCulture)} bytes) to {Path.GetFileName(path)}."
                );
            }
            finally
            {
                SetBusy(false);
            }
        }
        catch (Exception ex)
            when (ex is InvalidDataException or ArgumentException or IOException
                or UnauthorizedAccessException
            )
        {
            ShowStatus(ex.Message, true);
        }
    }

    /// <summary>Builds a safe default file name for an exported metadata entry.</summary>
    /// <param name="entry">Entry being exported.</param>
    /// <returns>The suggested file name.</returns>
    private static string BuildExportFileName(ChdMetadataEntryItem entry)
    {
        var tag = entry.Tag.Trim();
        if (tag.Length == 0)
            tag = "metadata";

        var invalidChars = Path.GetInvalidFileNameChars();
        var builder = new StringBuilder(tag.Length);
        foreach (var ch in tag)
            builder.Append(invalidChars.Contains(ch) ? '_' : ch);

        return $"{builder}_{entry.Index}.bin";
    }

    /// <summary>Closes the dialog when no metadata write is running.</summary>
    /// <param name="sender">Event sender.</param>
    /// <param name="e">Click event arguments.</param>
    private void CloseButton_Click(object? sender, RoutedEventArgs e)
    {
        if (_busy)
            return;

        Close();
    }

    /// <summary>Prevents closing while a CHD rewrite is still running.</summary>
    /// <param name="sender">Event sender.</param>
    /// <param name="e">Closing event arguments.</param>
    private void MetadataEditorWindow_Closing(object? sender, WindowClosingEventArgs e)
    {
        if (!_busy)
            return;

        e.Cancel = true;
        ShowStatus(
            "A metadata update is still running; wait for it to finish before closing.",
            true
        );
    }

    /// <summary>Handles Escape and the F8 screenshot hotkey.</summary>
    /// <param name="sender">Event sender.</param>
    /// <param name="e">Key event arguments.</param>
    private void MetadataEditorWindow_KeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.F8)
        {
            ScreenshotService.CaptureAndLog(this);
            e.Handled = true;
            return;
        }

        if (e.Key == Key.Escape && !_busy)
        {
            Close();
            e.Handled = true;
        }
    }
}

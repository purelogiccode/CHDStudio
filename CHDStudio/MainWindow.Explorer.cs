using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using System.Text;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using CHDSharp;
using CHDSharp.Models;
using CHDStudio.Dialogs;
using CHDStudio.Models;
using CHDStudio.Services;
using CHDStudio.Utilities;
using VideoGameFileSystemParser.Models;

namespace CHDStudio;

/// <summary>
///     Explorer tab: opens a CHD image, parses its file system with the selected
///     VideoGameFileSystemParser console parser, and lets the user browse and extract its contents.
/// </summary>
[SuppressMessage(
    "ReSharper",
    "UnusedParameter.Local",
    Justification = "Event handler signatures are fixed by Avalonia."
)]
[SuppressMessage(
    "ReSharper",
    "UnusedMember.Local",
    Justification = "Event handlers are referenced from XAML."
)]
internal partial class MainWindow
{
    private const string ExplorerTempFolderName = "Explorer";

    private readonly CancellationTokenSource _explorerCts = new();
    private readonly Lock _explorerLock = new();

    // Serializes explorer use with explorer retirement: the container is only disposed once any
    // in-flight background read or extraction using it has finished.
    private readonly SemaphoreSlim _explorerUseLock = new(1, 1);

    // Serializes whole open/replace operations so two overlapping opens cannot leak the
    // ChdExplorerService that loses the race.
    private readonly SemaphoreSlim _explorerOpenLock = new(1, 1);

    /// <summary>Set when the window has closed and no new explorer may be assigned.</summary>
    private bool _explorerDisposed;

    /// <summary>Directory currently shown in the Explorer grid (root is <c>"/"</c>).</summary>
    private string _explorerCurrentPath = "/";

    /// <summary>Set once the tab controls exist and the parser list is bound.</summary>
    private bool _explorerInitialized;

    /// <summary>Prevents an auto-selected parser from triggering a second open of the same image.</summary>
    private bool _explorerAutoSelectingParser;

    /// <summary>Whether the log column is currently collapsed for the Explorer tab.</summary>
    private bool _explorerLayoutActive;

    /// <summary>Whether the Explorer tab is running an open, load or extraction operation.</summary>
    private bool _explorerBusy;

    /// <summary>Log column width saved before the Explorer tab collapsed it.</summary>
    private GridLength _explorerSavedLogWidth = new(1, GridUnitType.Star);

    /// <summary>Splitter column width saved before the Explorer tab collapsed it.</summary>
    private GridLength _explorerSavedSplitterWidth = new(10);

    /// <summary>Display name of the parser the open image was parsed with, for status messages.</summary>
    private string _explorerParserName = string.Empty;

    /// <summary>The explorer for the image currently open, or <see langword="null" /> when none is.</summary>
    private ChdExplorerService? _explorerService;

    /// <summary>
    ///     Binds the parser drop-down and wires window lifetime events. Called from the main
    ///     constructor once every named control exists.
    /// </summary>
    private void InitializeExplorerTab()
    {
        // Three registry rows map to GenericIsoRaw2352; keep one row per enum value (the last
        // occurrence carries the generic "ISO RAW 2352" name).
        ExplorerParserComboBox.ItemsSource = ConsoleTypeRegistry.All
            .GroupBy(static entry => entry.Type)
            .Select(static group => group.Last())
            .ToList();

        // PlayStation (Auto) is the best default: it parses ISO 9660 on both CD and DVD CHDs,
        // where the plain ISO 9660 parser needs a CD track table that DVD images do not have.
        ExplorerParserComboBox.SelectedItem =
            ConsoleTypeRegistry.All.FirstOrDefault(static entry => entry.Type == ConsoleType.PlayStation
            );

        Closed += (_, _) => DisposeExplorer();
        _explorerInitialized = true;
        UpdateExplorerUiState();
    }

    /// <summary>
    ///     Collapses the log column (and its splitter) while the Explorer tab is active so the
    ///     browser uses the full window width, and restores the saved widths afterwards.
    /// </summary>
    /// <param name="explorerActive">Whether the Explorer tab is the selected tab.</param>
    private void SetExplorerLayout(bool explorerActive)
    {
        if (explorerActive == _explorerLayoutActive) return;

        var columns = ContentColumnsGrid.ColumnDefinitions;
        if (explorerActive)
        {
            _explorerSavedSplitterWidth = columns[1].Width;
            _explorerSavedLogWidth = columns[2].Width;
            columns[1].Width = new GridLength(0);
            columns[2].Width = new GridLength(0);
            LogSplitter.IsVisible = false;

            // A zero-width column alone still lets the unclipped log control draw over the tab at
            // the window edge, so the panel itself is hidden while the Explorer tab is active.
            LogPanelBorder.IsVisible = false;
        }
        else
        {
            columns[1].Width = _explorerSavedSplitterWidth;
            columns[2].Width = _explorerSavedLogWidth;
            LogSplitter.IsVisible = true;
            LogPanelBorder.IsVisible = true;
        }

        _explorerLayoutActive = explorerActive;
    }

    /// <summary>
    ///     Writes the Explorer tab instructions to the activity log when the tab is selected.
    /// </summary>
    private void DisplayExplorerInstructionsInLog()
    {
        LogMessage($"Welcome to {AppConfig.ApplicationName}. (Explorer Mode)");
        LogMessage("Open a CHD image, then choose the file system parser matching its console/system.");
        LogMessage("Double-click a folder to browse it; double-click a file to extract and open it.");
        LogMessage("--- Ready to explore ---");
    }

    /// <summary>
    ///     Opens a CHD file picker and loads the selected image into the Explorer tab.
    /// </summary>
    // ReSharper disable once UnusedMember.Local
    private async void BrowseExplorerChdButton_ClickAsync(object? sender, RoutedEventArgs e)
    {
        try
        {
            var storageProvider = GetTopLevel(this)?.StorageProvider;
            if (storageProvider is null) return;

            var files = await storageProvider.OpenFilePickerAsync(
                new FilePickerOpenOptions
                {
                    Title = "Select a CHD image to explore",
                    AllowMultiple = false,
                    FileTypeFilter =
                    [
                        new FilePickerFileType("CHD image") { Patterns = new[] { "*.chd" } },
                        FilePickerFileTypes.All
                    ]
                }
            );

            if (files.Count == 0) return;

            var chdPath = files[0].TryGetLocalPath();
            if (string.IsNullOrEmpty(chdPath))
            {
                ExplorerStatusTextBlock.Text = "The selected file is not available on the local file system.";
                return;
            }

            ExplorerChdPathTextBox.Text = chdPath;
            await OpenExplorerChdAsync(chdPath, autoDetectPlatform: true);
        }
        catch (Exception ex)
        {
            LogError($"Explorer: failed to open the CHD file picker: {ex.Message}", ex);
            ShowError($"Failed to open the CHD file picker: {ex.Message}");
        }
    }

    /// <summary>
    ///     Re-parses the open image when the user picks a different file system parser.
    /// </summary>
    // ReSharper disable once UnusedMember.Local
    private async void ExplorerParserComboBox_SelectionChangedAsync(object? sender, SelectionChangedEventArgs e)
    {
        try
        {
            if (!_explorerInitialized || _explorerAutoSelectingParser) return;

            var chdPath = ExplorerChdPathTextBox.Text;
            if (string.IsNullOrEmpty(chdPath)) return;

            await OpenExplorerChdAsync(chdPath, autoDetectPlatform: false);
        }
        catch (Exception ex)
        {
            LogError($"Explorer: failed to re-parse the open image: {ex.Message}", ex);
            ExplorerStatusTextBlock.Text = $"Failed to re-parse the open image: {ex.Message}";
        }
    }

    /// <summary>
    ///     Navigates one directory level up in the open image.
    /// </summary>
    // ReSharper disable once UnusedMember.Local
    private async void ExplorerUpButton_ClickAsync(object? sender, RoutedEventArgs e)
    {
        try
        {
            if (string.Equals(_explorerCurrentPath, "/", StringComparison.Ordinal)) return;

            await LoadExplorerDirectoryAsync(GetExplorerParentPath(_explorerCurrentPath));
        }
        catch (Exception ex)
        {
            LogError($"Explorer: failed to navigate up: {ex.Message}", ex);
        }
    }

    /// <summary>
    ///     Enters a directory or extracts and opens a file on double-click.
    /// </summary>
    // ReSharper disable once UnusedMember.Local
    private async void ExplorerEntriesDataGrid_DoubleTappedAsync(object? sender, TappedEventArgs e)
    {
        try
        {
            if (ExplorerEntriesDataGrid.SelectedItem is not ChdExplorerItem item) return;

            if (item.IsDirectory)
            {
                await LoadExplorerDirectoryAsync(item.Entry.FullPath);
            }
            else
            {
                await ExtractAndOpenExplorerFileAsync(item);
            }
        }
        catch (Exception ex)
        {
            LogError($"Explorer: double-click action failed: {ex.Message}", ex);
        }
    }

    /// <summary>
    ///     Keeps the Extract button state in sync with the grid selection.
    /// </summary>
    // ReSharper disable once UnusedMember.Local
    private void ExplorerEntriesDataGrid_SelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        ExplorerExtractButton.IsEnabled =
            _explorerService is not null && ExplorerEntriesDataGrid.SelectedItem is ChdExplorerItem;
    }

    /// <summary>
    ///     Extracts the selected entry (file or directory) to a folder chosen by the user.
    /// </summary>
    // ReSharper disable once UnusedMember.Local
    private async void ExplorerExtractButton_ClickAsync(object? sender, RoutedEventArgs e)
    {
        try
        {
            if (ExplorerEntriesDataGrid.SelectedItem is not ChdExplorerItem item) return;

            var destination = await SelectFolderAsync($"Select the folder to extract '{item.Name}' to");
            if (string.IsNullOrEmpty(destination)) return;

            // Never replace an existing file or folder of the same name: extract into a numbered
            // subfolder instead, the same isolation the Extraction tab applies. Otherwise a disc's
            // GAME.BIN could silently overwrite the original image it was converted from.
            var targetPath = Path.Combine(destination, item.Name);
            if (File.Exists(targetPath) || Directory.Exists(targetPath))
            {
                destination = PathUtils.ReserveFreeSubdirectory(destination, item.Name);
                Directory.CreateDirectory(destination);
                LogMessage(
                    $"Explorer: '{item.Name}' already exists in the chosen folder; extracting into '{Path.GetFileName(destination)}' instead."
                );
            }

            SetExplorerBusy(true, $"Extracting {item.Name}...");
            try
            {
                var extractedPath = await ExtractExplorerEntryAsync(item, destination, _explorerCts.Token);
                if (extractedPath is null) return;

                LogMessage($"Explorer: extracted '{item.Name}' to '{extractedPath}'.");
                ExplorerStatusTextBlock.Text = $"Extracted: {extractedPath}";
            }
            finally
            {
                SetExplorerBusy(false, null);
            }
        }
        catch (OperationCanceledException)
        {
            // Window is closing; nothing to report.
        }
        catch (Exception ex)
        {
            LogError($"Explorer: extraction failed: {ex.Message}", ex);
            ShowError($"Failed to extract the selected item: {ex.Message}");
        }
    }

    /// <summary>
    ///     Opens (or re-opens) a CHD image with the parser currently selected in the drop-down.
    ///     Open operations are serialized so overlapping calls cannot leak the service that loses
    ///     the race.
    /// </summary>
    /// <param name="chdPath">Path of the CHD image to open.</param>
    /// <param name="autoDetectPlatform">True to detect the platform and preselect its parser.</param>
    private async Task OpenExplorerChdAsync(string chdPath, bool autoDetectPlatform = true)
    {
        await _explorerOpenLock.WaitAsync();
        try
        {
            await OpenExplorerChdCoreAsync(chdPath, autoDetectPlatform);
        }
        finally
        {
            _explorerOpenLock.Release();
        }
    }

    /// <summary>
    ///     Opens a CHD image and installs the resulting explorer, retiring any previous one.
    /// </summary>
    /// <param name="chdPath">Path of the CHD image to open.</param>
    /// <param name="autoDetectPlatform">True to detect the platform and preselect its parser.</param>
    private async Task OpenExplorerChdCoreAsync(string chdPath, bool autoDetectPlatform)
    {
        var headerCheck = await Task.Run(
            () =>
            {
                var error = Chd.ReadHeader(chdPath, out var header);
                return (Error: error, Header: header);
            },
            _explorerCts.Token
        );
        if (headerCheck.Error == ChdError.Chderrnone && headerCheck.Header?.HasParent == true)
        {
            var childMessage =
                "This is a child (differential) CHD. The Explorer needs its parent data; use the Recompress tab to consolidate it into a standalone CHD first.";
            ExplorerStatusTextBlock.Text = childMessage;
            LogWarning($"Explorer: {childMessage}");
            ShowError(childMessage);
            return;
        }

        if (autoDetectPlatform)
        {
            var detection = await Task.Run(
                () => ChdPlatformMapping.TryDetect(chdPath),
                _explorerCts.Token
            );
            if (detection is not null)
            {
                LogMessage($"Explorer: detected {detection}");
                var detectedType = ChdPlatformMapping.ToConsoleType(detection.Platform);
                var parserItems =
                    ExplorerParserComboBox.ItemsSource?.Cast<ConsoleTypeInfo>().ToList()
                    ?? ConsoleTypeRegistry.All
                        .GroupBy(static entry => entry.Type)
                        .Select(static group => group.Last())
                        .ToList();
                var detectedParser = detectedType is { } type
                    ? parserItems.FirstOrDefault(entry => entry.Type == type)
                    : null;
                if (
                    detectedParser is not null
                    && !ReferenceEquals(ExplorerParserComboBox.SelectedItem, detectedParser)
                )
                {
                    _explorerAutoSelectingParser = true;
                    ExplorerParserComboBox.SelectedItem = detectedParser;
                    _explorerAutoSelectingParser = false;
                }
            }
        }

        var parser = ExplorerParserComboBox.SelectedItem as ConsoleTypeInfo;
        var consoleType = parser?.Type ?? ConsoleType.GenericIso9660;
        var parserName = parser?.DisplayName ?? consoleType.ToString();

        if (!TryGetExplorerInspectionOptions(out var inspectionOptions, out var optionsError))
        {
            var message = optionsError ?? "The Explorer cache settings are not valid.";
            ExplorerStatusTextBlock.Text = message;
            LogWarning($"Explorer: {message}");
            ShowError(message);
            return;
        }

        await RetireExplorerAsync();

        ExplorerInfoTextBox.Text = string.Empty;

        SetExplorerBusy(true, $"Opening '{Path.GetFileName(chdPath)}' as {parserName}...");
        LogMessage($"Explorer: opening '{chdPath}' with the {parserName} parser...");

        ChdExplorerService? service = null;
        string? error;
        try
        {
            var token = _explorerCts.Token;
            (service, error) = await Task.Run(
                () =>
                {
                    var opened = ChdExplorerService.TryOpen(
                        chdPath,
                        consoleType,
                        inspectionOptions,
                        out var openError
                    );
                    return (opened, openError);
                },
                token
            );
        }
        catch (OperationCanceledException)
        {
            return;
        }
        catch (Exception ex)
        {
            error = ex.Message;
        }
        finally
        {
            SetExplorerBusy(false, null);
        }

        if (service is null)
        {
            lock (_explorerLock)
            {
                _explorerService = null;
            }

            ExplorerEntriesDataGrid.ItemsSource = null;
            _explorerCurrentPath = "/";
            ExplorerInfoTextBox.Text = string.Empty;
            UpdateExplorerUiState();

            var message =
                $"Could not parse '{Path.GetFileName(chdPath)}' as {parserName} ({error}). Try another file system parser.";
            ExplorerStatusTextBlock.Text = message;
            LogError($"Explorer: {message}");
            ShowError(message);
            return;
        }

        var disposeNewService = false;
        lock (_explorerLock)
        {
            if (_explorerDisposed)
            {
                disposeNewService = true;
            }
            else
            {
                _explorerService = service;
            }
        }

        if (disposeNewService)
        {
            service.Dispose();
            return;
        }

        _explorerParserName = parserName;
        ExplorerInfoTextBox.Text = service.InfoReport;
        LogMessage(
            $"Explorer: parsed as {parserName} - volume '{service.VolumeName}' ({ChdExplorerItem.FormatSize(service.VolumeSize)})."
        );
        LogMessage($"Explorer: {service.CacheStatus}.");
        if (!string.IsNullOrEmpty(service.InspectionError))
        {
            LogWarning(
                $"Explorer: inspection tools unavailable: {service.InspectionError}"
            );
        }
        else if (
            inspectionOptions.PreloadInMemory
            && service.Inspection is { IsPrecached: false }
        )
        {
            LogMessage($"Explorer: {service.Inspection.PreloadStatus}.");
        }

        await LoadExplorerDirectoryAsync("/");
    }

    /// <summary>
    ///     Loads a directory of the open image into the grid.
    /// </summary>
    /// <param name="internalPath">Directory path inside the image.</param>
    private async Task LoadExplorerDirectoryAsync(string internalPath)
    {
        CancellationToken token;
        try
        {
            token = _explorerCts.Token;
        }
        catch (ObjectDisposedException)
        {
            return;
        }

        SetExplorerBusy(true, $"Loading {internalPath}...");
        try
        {
            var entries = await UseExplorerAsync(service => service.ListDirectory(internalPath), token);
            if (entries is null) return;

            var items = entries
                .Select(ChdExplorerItem.FromEntry)
                .OrderByDescending(static item => item.IsDirectory)
                .ThenBy(static item => item.Name, StringComparer.OrdinalIgnoreCase)
                .ToList();

            ExplorerEntriesDataGrid.ItemsSource = items;
            _explorerCurrentPath = internalPath;
            UpdateExplorerUiState();
            ExplorerStatusTextBlock.Text =
                $"{items.Count} item(s) - parsed as {_explorerParserName} - volume '{_explorerService?.VolumeName}'";
        }
        catch (OperationCanceledException)
        {
            // Window is closing or the image was replaced; nothing to report.
        }
        catch (Exception ex)
        {
            LogError($"Explorer: failed to list '{internalPath}': {ex.Message}", ex);
            ExplorerStatusTextBlock.Text = $"Failed to list '{internalPath}': {ex.Message}";
        }
        finally
        {
            SetExplorerBusy(false, null);
        }
    }

    /// <summary>
    ///     Extracts a file entry to a temp folder and opens it with the OS default application.
    /// </summary>
    /// <param name="item">The file row to open.</param>
    private async Task ExtractAndOpenExplorerFileAsync(ChdExplorerItem item)
    {
        var tempDirectory = Path.Combine(
            Path.GetTempPath(),
            AppConfig.ApplicationName,
            ExplorerTempFolderName,
            Guid.NewGuid().ToString("N")
        );

        var extracted = false;
        Process? openedProcess = null;
        try
        {
            SetExplorerBusy(true, $"Extracting {item.Name}...");
            var extractedPath = await ExtractExplorerEntryAsync(item, tempDirectory, _explorerCts.Token);
            if (extractedPath is null) return;

            extracted = true;
            var pathToOpen = extractedPath;
            await Dispatcher.UIThread.InvokeAsync(() =>
                {
                    openedProcess = Process.Start(
                        new ProcessStartInfo(pathToOpen) { UseShellExecute = true }
                    );
                }
            );

            LogMessage($"Explorer: extracted '{item.Name}' and opened it with the default application.");
            ExplorerStatusTextBlock.Text = $"Opened: {item.Name}";
        }
        catch (OperationCanceledException)
        {
            // Window is closing; nothing to report.
        }
        catch (Exception ex)
        {
            LogError($"Explorer: failed to extract/open '{item.Name}': {ex.Message}", ex);
            ShowError($"Failed to extract and open '{item.Name}': {ex.Message}");
        }
        finally
        {
            SetExplorerBusy(false, null);
            ScheduleExplorerTempCleanup(tempDirectory, openedProcess, extracted);
        }
    }

    /// <summary>
    ///     Extracts an entry to a destination directory while holding the explorer lease.
    /// </summary>
    /// <param name="item">The entry to extract.</param>
    /// <param name="destinationDirectory">Local directory that receives the entry.</param>
    /// <param name="token">Cancellation token.</param>
    /// <returns>The extracted path, or <see langword="null" /> when the explorer was retired.</returns>
    private async Task<string?> ExtractExplorerEntryAsync(
        ChdExplorerItem item,
        string destinationDirectory,
        CancellationToken token
    )
    {
        Directory.CreateDirectory(destinationDirectory);
        var progress = new Progress<double>(value => ExplorerProgressBar.Value = value * 100);
        return await UseExplorerAsync(
            service => service.ExtractEntry(item.Entry, destinationDirectory, progress, token),
            token
        );
    }

    /// <summary>
    ///     Runs an explorer operation on the thread pool while holding the explorer lease, so the
    ///     container cannot be disposed mid-read. Returns <see langword="null" /> when no image is open.
    /// </summary>
    /// <typeparam name="T">Result type of the operation.</typeparam>
    /// <param name="action">The operation to run.</param>
    /// <param name="token">Cancellation token.</param>
    /// <returns>The operation result, or the default value when no explorer is open.</returns>
    private async Task<T?> UseExplorerAsync<T>(Func<ChdExplorerService, T> action, CancellationToken token)
    {
        await _explorerUseLock.WaitAsync(token);
        try
        {
            ChdExplorerService? service;
            lock (_explorerLock)
            {
                service = _explorerService;
            }

            if (service is null) return default;

            return await Task.Run(() => action(service), token);
        }
        finally
        {
            _explorerUseLock.Release();
        }
    }

    /// <summary>
    ///     Disposes the explorer currently open, waiting for any in-flight operation to finish.
    /// </summary>
    private async Task RetireExplorerAsync()
    {
        ChdExplorerService? previous;
        lock (_explorerLock)
        {
            previous = _explorerService;
            _explorerService = null;
        }

        if (previous is null) return;

        await _explorerUseLock.WaitAsync();
        try
        {
            previous.Dispose();
        }
        catch (Exception ex)
        {
            LogError($"Explorer: failed to close the previous image: {ex.Message}", ex);
        }
        finally
        {
            _explorerUseLock.Release();
        }
    }

    /// <summary>
    ///     Disposes the explorer open when the window closes, waiting for any in-flight operation to
    ///     finish, then releases the explorer synchronization objects.
    /// </summary>
    private void DisposeExplorer()
    {
        ChdExplorerService? service;
        lock (_explorerLock)
        {
            _explorerDisposed = true;
            service = _explorerService;
            _explorerService = null;
        }

        _explorerCts.Cancel();

        _ = Task.Run(async () =>
            {
                try
                {
                    if (service is not null)
                    {
                        await _explorerUseLock.WaitAsync();
                        try
                        {
                            service.Dispose();
                        }
                        catch
                        {
                            /* process is shutting down */
                        }
                        finally
                        {
                            _explorerUseLock.Release();
                        }
                    }
                }
                catch (ObjectDisposedException)
                {
                    // Already disposed.
                }
                finally
                {
                    _explorerCts.Dispose();

                    // _explorerUseLock is deliberately not disposed: RetireExplorerAsync may be
                    // waiting on it, and disposing it there would throw and leak the previous
                    // service. One semaphore at shutdown is harmless.
                }
            }
        );
    }

    /// <summary>
    ///     Opens the metadata editor for the CHD selected in the Explorer tab. The Explorer is
    ///     retired first so CHDSharp's atomic metadata rewrite can replace the file without a
    ///     handle conflict, and the image is re-opened afterwards to show the updated metadata.
    /// </summary>
    /// <param name="sender">Event sender.</param>
    /// <param name="e">Click event arguments.</param>
    // ReSharper disable once UnusedMember.Local
    private async void ExplorerMetadataButton_ClickAsync(object? sender, RoutedEventArgs e)
    {
        var chdPath = ExplorerChdPathTextBox.Text;
        if (string.IsNullOrWhiteSpace(chdPath) || !File.Exists(chdPath))
        {
            ShowError("Select an existing CHD image before editing its metadata.");
            return;
        }

        try
        {
            SetExplorerBusy(true, "Loading metadata...");
            ChdMetadataSnapshot snapshot;
            try
            {
                snapshot = await Task.Run(
                    () => ChdMetadataService.Load(chdPath),
                    _explorerCts.Token
                );
            }
            catch (OperationCanceledException)
            {
                return;
            }
            catch (Exception ex)
                when (ex is InvalidDataException or IOException or UnauthorizedAccessException
                    or ArgumentException
                )
            {
                LogMessage(
                    $" Explorer: cannot open metadata editor for '{Path.GetFileName(chdPath)}': {ex.Message}"
                );
                ShowError($"Could not open the metadata editor:\n\n{ex.Message}");
                return;
            }

            await RetireExplorerAsync();
            var dialog = new MetadataEditorWindow(chdPath, snapshot);
            await dialog.ShowDialog(this);

            if (dialog.Changed)
            {
                LogMessage(
                    $"Explorer: updated metadata for '{Path.GetFileName(chdPath)}' ({dialog.ChangeCount} change(s))."
                );
                UpdateStatusBarMessage("Metadata updated");
            }

            if (File.Exists(chdPath))
                await OpenExplorerChdAsync(chdPath, autoDetectPlatform: false);
        }
        catch (OperationCanceledException)
        {
            // Window is closing; nothing to report.
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            LogError($"Explorer: metadata editor failed: {ex.Message}", ex);
            ShowError($"The metadata editor failed: {ex.Message}");
        }
        finally
        {
            SetExplorerBusy(false, null);
        }
    }

    /// <summary>
    ///     Returns whether the Explorer tab has a local CHD path whose metadata can be edited.
    /// </summary>
    /// <returns>True when a local CHD file is selected.</returns>
    private bool IsExplorerMetadataAvailable()
    {
        var path = ExplorerChdPathTextBox.Text;
        return !string.IsNullOrWhiteSpace(path) && File.Exists(path);
    }

    /// <summary>Parses the Explorer cache and preload controls into inspection options.</summary>
    /// <param name="options">Receives the validated options on success.</param>
    /// <param name="error">Receives a user-facing error, or null on success.</param>
    /// <returns>True when the settings are valid.</returns>
    private bool TryGetExplorerInspectionOptions(
        out ChdInspectionOptions options,
        out string? error
    )
    {
        return ChdInspectionOptions.TryParse(
            ExplorerCacheHunksTextBox.Text,
            ExplorerPreloadCheckBox.IsChecked == true,
            ExplorerPreloadLimitMbTextBox.Text,
            out options,
            out error
        );
    }

    /// <summary>Opens the CD/GD-ROM sector inspector for the open image.</summary>
    /// <param name="sender">Event sender.</param>
    /// <param name="e">Click event arguments.</param>
    private async void ExplorerSectorInspectorButton_ClickAsync(object? sender, RoutedEventArgs e)
    {
        try
        {
            var inspection = _explorerService?.Inspection;
            if (inspection is null)
            {
                ShowError("Open a CD or GD-ROM image before using the sector inspector.");
                return;
            }

            var dialog = new SectorInspectorWindow(inspection);
            await dialog.ShowDialog(this);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            LogError($"Explorer: sector inspector failed: {ex.Message}", ex);
            ShowError($"The sector inspector failed: {ex.Message}");
        }
    }

    /// <summary>Opens the developer hunk viewer for the open image.</summary>
    /// <param name="sender">Event sender.</param>
    /// <param name="e">Click event arguments.</param>
    private async void ExplorerHunkViewerButton_ClickAsync(object? sender, RoutedEventArgs e)
    {
        try
        {
            var inspection = _explorerService?.Inspection;
            if (inspection is null)
            {
                ShowError("Open a CHD image before using the hunk viewer.");
                return;
            }

            var dialog = new HunkInspectorWindow(inspection);
            await dialog.ShowDialog(this);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            LogError($"Explorer: hunk viewer failed: {ex.Message}", ex);
            ShowError($"The hunk viewer failed: {ex.Message}");
        }
    }

    /// <summary>Copies the human-readable TOC summary of the open CD/GD-ROM image.</summary>
    /// <param name="sender">Event sender.</param>
    /// <param name="e">Click event arguments.</param>
    private async void ExplorerCopyTocButton_ClickAsync(object? sender, RoutedEventArgs e)
    {
        try
        {
            var token = _explorerCts.Token;
            var toc = await UseExplorerAsync(
                service =>
                    service.Inspection is { } inspection && (inspection.IsCd || inspection.IsGdRom)
                        ? inspection.ExportToc()
                        : null,
                token
            );
            if (string.IsNullOrEmpty(toc))
            {
                ShowError("The open image has no CD/GD-ROM track metadata to export.");
                return;
            }

            var clipboard = GetTopLevel(this)?.Clipboard;
            if (clipboard is null)
            {
                ShowError("The clipboard is not available.");
                return;
            }

            await clipboard.SetTextAsync(toc);
            LogMessage("Explorer: copied the CD/GD-ROM TOC summary to the clipboard.");
            ExplorerStatusTextBlock.Text = "Copied the TOC summary to the clipboard.";
        }
        catch (OperationCanceledException)
        {
            // Window is closing; nothing to report.
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            LogError($"Explorer: failed to copy the TOC: {ex.Message}", ex);
            ShowError($"Failed to copy the TOC: {ex.Message}");
        }
    }

    /// <summary>Exports a cdrdao TOC descriptor for the open CD/GD-ROM image.</summary>
    /// <param name="sender">Event sender.</param>
    /// <param name="e">Click event arguments.</param>
    private async void ExplorerExportTocButton_ClickAsync(object? sender, RoutedEventArgs e)
    {
        try
        {
            var storageProvider = GetTopLevel(this)?.StorageProvider;
            if (storageProvider is null)
            {
                ShowError("The file picker is not available.");
                return;
            }

            var chdPath = ExplorerChdPathTextBox.Text;
            var baseName = string.IsNullOrWhiteSpace(chdPath)
                ? "disc"
                : Path.GetFileNameWithoutExtension(chdPath);
            var file = await storageProvider.SaveFilePickerAsync(
                new FilePickerSaveOptions
                {
                    Title = "Export TOC descriptor",
                    SuggestedFileName = baseName + FileExtensions.Toc,
                    DefaultExtension = "toc",
                    FileTypeChoices =
                    [
                        new FilePickerFileType("TOC descriptor") { Patterns = ["*.toc"] },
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
                ShowError("The selected destination is not available on the local file system.");
                return;
            }

            if (string.IsNullOrEmpty(Path.GetExtension(path)))
                path += FileExtensions.Toc;

            var binName = Path.GetFileNameWithoutExtension(path) + FileExtensions.Bin;
            var token = _explorerCts.Token;
            var toc = await UseExplorerAsync(
                service =>
                    service.Inspection is { } inspection && (inspection.IsCd || inspection.IsGdRom)
                        ? inspection.GenerateTocFileContents(binName)
                        : null,
                token
            );
            if (toc is null)
            {
                ShowError("The open image has no CD/GD-ROM track metadata to export.");
                return;
            }

            await File.WriteAllTextAsync(path, toc, new UTF8Encoding(false), token);
            LogMessage($"Explorer: exported TOC descriptor to '{path}'.");
            ExplorerStatusTextBlock.Text = $"Exported TOC: {path}";
        }
        catch (OperationCanceledException)
        {
            // Window is closing; nothing to report.
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            LogError($"Explorer: failed to export the TOC: {ex.Message}", ex);
            ShowError($"Failed to export the TOC: {ex.Message}");
        }
    }

    /// <summary>Applies the Explorer cache and preload settings to the open image.</summary>
    /// <param name="sender">Event sender.</param>
    /// <param name="e">Click event arguments.</param>
    private async void ExplorerApplyCacheButton_ClickAsync(object? sender, RoutedEventArgs e)
    {
        try
        {
            if (!TryGetExplorerInspectionOptions(out var options, out var error))
            {
                ShowError(error ?? "The Explorer cache settings are not valid.");
                return;
            }

            var token = _explorerCts.Token;
            var status = await UseExplorerAsync(
                service =>
                {
                    service.Inspection?.ApplyOptions(options);
                    return service.CacheStatus;
                },
                token
            );
            if (status is null)
            {
                ShowError("Open a CHD image before applying cache settings.");
                return;
            }

            LogMessage($"Explorer: {status}.");
            ExplorerStatusTextBlock.Text = $"Cache settings applied: {status}";
        }
        catch (OperationCanceledException)
        {
            // Window is closing; nothing to report.
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            LogError($"Explorer: failed to apply cache settings: {ex.Message}", ex);
            ShowError($"Failed to apply cache settings: {ex.Message}");
        }
    }

    /// <summary>Updates the inspection tool and cache control state for the open image.</summary>
    /// <param name="busy">Whether an Explorer operation is running.</param>
    private void UpdateExplorerToolButtons(bool busy)
    {
        var inspection = _explorerService?.Inspection;
        var hasInspection = inspection is not null;
        var isCd = hasInspection && (inspection!.IsCd || inspection.IsGdRom);
        ExplorerSectorInspectorButton.IsEnabled = !busy && isCd;
        ExplorerHunkViewerButton.IsEnabled = !busy && hasInspection;
        ExplorerCopyTocButton.IsEnabled = !busy && isCd;
        ExplorerExportTocButton.IsEnabled = !busy && isCd;
        ExplorerApplyCacheButton.IsEnabled = !busy && hasInspection;
        ExplorerCacheHunksTextBox.IsEnabled = !busy;
        ExplorerPreloadCheckBox.IsEnabled = !busy;
        ExplorerPreloadLimitMbTextBox.IsEnabled = !busy;
    }

    /// <summary>
    ///     Updates the navigation bar and action button state for the current path and selection.
    /// </summary>
    private void UpdateExplorerUiState()
    {
        ExplorerPathTextBlock.Text = $"Current Path: {_explorerCurrentPath}";
        ExplorerUpButton.IsEnabled =
            !string.Equals(_explorerCurrentPath, "/", StringComparison.Ordinal) && _explorerService is not null;
        ExplorerExtractButton.IsEnabled =
            _explorerService is not null && ExplorerEntriesDataGrid.SelectedItem is ChdExplorerItem;
        ExplorerMetadataButton.IsEnabled = !_explorerBusy && IsExplorerMetadataAvailable();
        UpdateExplorerToolButtons(_explorerBusy);
    }

    /// <summary>
    ///     Toggles the Explorer tab's busy state while an open/load/extract operation runs.
    /// </summary>
    /// <param name="busy">Whether an operation is running.</param>
    /// <param name="status">Optional status message to show.</param>
    private void SetExplorerBusy(bool busy, string? status)
    {
        _explorerBusy = busy;
        ExplorerProgressBar.IsVisible = busy;
        if (busy)
        {
            ExplorerProgressBar.Value = 0;
        }

        BrowseExplorerChdButton.IsEnabled = !busy;
        ExplorerParserComboBox.IsEnabled = !busy;
        ExplorerEntriesDataGrid.IsEnabled = !busy;
        ExplorerUpButton.IsEnabled =
            !busy
            && !string.Equals(_explorerCurrentPath, "/", StringComparison.Ordinal)
            && _explorerService is not null;
        ExplorerExtractButton.IsEnabled =
            !busy && _explorerService is not null && ExplorerEntriesDataGrid.SelectedItem is ChdExplorerItem;
        ExplorerMetadataButton.IsEnabled = !busy && IsExplorerMetadataAvailable();
        UpdateExplorerToolButtons(busy);

        if (!string.IsNullOrEmpty(status))
        {
            ExplorerStatusTextBlock.Text = status;
        }
    }

    /// <summary>
    ///     Returns the parent of an image-internal path, clamped at the root.
    /// </summary>
    /// <param name="internalPath">The current image-internal path.</param>
    /// <returns>The parent path, or <c>"/"</c> at the root.</returns>
    private static string GetExplorerParentPath(string internalPath)
    {
        var trimmed = internalPath.TrimEnd('\\', '/');
        if (trimmed.Length == 0) return "/";

        var separator = Math.Max(trimmed.LastIndexOf('\\'), trimmed.LastIndexOf('/'));
        return separator <= 0 ? "/" : trimmed[..separator];
    }

    /// <summary>
    ///     Deletes a temporary extraction folder once the application that opened it has exited, or
    ///     after a short delay when no process was started. Best effort.
    /// </summary>
    /// <param name="directory">The folder to delete.</param>
    /// <param name="openedProcess">The process the extracted file was opened with, or null.</param>
    /// <param name="extracted">Whether an extraction succeeded, so the fallback delay is longer.</param>
    private static void ScheduleExplorerTempCleanup(
        string directory,
        Process? openedProcess,
        bool extracted
    )
    {
        _ = Task.Run(async () =>
            {
                try
                {
                    var viewerRan = false;
                    if (openedProcess is not null)
                    {
                        // The external application may read the file lazily. Deleting it while it
                        // is still open fails on Windows and removes it under the app on Unix, so
                        // wait for the viewer to exit instead of using a fixed delay.
                        var startedAt = DateTime.UtcNow;
                        using (openedProcess)
                        {
                            await openedProcess.WaitForExitAsync();
                        }

                        // A shell launcher (xdg-open, open, a DDE handler) exits as soon as it has
                        // handed the file to the real viewer, which may still be starting. A quick
                        // exit therefore gets the fixed grace delay below rather than deleting the
                        // file out from under the viewer.
                        viewerRan = DateTime.UtcNow - startedAt >= TimeSpan.FromSeconds(3);
                    }

                    if (!viewerRan)
                    {
                        await Task.Delay(
                            extracted ? TimeSpan.FromSeconds(30) : TimeSpan.FromSeconds(5)
                        );
                    }

                    if (Directory.Exists(directory))
                    {
                        Directory.Delete(directory, true);
                    }
                }
                catch
                {
                    /* best effort */
                }
            }
        );
    }
}
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using Avalonia.Interactivity;
using Avalonia.Threading;
using CHDSharp;
using CHDStudio.Models;
using CHDStudio.Services;
using CHDStudio.Utilities;

namespace CHDStudio;

/// <summary>
///     Recompress tab: changes the codec set of existing CHD files and consolidates differential
///     child images into standalone CHDs.
/// </summary>
[SuppressMessage("ReSharper", "AsyncVoidEventHandlerMethod")]
[SuppressMessage("ReSharper", "UnusedMember.Local")]
[SuppressMessage("ReSharper", "UnusedParameter.Local")]
internal partial class MainWindow
{
    /// <summary>Reloads the recompression file list for the current input folder.</summary>
    private async Task LoadFilesForRecompressionAsync()
    {
        var inputFolder = RecompressInputFolderTextBox.Text;
        if (string.IsNullOrEmpty(inputFolder) || !Directory.Exists(inputFolder))
            return;

        var deselectedPaths = GetDeselectedPaths(_recompressFiles);

        CancellationToken token;
        lock (_ctsLock)
        {
            token = _cts.Token;
        }

        await AwaitFileScanAsync(Task.Run(
            async () =>
            {
                var options = new EnumerationOptions
                {
                    RecurseSubdirectories = false,
                    IgnoreInaccessible = true,
                    AttributesToSkip = FileAttributes.System | FileAttributes.Hidden
                };

                var files = Directory
                    .GetFiles(inputFolder, "*", options)
                    .Where(f =>
                        Path.GetExtension(f).Equals(".chd", StringComparison.OrdinalIgnoreCase)
                    )
                    .Select(f =>
                    {
                        var item = new FileItem
                        {
                            FileName = Path.GetRelativePath(inputFolder, f),
                            FullPath = f,
                            FileSize = new FileInfo(f).Length,
                            IsSelected = !deselectedPaths.Contains(f)
                        };
                        item.ApplyQuickInfo(ChdQuickInfo.Describe(f));
                        return item;
                    })
                    .ToList();

                Dispatcher.UIThread.Invoke(() =>
                {
                    _recompressFiles.Clear();
                    TotalFilesValue.Text = "0";
                });

                const int chunkSize = 100;
                try
                {
                    for (var i = 0; i < files.Count; i += chunkSize)
                    {
                        var chunk = files.Skip(i).Take(chunkSize).ToList();
                        await Dispatcher.UIThread.InvokeAsync(
                            () =>
                            {
                                foreach (var item in chunk)
                                    _recompressFiles.Add(item);
                                TotalFilesValue.Text = _recompressFiles.Count.ToString(
                                    CultureInfo.InvariantCulture
                                );
                            },
                            DispatcherPriority.Background,
                            token
                        );
                    }
                }
                catch (OperationCanceledException)
                {
                    // Partial results are fine while the folder is changing.
                }
            },
            token
        ));
    }

    /// <summary>Writes the Recompress tab guidance to the activity log.</summary>
    private void DisplayRecompressInstructionsInLog()
    {
        LogMessage($"Welcome to {AppConfig.ApplicationName}. (Recompress Mode)");
        LogMessage(
            "Recompress existing CHDs, change codecs, or consolidate a child CHD with its parent."
        );
        LogMessage("--- Ready to recompress ---");
    }

    /// <summary>Opens the recompression input folder picker.</summary>
    private async void BrowseRecompressInputButton_ClickAsync(object? sender, RoutedEventArgs e)
    {
        var folder = await SelectFolderAsync("Select the folder containing CHD files to recompress");
        if (string.IsNullOrEmpty(folder)) return;

        RecompressInputFolderTextBox.Text = folder;
        if (string.IsNullOrWhiteSpace(RecompressOutputFolderTextBox.Text))
            RecompressOutputFolderTextBox.Text = folder;

        try
        {
            await LoadFilesForRecompressionAsync();
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            LogError("Failed to load CHD files for recompression", ex);
        }
    }

    /// <summary>Opens the recompression output folder picker.</summary>
    private async void BrowseRecompressOutputButton_ClickAsync(object? sender, RoutedEventArgs e)
    {
        var folder = await SelectFolderAsync("Select the recompression output folder");
        if (!string.IsNullOrEmpty(folder))
            RecompressOutputFolderTextBox.Text = folder;
    }

    /// <summary>Selects the parent CHD for a child source.</summary>
    private async void BrowseRecompressParentButton_ClickAsync(object? sender, RoutedEventArgs e)
    {
        var path = await SelectChdFileAsync("Select the parent CHD of the child source");
        if (!string.IsNullOrEmpty(path))
            RecompressParentChdTextBox.Text = path;
    }

    /// <summary>Selects the parent CHD for delta output.</summary>
    private async void BrowseRecompressDeltaParentButton_ClickAsync(object? sender, RoutedEventArgs e)
    {
        var path = await SelectChdFileAsync("Select the parent CHD for the delta output");
        if (!string.IsNullOrEmpty(path))
            RecompressDeltaParentChdTextBox.Text = path;
    }

    /// <summary>Selects every CHD in the recompression list.</summary>
    private void SelectAllRecompress_Click(object? sender, RoutedEventArgs e)
    {
        foreach (var file in _recompressFiles) file.IsSelected = true;
    }

    /// <summary>Deselects every CHD in the recompression list.</summary>
    private void DeselectAllRecompress_Click(object? sender, RoutedEventArgs e)
    {
        foreach (var file in _recompressFiles) file.IsSelected = false;
    }

    /// <summary>Validates the recompression inputs and runs the batch.</summary>
    private async void StartRecompressButton_ClickAsync(object? sender, RoutedEventArgs e)
    {
        try
        {
            await Dispatcher.UIThread.InvokeAsync((Action)ClearUiLog);
            DisplayRecompressInstructionsInLog();

            var inputFolder = PathUtils.ValidateAndNormalizePath(
                RecompressInputFolderTextBox.Text,
                "CHD Files Folder",
                ShowError,
                LogMessage
            );
            var outputFolder = PathUtils.ValidateAndNormalizePath(
                RecompressOutputFolderTextBox.Text,
                "Output Folder",
                ShowError,
                LogMessage
            );
            if (inputFolder is null || outputFolder is null) return;

            var selectedFiles = _recompressFiles
                .Where(static f => f.IsSelected)
                .Select(static f => f.FullPath)
                .ToArray();
            if (selectedFiles.Length == 0)
            {
                ShowError("No files selected for recompression.");
                return;
            }

            // The list is filled asynchronously when the input folder changes. If Start is
            // clicked before that scan finishes, the old folder's entries must not be processed
            // against the new input folder (which could write outside the output root).
            if (
                selectedFiles.Any(file =>
                    !PathUtils.IsSameOrInsideDirectory(
                        inputFolder,
                        Path.GetDirectoryName(file)
                    )
                )
            )
            {
                ShowError(
                    "The file list is still updating for the selected folder. Wait for the scan to finish and try again."
                );
                return;
            }

            var preset =
                (RecompressCompressionComboBox.SelectedItem as ChdCompressionPresetInfo)?.Preset
                ?? ChdCompressionPreset.Default;
            var parentPath = RecompressParentChdTextBox.Text;
            var autoDetectParent = AutoDetectRecompressParentCheckBox.IsChecked ?? true;
            var verify = RecompressVerifyCheckBox.IsChecked ?? true;
            var deleteOriginal = RecompressDeleteOriginalCheckBox.IsChecked ?? false;
            var upgradeMetadata = RecompressUpgradeMetadataCheckBox.IsChecked ?? true;
            if (
                !TryParseOptionalHunkSize(
                    RecompressHunkSizeTextBox.Text,
                    out var hunkBytes,
                    out var hunkError
                )
            )
            {
                ShowError(hunkError ?? "The hunk size is not valid.");
                return;
            }

            var createDelta = RecompressCreateDeltaCheckBox.IsChecked == true;
            var deltaParentPath = createDelta
                ? RecompressDeltaParentChdTextBox.Text?.Trim() ?? string.Empty
                : null;
            if (createDelta && deltaParentPath!.Length == 0)
            {
                ShowError("Select an output parent CHD before creating a delta CHD.");
                return;
            }

            if (createDelta && !File.Exists(deltaParentPath))
            {
                ShowError($"The selected output parent CHD does not exist:\n\n{deltaParentPath}");
                return;
            }

            if (
                !TryParseConversionSlice(
                    RecompressSliceStartTextBox.Text,
                    RecompressSliceLengthTextBox.Text,
                    out var sliceStart,
                    out var sliceLength,
                    out var sliceError
                )
            )
            {
                ShowError(sliceError ?? "The slice start/length values are not valid.");
                return;
            }

            RenewCancellationTokenSource();

            ResetOperationStats();
            SetControlsState(false);
            _activeOperation = "Recompression";
            await Task.Yield();
            StartOperationTimer();
            ResetSpeedCounters();

            LogMessage("--- Starting batch recompression process... ---");
            _wasCancelled = false;

            try
            {
                CancellationToken token;
                lock (_ctsLock)
                {
                    token = _cts.Token;
                }

                await PerformBatchRecompressionAsync(
                    inputFolder,
                    outputFolder,
                    selectedFiles,
                    preset,
                    parentPath,
                    autoDetectParent,
                    verify,
                    deleteOriginal,
                    upgradeMetadata,
                    deltaParentPath,
                    hunkBytes,
                    sliceStart,
                    sliceLength,
                    token
                );
            }
            catch (OperationCanceledException)
            {
                LogMessage("Recompression canceled.");
                _wasCancelled = true;
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                LogError(ex.Message, ex);
            }
            finally
            {
                await FinishOperationAsync("Recompression");
            }
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            LogError("StartRecompressButton_Click error", ex);
        }
    }

    /// <summary>Runs the batch over the selected CHD files.</summary>
    private async Task PerformBatchRecompressionAsync(
        string inputFolder,
        string outputFolder,
        string[] selectedFiles,
        ChdCompressionPreset preset,
        string? parentPath,
        bool autoDetectParent,
        bool verify,
        bool deleteOriginal,
        bool upgradeMetadata,
        string? deltaParentPath,
        uint? hunkBytes,
        long sliceStart,
        long? sliceLength,
        CancellationToken token
    )
    {
        _totalFilesProcessed = selectedFiles.Length;
        UpdateStatsDisplay();
        LogMessage($"Found {_totalFilesProcessed} CHD files to recompress.");
        if (_totalFilesProcessed == 0) return;

        await CheckDiskSpaceAsync(outputFolder, selectedFiles, true, token);

        await Dispatcher.UIThread.InvokeAsync(() => ProgressBar.Maximum = _totalFilesProcessed);
        var processed = 0;
        ResetSpeedCounters();

        LogMessage("Checking CHD headers for parent/child images...");
        var plan = await Task.Run(
            () => ParentChdResolver.PrepareBatch(selectedFiles, parentPath, autoDetectParent, token),
            token
        );
        foreach (var file in plan.OrderedFiles)
        {
            token.ThrowIfCancellationRequested();

            UpdateProgressDisplay(
                processed,
                _totalFilesProcessed,
                Path.GetFileName(file),
                "Recompressing"
            );

            var success = await RecompressSingleFileAsync(
                inputFolder,
                outputFolder,
                file,
                preset,
                plan.ResolutionFor(file),
                verify,
                deleteOriginal,
                upgradeMetadata,
                deltaParentPath,
                hunkBytes,
                sliceStart,
                sliceLength,
                token
            );

            if (success)
                Interlocked.Increment(ref _processedOkCount);
            else
                Interlocked.Increment(ref _failedCount);

            processed++;
            UpdateProgressDisplay(
                processed,
                _totalFilesProcessed,
                Path.GetFileName(file),
                "Finishing"
            );
            UpdateStatsDisplay();
            UpdateProcessingTimeDisplay();
            UpdateWriteSpeedFromPerformanceCounter();
        }
    }

    /// <summary>Recompresses one CHD and moves the verified output into place.</summary>
    /// <param name="inputFolder">Root of the recompression input folder.</param>
    /// <param name="outputFolder">Root of the recompression output folder.</param>
    /// <param name="sourcePath">Full path of the CHD to recompress.</param>
    /// <param name="preset">Compression preset to apply.</param>
    /// <param name="resolution">Precomputed parent resolution for the source file.</param>
    /// <param name="verify">True to verify each recompressed CHD.</param>
    /// <param name="deleteOriginal">True to delete the source after a successful recompression.</param>
    /// <param name="upgradeMetadata">True to upgrade the CHD metadata while recompressing.</param>
    /// <param name="deltaParentPath">Optional parent CHD for delta output.</param>
    /// <param name="hunkBytes">Optional output hunk size override.</param>
    /// <param name="sliceStart">Starting byte offset into the source.</param>
    /// <param name="sliceLength">Number of source bytes to recompress, or null for the rest.</param>
    /// <param name="token">Cancellation token.</param>
    /// <returns>True when the file was recompressed successfully.</returns>
    private async Task<bool> RecompressSingleFileAsync(
        string inputFolder,
        string outputFolder,
        string sourcePath,
        ChdCompressionPreset preset,
        ParentChdResolver.Resolution resolution,
        bool verify,
        bool deleteOriginal,
        bool upgradeMetadata,
        string? deltaParentPath,
        uint? hunkBytes,
        long sliceStart,
        long? sliceLength,
        CancellationToken token
    )
    {
        // The file list is filled when the folder is scanned; a source deleted, moved or renamed
        // while the batch runs must be skipped with the rescan remedy, not reported as an encoder
        // failure (ChdFile.Open would return "File not found" and file a bug report).
        if (!File.Exists(sourcePath))
        {
            LogWarning(
                $" Skipping recompression of '{Path.GetFileName(sourcePath)}': the file no longer exists (it may have been deleted or moved after the folder was scanned). Rescan the folder."
            );
            return false;
        }

        if (!string.IsNullOrWhiteSpace(resolution.Warning))
            LogWarning($" {resolution.Warning}");

        if (resolution.Error is not null)
        {
            LogError($" Failed to recompress '{Path.GetFileName(sourcePath)}': {resolution.Error}");
            return false;
        }

        if (!string.IsNullOrWhiteSpace(resolution.ParentPath))
            LogMessage($" Parent: {Path.GetFileName(resolution.ParentPath)}");

        var relativeDirectory = PathUtils.GetSafeRelativePath(
            inputFolder,
            Path.GetDirectoryName(sourcePath) ?? inputFolder
        );
        var outputDirectory = string.Equals(relativeDirectory, ".", StringComparison.Ordinal)
            ? outputFolder
            : Path.Join(outputFolder, relativeDirectory);
        if (!PathUtils.TryCreateDirectory(outputDirectory, out var outputDirectoryError))
        {
            LogError(
                $" Output folder is not available: {outputDirectory} ({outputDirectoryError})."
            );
            return false;
        }

        var destination = Path.Join(outputDirectory, Path.GetFileName(sourcePath));
        if (PathsEqual(destination, sourcePath))
        {
            var baseDestination = Path.Join(
                outputDirectory,
                Path.GetFileNameWithoutExtension(sourcePath) + ".recompressed.chd"
            );
            destination = baseDestination;
            for (
                var suffix = 1;
                File.Exists(destination) || PathsEqual(destination, sourcePath);
                suffix++
            )
            {
                destination = Path.Join(
                    outputDirectory,
                    Path.GetFileNameWithoutExtension(sourcePath)
                        + $".recompressed ({suffix}).chd"
                );
            }
        }

        if (File.Exists(destination))
        {
            LogError(
                $" Recompression destination already exists: '{destination}'. Choose a different output folder or remove/rename the existing file."
            );
            return false;
        }

        var staging = Path.Join(
            outputDirectory,
            Path.GetFileNameWithoutExtension(destination)
                + "."
                + Guid.NewGuid().ToString("N")[..8]
                + StagingExtension
        );

        try
        {
            var progress = new ChdSharpProgressLogger(LogMessage, "Recompressing");
            var cores = Environment.ProcessorCount;

            using var speedCts = CancellationTokenSource.CreateLinkedTokenSource(token);
            var speedToken = speedCts.Token;
            var speedTask = Task.Run(
                async () =>
                {
                    try
                    {
                        while (!speedToken.IsCancellationRequested)
                        {
                            UpdateWriteSpeedFromPerformanceCounter();
                            await Task.Delay(
                                AppConfig.WriteSpeedUpdateIntervalMs,
                                speedToken
                            );
                        }
                    }
                    catch (OperationCanceledException)
                    {
                        // Expected when the file finishes.
                    }
                },
                CancellationToken.None
            );

            try
            {
                try
                {
                    await Task.Run(
                        () =>
                            ChdRecompressService.Recompress(
                                sourcePath,
                                staging,
                                preset,
                                resolution.ParentPath,
                                upgradeMetadata,
                                cores,
                                token,
                                progress.ReportHunk,
                                deltaParentPath,
                                hunkBytes,
                                sliceStart,
                                sliceLength
                            ),
                        token
                    );
                }
                catch (InvalidDataException ex)
                    when (ChdRecompressService.IsSourceReadFailure(ex)
                          && _isChdmanAvailable
                          && !_chdmanUnusableThisBatch)
                {
                    // The built-in decoder could not decompress a source hunk. chdman is the
                    // reference implementation and retries the read with different code, so give
                    // it one chance before telling the user the file is unreadable.
                    LogWarning(
                        $" The built-in decoder could not read the source CHD ({ex.Message})."
                    );
                    if (
                        await TryRecompressWithChdmanAsync(
                            sourcePath,
                            staging,
                            preset,
                            resolution.ParentPath,
                            deltaParentPath,
                            hunkBytes,
                            sliceStart,
                            sliceLength,
                            cores,
                            token
                        )
                    )
                    {
                        ChdRecompressService.StripSlicedMetadataIfNeeded(
                            sourcePath,
                            resolution.ParentPath,
                            staging,
                            deltaParentPath,
                            sliceStart,
                            sliceLength,
                            token
                        );
                        LogMessage(
                            $" {_chdmanResolvedName} successfully recompressed {Path.GetFileName(sourcePath)}."
                        );
                    }
                    else
                    {
                        LogError(
                            $" Failed to recompress '{Path.GetFileName(sourcePath)}': {ex.Message}"
                        );
                        TryBestEffortDelete(staging);
                        return false;
                    }
                }
            }
            finally
            {
                speedCts.Cancel();
                await Task.WhenAny(speedTask, Task.Delay(500, CancellationToken.None));
            }

            if (!File.Exists(staging) || new FileInfo(staging).Length == 0)
            {
                LogError(
                    $" Recompression of '{Path.GetFileName(sourcePath)}' produced no output file."
                );
                TryBestEffortDelete(staging);
                return false;
            }

            if (!verify && deleteOriginal)
            {
                LogMessage(
                    " Deep verification is required before deleting the original; verifying the recompressed CHD."
                );
            }

            if (verify || deleteOriginal)
            {
                var check = await Task.Run(
                    () => ValidateStagedChd(staging, deltaParentPath, token),
                    token
                );

                if (!check.IsSuccess)
                {
                    LogError(
                        $" Recompressed CHD for '{Path.GetFileName(sourcePath)}' failed verification ({check.Error.GetMessage()}); keeping the original."
                    );
                    TryBestEffortDelete(staging);
                    return false;
                }
            }

            var moved = await RetryingFileOperations
                .TryMoveAsync(staging, destination, token, overwrite: true)
                .ConfigureAwait(false);
            if (!moved || !File.Exists(destination))
                throw new IOException($"Could not move the recompressed CHD to '{destination}'.");

            LogMessage($" Recompressed: {Path.GetFileName(destination)}");

            if (deleteOriginal && !PathsEqual(destination, sourcePath))
                await TryDeleteFileAsync(sourcePath, "original CHD", token);

            return true;
        }
        catch (OperationCanceledException)
        {
            TryBestEffortDelete(staging);
            throw;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            TryBestEffortDelete(staging);
            LogError($" Failed to recompress '{Path.GetFileName(sourcePath)}': {ex.Message}");
            return false;
        }
    }

    /// <summary>
    ///     Builds the command-line arguments for chdman's <c>copy</c> command, used when the
    ///     built-in decoder cannot read a source hunk.
    /// </summary>
    /// <param name="sourcePath">Source CHD.</param>
    /// <param name="outputPath">Destination CHD.</param>
    /// <param name="parentPath">Parent of a child source, or null.</param>
    /// <param name="codecArgument">Value for chdman's -c option, or null to keep the source codecs.</param>
    /// <param name="processors">Worker count for chdman's -np option.</param>
    /// <param name="outputParentPath">Optional parent CHD for delta output (<c>-op</c>).</param>
    /// <param name="hunkBytes">Optional output hunk size in bytes (<c>-hs</c>).</param>
    /// <param name="inputStartBytes">Starting byte offset into the source (<c>-isb</c>).</param>
    /// <param name="inputLengthBytes">Number of source bytes to copy (<c>-ib</c>).</param>
    /// <returns>The argument string.</returns>
    internal static string BuildChdmanCopyArguments(
        string sourcePath,
        string outputPath,
        string? parentPath,
        string? codecArgument,
        int processors,
        string? outputParentPath = null,
        uint? hunkBytes = null,
        long inputStartBytes = 0,
        long? inputLengthBytes = null
    )
    {
        var args =
            $"copy -i \"{sourcePath}\" -o \"{outputPath}\" -f -np {Math.Clamp(processors, 1, 64)}";
        if (!string.IsNullOrWhiteSpace(parentPath))
            args += $" -ip \"{parentPath}\"";
        if (!string.IsNullOrWhiteSpace(outputParentPath))
            args += $" -op \"{outputParentPath}\"";
        if (hunkBytes is { } size)
            args += string.Create(CultureInfo.InvariantCulture, $" -hs {size}");
        if (inputStartBytes > 0)
            args += string.Create(CultureInfo.InvariantCulture, $" -isb {inputStartBytes}");
        if (inputLengthBytes is { } length)
            args += string.Create(CultureInfo.InvariantCulture, $" -ib {length}");
        if (!string.IsNullOrWhiteSpace(codecArgument))
            args += $" -c {codecArgument}";
        return args;
    }

    /// <summary>
    ///     Parses the optional recompression hunk size field.
    /// </summary>
    /// <param name="text">Text entered by the user; blank keeps the source hunk size.</param>
    /// <param name="hunkBytes">Receives the parsed hunk size, or null when blank.</param>
    /// <param name="error">Receives a user-facing validation error, or null on success.</param>
    /// <returns>True when the text is blank or a valid hunk size.</returns>
    internal static bool TryParseOptionalHunkSize(
        string? text,
        out uint? hunkBytes,
        out string? error
    )
    {
        hunkBytes = null;
        error = null;
        var trimmed = text?.Trim() ?? string.Empty;
        if (trimmed.Length == 0)
            return true;

        if (
            !uint.TryParse(
                trimmed,
                NumberStyles.None,
                CultureInfo.InvariantCulture,
                out var parsed
            )
            || parsed is < 16 or > 1024 * 1024
        )
        {
            error =
                "Hunk size must be a whole number between 16 bytes and 1,048,576 bytes (1 MiB), or blank to keep the source hunk size.";
            return false;
        }

        hunkBytes = parsed;
        return true;
    }

    /// <summary>
    ///     Parses an optional custom hunk or unit size field for conversion geometry.
    /// </summary>
    /// <param name="text">Text entered by the user; blank selects the default.</param>
    /// <param name="optionName">Label used in the validation message.</param>
    /// <param name="value">Receives the parsed size, or null when blank.</param>
    /// <param name="error">Receives a user-facing validation error, or null on success.</param>
    /// <returns>True when the text is blank or a valid size.</returns>
    internal static bool TryParseOptionalGeometrySize(
        string? text,
        string optionName,
        out uint? value,
        out string? error
    )
    {
        value = null;
        error = null;
        var trimmed = text?.Trim() ?? string.Empty;
        if (trimmed.Length == 0)
            return true;

        if (
            !uint.TryParse(
                trimmed,
                NumberStyles.None,
                CultureInfo.InvariantCulture,
                out var parsed
            )
            || parsed is < 16 or > 1024 * 1024
        )
        {
            error =
                $"{optionName} must be a whole number between 16 bytes and 1,048,576 bytes (1 MiB), or blank for the default.";
            return false;
        }

        value = parsed;
        return true;
    }

    /// <summary>
    ///     Runs chdman's copy command as a fallback when the built-in decoder cannot read the
    ///     source CHD. The result is verified by the caller like any other recompressed output.
    /// </summary>
    /// <param name="sourcePath">Source CHD.</param>
    /// <param name="outputPath">Staging path for the recompressed CHD.</param>
    /// <param name="preset">Selected compression preset.</param>
    /// <param name="parentPath">Parent of a child source, or null.</param>
    /// <param name="outputParentPath">Optional parent CHD for delta output.</param>
    /// <param name="hunkBytes">Optional output hunk size override.</param>
    /// <param name="sliceStart">Starting byte offset into the source.</param>
    /// <param name="sliceLength">Number of source bytes to copy, or null for the rest.</param>
    /// <param name="cores">Worker count.</param>
    /// <param name="token">Cancellation token.</param>
    /// <returns>True when chdman produced the output file.</returns>
    private async Task<bool> TryRecompressWithChdmanAsync(
        string sourcePath,
        string outputPath,
        ChdCompressionPreset preset,
        string? parentPath,
        string? outputParentPath,
        uint? hunkBytes,
        long sliceStart,
        long? sliceLength,
        int cores,
        CancellationToken token
    )
    {
        if (
            !OperatingSystem.IsWindows()
            || !_isChdmanAvailable
            || string.IsNullOrEmpty(_chdmanExePath)
            || !File.Exists(_chdmanExePath)
        )
        {
            return false;
        }

        string? codecArgument = null;
        try
        {
            codecArgument = ChdRecompressService.GetChdmanCodecArgument(
                sourcePath,
                parentPath,
                preset,
                token
            );
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            LogWarning(
                $" Could not resolve the codec preset for {_chdmanResolvedName} ({ex.Message}); keeping the source codecs."
            );
        }

        var args = BuildChdmanCopyArguments(
            sourcePath,
            outputPath,
            parentPath,
            codecArgument,
            cores,
            outputParentPath,
            hunkBytes,
            sliceStart,
            sliceLength
        );
        LogMessage($" Retrying with {_chdmanResolvedName}: copy {Path.GetFileName(sourcePath)}");

        return await RunChdmanExtractAsync(_chdmanExePath, args, token).ConfigureAwait(false)
               && File.Exists(outputPath);
    }
}

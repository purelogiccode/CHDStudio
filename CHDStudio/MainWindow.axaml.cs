using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Security;
using System.Security.Cryptography;
using System.Text;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using CHDStudio.Diagnostics;
using CHDStudio.Dialogs;
using CHDStudio.Interfaces;
using CHDStudio.Models;
using CHDStudio.Services;
using CHDStudio.Utilities;
using CHDStudio.Utilities.Ecm;
using CCDSharp;
using CCDSharp.Models;
using CHDSharp;
using CHDSharp.Encoder;
using CHDSharp.Encoder.Models;
using CHDSharp.Models;
using MDSSharp;
using PBPSharp;
using PBPSharp.Models;
using Serilog;
using ISZSharp;

namespace CHDStudio;

/// <summary>
///     Main application window for CHDStudio.
///     Provides functionality for converting, verifying, and extracting CHD files.
/// </summary>
internal partial class MainWindow : Window, IDisposable
{
    // Temp Directory Prefix
    private const string TempDirPrefix = "CHDStudio_Temp_";

    // Downloaded updates are staged under the system temp folder by UpdateInstallerService.
    private const string UpdateTempDirPrefix = "CHDStudio_Update_";

    // Extension used while a CHD is still being written. chdman ignores the output extension, and
    // keeping it off ".chd" means a leftover staging file is never mistaken for a finished CHD by
    // the verification and extraction tabs.
    private const string StagingExtension = ".chdtmp";

    // A temp directory younger than this may belong to a conversion that started while the
    // startup cleanup was still running. Deleting it on Unix unlinks the output file the encoder
    // is still writing, so the conversion finishes successfully with nothing visible on disk.
    private static readonly TimeSpan LeftoverTempMinimumAge = TimeSpan.FromHours(1);

    // On-screen log limits, so a chatty tool (chdman streams progress lines) can never freeze the
    // window: at most MaxLogLength characters are kept (the oldest half is dropped when exceeded),
    // at most MaxPendingLogLines are buffered while the UI thread is busy (a longer burst drops the
    // oldest lines), and each flush appends at most MaxLogLinesPerFlush lines. MaxLogLineLength
    // caps a single pathological line.
    private const int MaxLogLength = 50000;
    private const int MaxPendingLogLines = 2000;
    private const int MaxLogLinesPerFlush = 200;
    private const int MaxLogLineLength = 2000;

    /// <summary>
    ///     Hunks the built-in reader pre-decompresses in the background during extraction, so
    ///     sequential reads do not wait for one hunk at a time.
    /// </summary>
    private const int ExtractionReadAheadHunks = 16;

    /// <summary>
    ///     Free space below this on the output drive means no conversion can succeed.
    /// </summary>
    private const long MinimumOutputFreeBytes = 64L * 1024 * 1024;

    /// <summary>
    ///     A CHD below this fraction of its source is rare for game data, so less free space than this
    ///     is treated as certain failure rather than something to discover an hour in.
    /// </summary>
    private const double MinimumOutputSizeRatio = 0.10;

    /// <summary>How a .isz file is referred to when its content turns out not to be one.</summary>
    private const string IszContainerDescription = "a compressed ISZ image";

    private const int MaxFileOperationRetries = 5;

    /// <summary>
    ///     Extra room kept free beyond a PBP's extracted ISO sizes, so a nearly full drive does not
    ///     fail halfway through the last disc.
    /// </summary>
    private const long PbpExtractionMarginBytes = 64L * 1024 * 1024;

    // MP3 audio track decoder (Media Foundation) for cue sheets with MP3 tracks.
    private static readonly IMp3Decoder Mp3Decoder = new Mp3ToWavDecoder();
    private readonly ArchiveService _archiveService;
    private readonly string _chdmanExePath;
    private readonly string _chdmanResolvedName;

    // File collections for DataGrids
    private readonly ObservableCollection<FileItem> _conversionFiles = new();
    private readonly Lock _ctsLock = new();
    private readonly ObservableCollection<FileItem> _extractionFiles = new();
    private readonly ObservableCollection<FileItem> _recompressFiles = new();
    private readonly FileWatcherService _fileWatcher = new();
    private readonly bool _isChdmanAvailable;
    private readonly Stopwatch _operationTimer = new();
    private readonly DispatcherTimer _elapsedTimeTimer;
    private readonly DispatcherTimer _logFlushTimer;
    private readonly Lock _logQueueLock = new();
    private readonly Lock _performanceCounterLock = new();
    private readonly Queue<string> _pendingLogLines = new();

    // Services
    private readonly UpdateInstallerService _updateInstallerService;
    private readonly UpdateService _updateService;
    private readonly ObservableCollection<FileItem> _verificationFiles = new();
    private CancellationTokenSource _cts;
    private readonly CancellationTokenSource _updateCancellation = new();
    private volatile int _failedCount;
    private readonly bool _uiInitialized;

    // Donation recognition. The state file keeps the donor's email and whether a completed donation
    // was recognized; the banner stays hidden for the rest of this session when dismissed.
    private readonly DonationState _donationState;
    private bool _donationBannerDismissed;
    private bool _donationCheckInProgress;
    private string? _donationBannerMessage;
    private DateTime _lastDonationCheckUtc = DateTime.MinValue;

    // Operation state tracking (0 = idle, >0 = running) - using Interlocked for thread safety
    private int _operationRunningState;

    // CHD paths already produced by the running batch, so a second input resolving to the same
    // output cannot silently replace the first product. Paths are case-insensitive on Windows and
    // case-sensitive elsewhere, matching the file system.
    private readonly Lock _batchOutputPathsLock = new();
    private readonly HashSet<string> _batchOutputPaths = new(
        OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal
    );

    // Set when chdman crashes while converting a file (negative exit code: the same CPU/OS
    // incompatibility the startup probe catches, or antivirus damage). The built-in CHDSharp
    // encoder takes over for the rest of the batch instead of crashing once per file.
    private volatile bool _chdmanUnusableThisBatch;

    // Compression settings selected for the running conversion batch. Keeping them in fields
    // avoids threading two more values through every per-format conversion path.
    private ChdCompressionPreset _conversionCompressionPreset = ChdCompressionPreset.Default;
    private string? _conversionParentPath;
    private bool _createDeltaChd;
    private bool _pspHunkSize;
    private uint? _customHunkBytes;
    private uint? _customUnitBytes;
    private long _conversionSliceStart;
    private long? _conversionSliceLength;
    private long _extractionSliceStart;
    private long? _extractionSliceLength;

    // Tracks whether a close was requested while an operation was running
    private bool _pendingClose;

    // Name of the operation currently running (Conversion, Verification or Extraction)
    private string _activeOperation = string.Empty;
    private volatile int _processedOkCount;
    private IoThroughputCounter? _readBytesCounter;

    // Statistics
    private volatile int _totalFilesProcessed;
    private bool _wasCancelled;
    private IoThroughputCounter? _writeBytesCounter;

    // Conversion batch accounting. Source bytes are measured before the first conversion, output
    // bytes after the last one, so the summary describes what actually happened on disk instead
    // of the encoder's ratio for a single stream.
    private long _conversionSourceBytes;
    private long _conversionOutputBytes;
    private bool _conversionDeleteOriginals;
    private readonly List<ConversionReport.FailedConversion> _conversionFailedInputs = [];
    private readonly HashSet<string> _offeredDiagnosticSamples = new(
        OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal
    );

    // Per-file diagnostics captured from the log while a conversion input is in flight. The
    // activity log remains the full record; these fields let the file list and the failure report
    // show why each failed input failed without asking the user to hunt through the log.
    private readonly Lock _conversionDiagnosticsLock = new();
    private string? _activeConversionDiagnosticsFile;
    private string? _activeConversionLastError;
    private string? _activeConversionLastWarning;
    private string? _activeConversionLastInfo;

    /// <summary>
    ///     Initializes a new instance of the <see cref="MainWindow" /> class.
    ///     Sets up services, checks for required executables, and initializes the UI.
    /// </summary>
    public MainWindow()
        : this(null, AppOptionsStore.Load(), AppOptionsStore.GetDefaultPath()) { }

    /// <summary>
    ///     Initializes a new instance of the <see cref="MainWindow" /> class with the supplied
    ///     donation state. Used by tests so they do not depend on the user's AppData file.
    /// </summary>
    /// <param name="donationState">Donation state to use, or <see langword="null" /> to load it.</param>
    internal MainWindow(DonationState? donationState)
        : this(donationState, null, null) { }

    /// <summary>
    ///     Initializes a new instance of the <see cref="MainWindow" /> class with the supplied
    ///     donation state and operation options.
    /// </summary>
    /// <param name="donationState">Donation state to use, or <see langword="null" /> to load it.</param>
    /// <param name="appOptions">Options to apply, or <see langword="null" /> to keep the XAML defaults.</param>
    /// <param name="appOptionsPath">Options file to write on close, or <see langword="null" /> to keep options in memory.</param>
    internal MainWindow(
        DonationState? donationState,
        AppOptions? appOptions,
        string? appOptionsPath
    )
    {
        InitializeComponent();
        _appOptionsPath = appOptionsPath;
        _cts = new CancellationTokenSource();

        // Ticks once a second while an operation runs so the elapsed-time stat card keeps
        // counting during long single-file conversions (e.g. a CHDSharp run), which produce
        // no per-file UI updates for the batch loops to refresh from.
        _elapsedTimeTimer = new DispatcherTimer
        {
            Interval = TimeSpan.FromSeconds(1)
        };
        _elapsedTimeTimer.Tick += (_, _) => UpdateProcessingTimeDisplay();

        // Batches bursty log output (chdman prints per file) into one UI update per tick instead
        // of one dispatcher call per line, and the flush caps the on-screen text length, so a large
        // log cannot freeze the window.
        _logFlushTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(100) };
        _logFlushTimer.Tick += (_, _) => FlushPendingLogLines();
        _logFlushTimer.Start();

        ConversionFilesDataGrid.ItemsSource = _conversionFiles;
        VerificationFilesDataGrid.ItemsSource = _verificationFiles;
        ExtractionFilesDataGrid.ItemsSource = _extractionFiles;
        RecompressFilesDataGrid.ItemsSource = _recompressFiles;

        ConversionCompressionComboBox.ItemsSource = ChdCompressionPresetInfo.All;
        ConversionCompressionComboBox.SelectedIndex = 0;
        RecompressCompressionComboBox.ItemsSource = ChdCompressionPresetInfo.All;
        RecompressCompressionComboBox.SelectedIndex = 0;
        ExtractCueStyleComboBox.ItemsSource = ChdCueStyleInfo.All;
        ExtractCueStyleComboBox.SelectedIndex = 0;

        var appDirectory = AppDomain.CurrentDomain.BaseDirectory;

        // Resolve the bundled tools once, in preference order. On an ARM64 machine both builds
        // execute (natively or emulated), so a missing preferred binary falls back to the other
        // architecture's file instead of failing outright; on pure x64 there is nothing to fall
        // back to and the missing-dependency messaging stays accurate.
        (_chdmanExePath, _chdmanResolvedName, _isChdmanAvailable) = ResolveToolExecutable(
            appDirectory,
            GetChdmanCandidates()
        );
        var (sevenZipExePath, _, isSevenZipAvailable) = ResolveToolExecutable(
            appDirectory,
            GetSevenZipCandidates()
        );

        // Initialize Services
        _updateService = new UpdateService(AppConfig.ApplicationName)
        {
            ShowUpdatePromptAsync = ShowUpdatePromptAsync
        };
        _updateInstallerService = new UpdateInstallerService(
            AppConfig.ApplicationName,
            UpdateHttpClient.Client
        );
        _archiveService = new ArchiveService(sevenZipExePath, isSevenZipAvailable);

        _donationState = donationState ?? DonationStateStore.Load();
        UpdateDonationBanner();

        // F8 screenshot hotkey (window-scoped on every platform)
        KeyDown += MainWindow_KeyDown;

        InitializeStatusBar();
        _ = Task.Run(
            static async () =>
            {
                try
                {
                    await Task.Delay(2000);
                    CleanupLeftoverTempDirectories();
                    LegacyCleanupService.RunInBackground();
                }
                catch (Exception ex) when (ex is not OutOfMemoryException)
                {
                    Log.Debug(ex, "Startup cleanup failed.");
                }
            },
            GetCancellationToken()
        );
        DisplayConversionInstructionsInLog();
        ResetOperationStats();
        LogEnvironmentDetails();
        InitializeExplorerTab();

        // Restore the options saved when the window last closed, after every named control and
        // the compression lists exist.
        if (appOptions is not null)
        {
            ApplyAppOptions(appOptions);
        }

        // Defer heavy initialization until after window is shown
        Opened += MainWindow_OpenedAsync;

        // Hide speed display initially until we know counters are available
        SpeedStatCard.IsVisible = false;

        // From here on the event handlers can safely touch every named control.
        _uiInitialized = true;
    }

    /// <summary>
    ///     Releases all resources used by the <see cref="MainWindow" />.
    ///     Cancels ongoing operations and disposes managed resources.
    /// </summary>
    public void Dispose()
    {
        _updateCancellation.Cancel();

        lock (_ctsLock)
        {
            _cts.Cancel();
            _cts.Dispose();
            _cts = new CancellationTokenSource();
        }

        _writeBytesCounter?.Dispose();
        _readBytesCounter?.Dispose();
        _fileWatcher.Dispose();
        _operationTimer.Stop();
        _elapsedTimeTimer.Stop();
        _logFlushTimer.Stop();

        KillOrphanedProcesses();
    }

    /// <summary>
    ///     Runs deferred startup work once the window is shown: performance counters, a command-line
    ///     input folder, the dependency notice and the update check.
    /// </summary>
    private async void MainWindow_OpenedAsync(object? sender, EventArgs e)
    {
        try
        {
            var token = GetCancellationToken();

            // Initialize performance counters off the UI thread (WMI queries are slow)
            await Task.Run(
                () =>
                {
                    _writeBytesCounter = CreateWritePerformanceCounter();
                    _readBytesCounter = CreateReadPerformanceCounter();
                },
                token
            );

            // Apply command-line argument for input folder path if provided
            var args = Environment.GetCommandLineArgs();
            if (args.Length > 1)
            {
                var inputPath = args[1];
                SetInputFolder(inputPath);
            }

            // Show speed display if counters are available
            if (_writeBytesCounter != null || _readBytesCounter != null) SpeedStatCard.IsVisible = true;

            // Check for missing dependencies and notify user; awaited so the notice is dismissed
            // before the update check can show a second dialog on top of it.
            await CheckDependenciesAndNotifyUserAsync();

            // Defer update check until window is responsive
            await Task.Delay(100, token); // Allow UI to render first
            SafeFireAndForget(
                _updateService.CheckForNewVersionAsync(
                    LogMessage,
                    UpdateStatusBarMessage,
                    ReportBugAsync
                )
            );

            // Refresh a previously saved donation email in the background so a returning donor is
            // recognized without opening the banner form again.
            SafeFireAndForget(RefreshDonationStatusAsync(showMessages: false));
        }
        catch (OperationCanceledException)
        {
            // The window was closed while startup work was still pending (OnClosed cancels
            // _cts), so cancellation here is the normal shutdown path, not an error.
            Log.Debug("MainWindow_LoadedAsync cancelled - window closed during startup");
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            LogError("MainWindow_Loaded error", ex);
        }
    }

    /// <summary>Handles the F5 file-list refresh and F8 screenshot hotkeys.</summary>
    private void MainWindow_KeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.F5)
        {
            e.Handled = true;
            RefreshActiveFileList();
            return;
        }

        if (e.Key != Key.F8) return;

        try
        {
            var filePath = ScreenshotService.TakeScreenshot(this);
            if (filePath != null)
            {
                LogMessage($"Screenshot saved: {filePath}");
                UpdateStatusBarMessage("Screenshot captured");
            }
            else
            {
                LogMessage("Screenshot failed: could not capture the application window.");
                UpdateStatusBarMessage("Screenshot failed");
            }
        }
        catch (Exception ex)
        {
            LogError($"Screenshot error: {ex.Message}", ex);
        }

        e.Handled = true;
    }

    /// <summary>Starts a window move drag when the title bar is pressed with the left mouse button.</summary>
    private void TitleBar_PointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
        {
            BeginMoveDrag(e);
        }
    }

    /// <summary>Toggles the maximized state when the title bar is double-clicked.</summary>
    private void TitleBar_DoubleTapped(object? sender, TappedEventArgs e)
    {
        ToggleMaximize();
    }

    /// <summary>Minimizes the window.</summary>
    private void MinimizeButton_Click(object? sender, RoutedEventArgs e)
    {
        WindowState = WindowState.Minimized;
    }

    /// <summary>Toggles the maximized state of the window.</summary>
    private void MaximizeButton_Click(object? sender, RoutedEventArgs e)
    {
        ToggleMaximize();
    }

    /// <summary>Closes the window.</summary>
    private void CloseButton_Click(object? sender, RoutedEventArgs e)
    {
        Close();
    }

    /// <summary>Switches the window between the maximized and normal states.</summary>
    private void ToggleMaximize()
    {
        WindowState =
            WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
    }

    /// <summary>
    ///     Returns the first candidate name that exists in <paramref name="baseDirectory" />, together
    ///     with its name and availability. The candidate list is ordered best-first (the OS-native
    ///     build on ARM64 machines), so a partial or mixed deployment still finds an executable the
    ///     machine can run. On Unix the execute bit is repaired when an extractor dropped it, and a
    ///     tool that still cannot be made executable is skipped. When nothing usable exists, the
    ///     preferred name is returned so missing-dependency messages point at the file that should be
    ///     there.
    /// </summary>
    private static (string Path, string Name, bool Available) ResolveToolExecutable(
        string baseDirectory,
        IReadOnlyList<string> candidateNames
    )
    {
        foreach (var name in candidateNames)
        {
            var path = Path.Join(baseDirectory, name);
            if (File.Exists(path) && PathUtils.TryEnsureExecutable(path))
                return (path, name, true);
        }

        // On Linux and macOS the tools are normally installed system-wide (MAME's chdman,
        // p7zip, ...) rather than next to the app, so fall back to PATH.
        foreach (var name in candidateNames)
        {
            var path = FindOnPath(name);
            if (path != null && PathUtils.TryEnsureExecutable(path)) return (path, name, true);
        }

        var preferred = candidateNames[0];
        return (Path.Combine(baseDirectory, preferred), preferred, false);
    }

    /// <summary>
    ///     Returns the chdman executable names to probe, best first, for the current platform.
    /// </summary>
    private static IReadOnlyList<string> GetChdmanCandidates()
    {
        return OperatingSystem.IsWindows() ? AppConfig.ChdmanExeCandidates : ["chdman"];
    }

    /// <summary>
    ///     Returns the 7-Zip executable names to probe, best first, for the current platform.
    /// </summary>
    private static IReadOnlyList<string> GetSevenZipCandidates()
    {
        return OperatingSystem.IsWindows()
            ? AppConfig.SevenZipExeCandidates
            : ["7z", "7za", "7zz"];
    }

    /// <summary>
    ///     Returns the full path of the first executable named <paramref name="executableName" />
    ///     found in the <c>PATH</c> environment variable, or null when it is not present.
    /// </summary>
    /// <param name="executableName">The executable file name to locate.</param>
    private static string? FindOnPath(string executableName)
    {
        var pathVariable = Environment.GetEnvironmentVariable("PATH");
        if (string.IsNullOrWhiteSpace(pathVariable)) return null;

        foreach (
            var directory in pathVariable.Split(
                Path.PathSeparator,
                StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries
            )
        )
        {
            string candidate;
            try
            {
                candidate = Path.Combine(directory, executableName);
            }
            catch (ArgumentException)
            {
                continue;
            }

            if (File.Exists(candidate)) return candidate;

            if (OperatingSystem.IsWindows() && File.Exists(candidate + ".exe"))
                return candidate + ".exe";
        }

        return null;
    }

    /// <summary>
    ///     Warns the user on Windows when chdman was not found, since conversions then use the
    ///     built-in CHDSharp encoder.
    /// </summary>
    private async Task CheckDependenciesAndNotifyUserAsync()
    {
        // The built-in CHDSharp encoder always exists, so conversion can never hard-fail on a
        // missing encoder. chdman is the primary encoder on Windows and is bundled with the app;
        // on Linux and macOS the built-in encoder is the expected path, and a system-installed
        // chdman on PATH is only a bonus, so its absence is not worth a warning there.
        if (!_isChdmanAvailable && OperatingSystem.IsWindows())
        {
            const string msg =
                "chdman.exe was not found, so conversions will run on the built-in CHDSharp encoder.";

            LogWarning(" " + msg);
            await ShowMessageBoxAsync(
                msg,
                "Encoder Notice",
                MessageBoxButton.Ok,
                MessageBoxImage.Warning
            );
        }
    }

    /// <summary>Creates the write-throughput performance counter.</summary>
    /// <returns>The counter, or null when it is unavailable.</returns>
    private static IoThroughputCounter? CreateWritePerformanceCounter()
    {
        try
        {
            return IoThroughputCounter.CreateForWrites();
        }
        catch
        {
            // Best effort - return null if creation fails
            return null;
        }
    }

    /// <summary>Creates the read-throughput performance counter.</summary>
    /// <returns>The counter, or null when it is unavailable.</returns>
    private static IoThroughputCounter? CreateReadPerformanceCounter()
    {
        try
        {
            return IoThroughputCounter.CreateForReads();
        }
        catch
        {
            // Best effort - return null if creation fails
            return null;
        }
    }

    /// <summary>
    ///     Initializes the status bar labels, colors and initial message from the resolved tool
    ///     availability.
    /// </summary>
    private void InitializeStatusBar()
    {
        _ = Dispatcher.UIThread.InvokeAsync(() =>
        {
            try
            {
                StatusBarChdSharp.Text = " CHDSharp ";
                StatusBarChdSharp.Foreground = FindBrush("SuccessTextBrush");
                StatusBarChdman.Text = " CHDMAN ";
                StatusBarChdman.Foreground = _isChdmanAvailable
                    ? FindBrush("SuccessTextBrush")
                    : OperatingSystem.IsWindows()
                        ? FindBrush("FailedTextBrush")
                        : Brushes.Gray;
                StatusBarMessage.Text = "Ready";
                SpeedValue.Text = "0.0 MB/s";
            }
            catch (Exception ex)
            {
                LogError("StatusBar Initialization Error", ex);
            }
        });
    }

    /// <summary>
    ///     Looks up a brush resource from the application resources, falling back to gray.
    /// </summary>
    /// <param name="resourceKey">The resource key to look up.</param>
    private static IBrush FindBrush(string resourceKey)
    {
        if (
            Application.Current is { } app
            && app.TryFindResource(resourceKey, out var resource)
            && resource is IBrush brush
        )
        {
            return brush;
        }

        return Brushes.Gray;
    }

    /// <summary>Deletes leftover temp directories from previous runs in the background.</summary>
    private static void CleanupLeftoverTempDirectories()
    {
        _ = Task.Run(static () =>
        {
            var utcNow = DateTime.UtcNow;

            try
            {
                foreach (var basePath in PathUtils.GetPossibleTempBasePaths())
                {
                    try
                    {
                        string[] tempPrefixes = [TempDirPrefix, UpdateTempDirPrefix];
                        foreach (var prefix in tempPrefixes)
                        {
                            var directories = Directory.GetDirectories(basePath, $"{prefix}*");
                            foreach (var dir in directories)
                            {
                                try
                                {
                                    // Only remove directories old enough to be orphaned. A conversion
                                    // that started while this cleanup was pending uses a fresh
                                    // directory, and unlinking it on Unix would make the encoder
                                    // finish against a file that no longer has a name.
                                    if (!IsStaleTempDirectory(dir, utcNow, LeftoverTempMinimumAge))
                                        continue;

                                    Directory.Delete(dir, true);
                                    PathUtils.TryDeleteEmptyTempParent(dir);
                                }
                                catch (Exception ex)
                                    when (ex is IOException or UnauthorizedAccessException
                                        or ArgumentException or NotSupportedException
                                    )
                                {
                                    /* ignore */
                                }
                            }
                        }

                        // An empty fallback folder (its staged directories already gone) is
                        // removed too, so previous runs do not leave it on drive roots.
                        PathUtils.TryDeleteEmptyTempFolder(basePath);
                    }
                    catch (Exception ex)
                        when (ex is IOException or UnauthorizedAccessException
                            or ArgumentException or NotSupportedException
                        )
                    {
                        /* ignore */
                    }
                }

                CleanupStaleExplorerExtractions();
            }
            catch (Exception ex)
                when (ex is IOException or UnauthorizedAccessException or ArgumentException
                    or NotSupportedException
                )
            {
                /* ignore */
            }
        });
    }

    /// <summary>
    ///     Returns whether a temporary directory is old enough to be treated as a leftover from a
    ///     previous run. Fresh directories are kept because a conversion may still be writing to
    ///     them, and deleting a directory does not stop an open file on Unix.
    /// </summary>
    /// <param name="directory">Directory to test.</param>
    /// <param name="utcNow">Current UTC time.</param>
    /// <param name="minimumAge">Minimum age before the directory is considered orphaned.</param>
    /// <returns>True when the directory is old enough to delete.</returns>
    internal static bool IsStaleTempDirectory(
        string directory,
        DateTime utcNow,
        TimeSpan minimumAge
    )
    {
        return utcNow - Directory.GetLastWriteTimeUtc(directory) >= minimumAge;
    }

    /// <summary>
    ///     Removes Explorer temp extractions older than a day. A viewer launched from a previous
    ///     run may still hold a recent one open, so only clearly stale folders are removed.
    /// </summary>
    private static void CleanupStaleExplorerExtractions()
    {
        try
        {
            var explorerRoot = Path.Combine(
                Path.GetTempPath(),
                AppConfig.ApplicationName,
                "Explorer"
            );
            if (!Directory.Exists(explorerRoot)) return;

            var cutoff = DateTime.UtcNow.AddDays(-1);
            foreach (var directory in Directory.GetDirectories(explorerRoot))
            {
                try
                {
                    if (Directory.GetCreationTimeUtc(directory) < cutoff)
                        Directory.Delete(directory, true);
                }
                catch
                {
                    /* ignore */
                }
            }
        }
        catch
        {
            /* ignore */
        }
    }

    /// <summary>Updates the status bar message on the UI thread.</summary>
    /// <param name="message">The message to show.</param>
    private void UpdateStatusBarMessage(string message)
    {
        _ = Dispatcher.UIThread.InvokeAsync(() => StatusBarMessage.Text = message);
    }

    /// <summary>
    ///     Checks that an executable exists and can be opened for reading, reporting a user-facing
    ///     error when it cannot.
    /// </summary>
    /// <param name="exePath">Full path of the executable.</param>
    /// <param name="exeName">Name used in log and error messages.</param>
    /// <returns>True when the executable is accessible.</returns>
    private async Task<bool> ValidateExecutableAccessAsync(string exePath, string exeName)
    {
        try
        {
            if (!File.Exists(exePath))
            {
                LogError($" {exeName} not found at: {exePath}");
                ShowError($"{exeName} not found.");
                return false;
            }

            // Check if file has executable extension (Windows only; Unix tools have no extension)
            if (
                OperatingSystem.IsWindows()
                && !exePath.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)
            )
            {
                LogError($" {exeName} is not an executable file.");
                ShowError($"{exeName} is not a valid executable.");
                return false;
            }

            // Check for read access. The sharing level mirrors how Windows itself opens executable
            // images (read + delete), so a chdman.exe currently running under another instance of
            // this app, or briefly held open by an antivirus scan, does not produce a false
            // "locked by another process" abort; only a file that cannot be opened at all fails.
            try
            {
                await using (
                    File.Open(
                        exePath,
                        FileMode.Open,
                        FileAccess.Read,
                        FileShare.Read | FileShare.Delete
                    )
                )
                {
                    // File is readable and can be executed
                }
            }
            catch (IOException ioEx)
                when (ioEx.Message.Contains(
                          "being used by another process",
                          StringComparison.OrdinalIgnoreCase
                      )
                     )
            {
                LogError(
                    $" {exeName} cannot be opened - it is held with incompatible access by another process."
                );
                LogMessage(
                    "       Close other instances of this application and any antivirus scan in progress, then try again."
                );
                ShowError($"{exeName} is currently in use by another process.");
                return false;
            }

            return true;
        }
        catch (UnauthorizedAccessException)
        {
            LogError($" Cannot access {exeName}. Insufficient permissions.");
            ShowError($"Access denied to {exeName}. Check antivirus or permissions.");
            return false;
        }
        catch (Exception ex)
        {
            LogError($"Cannot access {exeName}. {ex.Message}", ex);
            ShowError(
                $"Cannot access {exeName}. Check permissions and ensure the file is not in use."
            );
            return false;
        }
    }

    /// <summary>
    ///     Validates that chdman.exe is compatible with the current OS platform.
    ///     This catches Win32Exception (0x800700C1) when the executable is not valid for this OS.
    /// </summary>
    private async Task<bool> ValidateChdmanCompatibilityAsync(
        string chdmanPath,
        CancellationToken token
    )
    {
        using var process = new Process();
        try
        {
            process.StartInfo = new ProcessStartInfo
            {
                FileName = chdmanPath,
                Arguments = "help",
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true,
                ErrorDialog = false
            };

            process.Start();
            await process.WaitForExitAsync(token);

            // A negative exit code means Windows terminated chdman abnormally (e.g. 0xC000001D
            // illegal instruction on a CPU without the SIMD extensions this build was compiled
            // with). The exe launches fine but will crash on every conversion, so stop before the
            // batch starts instead of failing each file with "produced no error output".
            if (process.ExitCode < 0)
            {
                LogError(
                    $" chdman.exe terminated abnormally during the startup check (exit code {process.ExitCode}{DescribeChdmanCrash(process.ExitCode)})."
                );
                LogWarning(
                    "       The bundled chdman.exe is likely incompatible with this computer's CPU or Windows version, or was damaged/quarantined by antivirus software."
                );
                LogMessage(
                    "       Replace chdman.exe with a build that matches your CPU and Windows version (e.g. an official MAME tools release) and add an antivirus exclusion for it."
                );
                ShowError(
                    $"chdman.exe crashed during the startup check (exit code {process.ExitCode}).\n\n"
                    + "The bundled build may be incompatible with this computer's CPU, or it was damaged/quarantined by antivirus software.\n"
                    + "Replace chdman.exe with a build that matches your CPU and check your antivirus settings."
                );
                return false;
            }

            return true;
        }
        catch (OperationCanceledException)
        {
            if (!process.HasExited)
            {
                try
                {
                    process.Kill(true);
                    await Task.Run(() => process.WaitForExit(5000), CancellationToken.None);
                }
                catch
                {
                    // Best effort - ignore errors during cleanup
                }
            }

            throw;
        }
        catch (Win32Exception ex)
            when (ex.NativeErrorCode == 193
                  || ex.Message.Contains("not a valid application", StringComparison.Ordinal)
                 )
        {
            LogError(" The bundled chdman.exe is not compatible with this version of Windows.");
            LogMessage(
                "       This typically occurs when running on older Windows versions (e.g., Windows 7)."
            );
            LogMessage(
                "       It can also occur when files from the win-arm64 release are copied into a win-x64 installation (or vice versa) - keep the two releases separate."
            );
            LogMessage(
                "       Please download a compatible version of chdman.exe from MAME releases."
            );
            ShowError(
                "chdman.exe is not compatible with this OS.\n\n"
                + "The bundled chdman.exe requires a newer Windows version, or it belongs to the other architecture release (win-x64 vs win-arm64).\n"
                + "For Windows 7, please obtain a compatible chdman.exe from an older MAME release."
            );
            return false;
        }
        catch (Win32Exception ex) when (ex.NativeErrorCode == 5)
        {
            LogError($" Access denied when trying to start {Path.GetFileName(chdmanPath)}.");
            LogMessage(
                "       This can be caused by antivirus blocking the executable or insufficient file permissions."
            );
            ShowError(
                $"Access denied to {Path.GetFileName(chdmanPath)}.\n\nPlease check your antivirus settings or file permissions."
            );
            return false;
        }
        catch (Exception ex)
        {
            // Ensure process is terminated on any other exception
            if (!process.HasExited)
            {
                try
                {
                    process.Kill(true);
                    await Task.Run(() => process.WaitForExit(5000), CancellationToken.None);
                }
                catch
                {
                    // Best effort - ignore errors during cleanup
                }
            }

            // Other errors are acceptable - at least the exe started or we have a generic error
            LogWarning($"Could not validate chdman compatibility: {ex.Message}", ex);
            SafeFireAndForget(ReportBugAsync("Could not validate chdman compatibility", ex));
            return true;
        }
    }

    /// <summary>Writes OS, architecture and resolved tool details to the activity log.</summary>
    private void LogEnvironmentDetails()
    {
        try
        {
            var sb = new StringBuilder();
            sb.AppendLine("=== Environment Details ===");
            sb.AppendLine(CultureInfo.InvariantCulture, $"OS: {Environment.OSVersion}");
            sb.AppendLine(CultureInfo.InvariantCulture, $"User: {Environment.UserName}");
            sb.AppendLine(
                CultureInfo.InvariantCulture,
                $"Process Architecture: {RuntimeInformation.ProcessArchitecture}"
            );
            sb.AppendLine(
                CultureInfo.InvariantCulture,
                $"OS Architecture: {RuntimeInformation.OSArchitecture}"
            );
            sb.AppendLine(
                CultureInfo.InvariantCulture,
                $"chdman executable: {_chdmanResolvedName} ({(_isChdmanAvailable ? "found" : "NOT FOUND")})"
            );
            sb.AppendLine("CHDSharp encoder: built-in (always available)");
            LogMessage(sb.ToString());
        }
        catch
        {
            /* ignore */
        }
    }

    /// <summary>Writes the conversion mode welcome and readiness messages to the activity log.</summary>
    private void DisplayConversionInstructionsInLog()
    {
        LogMessage($"Welcome to {AppConfig.ApplicationName}. (Conversion Mode)");
        if (!_isChdmanAvailable && OperatingSystem.IsWindows())
        {
            LogWarning(
                " chdman.exe not found; conversions will use the built-in CHDSharp encoder."
            );
        }

        LogMessage(" Compression and optional delta-CHD settings are under Options.");
        LogMessage("--- Ready for Conversion ---");
    }

    /// <summary>Writes the verification mode welcome and readiness messages to the activity log.</summary>
    private void DisplayVerificationInstructionsInLog()
    {
        LogMessage($"Welcome to {AppConfig.ApplicationName}. (Verification Mode)");
        LogMessage(
            " For a differential child CHD, select its Parent CHD (or leave auto-detection on) under Options."
        );
        LogMessage("--- Ready for Verification ---");
    }

    /// <summary>Writes the extraction mode welcome, guidance and readiness messages to the activity log.</summary>
    private void DisplayExtractionInstructionsInLog()
    {
        LogMessage($"Welcome to {AppConfig.ApplicationName}. (Extraction Mode)");

        LogMessage(
            "This feature extracts CHD files back to their original format (ISO/BIN/CUE etc.)"
        );
        LogMessage(
            " For a differential child CHD, select its Parent CHD (or leave auto-detection on) under Options."
        );
        LogMessage("--- Ready for Extraction ---");
    }

    /// <summary>
    ///     Updates the activity log, status message and Explorer layout when the selected tab changes.
    /// </summary>
    private void MainTabControl_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        // Avalonia raises selection changes while the XAML is still being populated, before the
        // named controls exist; ignore those and react only to user/programmatic changes later.
        if (!_uiInitialized) return;

        if (e.Source is not TabControl control) return;

        if (!StartConversionButton.IsEnabled && !StartVerificationButton.IsEnabled) return;

        // The selection-changed handler already runs on the UI thread, so clear synchronously;
        // posting the clear would let it run after the mode instructions were queued and wipe them.
        ClearUiLog();
        if (control.SelectedItem is TabItem selectedTab)
        {
            switch (selectedTab.Name)
            {
                case "ConvertTab":
                    DisplayConversionInstructionsInLog();
                    UpdateStatusBarMessage("Ready for conversion");
                    SpeedValue.Text = "0.0 MB/s";
                    break;
                case "VerifyTab":
                    DisplayVerificationInstructionsInLog();
                    UpdateStatusBarMessage("Ready for verification");
                    break;
                case "ExtractTab":
                    DisplayExtractionInstructionsInLog();
                    UpdateStatusBarMessage("Ready for extraction");
                    break;
                case "RecompressTab":
                    DisplayRecompressInstructionsInLog();
                    UpdateStatusBarMessage("Ready to recompress");
                    break;
                case "ExplorerTab":
                    DisplayExplorerInstructionsInLog();
                    UpdateStatusBarMessage("Ready to explore");
                    break;
            }

            SetExplorerLayout(string.Equals(selectedTab.Name, "ExplorerTab", StringComparison.Ordinal));
        }

        UpdateWriteSpeedDisplay(0);
        UpdateReadSpeedDisplay(0);
    }

    /// <summary>
    ///     Cancels a running operation before closing, then disposes resources and shuts the
    ///     application down.
    /// </summary>
    private void Window_Closing(object? sender, WindowClosingEventArgs e)
    {
        _updateCancellation.Cancel();

        // Check if any operation is currently running using thread-safe Interlocked check
        var isOperationRunning = Interlocked.CompareExchange(ref _operationRunningState, 0, 0) != 0;

        if (isOperationRunning)
        {
            lock (_ctsLock)
            {
                if (!_cts.IsCancellationRequested)
                {
                    _cts.Cancel();
                    LogMessage("Cancelling operations before closing...");
                    UpdateStatusBarMessage("Cancelling...");
                }
            }

            _pendingClose = true;
            e.Cancel = true;
            return;
        }

        SaveAppOptions();
        Dispose();

        // Shutting down re-entrantly from inside Closing calls Close() on this window again,
        // which raises Closing again in a loop and the window never closes. Post the shutdown so
        // it runs after the close has completed (the desktop lifetime also shuts down on the
        // main window close, so this is the explicit, ordered path).
        Dispatcher.UIThread.Post(App.ShutdownApp, DispatcherPriority.Background);
    }

    /// <summary>Writes an informational message to the Serilog log and the on-screen activity log.</summary>
    /// <param name="message">The message to log.</param>
    private void LogMessage(string message)
    {
        Log.Information("{Message}", message);
        AppendToUiLog(message);
        RecordConversionDiagnostic(message, ConversionDiagnosticKind.Info);
    }

    /// <summary>Writes an error message to the Serilog log and the on-screen activity log.</summary>
    /// <param name="message">The message to log.</param>
    /// <param name="ex">Optional exception to log with the message.</param>
    private void LogError(string message, Exception? ex = null)
    {
        Log.Error(ex, "{Message}", message.TrimStart());
        AppendToUiLog($"ERROR: {message.TrimStart()}");
        RecordConversionDiagnostic(message, ConversionDiagnosticKind.Error);
    }

    /// <summary>Writes a warning message to the Serilog log and the on-screen activity log.</summary>
    /// <param name="message">The message to log.</param>
    /// <param name="ex">Optional exception to log with the message.</param>
    private void LogWarning(string message, Exception? ex = null)
    {
        Log.Warning(ex, "{Message}", message.TrimStart());
        AppendToUiLog($"WARNING: {message.TrimStart()}");
        RecordConversionDiagnostic(message, ConversionDiagnosticKind.Warning);
    }

    /// <summary>
    ///     Queues a timestamped line for the UI log. The line is written to the control by the
    ///     flush timer, which batches bursts and caps the on-screen text length.
    /// </summary>
    /// <param name="message">The message to append.</param>
    private void AppendToUiLog(string message)
    {
        if (message.Length > MaxLogLineLength)
            message = string.Concat(message.AsSpan(0, MaxLogLineLength), "...");

        var timestampedMessage = $"[{DateTime.Now:HH:mm:ss.fff}] {message}";

        lock (_logQueueLock)
        {
            if (_pendingLogLines.Count >= MaxPendingLogLines) _pendingLogLines.Dequeue();

            _pendingLogLines.Enqueue(timestampedMessage);
        }
    }

    /// <summary>
    ///     Writes the queued log lines to the control, dropping the oldest half of the on-screen
    ///     text when it exceeds the cap. At most <see cref="MaxLogLinesPerFlush" /> lines are
    ///     appended per tick, so a burst of output cannot stall the UI thread. Runs on the UI
    ///     thread from the flush timer.
    /// </summary>
    private void FlushPendingLogLines()
    {
        string[] lines;
        lock (_logQueueLock)
        {
            if (_pendingLogLines.Count == 0) return;

            var count = Math.Min(_pendingLogLines.Count, MaxLogLinesPerFlush);
            lines = new string[count];
            for (var i = 0; i < count; i++) lines[i] = _pendingLogLines.Dequeue();
        }

        try
        {
            if (LogViewer.Text.Length > MaxLogLength)
            {
                var excess = LogViewer.Text.Length - MaxLogLength / 2;
                LogViewer.SelectionStart = 0;
                LogViewer.SelectionLength = excess;
                LogViewer.SelectedText =
                    $"[{DateTime.Now:HH:mm:ss.fff}] --- Log truncated to keep app responsive ---{Environment.NewLine}";
            }

            LogViewer.AppendText(
                $"{string.Join(Environment.NewLine, lines)}{Environment.NewLine}"
            );
            LogViewer.ScrollToEnd();
        }
        catch
        {
            /* ignore logging errors */
        }
    }

    /// <summary>Clears the on-screen log and discards any lines queued for it.</summary>
    private void ClearUiLog()
    {
        lock (_logQueueLock)
        {
            _pendingLogLines.Clear();
        }

        LogViewer.Clear();
    }

    /// <summary>
    ///     Sets the input folder for conversion from a command line argument.
    /// </summary>
    /// <param name="path">The path to the input folder.</param>
    private void SetInputFolder(string path)
    {
        if (Directory.Exists(path))
        {
            ConversionInputFolderTextBox.Text = path;
            if (string.IsNullOrWhiteSpace(ConversionOutputFolderTextBox.Text))
            {
                ConversionOutputFolderTextBox.Text = path;
            }

            LogMessage($"Input folder set from command line: {path}");
            SafeFireAndForget(LoadFilesForConversionAsync());
        }
        else
        {
            LogMessage($"Warning: Command line path does not exist: {path}");
        }
    }

    /// <summary>Opens the folder picker for the conversion input folder.</summary>
    private async void BrowseConversionInputButton_ClickAsync(object? sender, RoutedEventArgs e)
    {
        try
        {
            await HandleFolderBrowseAsync(ConversionInputFolderTextBox, "Conversion input");
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Error in method BrowseConversionInputButton_ClickAsync");
        }
    }

    /// <summary>Opens the folder picker for the conversion output folder.</summary>
    private async void BrowseConversionOutputButton_ClickAsync(object? sender, RoutedEventArgs e)
    {
        try
        {
            await HandleFolderBrowseAsync(ConversionOutputFolderTextBox, "Conversion output");
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Error in method BrowseConversionOutputButton_ClickAsync");
        }
    }

    /// <summary>Opens the folder picker for the verification input folder.</summary>
    private async void BrowseVerificationInputButton_ClickAsync(object? sender, RoutedEventArgs e)
    {
        try
        {
            await HandleFolderBrowseAsync(VerificationInputFolderTextBox, "Verification input");
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Error in method BrowseVerificationInputButton_ClickAsync");
        }
    }

    /// <summary>Opens the folder picker for the extraction input folder.</summary>
    private async void BrowseExtractionInputButton_ClickAsync(object? sender, RoutedEventArgs e)
    {
        try
        {
            await HandleFolderBrowseAsync(ExtractionInputFolderTextBox, "Extraction input");
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Error in method BrowseExtractionInputButton_ClickAsync");
        }
    }

    /// <summary>Opens the folder picker for the extraction output folder.</summary>
    private async void BrowseExtractionOutputButton_ClickAsync(object? sender, RoutedEventArgs e)
    {
        try
        {
            await HandleFolderBrowseAsync(ExtractionOutputFolderTextBox, "Extraction output");
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Error in method BrowseExtractionOutputButton_ClickAsync");
        }
    }

    /// <summary>Validates the extraction inputs and options and runs the batch CHD extraction.</summary>
    private async void StartExtractionButton_ClickAsync(object sender, RoutedEventArgs e)
    {
        try
        {
            await Dispatcher.UIThread.InvokeAsync((Action)ClearUiLog);
            DisplayExtractionInstructionsInLog();

            var inputFolder = PathUtils.ValidateAndNormalizePath(
                ExtractionInputFolderTextBox.Text,
                "CHD Files Folder",
                ShowError,
                LogMessage
            );
            var outputFolder = PathUtils.ValidateAndNormalizePath(
                ExtractionOutputFolderTextBox.Text,
                "Output Folder",
                ShowError,
                LogMessage
            );

            if (inputFolder == null || outputFolder == null) return;

            if (!Directory.Exists(inputFolder))
            {
                ShowError($"Input folder does not exist: {inputFolder}");
                return;
            }

            if (!Directory.Exists(outputFolder))
            {
                ShowError($"Output folder does not exist: {outputFolder}");
                return;
            }

            var selectedFiles = _extractionFiles
                .Where(static f => f.IsSelected)
                .Select(static f => f.FullPath)
                .ToArray();
            if (selectedFiles.Length == 0)
            {
                ShowError("No files selected for extraction.");
                return;
            }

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

            // Extracting into the source folder is allowed and needs no warning: an extraction whose
            // output would replace existing files of the same name is diverted into a subfolder
            // instead (see ExtractChdAsync), so nothing is overwritten and nothing is asked.

            var extractionParentPath = ExtractionParentChdTextBox.Text;
            var autoDetectExtractionParent =
                AutoDetectExtractionParentCheckBox.IsChecked ?? true;
            if (
                !TryParseConversionSlice(
                    ExtractSliceStartTextBox.Text,
                    ExtractSliceLengthTextBox.Text,
                    out var extractSliceStart,
                    out var extractSliceLength,
                    out var extractSliceError
                )
            )
            {
                ShowError(extractSliceError ?? "The slice start/length values are not valid.");
                return;
            }

            _extractionSliceStart = extractSliceStart;
            _extractionSliceLength = extractSliceLength;

            RenewCancellationTokenSource();

            ResetOperationStats();
            SetControlsState(false);
            _activeOperation = "Extraction";
            await Task.Yield();
            StartOperationTimer();
            ResetSpeedCounters();

            var deleteOriginal = DeleteOriginalChdCheckBox.IsChecked ?? false;

            LogMessage("--- Starting batch extraction process... ---");
            _wasCancelled = false;

            try
            {
                CancellationToken token;
                lock (_ctsLock)
                {
                    token = _cts.Token;
                }

                await PerformBatchExtractionAsync(
                    inputFolder,
                    outputFolder,
                    deleteOriginal,
                    selectedFiles,
                    extractionParentPath,
                    autoDetectExtractionParent,
                    token
                );
            }
            catch (OperationCanceledException)
            {
                LogMessage("Extraction canceled.");
                _wasCancelled = true;
            }
            catch (Exception ex)
            {
                LogError(ex.Message, ex);
            }
            finally
            {
                await FinishOperationAsync("Extraction");
            }
        }
        catch (Exception ex)
        {
            LogError("StartExtractionButton_Click error", ex);
        }
    }

    /// <summary>
    ///     Shows a folder picker for a text box, stores the chosen path and refreshes the active tab's
    ///     file list.
    /// </summary>
    /// <param name="targetBox">Text box that receives the chosen folder.</param>
    /// <param name="logName">Folder type name used in the picker title and log messages.</param>
    private async Task HandleFolderBrowseAsync(TextBox targetBox, string logName)
    {
        var folder = await SelectFolderAsync($"Select {logName} folder");
        if (string.IsNullOrEmpty(folder))
        {
            return;
        }

        var normalized = PathUtils.ValidateAndNormalizePath(folder, logName, ShowError, LogMessage);
        if (normalized != null)
        {
            targetBox.Text = normalized;
            RefreshFileListForActiveTab();
        }

        if (targetBox == ConversionInputFolderTextBox && normalized != null)
        {
            if (string.IsNullOrWhiteSpace(ConversionOutputFolderTextBox.Text))
            {
                ConversionOutputFolderTextBox.Text = normalized;
            }

            _fileWatcher.StartWatching(normalized);
            if (_fileWatcher.IsWatching)
            {
                LogMessage($"Monitoring input folder for file changes: {normalized}");
            }
        }

        UpdateStatusBarMessage($"{logName} folder selected");
    }

    /// <summary>Reloads the file list for the currently selected tab.</summary>
    /// <returns><see langword="true" /> when the active tab has a rescanable file list.</returns>
    private bool RefreshFileListForActiveTab()
    {
        if (MainTabControl.SelectedItem is not TabItem selectedTab)
        {
            return false;
        }

        switch (selectedTab.Name)
        {
            case "ConvertTab":
                SafeFireAndForget(LoadFilesForConversionAsync());
                return true;
            case "VerifyTab":
                SafeFireAndForget(LoadFilesForVerificationAsync());
                return true;
            case "ExtractTab":
                SafeFireAndForget(LoadFilesForExtractionAsync());
                return true;
            case "RecompressTab":
                SafeFireAndForget(LoadFilesForRecompressionAsync());
                return true;
            default:
                return false;
        }
    }

    /// <summary>
    ///     Rescans the active tab's input folder for files added, removed or renamed outside the
    ///     application.
    /// </summary>
    private void RefreshFileListButton_Click(object? sender, RoutedEventArgs e)
    {
        RefreshActiveFileList();
    }

    /// <summary>Rescans the active tab's input folder unless a batch operation is running.</summary>
    private void RefreshActiveFileList()
    {
        if (Interlocked.CompareExchange(ref _operationRunningState, 0, 0) != 0)
        {
            return;
        }

        if (RefreshFileListForActiveTab())
        {
            UpdateStatusBarMessage("Refreshing file list...");
        }
    }

    /// <summary>
    ///     Captures the paths the user unchecked before a rescan, so a refresh keeps those rows
    ///     unchecked while any newly discovered files start selected.
    /// </summary>
    /// <param name="files">The current file list.</param>
    /// <returns>The full paths of the unchecked files.</returns>
    private static HashSet<string> GetDeselectedPaths(IEnumerable<FileItem> files)
    {
        return files
            .Where(static file => !file.IsSelected)
            .Select(static file => file.FullPath)
            .ToHashSet(
                OperatingSystem.IsWindows()
                    ? StringComparer.OrdinalIgnoreCase
                    : StringComparer.Ordinal
            );
    }

    /// <summary>Scans the conversion input folder and populates the conversion file grid.</summary>
    /// <returns>A task that completes when the file list has been loaded.</returns>
    private async Task LoadFilesForConversionAsync()
    {
        var inputFolder = ConversionInputFolderTextBox.Text;
        if (string.IsNullOrEmpty(inputFolder) || !Directory.Exists(inputFolder)) return;

        var includeSub = SearchSubfoldersConversionCheckBox.IsChecked ?? false;
        var deselectedPaths = GetDeselectedPaths(_conversionFiles);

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
                    RecurseSubdirectories = includeSub,
                    IgnoreInaccessible = true,
                    AttributesToSkip = FileAttributes.System | FileAttributes.Hidden
                };

                var paths = Directory
                    .GetFiles(inputFolder, "*.*", options)
                    .Where(static file =>
                        FileExtensions.AllSupportedInputExtensionsForConversionSet.Contains(
                            Path.GetExtension(file)
                        )
                    )
                    .ToList();

                // A raw image that a sibling descriptor already covers must not be offered as its own
                // input. Both would target the same CHD name, and because the raw image has no track
                // layout it fails in chdman - which would then delete the descriptor's good output.
                paths = await InputFileFilter.RemoveCompanionDataFilesAsync(
                    paths,
                    LogMessage,
                    token
                );

                // A multi-part RAR is decoded from its first volume, so only that volume is offered.
                paths = InputFileFilter.RemoveRarVolumeParts(paths, LogMessage);

                var files = paths
                        .ConvertAll(f =>
                        {
                            var item = new FileItem
                            {
                                FileName = Path.GetRelativePath(inputFolder, f),
                                FullPath = f,
                                FileSize = new FileInfo(f).Length,
                                IsSelected = !deselectedPaths.Contains(f)
                            };
                            if (
                                Path.GetExtension(f)
                                    .Equals(FileExtensions.Chd, StringComparison.OrdinalIgnoreCase)
                            )
                                item.ApplyQuickInfo(ChdQuickInfo.Describe(f));
                            return item;
                        })
                    ;

                Dispatcher.UIThread.Invoke(() =>
                {
                    _conversionFiles.Clear();
                    TotalFilesValue.Text = "0";
                });

                // Add items in chunks to avoid freezing the UI thread if there are thousands of files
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
                                    _conversionFiles.Add(item);
                                TotalFilesValue.Text = _conversionFiles.Count.ToString(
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
                    // Cancellation during chunked load is expected; partial results remain visible
                }
            },
            token
        ));
    }

    /// <summary>Scans the verification input folder for CHD files and populates the verification grid.</summary>
    /// <returns>A task that completes when the file list has been loaded.</returns>
    private async Task LoadFilesForVerificationAsync()
    {
        var inputFolder = VerificationInputFolderTextBox.Text;
        if (string.IsNullOrEmpty(inputFolder) || !Directory.Exists(inputFolder)) return;

        var includeSub = SearchSubfoldersVerificationCheckBox.IsChecked ?? false;
        var deselectedPaths = GetDeselectedPaths(_verificationFiles);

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
                    RecurseSubdirectories = includeSub,
                    IgnoreInaccessible = true,
                    AttributesToSkip = FileAttributes.System | FileAttributes.Hidden
                };

                var files = Directory
                    .GetFiles(inputFolder, "*", options)
                    .Where(f =>
                        Path.GetExtension(f).Equals(".chd", StringComparison.OrdinalIgnoreCase)
                    )
                    .Where(f =>
                    {
                        if (!includeSub) return true;

                        var relPath = Path.GetRelativePath(inputFolder, f);
                        var firstPart = relPath.Split(Path.DirectorySeparatorChar)[0];
                        return !firstPart.Equals("Success", StringComparison.OrdinalIgnoreCase)
                               && !firstPart.Equals("Failed", StringComparison.OrdinalIgnoreCase);
                    })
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
                    _verificationFiles.Clear();
                    TotalFilesValue.Text = "0";
                });

                // Add items in chunks to avoid freezing the UI thread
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
                                    _verificationFiles.Add(item);
                                TotalFilesValue.Text = _verificationFiles.Count.ToString(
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
                    // Cancellation during chunked load is expected; partial results remain visible
                }
            },
            token
        ));
    }

    /// <summary>Scans the extraction input folder for CHD files and populates the extraction grid.</summary>
    /// <returns>A task that completes when the file list has been loaded.</returns>
    private async Task LoadFilesForExtractionAsync()
    {
        var inputFolder = ExtractionInputFolderTextBox.Text;
        if (string.IsNullOrEmpty(inputFolder) || !Directory.Exists(inputFolder)) return;

        var includeSub = SearchSubfoldersExtractionCheckBox.IsChecked ?? false;
        var deselectedPaths = GetDeselectedPaths(_extractionFiles);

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
                    RecurseSubdirectories = includeSub,
                    IgnoreInaccessible = true,
                    AttributesToSkip = FileAttributes.System | FileAttributes.Hidden
                };

                var files = Directory
                    .GetFiles(inputFolder, "*", options)
                    .Where(f =>
                        Path.GetExtension(f).Equals(".chd", StringComparison.OrdinalIgnoreCase)
                    )
                    .Where(f =>
                    {
                        if (!includeSub) return true;

                        var relPath = Path.GetRelativePath(inputFolder, f);
                        var firstPart = relPath.Split(Path.DirectorySeparatorChar)[0];
                        return !firstPart.Equals("Success", StringComparison.OrdinalIgnoreCase)
                               && !firstPart.Equals("Failed", StringComparison.OrdinalIgnoreCase);
                    })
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
                    _extractionFiles.Clear();
                    TotalFilesValue.Text = "0";
                });

                // Add items in chunks to avoid freezing the UI thread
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
                                    _extractionFiles.Add(item);
                                TotalFilesValue.Text = _extractionFiles.Count.ToString(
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
                    // Cancellation during chunked load is expected; partial results remain visible
                }
            },
            token
        ));
    }

    /// <summary>Selects every conversion input file.</summary>
    private void SelectAllConversion_Click(object sender, RoutedEventArgs e)
    {
        foreach (var f in _conversionFiles) f.IsSelected = true;
    }

    /// <summary>Clears the selection of every conversion input file.</summary>
    private void DeselectAllConversion_Click(object sender, RoutedEventArgs e)
    {
        foreach (var f in _conversionFiles) f.IsSelected = false;
    }

    /// <summary>Selects only the conversion inputs that failed in the last batch.</summary>
    private void SelectFailedConversion_Click(object sender, RoutedEventArgs e)
    {
        var failed = _conversionFiles
            .Where(static f => string.Equals(f.Status, "Failed", StringComparison.Ordinal))
            .ToList();
        if (failed.Count == 0)
        {
            ShowError("No conversion failures are available to select.");
            return;
        }

        foreach (var file in _conversionFiles)
            file.IsSelected = string.Equals(file.Status, "Failed", StringComparison.Ordinal);

        LogMessage($"Selected {failed.Count} failed file(s) for retry.");
        UpdateStatusBarMessage("Ready to retry failed files");
    }

    /// <summary>
    ///     Moves every conversion input marked <c>Failed</c>, plus the data files its descriptor
    ///     references and every volume of a split set, into a <c>Failed</c> folder inside the source
    ///     folder. This is the one-click way to separate a difficult set from the rest of a large
    ///     collection.
    /// </summary>
    private async void MoveFailedConversion_ClickAsync(object? sender, RoutedEventArgs e)
    {
        try
        {
            var failed = _conversionFiles
                .Where(static f => string.Equals(f.Status, "Failed", StringComparison.Ordinal))
                .Select(static f => f.FullPath)
                .ToArray();
            if (failed.Length == 0)
            {
                ShowError("No conversion failures are available to move.");
                return;
            }

            var inputFolder = PathUtils.ValidateAndNormalizePath(
                ConversionInputFolderTextBox.Text,
                "Source Files Folder",
                ShowError,
                LogMessage
            );
            if (inputFolder == null) return;

            var destination = Path.Join(inputFolder, "Failed");
            Interlocked.Exchange(ref _operationRunningState, 1);
            RenewCancellationTokenSource();
            var token = GetCancellationToken();
            MoveFailedConversionButton.IsEnabled = false;
            StartConversionButton.IsEnabled = false;
            SelectFailedConversionButton.IsEnabled = false;
            CopyFailureDetailsButton.IsEnabled = false;
            SubmitSampleButton.IsEnabled = false;
            UpdateStatusBarMessage("Moving failed files...");

            var result = await SelectedInputMover.MoveAsync(
                destination,
                failed,
                LogMessage,
                message => LogError(message),
                token
            );

            if (result.MovedInputs.Count > 0)
            {
                var moved = new HashSet<string>(
                    result.MovedInputs,
                    OperatingSystem.IsWindows()
                        ? StringComparer.OrdinalIgnoreCase
                        : StringComparer.Ordinal
                );
                foreach (var item in _conversionFiles.Where(item => moved.Contains(item.FullPath)).ToList())
                {
                    _conversionFiles.Remove(item);
                }

                TotalFilesValue.Text = _conversionFiles.Count.ToString(
                    CultureInfo.InvariantCulture
                );
                LogMessage(
                    $" Moved {result.MovedInputs.Count} failed file(s) to: {destination}"
                );
            }

            if (result.FailedInputs.Count > 0)
            {
                var failedNames = string.Join(
                    ", ",
                    result.FailedInputs.Take(5).Select(static path => Path.GetFileName(path))
                );
                if (result.FailedInputs.Count > 5)
                    failedNames += $", and {result.FailedInputs.Count - 5} more";

                LogError(
                    $" {result.FailedInputs.Count} failed file(s) could not be moved: {failedNames}."
                );
                UpdateStatusBarMessage("Some failed files could not be moved");
            }
            else
            {
                UpdateStatusBarMessage("Failed files moved");
            }
        }
        catch (OperationCanceledException)
        {
            LogMessage(" Moving failed files canceled.");
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            LogError($"Could not move the failed files: {ex.Message}", ex);
            ShowError($"The failed files could not be moved:\n\n{ex.Message}");
        }
        finally
        {
            Interlocked.Exchange(ref _operationRunningState, 0);
            StartConversionButton.IsEnabled = true;
            var hasFailures = _conversionFiles.Any(static f =>
                string.Equals(f.Status, "Failed", StringComparison.Ordinal)
            );
            MoveFailedConversionButton.IsEnabled = hasFailures;
            SelectFailedConversionButton.IsEnabled = hasFailures;
            CopyFailureDetailsButton.IsEnabled = hasFailures;
            SubmitSampleButton.IsEnabled = hasFailures;

            if (_pendingClose) Close();
        }
    }

    /// <summary>
    ///     Copies the failed conversion rows with their reasons to the clipboard, so the user can
    ///     paste them into an issue or a message when asking for help with a file.
    /// </summary>
    private async void CopyFailureDetails_ClickAsync(object? sender, RoutedEventArgs e)
    {
        var failed = _conversionFiles
            .Where(static f => string.Equals(f.Status, "Failed", StringComparison.Ordinal))
            .ToList();
        if (failed.Count == 0)
        {
            ShowError("No conversion failures are available to copy.");
            return;
        }

        var builder = new StringBuilder();
        builder
            .AppendLine(
                CultureInfo.InvariantCulture,
                $"{AppConfig.ApplicationName} {typeof(AppConfig).Assembly.GetName().Version}"
            )
            .AppendLine(
                CultureInfo.InvariantCulture,
                $"Failed conversions: {failed.Count}"
            )
            .AppendLine();
        foreach (var file in failed)
        {
            builder.AppendLine(file.FullPath);
            builder.AppendLine(
                string.IsNullOrWhiteSpace(file.FailureReason)
                    ? "    Reason: (none recorded; see the activity log)"
                    : $"    Reason: {file.FailureReason}"
            );
        }

        var clipboard = GetTopLevel(this)?.Clipboard;
        if (clipboard is null)
        {
            ShowError("The clipboard is not available.");
            return;
        }

        try
        {
            await clipboard.SetTextAsync(builder.ToString());
            LogMessage($" Copied {failed.Count} failure detail(s) to the clipboard.");
            UpdateStatusBarMessage("Failure details copied");
        }
        catch (Exception ex)
            when (ex is InvalidOperationException or NotSupportedException
                or ObjectDisposedException or ExternalException or IOException
            )
        {
            LogError($"Could not copy the failure details: {ex.Message}", ex);
            ShowError($"The failure details could not be copied:\n\n{ex.Message}");
        }
    }

    /// <summary>
    ///     Uploads the checked failed input to the developer's private sample storage so the
    ///     conversion failure can be reproduced and investigated.
    /// </summary>
    private async void SubmitSample_ClickAsync(object? sender, RoutedEventArgs e)
    {
        try
        {
            var checkedFailed = _conversionFiles
                .Where(static f =>
                    string.Equals(f.Status, "Failed", StringComparison.Ordinal) && f.IsSelected
                )
                .ToList();

            if (checkedFailed.Count != 1)
            {
                ShowError("Check exactly one file marked Failed to submit as a diagnostic sample.");
                return;
            }

            var chosen = checkedFailed[0];
            List<(string FullPath, string EntryName)> uploadSet;
            try
            {
                uploadSet = await GetDiagnosticUploadSetAsync(
                    chosen.FullPath,
                    CancellationToken.None
                );
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                ShowError($"The file set could not be read:\n\n{ex.Message}");
                return;
            }

            if (uploadSet.Count == 0 || !File.Exists(chosen.FullPath))
            {
                ShowError($"The file no longer exists:\n\n{chosen.FullPath}");
                return;
            }

            var totalBytes = GetDiagnosticUploadSetBytes(uploadSet);
            if (totalBytes <= 0)
            {
                ShowError("The sample has no readable data to submit.");
                return;
            }

            var isSet = uploadSet.Count > 1;
            var reason = string.IsNullOrWhiteSpace(chosen.FailureReason)
                ? "No error detail was recorded."
                : chosen.FailureReason;
            if (reason.Length > 1500) reason = reason[..1500] + "...";

            var sizeDescription = isSet
                ? $"{ChdExplorerItem.FormatSize((ulong)totalBytes)} across {uploadSet.Count} files"
                : ChdExplorerItem.FormatSize((ulong)totalBytes);
            var setNote = isSet
                ? "\n\nThe set's cue/gdi/toc/ccd/mds data files and split volumes will be packed into one ZIP for the upload."
                : string.Empty;

            var answer = await ShowMessageBoxAsync(
                $"Submit '{chosen.FileName}' ({sizeDescription}) to the developer for investigation?\n\n"
                    + "The file is uploaded to private storage and used only to diagnose conversion failures. "
                    + "Only submit a file you have the right to share. Do not submit personal data."
                    + setNote
                    + $"\n\nRecorded reason:\n{reason}",
                "Submit Diagnostic Sample",
                MessageBoxButton.YesNo,
                MessageBoxImage.Question
            );
            if (answer != MessageBoxResult.Yes) return;

            RenewCancellationTokenSource();
            CancellationToken token;
            lock (_ctsLock)
            {
                token = _cts.Token;
            }

            SetControlsState(false);
            try
            {
                ProgressBar.IsIndeterminate = isSet;
                ProgressBar.Maximum = Math.Max(totalBytes, 1);
                ProgressBar.Value = 0;
                ProgressText.Text = isSet
                    ? "Preparing diagnostic sample ZIP..."
                    : "Uploading diagnostic sample...";
                UpdateStatusBarMessage(ProgressText.Text);

                var progress = new Progress<SampleUploadProgress>(state =>
                {
                    ProgressBar.IsIndeterminate = false;
                    ProgressBar.Maximum = Math.Max(state.TotalBytes, 1);
                    ProgressBar.Value = state.BytesUploaded;
                    ProgressText.Text =
                        $"Uploading diagnostic sample: {state.PercentComplete:0}% ({ChdExplorerItem.FormatSize((ulong)state.BytesUploaded)} of {ChdExplorerItem.FormatSize((ulong)state.TotalBytes)})";
                });

                var note = isSet
                    ? $"Set of {uploadSet.Count} files: {string.Join(", ", uploadSet.Select(static entry => entry.EntryName))}"
                    : null;
                if (note is { Length: > 1500 }) note = note[..1500];

                var result = await UploadDiagnosticSampleSetAsync(
                    uploadSet,
                    reason,
                    note,
                    progress,
                    token,
                    uploadLength =>
                    {
                        ProgressBar.IsIndeterminate = false;
                        ProgressBar.Maximum = Math.Max(uploadLength, 1);
                        ProgressBar.Value = 0;
                        ProgressText.Text = "Uploading diagnostic sample...";
                        UpdateStatusBarMessage(ProgressText.Text);
                    }
                );

                LogMessage($" Diagnostic sample submitted: {result.FileName} (id {result.Id}).");
                await ShowMessageBoxAsync(
                    $"The sample '{result.FileName}' was uploaded successfully.\n\n"
                        + $"Sample id: {result.Id}\n\n"
                        + "Thank you - it will help us reproduce and fix the conversion failure.",
                    "Sample Submitted",
                    MessageBoxButton.Ok,
                    MessageBoxImage.Information
                );
            }
            finally
            {
                ProgressBar.IsIndeterminate = false;
            }
        }
        catch (OperationCanceledException)
        {
            LogMessage(" Diagnostic sample upload canceled.");
        }
        catch (SampleUploadException ex)
        {
            LogError($" Could not submit the diagnostic sample: {ex.Message}");
            ShowError($"The sample could not be submitted:\n\n{ex.Message}");
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            LogError($" Could not submit the diagnostic sample: {ex.Message}", ex);
            ShowError($"The sample could not be submitted:\n\n{ex.Message}");
        }
        finally
        {
            ClearProgressDisplay();
            SetControlsState(true);
            UpdateStatusBarMessage("Ready for conversion");
            if (_pendingClose) Close();
        }
    }

    /// <summary>Enumerates the files that belong to one diagnostic sample upload.</summary>
    /// <param name="fullPath">Primary input path.</param>
    /// <param name="token">Cancellation token.</param>
    /// <returns>The files in the set with their relative ZIP entry names.</returns>
    private static async Task<List<(string FullPath, string EntryName)>> GetDiagnosticUploadSetAsync(
        string fullPath,
        CancellationToken token
    )
    {
        var entries = await SelectedInputMover
            .GetUploadSetEntriesAsync(fullPath, token)
            .ConfigureAwait(false);
        return [.. entries];
    }

    /// <summary>Returns the total readable byte count of a diagnostic upload set.</summary>
    /// <param name="uploadSet">Files in the upload set.</param>
    /// <returns>The total size in bytes, counting each readable file once.</returns>
    private static long GetDiagnosticUploadSetBytes(
        IReadOnlyList<(string FullPath, string EntryName)> uploadSet
    )
    {
        long totalBytes = 0;
        foreach (var file in uploadSet)
        {
            try
            {
                totalBytes += new FileInfo(file.FullPath).Length;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // A member that vanished is reported by the ZIP/upload step if it is needed.
            }
        }

        return totalBytes;
    }

    /// <summary>
    ///     Uploads one diagnostic sample set, packing descriptor companions into a ZIP when the set
    ///     contains more than one file. The temporary ZIP is always removed after the attempt.
    /// </summary>
    /// <param name="uploadSet">Files in the set with their relative ZIP entry names.</param>
    /// <param name="reason">Failure reason recorded with the sample.</param>
    /// <param name="note">Optional note recorded with the sample.</param>
    /// <param name="progress">Optional upload progress receiver.</param>
    /// <param name="token">Cancellation token.</param>
    /// <param name="onUploadFileReady">
    ///     Optional callback receiving the final upload file size before the HTTP upload starts.
    /// </param>
    /// <returns>The uploaded sample id and file name.</returns>
    private async Task<(Guid Id, string FileName)> UploadDiagnosticSampleSetAsync(
        IReadOnlyList<(string FullPath, string EntryName)> uploadSet,
        string reason,
        string? note,
        IProgress<SampleUploadProgress>? progress,
        CancellationToken token,
        Action<long>? onUploadFileReady = null
    )
    {
        var isSet = uploadSet.Count > 1;
        var uploadPath = uploadSet[0].FullPath;
        string? temporaryZip = null;
        try
        {
            if (isSet)
            {
                var baseName = PathUtils.SanitizeFileName(
                    Path.GetFileNameWithoutExtension(uploadSet[0].FullPath)
                );
                if (baseName.Length > 40) baseName = baseName[..40];
                temporaryZip = Path.Join(
                    Path.GetTempPath(),
                    $"{baseName}.sample.{Guid.NewGuid().ToString("N")[..8]}.zip"
                );
                var zipPath = temporaryZip;
                await Task.Run(
                    () =>
                    {
                        using var archive = ZipFile.Open(zipPath, ZipArchiveMode.Create);
                        foreach (var file in uploadSet)
                        {
                            token.ThrowIfCancellationRequested();
                            archive.CreateEntryFromFile(
                                file.FullPath,
                                file.EntryName,
                                CompressionLevel.Fastest
                            );
                        }
                    },
                    token
                );
                uploadPath = temporaryZip;
            }

            long uploadLength;
            try
            {
                uploadLength = new FileInfo(uploadPath).Length;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                uploadLength = 0;
            }

            onUploadFileReady?.Invoke(uploadLength);

            return await SampleUploadService.UploadAsync(
                uploadPath,
                reason,
                note,
                progress,
                token
            );
        }
        finally
        {
            if (temporaryZip is not null)
            {
                try
                {
                    if (File.Exists(temporaryZip)) File.Delete(temporaryZip);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    LogWarning($" Could not delete the temporary sample ZIP: {ex.Message}");
                }
            }
        }
    }

    /// <summary>
    ///     Asks the user for consent to upload the source sample when CHDSharp reports an encoder
    ///     defect (including recovered defects). The upload only runs after explicit approval.
    /// </summary>
    /// <param name="fullPath">Path of the source input that triggered the defect.</param>
    /// <param name="reason">Short defect reason recorded with the sample.</param>
    /// <param name="note">Optional detailed diagnostics recorded with the sample.</param>
    /// <param name="token">Cancellation token.</param>
    /// <returns>A task that completes after the prompt/upload finishes or is declined.</returns>
    private async Task OfferDiagnosticSampleUploadAsync(
        string fullPath,
        string reason,
        string? note,
        CancellationToken token
    )
    {
        if (
            !_uiInitialized
            || token.IsCancellationRequested
            || string.IsNullOrWhiteSpace(fullPath)
            || !File.Exists(fullPath)
        )
            return;

        string normalizedPath;
        try
        {
            normalizedPath = Path.GetFullPath(fullPath);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return;
        }

        if (_offeredDiagnosticSamples.Contains(normalizedPath)) return;

        List<(string FullPath, string EntryName)> uploadSet;
        try
        {
            uploadSet = await GetDiagnosticUploadSetAsync(fullPath, token);
        }
        catch (OperationCanceledException)
        {
            return;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            LogMessage(
                $" Diagnostic sample upload skipped for '{Path.GetFileName(fullPath)}': the file set could not be read ({ex.Message})."
            );
            return;
        }

        if (uploadSet.Count == 0 || !File.Exists(fullPath)) return;
        var totalBytes = GetDiagnosticUploadSetBytes(uploadSet);
        if (totalBytes <= 0 || token.IsCancellationRequested) return;
        if (!_offeredDiagnosticSamples.Add(normalizedPath)) return;
        var isSet = uploadSet.Count > 1;
        var sizeDescription = isSet
            ? $"{ChdExplorerItem.FormatSize((ulong)totalBytes)} across {uploadSet.Count} files"
            : ChdExplorerItem.FormatSize((ulong)totalBytes);
        var setNote = isSet
            ? "\n\nThe set's cue/gdi/toc/ccd/mds data files and split volumes will be packed into one ZIP for the upload."
            : string.Empty;
        var answer = await ShowMessageBoxAsync(
            $"CHDSharp reported an internal encoder problem while converting '{Path.GetFileName(fullPath)}'.\n\n"
                + $"May CHD Studio send this source{(isSet ? " set" : string.Empty)} ({sizeDescription}) to the developer for debugging so the defect can be reproduced and fixed?\n\n"
                + "If you approve, the sample is sent through CHD Studio's diagnostic sample service to private storage and used only to debug encoder failures. "
                + "Only approve if you have the right to share it. Do not submit personal data."
                + setNote,
            "Send Diagnostic Sample?",
            MessageBoxButton.YesNo,
            MessageBoxImage.Question
        );
        if (answer != MessageBoxResult.Yes)
        {
            LogMessage($" Diagnostic sample not submitted for '{Path.GetFileName(fullPath)}'.");
            return;
        }

        if (token.IsCancellationRequested) return;

        var previousText = ProgressText.Text ?? string.Empty;
        var previousMaximum = ProgressBar.Maximum;
        var previousValue = ProgressBar.Value;
        var previousIndeterminate = ProgressBar.IsIndeterminate;
        try
        {
            ProgressBar.IsIndeterminate = isSet;
            ProgressBar.Maximum = Math.Max(totalBytes, 1);
            ProgressBar.Value = 0;
            ProgressText.Text = isSet
                ? "Preparing diagnostic sample ZIP..."
                : "Uploading diagnostic sample...";
            UpdateStatusBarMessage(ProgressText.Text);

            var progress = new Progress<SampleUploadProgress>(state =>
            {
                ProgressBar.IsIndeterminate = false;
                ProgressBar.Maximum = Math.Max(state.TotalBytes, 1);
                ProgressBar.Value = state.BytesUploaded;
                ProgressText.Text =
                    $"Uploading diagnostic sample: {state.PercentComplete:0}% ({ChdExplorerItem.FormatSize((ulong)state.BytesUploaded)} of {ChdExplorerItem.FormatSize((ulong)state.TotalBytes)})";
            });

            var sampleReason = string.IsNullOrWhiteSpace(reason)
                ? "CHDSharp encoder defect"
                : reason;
            if (sampleReason.Length > 1500) sampleReason = sampleReason[..1500] + "...";
            var sampleNote = note;
            if (sampleNote is { Length: > 1500 }) sampleNote = sampleNote[..1500] + "...";

            var result = await UploadDiagnosticSampleSetAsync(
                uploadSet,
                sampleReason,
                sampleNote,
                progress,
                token,
                uploadLength =>
                {
                    ProgressBar.IsIndeterminate = false;
                    ProgressBar.Maximum = Math.Max(uploadLength, 1);
                    ProgressBar.Value = 0;
                    ProgressText.Text = "Uploading diagnostic sample...";
                    UpdateStatusBarMessage(ProgressText.Text);
                }
            );
            LogMessage($" Diagnostic sample submitted: {result.FileName} (id {result.Id}).");
            await ShowMessageBoxAsync(
                $"The sample '{result.FileName}' was uploaded successfully.\n\n"
                    + $"Sample id: {result.Id}\n\n"
                    + "Thank you - it will help us reproduce and fix the encoder defect.",
                "Sample Submitted",
                MessageBoxButton.Ok,
                MessageBoxImage.Information
            );
        }
        catch (OperationCanceledException)
        {
            LogMessage(" Diagnostic sample upload canceled.");
        }
        catch (SampleUploadException ex)
        {
            LogMessage(
                $" Diagnostic sample upload failed for '{Path.GetFileName(fullPath)}': {ex.Message}"
            );
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            LogMessage(
                $" Diagnostic sample upload failed for '{Path.GetFileName(fullPath)}': {ex.Message}"
            );
        }
        finally
        {
            ProgressBar.IsIndeterminate = previousIndeterminate;
            ProgressBar.Maximum = previousMaximum;
            ProgressBar.Value = previousValue;
            ProgressText.Text = previousText;
            if (
                string.Equals(
                    _activeOperation,
                    "Conversion",
                    StringComparison.OrdinalIgnoreCase
                )
            )
                UpdateStatusBarMessage("Converting files...");
        }
    }

    /// <summary>Selects every verification CHD file.</summary>
    private void SelectAllVerification_Click(object sender, RoutedEventArgs e)
    {
        foreach (var f in _verificationFiles) f.IsSelected = true;
    }

    /// <summary>Clears the selection of every verification CHD file.</summary>
    private void DeselectAllVerification_Click(object sender, RoutedEventArgs e)
    {
        foreach (var f in _verificationFiles) f.IsSelected = false;
    }

    /// <summary>Selects every extraction CHD file.</summary>
    private void SelectAllExtraction_Click(object sender, RoutedEventArgs e)
    {
        foreach (var f in _extractionFiles) f.IsSelected = true;
    }

    /// <summary>Clears the selection of every extraction CHD file.</summary>
    private void DeselectAllExtraction_Click(object sender, RoutedEventArgs e)
    {
        foreach (var f in _extractionFiles) f.IsSelected = false;
    }

    /// <summary>
    ///     Opens the blank hard-disk CHD dialog and creates the image through CHDSharp.
    /// </summary>
    /// <param name="sender">Event sender.</param>
    /// <param name="e">Click event arguments.</param>
    // ReSharper disable once UnusedMember.Local
    private async void CreateBlankHdButton_ClickAsync(object? sender, RoutedEventArgs e)
    {
        try
        {
            if (Interlocked.CompareExchange(ref _operationRunningState, 0, 0) != 0)
                return;

            var dialog = new BlankHdWindow();
            await dialog.ShowDialog(this);
            if (dialog.Request is not { } request)
                return;

            await CreateBlankHdAsync(request);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            LogError("Create blank HD CHD error", ex);
        }
    }

    /// <summary>
    ///     Creates a blank hard-disk CHD at the requested destination through a staging file,
    ///     verifies it with CHDSharp, and moves it into place.
    /// </summary>
    /// <param name="request">Validated creation request.</param>
    /// <returns>A task that completes when the operation finishes.</returns>
    private async Task CreateBlankHdAsync(BlankHdCreateRequest request)
    {
        var outputPath = Path.GetFullPath(request.OutputPath);
        if (Directory.Exists(outputPath))
        {
            LogMessage($" The output path is a directory, not a CHD file: {outputPath}");
            return;
        }

        var outputDir = Path.GetDirectoryName(outputPath);
        if (string.IsNullOrEmpty(outputDir))
        {
            LogMessage($" The output folder could not be determined for '{outputPath}'.");
            return;
        }

        if (!PathUtils.TryCreateDirectory(outputDir, out var directoryError))
        {
            LogMessage(
                $" The output folder is not available: {outputDir} ({directoryError})."
            );
            return;
        }

        var staging = Path.Join(
            outputDir,
            Path.GetFileNameWithoutExtension(outputPath)
                + "."
                + Guid.NewGuid().ToString("N")[..8]
                + StagingExtension
        );
        var stagingRequest = request with { OutputPath = staging };
        var cores = Math.Clamp(Environment.ProcessorCount, 1, 64);
        var operationStarted = false;
        try
        {
            await Dispatcher.UIThread.InvokeAsync((Action)ClearUiLog);
            LogMessage($"Creating blank HD CHD: {Path.GetFileName(outputPath)}");
            RenewCancellationTokenSource();
            ResetOperationStats();
            _totalFilesProcessed = 1;
            SetControlsState(false);
            _activeOperation = "Blank HD creation";
            await Task.Yield();
            StartOperationTimer();
            ResetSpeedCounters();
            _wasCancelled = false;
            UpdateProgressDisplay(
                0,
                1,
                Path.GetFileName(outputPath),
                "Creating blank HD"
            );
            UpdateStatusBarMessage("Creating blank HD CHD...");
            operationStarted = true;

            CancellationToken token;
            lock (_ctsLock)
            {
                token = _cts.Token;
            }

            var progress = new ChdSharpProgressLogger(LogMessage, "Compressing");
            BlankHdCreateResult result;
            try
            {
                result = await Task.Run(
                    () =>
                        ChdBlankHdService.Create(
                            stagingRequest,
                            cores,
                            progress.ReportHunk,
                            token
                        ),
                    token
                );
            }
            catch (OperationCanceledException)
            {
                LogMessage(" Blank HD CHD creation canceled.");
                _wasCancelled = true;
                return;
            }
            catch (Exception ex)
                when (ex is ArgumentException or InvalidDataException or IOException
                    or UnauthorizedAccessException
                )
            {
                _failedCount = 1;
                LogMessage($" Failed to create blank HD CHD: {ex.Message}");
                return;
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                _failedCount = 1;
                var codecs = ChdBlankHdService.DescribeCodecs(request.Compression);
                var sectorSize = ResolveRequestedSectorSize(request);
                var context = EncoderDiagnostics.BuildChdSharpContext(
                    "createhd",
                    outputPath,
                    null,
                    cores,
                    codecs,
                    codecs,
                    "none",
                    request.HunkBytes,
                    sectorSize,
                    false,
                    null,
                    ex.Message,
                    null,
                    null,
                    File.Exists(staging)
                        ? EncoderDiagnostics.DescribeChdFile(staging)
                        : null,
                    null,
                    null
                );
                LogError(
                    EncoderDiagnostics.Append(
                        $" CHDSharp blank HD creation failed: {ex.Message}",
                        context
                    ),
                    ex
                );
                return;
            }

            if (!File.Exists(staging))
            {
                _failedCount = 1;
                LogMessage(
                    $" Blank HD CHD creation produced no output file at '{staging}'."
                );
                return;
            }

            long stagingLength;
            try
            {
                stagingLength = new FileInfo(staging).Length;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                _failedCount = 1;
                LogMessage(
                    $" The blank HD CHD output could not be read: {ex.Message}"
                );
                return;
            }

            if (stagingLength == 0)
            {
                _failedCount = 1;
                LogMessage(" Blank HD CHD creation produced an empty output file.");
                return;
            }

            ChdResult check;
            try
            {
                ChdSharpLoggerFactory.TakeLastWarning();
                check = await Task.Run(
                    () =>
                    {
                        using var stream = File.OpenRead(staging);
                        return Chd.CheckFile(
                            stream,
                            Path.GetFileName(staging),
                            true,
                            cancellationToken: token
                        );
                    },
                    token
                );
            }
            catch (OperationCanceledException)
            {
                LogMessage(" Blank HD CHD creation canceled.");
                _wasCancelled = true;
                return;
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                _failedCount = 1;
                var detail = ChdSharpLoggerFactory.TakeLastWarning();
                var reason = string.IsNullOrWhiteSpace(detail)
                    ? ex.Message
                    : $"{ex.Message} ({detail})";
                var context = BuildBlankHdDiagnostics(
                    request,
                    outputPath,
                    staging,
                    cores,
                    reason
                );
                LogError(
                    EncoderDiagnostics.Append(
                        $" CHDSharp blank HD CHD output could not be validated: {reason}",
                        context
                    ),
                    ex
                );
                return;
            }

            if (!check.IsSuccess)
            {
                _failedCount = 1;
                var detail = ChdSharpLoggerFactory.TakeLastWarning();
                var reason = string.IsNullOrWhiteSpace(detail)
                    ? check.Error.GetMessage()
                    : $"{check.Error.GetMessage()} ({detail})";
                var context = BuildBlankHdDiagnostics(
                    request,
                    outputPath,
                    staging,
                    cores,
                    reason
                );
                LogError(
                    EncoderDiagnostics.Append(
                        $" CHDSharp blank HD CHD failed verification: {reason}",
                        context
                    )
                );
                return;
            }

            var moved = await RetryingFileOperations
                .TryMoveAsync(staging, outputPath, token, overwrite: true)
                .ConfigureAwait(false);
            if (!moved || !File.Exists(outputPath))
            {
                _failedCount = 1;
                LogMessage(
                    $" Failed to move the blank HD CHD to '{outputPath}'. Check that the destination is writable and not in use."
                );
                return;
            }

            _processedOkCount = 1;
            UpdateProgressDisplay(
                1,
                1,
                Path.GetFileName(outputPath),
                "Creating blank HD"
            );
            LogMessage(
                $" Created blank HD CHD: {Path.GetFileName(outputPath)} (CHD V{check.Version}, {result.TotalBytes.ToString("N0", CultureInfo.InvariantCulture)} bytes, CHS {result.Cylinders}/{result.Heads}/{result.Sectors}, sector {result.SectorSize.ToString("N0", CultureInfo.InvariantCulture)}, hunk {result.HunkBytes.ToString("N0", CultureInfo.InvariantCulture)}, codecs {result.Codecs})"
            );
            UpdateStatusBarMessage("Blank HD CHD created");
        }
        finally
        {
            TryBestEffortDelete(staging);
            if (operationStarted) await FinishOperationAsync("Blank HD creation");
        }
    }

    /// <summary>Resolves the sector size requested for encoder diagnostics.</summary>
    /// <param name="request">Creation request.</param>
    /// <returns>The sector size in bytes.</returns>
    private static uint ResolveRequestedSectorSize(BlankHdCreateRequest request)
    {
        if (
            request.GeometryMode == BlankHdGeometryMode.Template
            && request.TemplateId is { } templateId
            && templateId >= 0
            && templateId < HardDiskTemplates.Templates.Length
        )
        {
            return HardDiskTemplates.GetTemplate(templateId).SectorSize;
        }

        return request.SectorSize;
    }

    /// <summary>Builds CHDSharp diagnostics for a blank hard-disk creation failure.</summary>
    /// <param name="request">Creation request.</param>
    /// <param name="outputPath">Final output path.</param>
    /// <param name="staging">Staged CHD path.</param>
    /// <param name="cores">Worker count.</param>
    /// <param name="reason">Verification failure reason.</param>
    /// <returns>The diagnostic context.</returns>
    private static string BuildBlankHdDiagnostics(
        BlankHdCreateRequest request,
        string outputPath,
        string staging,
        int cores,
        string reason
    )
    {
        var codecs = ChdBlankHdService.DescribeCodecs(request.Compression);
        return EncoderDiagnostics.BuildChdSharpContext(
            "createhd",
            outputPath,
            null,
            cores,
            codecs,
            codecs,
            "none",
            request.HunkBytes,
            ResolveRequestedSectorSize(request),
            false,
            null,
            reason,
            null,
            null,
            EncoderDiagnostics.DescribeChdFile(staging),
            null,
            null
        );
    }

    /// <summary>Validates the conversion inputs and options and runs the batch conversion.</summary>
    private async void StartConversionButton_ClickAsync(object sender, RoutedEventArgs e)
    {
        try
        {
            await Dispatcher.UIThread.InvokeAsync((Action)ClearUiLog);
            DisplayConversionInstructionsInLog();

            var inputFolder = PathUtils.ValidateAndNormalizePath(
                ConversionInputFolderTextBox.Text,
                "Source Files Folder",
                ShowError,
                LogMessage
            );
            var outputFolder = PathUtils.ValidateAndNormalizePath(
                ConversionOutputFolderTextBox.Text,
                "Output CHD Folder",
                ShowError,
                LogMessage
            );
            if (inputFolder == null || outputFolder == null) return;

            // Converting in place is allowed. The output name is always "<base>.chd" and .chd is not
            // a conversion input, so a source file can never be the target; and since the conversion
            // stages to .chdtmp and only moves into place on success, an existing CHD of the same
            // name survives a failed run.
            if (PathUtils.IsSameOrInsideDirectory(inputFolder, outputFolder))
            {
                LogMessage(
                    " The output folder is inside the source folder, so CHDs will be written alongside the originals."
                );
            }

            var selectedFiles = _conversionFiles
                .Where(static f => f.IsSelected)
                .Select(static f => f.FullPath)
                .ToArray();
            if (selectedFiles.Length == 0)
            {
                ShowError("No files selected for conversion.");
                return;
            }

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

            var compressionPreset =
                (ConversionCompressionComboBox.SelectedItem as ChdCompressionPresetInfo)?.Preset
                ?? ChdCompressionPreset.Default;
            var createDelta = CreateDeltaChdCheckBox.IsChecked == true;
            var parentPath = ConversionParentChdTextBox.Text;
            if (createDelta && string.IsNullOrWhiteSpace(parentPath))
            {
                ShowError("Select a parent CHD before creating a delta CHD.");
                return;
            }

            if (createDelta && !File.Exists(parentPath))
            {
                ShowError($"The selected parent CHD does not exist:\n\n{parentPath}");
                return;
            }

            if (createDelta && !string.IsNullOrWhiteSpace(parentPath))
            {
                var collidingFile = selectedFiles.FirstOrDefault(file =>
                    PathsEqual(
                        ComputeOutputChdPath(file, inputFolder, outputFolder),
                        parentPath
                    )
                );
                if (collidingFile is not null)
                {
                    ShowError(
                        $"The output CHD for '{Path.GetFileName(collidingFile)}' would overwrite the selected parent CHD:\n\n{parentPath}\n\nChoose a different output folder."
                    );
                    return;
                }
            }

            var pspHunk = PspHunkSizeCheckBox.IsChecked == true;
            if (
                !TryParseOptionalHunkSize(
                    ConversionCustomHunkSizeTextBox.Text,
                    out var customHunkBytes,
                    out var customHunkError
                )
            )
            {
                ShowError(customHunkError ?? "The custom hunk size is not valid.");
                return;
            }

            if (
                !TryParseOptionalGeometrySize(
                    ConversionCustomUnitSizeTextBox.Text,
                    "Unit size",
                    out var customUnitBytes,
                    out var customUnitError
                )
            )
            {
                ShowError(customUnitError ?? "The custom unit size is not valid.");
                return;
            }

            if (pspHunk && (customHunkBytes.HasValue || customUnitBytes.HasValue))
            {
                ShowError(
                    "The PSP 2048-byte hunk preset cannot be combined with a custom hunk or unit size. "
                        + "Uncheck one of the options."
                );
                return;
            }

            if (createDelta && pspHunk)
            {
                ShowError(
                    "The PSP 2048-byte hunk size cannot be combined with a delta CHD. "
                        + "The parent CHD's hunk size must match, so uncheck one of the options."
                );
                return;
            }

            if (createDelta && (customHunkBytes.HasValue || customUnitBytes.HasValue))
            {
                ShowError(
                    "Custom hunk/unit sizes cannot be combined with a delta CHD. "
                        + "The parent CHD's geometry must match."
                );
                return;
            }

            if (
                !TryParseConversionSlice(
                    ConversionSliceStartTextBox.Text,
                    ConversionSliceLengthTextBox.Text,
                    out var sliceStart,
                    out var sliceLength,
                    out var sliceError
                )
            )
            {
                ShowError(
                    sliceError
                        ?? "The slice start/length values are not valid."
                );
                return;
            }

            _conversionCompressionPreset = compressionPreset;
            _createDeltaChd = createDelta;
            _conversionParentPath = createDelta ? parentPath : null;
            _pspHunkSize = pspHunk;
            _customHunkBytes = customHunkBytes;
            _customUnitBytes = customUnitBytes;
            _conversionSliceStart = sliceStart;
            _conversionSliceLength = sliceLength;

            RenewCancellationTokenSource();

            ResetOperationStats();
            SetControlsState(false);
            _activeOperation = "Conversion";
            await Task.Yield();
            StartOperationTimer();
            ResetSpeedCounters();

            var deleteFiles = DeleteOriginalsCheckBox.IsChecked ?? false;
            _conversionDeleteOriginals = deleteFiles;
            var processSmallerFirst = ProcessSmallerFirstCheckBox.IsChecked ?? false;
            var forceCd = ForceCreateCdCheckBox.IsChecked ?? false;
            var forceDvd = ForceCreateDvdCheckBox.IsChecked ?? false;

            var timeoutEnabled = EnableConversionTimeoutCheckBox.IsChecked ?? false;
            var timeoutMinutes =
                timeoutEnabled
                && int.TryParse(
                    ConversionTimeoutTextBox.Text,
                    CultureInfo.InvariantCulture,
                    out var mins
                )
                && mins > 0
                    ? (int?)Math.Min(mins, AppConfig.MaxConversionTimeoutHours * 60)
                    : null;

            LogMessage("--- Starting batch conversion process... ---");
            if (pspHunk)
                LogMessage(
                    "PSP mode: using createdvd with a 2048-byte hunk size (-hs 2048)."
                );
            if (customHunkBytes.HasValue || customUnitBytes.HasValue)
            {
                LogMessage(
                    $"Custom geometry: hunk size {customHunkBytes?.ToString(CultureInfo.InvariantCulture) ?? "default"}, unit size {customUnitBytes?.ToString(CultureInfo.InvariantCulture) ?? "default"}."
                );
            }

            _wasCancelled = false;

            try
            {
                CancellationToken token;
                lock (_ctsLock)
                {
                    token = _cts.Token;
                }

                await PerformBatchConversionAsync(
                    _chdmanExePath,
                    inputFolder,
                    outputFolder,
                    deleteFiles,
                    processSmallerFirst,
                    forceCd,
                    forceDvd,
                    timeoutMinutes,
                    selectedFiles,
                    token
                );
            }
            catch (OperationCanceledException)
            {
                LogMessage("Conversion canceled.");
                _wasCancelled = true;
            }
            catch (Exception ex)
                when (ex is IOException or UnauthorizedAccessException or ArgumentException
                    or NotSupportedException or SecurityException
                )
            {
                LogError(ex.Message, ex);
            }
            finally
            {
                // A cancelled or aborted batch can leave the file that was in flight marked
                // "Converting"; it did not finish, so return it to the retryable state.
                foreach (
                    var item in _conversionFiles.Where(static item =>
                        string.Equals(item.Status, "Converting", StringComparison.Ordinal)
                    )
                )
                {
                    item.Status = "Pending";
                    item.FailureReason = string.Empty;
                }

                ClearConversionFileDiagnostics();

                if (_conversionFailedInputs.Count > 0)
                {
                    var reportPath = await ConversionReport.WriteFailureReportAsync(
                        outputFolder,
                        inputFolder,
                        _conversionFailedInputs,
                        CancellationToken.None
                    );
                    if (reportPath is not null)
                    {
                        LogMessage(
                            $" {_conversionFailedInputs.Count} failed file(s) listed in: {reportPath}"
                        );
                        LogMessage(
                            "       The same files are marked 'Failed' in the list; use 'Select Failed' to retry only those."
                        );
                    }
                }

                await FinishOperationAsync("Conversion");
            }
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            LogError("StartConversionButton_Click error", ex);
        }
    }

    /// <summary>
    ///     Parses the optional conversion slice fields. Values are bytes for raw/HDD/DVD inputs and
    ///     frames for AVI laserdisc inputs.
    /// </summary>
    /// <param name="startText">Starting byte/frame offset text.</param>
    /// <param name="lengthText">Length text, or blank to encode to the end.</param>
    /// <param name="start">Receives the parsed start offset.</param>
    /// <param name="length">Receives the parsed length, or null when blank.</param>
    /// <param name="error">Receives a user-facing validation error, or null on success.</param>
    /// <returns>True when both values are valid.</returns>
    internal static bool TryParseConversionSlice(
        string? startText,
        string? lengthText,
        out long start,
        out long? length,
        out string? error
    )
    {
        start = 0;
        length = null;
        error = null;

        var trimmedStart = startText?.Trim() ?? string.Empty;
        if (
            trimmedStart.Length > 0
            && (
                !long.TryParse(
                    trimmedStart,
                    NumberStyles.None,
                    CultureInfo.InvariantCulture,
                    out start
                )
                || start < 0
            )
        )
        {
            error =
                "Slice start must be a whole number of bytes or frames (0 or greater), or blank for 0.";
            return false;
        }

        var trimmedLength = lengthText?.Trim() ?? string.Empty;
        long parsedLength = 0;
        if (
            trimmedLength.Length > 0
            && (
                !long.TryParse(
                    trimmedLength,
                    NumberStyles.None,
                    CultureInfo.InvariantCulture,
                    out parsedLength
                )
                || parsedLength <= 0
            )
        )
        {
            error =
                "Slice length must be a whole number of bytes or frames greater than zero, or blank to encode to the end.";
            return false;
        }

        if (trimmedLength.Length > 0) length = parsedLength;

        return true;
    }

    /// <summary>
    ///     Builds the chdman slice option string for a conversion command. Raw/HDD/DVD commands use
    ///     <c>-isb</c>/<c>-ib</c> in bytes; <c>createld</c> uses <c>-isf</c>/<c>-if</c> in frames.
    /// </summary>
    /// <param name="command">chdman creation command.</param>
    /// <param name="start">Start byte or frame offset.</param>
    /// <param name="length">Optional length in bytes or frames.</param>
    /// <returns>The argument suffix, or an empty string when slicing does not apply.</returns>
    internal static string BuildChdmanCreateSliceArguments(
        string command,
        long start,
        long? length
    )
    {
        var builder = new StringBuilder();
        if (command is "createraw" or "createhd" or "createdvd")
        {
            if (start > 0)
                builder
                    .Append(" -isb ")
                    .Append(start.ToString(CultureInfo.InvariantCulture));
            if (length is { } byteLength)
                builder
                    .Append(" -ib ")
                    .Append(byteLength.ToString(CultureInfo.InvariantCulture));
        }
        else if (
            string.Equals(command, "createld", StringComparison.Ordinal)
            && (start > 0 || length is not null)
        )
        {
            if (start > 0)
                builder
                    .Append(" -isf ")
                    .Append(start.ToString(CultureInfo.InvariantCulture));
            if (length is { } frameLength)
                builder
                    .Append(" -if ")
                    .Append(frameLength.ToString(CultureInfo.InvariantCulture));
        }

        return builder.ToString();
    }

    /// <summary>Validates the verification inputs and options and runs the batch CHD verification.</summary>
    private async void StartVerificationButton_ClickAsync(object sender, RoutedEventArgs e)
    {
        try
        {
            await Dispatcher.UIThread.InvokeAsync((Action)ClearUiLog);
            DisplayVerificationInstructionsInLog();

            var inputFolder = PathUtils.ValidateAndNormalizePath(
                VerificationInputFolderTextBox.Text,
                "CHD Files Folder",
                ShowError,
                LogMessage
            );
            if (inputFolder == null) return;

            var selectedFiles = _verificationFiles
                .Where(static f => f.IsSelected)
                .Select(static f => f.FullPath)
                .ToArray();
            if (selectedFiles.Length == 0)
            {
                ShowError("No files selected for verification.");
                return;
            }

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

            RenewCancellationTokenSource();

            ResetOperationStats();
            SetControlsState(false);
            _activeOperation = "Verification";
            await Task.Yield();
            StartOperationTimer();
            ResetSpeedCounters();

            var includeSubfolders = SearchSubfoldersVerificationCheckBox.IsChecked ?? false;
            var moveSuccess = MoveSuccessFilesCheckBox.IsChecked ?? false;
            var moveFailed = MoveFailedFilesCheckBox.IsChecked ?? false;
            var successFolder = moveSuccess ? Path.Join(inputFolder, "Success") : string.Empty;
            var failedFolder = moveFailed ? Path.Join(inputFolder, "Failed") : string.Empty;
            var parentPath = VerificationParentChdTextBox.Text;
            var autoDetectParent = AutoDetectVerificationParentCheckBox.IsChecked ?? true;
            var repairHeaderHashes = RepairHeaderHashesCheckBox.IsChecked ?? false;

            LogMessage("--- Starting batch verification process... ---");
            _wasCancelled = false;

            try
            {
                CancellationToken token;
                lock (_ctsLock)
                {
                    token = _cts.Token;
                }

                await PerformBatchVerificationAsync(
                    inputFolder,
                    includeSubfolders,
                    moveSuccess,
                    successFolder,
                    moveFailed,
                    failedFolder,
                    selectedFiles,
                    parentPath,
                    autoDetectParent,
                    repairHeaderHashes,
                    token
                );
            }
            catch (OperationCanceledException)
            {
                LogMessage("Verification canceled.");
                _wasCancelled = true;
            }
            catch (Exception ex)
            {
                LogError(ex.Message, ex);
            }
            finally
            {
                await FinishOperationAsync("Verification");
            }
        }
        catch (Exception ex)
        {
            LogError("StartVerificationButton_Click error", ex);
        }
    }

    /// <summary>
    ///     Stops the operation timers, restores the controls, logs the summary and closes the window
    ///     when a close was pending. The completion dialog is awaited before a pending close, so the
    ///     user always sees the summary.
    /// </summary>
    /// <param name="opName">Name of the finished operation.</param>
    private async Task FinishOperationAsync(string opName)
    {
        _activeOperation = string.Empty;
        _operationTimer.Stop();
        _elapsedTimeTimer.Stop();
        UpdateProcessingTimeDisplay();
        UpdateWriteSpeedDisplay(0);
        UpdateReadSpeedDisplay(0);
        SetControlsState(true);

        await LogOperationSummaryAsync(opName);

        // Clear progress display
        ClearProgressDisplay();

        if (_pendingClose) Close();
    }

    /// <summary>Captures the current cancellation token under the source lock.</summary>
    /// <returns>The token tied to the current operation lifetime.</returns>
    private CancellationToken GetCancellationToken()
    {
        lock (_ctsLock)
        {
            return _cts.Token;
        }
    }

    /// <summary>Replaces the cancellation token source with a fresh one for the next operation.</summary>
    private void RenewCancellationTokenSource()
    {
        lock (_ctsLock)
        {
            _cts.Cancel();
            _cts.Dispose();
            _cts = new CancellationTokenSource();
        }
    }

    /// <summary>Requests cancellation of the running operation.</summary>
    private void CancelButton_Click(object sender, RoutedEventArgs e)
    {
        _updateCancellation.Cancel();

        lock (_ctsLock)
        {
            _cts.Cancel();
        }

        LogMessage("Cancellation requested...");
        UpdateStatusBarMessage("Cancelling...");
    }

    /// <summary>
    ///     Enables or disables the input controls and toggles the progress area while an operation runs.
    /// </summary>
    /// <param name="enabled">True when the UI should be idle and interactive.</param>
    private void SetControlsState(bool enabled)
    {
        // Thread-safely update operation state (0 = idle, 1 = running)
        Interlocked.Exchange(ref _operationRunningState, enabled ? 0 : 1);

        ConversionInputFolderTextBox.IsEnabled = enabled;
        BrowseConversionInputButton.IsEnabled = enabled;
        ConversionOutputFolderTextBox.IsEnabled = enabled;
        BrowseConversionOutputButton.IsEnabled = enabled;
        SearchSubfoldersConversionCheckBox.IsEnabled = enabled;
        DeleteOriginalsCheckBox.IsEnabled = enabled;
        ProcessSmallerFirstCheckBox.IsEnabled = enabled;
        CreateBlankHdButton.IsEnabled = enabled;
        StartConversionButton.IsEnabled = enabled;
        SelectFailedConversionButton.IsEnabled =
            enabled
            && _conversionFiles.Any(static f =>
                string.Equals(f.Status, "Failed", StringComparison.Ordinal)
            );
        MoveFailedConversionButton.IsEnabled =
            enabled
            && _conversionFiles.Any(static f =>
                string.Equals(f.Status, "Failed", StringComparison.Ordinal)
            );
        CopyFailureDetailsButton.IsEnabled =
            enabled
            && _conversionFiles.Any(static f =>
                string.Equals(f.Status, "Failed", StringComparison.Ordinal)
            );
        SubmitSampleButton.IsEnabled = CopyFailureDetailsButton.IsEnabled;
        ForceCreateCdCheckBox.IsEnabled = enabled;
        ForceCreateDvdCheckBox.IsEnabled = enabled;
        PspHunkSizeCheckBox.IsEnabled = enabled;
        ConversionCustomHunkSizeTextBox.IsEnabled = enabled;
        ConversionCustomUnitSizeTextBox.IsEnabled = enabled;
        ConversionCompressionComboBox.IsEnabled = enabled;
        CreateDeltaChdCheckBox.IsEnabled = enabled;
        ConversionParentChdTextBox.IsEnabled = enabled;
        BrowseConversionParentButton.IsEnabled = enabled;
        ConversionSliceStartTextBox.IsEnabled = enabled;
        ConversionSliceLengthTextBox.IsEnabled = enabled;
        VerificationInputFolderTextBox.IsEnabled = enabled;
        BrowseVerificationInputButton.IsEnabled = enabled;
        SearchSubfoldersVerificationCheckBox.IsEnabled = enabled;
        StartVerificationButton.IsEnabled = enabled;
        MoveSuccessFilesCheckBox.IsEnabled = enabled;
        MoveFailedFilesCheckBox.IsEnabled = enabled;
        RepairHeaderHashesCheckBox.IsEnabled = enabled;
        VerificationParentChdTextBox.IsEnabled = enabled;
        BrowseVerificationParentButton.IsEnabled = enabled;
        AutoDetectVerificationParentCheckBox.IsEnabled = enabled;
        ExtractionInputFolderTextBox.IsEnabled = enabled;
        BrowseExtractionInputButton.IsEnabled = enabled;
        ExtractionOutputFolderTextBox.IsEnabled = enabled;
        BrowseExtractionOutputButton.IsEnabled = enabled;
        SearchSubfoldersExtractionCheckBox.IsEnabled = enabled;
        DeleteOriginalChdCheckBox.IsEnabled = enabled;
        ExtractAutoRadioButton.IsEnabled = enabled;
        ExtractCdRadioButton.IsEnabled = enabled;
        ExtractCdSplitRadioButton.IsEnabled = enabled;
        ExtractTocRadioButton.IsEnabled = enabled;
        ExtractDvdRadioButton.IsEnabled = enabled;
        ExtractGdiRadioButton.IsEnabled = enabled;
        ExtractHdRadioButton.IsEnabled = enabled;
        ExtractAviRadioButton.IsEnabled = enabled;
        ExtractRawFramesCheckBox.IsEnabled = enabled;
        ExtractCueStyleComboBox.IsEnabled = enabled;
        ExtractSliceStartTextBox.IsEnabled = enabled;
        ExtractSliceLengthTextBox.IsEnabled = enabled;
        StartExtractionButton.IsEnabled = enabled;
        ExtractionParentChdTextBox.IsEnabled = enabled;
        BrowseExtractionParentButton.IsEnabled = enabled;
        AutoDetectExtractionParentCheckBox.IsEnabled = enabled;
        RecompressInputFolderTextBox.IsEnabled = enabled;
        BrowseRecompressInputButton.IsEnabled = enabled;
        RecompressOutputFolderTextBox.IsEnabled = enabled;
        BrowseRecompressOutputButton.IsEnabled = enabled;
        RecompressCompressionComboBox.IsEnabled = enabled;
        RecompressHunkSizeTextBox.IsEnabled = enabled;
        RecompressCreateDeltaCheckBox.IsEnabled = enabled;
        RecompressDeltaParentChdTextBox.IsEnabled = enabled;
        BrowseRecompressDeltaParentButton.IsEnabled = enabled;
        RecompressSliceStartTextBox.IsEnabled = enabled;
        RecompressSliceLengthTextBox.IsEnabled = enabled;
        RecompressVerifyCheckBox.IsEnabled = enabled;
        RecompressDeleteOriginalCheckBox.IsEnabled = enabled;
        RecompressUpgradeMetadataCheckBox.IsEnabled = enabled;
        RecompressParentChdTextBox.IsEnabled = enabled;
        BrowseRecompressParentButton.IsEnabled = enabled;
        AutoDetectRecompressParentCheckBox.IsEnabled = enabled;
        StartRecompressButton.IsEnabled = enabled;
        MainTabControl.IsEnabled = enabled;

        // Toggle progress area visibility
        ProgressAreaGrid.IsVisible = !enabled;
        ProgressText.IsVisible = !enabled;
        ProgressBar.IsVisible = !enabled;
        ProgressBar.IsIndeterminate = !enabled; // Start moving immediately
        CancelButton.IsVisible = !enabled;

        if (!enabled)
        {
            var tab = MainTabControl.SelectedItem as TabItem;
            var message = tab?.Name switch
            {
                "ConvertTab" => "Converting files...",
                "VerifyTab" => "Verifying files...",
                "ExtractTab" => "Extracting files...",
                "RecompressTab" => "Recompressing files...",
                _ => "Processing..."
            };
            UpdateStatusBarMessage(message);
        }
        else
        {
            ClearProgressDisplay();
            UpdateWriteSpeedDisplay(0);
            UpdateReadSpeedDisplay(0);
        }
    }

    /// <summary>Shows a folder picker and returns the chosen local path.</summary>
    /// <param name="description">Title shown in the picker.</param>
    /// <returns>The chosen folder path, or null when no folder was chosen.</returns>
    private async Task<string?> SelectFolderAsync(string description)
    {
        try
        {
            var storageProvider = GetTopLevel(this)?.StorageProvider;
            if (storageProvider is null) return null;

            var folders = await storageProvider.OpenFolderPickerAsync(
                new FolderPickerOpenOptions { Title = description, AllowMultiple = false }
            );

            return folders.Count > 0 ? folders[0].TryGetLocalPath() : null;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            return null;
        }
    }

    /// <summary>Shows a CHD file picker and returns the chosen local path.</summary>
    /// <param name="description">Title shown in the picker.</param>
    /// <returns>The chosen CHD path, or null when no file was chosen.</returns>
    private async Task<string?> SelectChdFileAsync(string description)
    {
        try
        {
            var storageProvider = GetTopLevel(this)?.StorageProvider;
            if (storageProvider is null) return null;

            var files = await storageProvider.OpenFilePickerAsync(
                new FilePickerOpenOptions
                {
                    Title = description,
                    AllowMultiple = false,
                    FileTypeFilter =
                    [
                        new FilePickerFileType("CHD image") { Patterns = new[] { "*.chd" } },
                        FilePickerFileTypes.All
                    ]
                }
            );

            return files.Count > 0 ? files[0].TryGetLocalPath() : null;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            return null;
        }
    }

    /// <summary>Selects the parent CHD used by the verification tab.</summary>
    private async void BrowseVerificationParentButton_ClickAsync(
        object? sender,
        RoutedEventArgs e
    )
    {
        var path = await SelectChdFileAsync("Select the parent CHD for verification");
        if (!string.IsNullOrEmpty(path))
            VerificationParentChdTextBox.Text = path;
    }

    /// <summary>Selects the parent CHD used by the extraction tab.</summary>
    private async void BrowseExtractionParentButton_ClickAsync(
        object? sender,
        RoutedEventArgs e
    )
    {
        var path = await SelectChdFileAsync("Select the parent CHD for extraction");
        if (!string.IsNullOrEmpty(path))
            ExtractionParentChdTextBox.Text = path;
    }

    /// <summary>Selects the parent CHD used when creating a delta CHD.</summary>
    private async void BrowseConversionParentButton_ClickAsync(
        object? sender,
        RoutedEventArgs e
    )
    {
        var path = await SelectChdFileAsync("Select the parent CHD for delta creation");
        if (!string.IsNullOrEmpty(path))
            ConversionParentChdTextBox.Text = path;
    }

    /// <summary>
    ///     Runs the conversion batch: checks the encoder and output folder, filters the selected inputs
    ///     and converts each file.
    /// </summary>
    /// <param name="chdmanPath">Path of the chdman executable.</param>
    /// <param name="inputFolder">Root of the conversion input folder.</param>
    /// <param name="outputFolder">Root of the conversion output folder.</param>
    /// <param name="deleteFiles">Whether to delete each source after a successful conversion.</param>
    /// <param name="processSmallerFirst">Whether to convert the smallest files first.</param>
    /// <param name="forceCd">Whether to force the createcd verb.</param>
    /// <param name="forceDvd">Whether to force the createdvd verb.</param>
    /// <param name="timeoutMinutes">Per-file timeout in minutes, or null for none.</param>
    /// <param name="selectedFiles">Full paths of the files to convert.</param>
    /// <param name="token">Cancellation token.</param>
    /// <returns>A task that completes when the batch has finished.</returns>
    private async Task PerformBatchConversionAsync(
        string chdmanPath,
        string inputFolder,
        string outputFolder,
        bool deleteFiles,
        bool processSmallerFirst,
        bool forceCd,
        bool forceDvd,
        int? timeoutMinutes,
        string[] selectedFiles,
        CancellationToken token
    )
    {
        // The built-in CHDSharp encoder is always available, so a batch can never be refused for a
        // missing encoder. On Windows chdman is the primary encoder and is probed once up front: an
        // executable the OS cannot start must fail here with one actionable message, not once per
        // file. A chdman that launches but crashes the CPU-compatibility probe is a different case -
        // the built-in encoder takes over per file.
        _chdmanUnusableThisBatch = false;
        if (OperatingSystem.IsWindows() && File.Exists(chdmanPath))
        {
            if (!await ValidateExecutableAccessAsync(chdmanPath, "chdman.exe"))
                return;

            if (!await ValidateChdmanCompatibilityAsync(chdmanPath, token))
            {
                _chdmanUnusableThisBatch = true;
                LogWarning(
                    " Continuing without chdman: the built-in CHDSharp encoder takes over whenever chdman fails."
                );
            }
        }
        else if (OperatingSystem.IsWindows())
        {
            LogMessage(
                " chdman.exe not found; every file will be converted with the built-in CHDSharp encoder."
            );
        }
        else
        {
            LogMessage(" Using the built-in CHDSharp encoder.");
        }

        var filesToConvert = selectedFiles;

        if (processSmallerFirst)
        {
            filesToConvert = filesToConvert
                .OrderBy(static f =>
                {
                    try
                    {
                        return new FileInfo(f).Length;
                    }
                    catch
                    {
                        return 0;
                    }
                })
                .ToArray();
        }

        // Second line of defence behind the folder scan: whatever route the selection arrived by,
        // a raw image covered by a sibling descriptor is never converted on its own.
        filesToConvert =
        [
            .. await InputFileFilter.RemoveCompanionDataFilesAsync(
                filesToConvert,
                LogMessage,
                token
            )
        ];

        // Whatever route the selection arrived by, a multi-part RAR is only processed once, from
        // its first volume; the remaining parts would each extract the same set.
        filesToConvert = [.. InputFileFilter.RemoveRarVolumeParts(filesToConvert, LogMessage)];

        filesToConvert = ResolveOutputCollisions(filesToConvert, inputFolder, outputFolder);

        var statusComparer = OperatingSystem.IsWindows()
            ? StringComparer.OrdinalIgnoreCase
            : StringComparer.Ordinal;
        var keptPaths = new HashSet<string>(filesToConvert, statusComparer);
        foreach (var item in _conversionFiles)
        {
            item.FailureReason = string.Empty;
            if (!item.IsSelected)
            {
                item.Status = string.Empty;
                continue;
            }

            item.Status = keptPaths.Contains(item.FullPath) ? "Pending" : "Skipped";
        }

        // Measure each input before the first conversion: with "Delete originals" enabled the
        // source set is gone by the time the batch ends.
        var sourceBytesByInput = await ConversionReport.GetSourceBytesByInputAsync(
            filesToConvert,
            token
        );

        lock (_batchOutputPathsLock)
        {
            _batchOutputPaths.Clear();
        }

        _totalFilesProcessed = filesToConvert.Length;
        UpdateStatsDisplay();
        LogMessage($"Found {_totalFilesProcessed} files to process.");
        if (_totalFilesProcessed == 0) return;

        await CheckDiskSpaceAsync(outputFolder, filesToConvert, true, token);

        // A disconnected or unmounted output drive (USB stick unplugged, mapped drive gone) is a
        // common cause of mid-batch failures: every file then dies with a confusing "Could not
        // find a part of the path" from deep inside the staging logic. Probe the folder once up
        // front so the user gets one actionable message instead of a batch of failures.
        if (!Directory.Exists(outputFolder))
        {
            try
            {
                Directory.CreateDirectory(outputFolder);
            }
            catch (Exception ex)
                when (ex
                          is DriveNotFoundException
                          or DirectoryNotFoundException
                          or IOException
                          or UnauthorizedAccessException
                          or SecurityException
                      && !IsCancellationException(ex)
                     )
            {
                LogError($" The output folder is not available: {outputFolder}");
                LogMessage(
                    "       Reconnect the drive that holds the output folder, or pick an output folder that exists, and try again."
                );
                ShowError(
                    $"The output folder is not available:\n\n{outputFolder}\n\nReconnect the drive or choose a different output folder and try again."
                );
                return;
            }
        }

        // chdman reports an unwritable destination only as a per-file "Permission denied" deep in
        // its own output (e.g. writing into "Program Files" without elevation). Probe the folder
        // once up front so the user gets one actionable message instead of a batch of failures.
        if (!IsOutputFolderWritable(outputFolder))
        {
            LogError($" The output folder is not writable: {outputFolder}");
            LogMessage(
                "       Choose a folder you have write access to (for example Documents or a data drive) and try again."
            );
            LogMessage(
                "       Writing into folders like 'Program Files' requires administrator rights."
            );
            ShowError(
                $"The output folder is not writable:\n\n{outputFolder}\n\nChoose a folder you have write access to and try again."
            );
            return;
        }

        // A report left by an earlier batch would otherwise stay next to the new CHDs and look
        // current even when this run has no failures.
        ConversionReport.DeleteFailureReport(outputFolder);
        _offeredDiagnosticSamples.Clear();

        await Dispatcher.UIThread.InvokeAsync(() =>
            ProgressBar.Maximum = _totalFilesProcessed
        );
        var processedCount = 0;
        var cores = Environment.ProcessorCount;
        ResetSpeedCounters();

        foreach (var file in filesToConvert)
        {
            token.ThrowIfCancellationRequested();

            // Update text to show we are starting this file, but bar stays at 'processedCount'
            UpdateProgressDisplay(
                processedCount,
                _totalFilesProcessed,
                Path.GetFileName(file),
                "Converting"
            );

            SetConversionFileStatus(file, "Converting");
            BeginConversionFileDiagnostics(file);

            var success = await ProcessSingleFileForConversionAsync(
                chdmanPath,
                file,
                inputFolder,
                outputFolder,
                deleteFiles,
                cores,
                forceCd,
                forceDvd,
                timeoutMinutes,
                token
            );

            var failureReason = EndConversionFileDiagnostics();
            SetConversionFileStatus(
                file,
                success ? "OK" : "Failed",
                success ? null : failureReason
            );

            if (success)
            {
                if (sourceBytesByInput.TryGetValue(file, out var sourceBytes))
                    _conversionSourceBytes += sourceBytes;
                Interlocked.Increment(ref _processedOkCount);
            }
            else
            {
                Interlocked.Increment(ref _failedCount);
                _conversionFailedInputs.Add(
                    new ConversionReport.FailedConversion(file, failureReason)
                );
            }

            processedCount++;
            UpdateProgressDisplay(
                processedCount,
                _totalFilesProcessed,
                Path.GetFileName(file),
                "Finishing"
            );
            UpdateStatsDisplay();
            UpdateProcessingTimeDisplay();
            UpdateWriteSpeedFromPerformanceCounter();
            token.ThrowIfCancellationRequested();
        }

        _conversionOutputBytes = GetProducedChdBytes();

        if (_conversionSourceBytes > 0)
        {
            if (_conversionOutputBytes > 0)
            {
                LogMessage(
                    $" Space: {ChdExplorerItem.FormatSize((ulong)_conversionSourceBytes)} of converted source -> "
                        + $"{ChdExplorerItem.FormatSize((ulong)_conversionOutputBytes)} of CHD "
                        + $"({ConversionReport.FormatSavings(_conversionSourceBytes, _conversionOutputBytes)})."
                );
            }
            else
            {
                LogMessage(" No CHD output was produced, so the source files still occupy their original space.");
            }
        }
    }

    /// <summary>Marks a listed conversion input with its batch outcome and failure reason.</summary>
    /// <param name="file">Full path of the input.</param>
    /// <param name="status">Short status shown in the file list.</param>
    /// <param name="failureReason">Why the file failed, or null/empty for a success.</param>
    private void SetConversionFileStatus(
        string file,
        string status,
        string? failureReason = null
    )
    {
        var comparison = OperatingSystem.IsWindows()
            ? StringComparison.OrdinalIgnoreCase
            : StringComparison.Ordinal;
        var item = _conversionFiles.FirstOrDefault(f =>
            string.Equals(f.FullPath, file, comparison)
        );
        if (item is null) return;

        item.Status = status;
        item.FailureReason = failureReason ?? string.Empty;
    }

    /// <summary>Starts collecting the log lines a single conversion input produces.</summary>
    /// <param name="file">Full path of the input about to be processed.</param>
    private void BeginConversionFileDiagnostics(string file)
    {
        lock (_conversionDiagnosticsLock)
        {
            _activeConversionDiagnosticsFile = file;
            _activeConversionLastError = null;
            _activeConversionLastWarning = null;
            _activeConversionLastInfo = null;
        }
    }

    /// <summary>
    ///     Stops collecting diagnostics for the current input and returns the most useful reason it
    ///     failed: the last error, then the last warning, then the last informational line.
    /// </summary>
    /// <returns>The failure reason, or a fallback when no line was captured.</returns>
    private string EndConversionFileDiagnostics()
    {
        lock (_conversionDiagnosticsLock)
        {
            var reason = _activeConversionLastError
                         ?? _activeConversionLastWarning
                         ?? _activeConversionLastInfo;
            _activeConversionDiagnosticsFile = null;
            _activeConversionLastError = null;
            _activeConversionLastWarning = null;
            _activeConversionLastInfo = null;

            return string.IsNullOrWhiteSpace(reason)
                ? "No error detail was logged; see the activity log."
                : reason.Trim();
        }
    }

    /// <summary>Discards any diagnostics collected for the current input.</summary>
    private void ClearConversionFileDiagnostics()
    {
        lock (_conversionDiagnosticsLock)
        {
            _activeConversionDiagnosticsFile = null;
            _activeConversionLastError = null;
            _activeConversionLastWarning = null;
            _activeConversionLastInfo = null;
        }
    }

    /// <summary>
    ///     Records a log line against the conversion input currently in flight, if any. Lines logged
    ///     at batch level (before the first file or between files) are deliberately ignored.
    /// </summary>
    /// <param name="message">The logged message.</param>
    /// <param name="kind">Severity of the line.</param>
    private void RecordConversionDiagnostic(string message, ConversionDiagnosticKind kind)
    {
        lock (_conversionDiagnosticsLock)
        {
            if (_activeConversionDiagnosticsFile is null) return;

            var line = message.Trim();
            if (line.Length == 0) return;

            if (kind == ConversionDiagnosticKind.Info && IsChdmanProgressLine(line))
                return;

            switch (kind)
            {
                case ConversionDiagnosticKind.Error:
                    _activeConversionLastError = line;
                    break;
                case ConversionDiagnosticKind.Warning:
                    _activeConversionLastWarning = line;
                    break;
                default:
                    _activeConversionLastInfo = line;
                    break;
            }
        }
    }

    /// <summary>Severity of a conversion diagnostic captured from the activity log.</summary>
    private enum ConversionDiagnosticKind
    {
        Info,
        Warning,
        Error
    }

    /// <summary>Returns the total size of the CHD files produced by the running batch.</summary>
    /// <returns>The output size in bytes.</returns>
    private long GetProducedChdBytes()
    {
        long total = 0;
        lock (_batchOutputPathsLock)
        {
            foreach (var path in _batchOutputPaths)
            {
                try
                {
                    total += new FileInfo(path).Length;
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    // A path that vanished after being reserved contributes nothing.
                }
            }
        }

        return total;
    }

    /// <summary>Runs the extraction batch over the selected CHD files.</summary>
    /// <param name="inputFolder">Root of the extraction input folder.</param>
    /// <param name="outputFolder">Root of the extraction output folder.</param>
    /// <param name="deleteOriginal">Whether to delete each CHD after a successful extraction.</param>
    /// <param name="selectedFiles">Full paths of the CHD files to extract.</param>
    /// <param name="parentPath">Optional parent CHD used for differential child images.</param>
    /// <param name="autoDetectParent">True to search sibling CHD files for a matching parent.</param>
    /// <param name="token">Cancellation token.</param>
    /// <returns>A task that completes when the batch has finished.</returns>
    private async Task PerformBatchExtractionAsync(
        string inputFolder,
        string outputFolder,
        bool deleteOriginal,
        string[] selectedFiles,
        string? parentPath,
        bool autoDetectParent,
        CancellationToken token
    )
    {
        _totalFilesProcessed = selectedFiles.Length;
        UpdateStatsDisplay();
        LogMessage($"Found {_totalFilesProcessed} CHD files to extract.");
        if (_totalFilesProcessed == 0) return;

        await CheckDiskSpaceAsync(outputFolder, selectedFiles, false, token);

        await Dispatcher.UIThread.InvokeAsync(() =>
            ProgressBar.Maximum = _totalFilesProcessed
        );
        var processedCount = 0;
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
                processedCount,
                _totalFilesProcessed,
                Path.GetFileName(file),
                "Extracting"
            );

            var resolution = plan.ResolutionFor(file);
            if (!string.IsNullOrWhiteSpace(resolution.Warning))
                LogWarning($" {resolution.Warning}");

            var resolvedParentPath = resolution.ParentPath;
            if (resolution.Error is not null)
            {
                // A file that disappeared after the folder was scanned (most often because the
                // previous extraction deleted it and the list was not refreshed) cannot be
                // processed. Tell the user to rescan instead of filing a bug report.
                if (!File.Exists(file))
                {
                    LogWarning(
                        $" Skipping extraction of '{Path.GetFileName(file)}': the file no longer exists (it may have been deleted or moved after the folder was scanned). Rescan the folder."
                    );
                    Interlocked.Increment(ref _failedCount);
                    processedCount++;
                    UpdateProgressDisplay(
                        processedCount,
                        _totalFilesProcessed,
                        Path.GetFileName(file),
                        "Finishing"
                    );
                    UpdateStatsDisplay();
                    UpdateProcessingTimeDisplay();
                    continue;
                }

                // A header read failure can be transient (antivirus/indexer lock) or mean the
                // file is damaged. Extraction is still attempted so the real encoder error is
                // reported; for a valid file the transient condition has usually cleared by now.
                if (!IsRecoverableHeaderReadFailure(resolution.Error))
                {
                    LogError($" Failed to extract '{Path.GetFileName(file)}': {resolution.Error}");
                    Interlocked.Increment(ref _failedCount);
                    processedCount++;
                    UpdateProgressDisplay(
                        processedCount,
                        _totalFilesProcessed,
                        Path.GetFileName(file),
                        "Finishing"
                    );
                    UpdateStatsDisplay();
                    UpdateProcessingTimeDisplay();
                    continue;
                }

                LogWarning(
                    $" Could not read the CHD header for '{Path.GetFileName(file)}': {resolution.Error} Attempting extraction anyway."
                );
                resolvedParentPath = null;
            }

            if (!string.IsNullOrWhiteSpace(resolvedParentPath))
                LogMessage($" Parent: {Path.GetFileName(resolvedParentPath)}");

            var success = await ExtractChdAsync(
                _chdmanExePath,
                file,
                inputFolder,
                outputFolder,
                deleteOriginal,
                resolvedParentPath,
                token
            );
            if (success)
                Interlocked.Increment(ref _processedOkCount);
            else
                Interlocked.Increment(ref _failedCount);

            processedCount++;
            UpdateProgressDisplay(
                processedCount,
                _totalFilesProcessed,
                Path.GetFileName(file),
                "Finishing"
            );
            UpdateStatsDisplay();
            UpdateProcessingTimeDisplay();
            UpdateReadSpeedFromPerformanceCounter();
        }
    }

    /// <summary>
    ///     Converts a single input file to CHD, routing it to the handler for its resolved content type.
    /// </summary>
    /// <param name="chdmanPath">Path of the chdman executable.</param>
    /// <param name="inputFile">Full path of the input file.</param>
    /// <param name="inputFolder">Root of the conversion input folder.</param>
    /// <param name="outputFolder">Root of the conversion output folder.</param>
    /// <param name="deleteOriginal">Whether to delete the source after a successful conversion.</param>
    /// <param name="cores">Worker threads to give the encoder.</param>
    /// <param name="forceCd">Whether to force the createcd verb.</param>
    /// <param name="forceDvd">Whether to force the createdvd verb.</param>
    /// <param name="timeoutMinutes">Per-file timeout in minutes, or null for none.</param>
    /// <param name="token">Cancellation token.</param>
    /// <returns>True when the file was converted successfully.</returns>
    private async Task<bool> ProcessSingleFileForConversionAsync(
        string chdmanPath,
        string inputFile,
        string inputFolder,
        string outputFolder,
        bool deleteOriginal,
        int cores,
        bool forceCd,
        bool forceDvd,
        int? timeoutMinutes,
        CancellationToken token
    )
    {
        inputFile = Path.GetFullPath(inputFile);
        var originalName = Path.GetFileName(inputFile);
        LogMessage($"Processing: {originalName}");

        if (!File.Exists(inputFile))
        {
            LogMessage($" File not found, skipping: {inputFile}");

            var watcherCtx = _fileWatcher.GetContextForMissingFile(inputFile);
            if (watcherCtx != null)
                LogMessage($"       {watcherCtx}");

            return false;
        }

        // A folder whose name looks like an image ("Game.BIN.ISO") would otherwise be handed to
        // chdman and fail deep inside it with a bare "Is a directory".
        if (Directory.Exists(inputFile))
        {
            LogWarning($" {originalName} is a folder, not a disc image file - skipping.");
            return false;
        }

        var ext = Path.GetExtension(inputFile).ToLowerInvariant();
        var tempDirs = new List<string>();

        try
        {
            token.ThrowIfCancellationRequested();

            // A numbered split archive set (.zip.001, .7z.001, renamed .rar.001) is one archive:
            // extract it once, convert every disc it contains, and delete all volumes together.
            if (inputFile.EndsWith(FileExtensions.SplitFirstNumbered, StringComparison.OrdinalIgnoreCase))
            {
                var splitArchiveVolumes = SplitImageJoiner.TryGetVolumeSet(inputFile);
                if (
                    splitArchiveVolumes is not null
                    && DiscImageSignature.IsArchive(DiscImageSignature.Detect(inputFile))
                )
                {
                    return await ProcessArchiveFileForConversionAsync(
                        inputFile,
                        inputFolder,
                        outputFolder,
                        tempDirs,
                        token,
                        chdmanPath,
                        cores,
                        forceCd,
                        forceDvd,
                        timeoutMinutes,
                        deleteOriginal,
                        splitArchiveVolumes
                    );
                }
            }

            var outputChd = ComputeOutputChdPath(inputFile, inputFolder, outputFolder);

            // Before trusting the extension, check what the file actually is. This picks up split
            // volume sets and files whose name disagrees with their content, both of which the
            // extension-based dispatch below would mishandle.
            var resolved = await TryResolveByContentAsync(
                inputFile,
                originalName,
                outputFolder,
                tempDirs,
                token
            );
            if (resolved is not null)
            {
                if (resolved.SkipReason is not null)
                {
                    LogWarning($" {originalName}: {resolved.SkipReason}");
                    return false;
                }

                var resolvedOutputDir = Path.GetDirectoryName(outputChd) ?? outputFolder;
                if (
                    !PathUtils.TryCreateDirectory(
                        resolvedOutputDir,
                        out var resolvedOutputDirError
                    )
                )
                {
                    LogError(
                        $" Output folder is not available: {resolvedOutputDir} ({resolvedOutputDirError})."
                    );
                    return false;
                }

                UpdateWriteSpeedDisplay(0);
                if (resolved.PathToConvert is null)
                {
                    LogWarning($" {originalName}: resolved path is null; skipping.");
                    return false;
                }

                var resolvedSuccess = await ConvertToChdAsync(
                    chdmanPath,
                    resolved.PathToConvert,
                    outputChd,
                    cores,
                    forceCd,
                    resolved.ForceDvd || forceDvd,
                    timeoutMinutes,
                    token,
                    sourceInputFile: inputFile
                );

                return await HandleConversionResultAsync(
                    resolvedSuccess,
                    inputFile,
                    originalName,
                    ext,
                    inputFolder,
                    outputChd,
                    deleteOriginal,
                    token
                );
            }

            string fileToProcess;
            if (ext.Equals(FileExtensions.Cso, StringComparison.OrdinalIgnoreCase))
            {
                return await ProcessCsoFileForConversionAsync(
                    inputFile,
                    originalName,
                    outputFolder,
                    tempDirs,
                    token,
                    chdmanPath,
                    outputChd,
                    cores,
                    forceCd,
                    forceDvd,
                    timeoutMinutes,
                    deleteOriginal,
                    inputFolder
                );
            }
            else if (FileExtensions.ArchiveExtensionsSet.Contains(ext))
            {
                return await ProcessArchiveFileForConversionAsync(
                    inputFile,
                    inputFolder,
                    outputFolder,
                    tempDirs,
                    token,
                    chdmanPath,
                    cores,
                    forceCd,
                    forceDvd,
                    timeoutMinutes,
                    deleteOriginal
                );
            }
            else if (ext.Equals(FileExtensions.Pbp, StringComparison.OrdinalIgnoreCase))
            {
                return await ProcessPbpFileForConversionAsync(
                    inputFile,
                    originalName,
                    inputFolder,
                    outputFolder,
                    tempDirs,
                    token,
                    chdmanPath,
                    cores,
                    forceCd,
                    forceDvd,
                    timeoutMinutes,
                    deleteOriginal
                );
            }
            else if (ext.Equals(FileExtensions.Ccd, StringComparison.OrdinalIgnoreCase))
            {
                return await ProcessCcdFileForConversionAsync(
                    inputFile,
                    inputFolder,
                    outputFolder,
                    tempDirs,
                    token,
                    chdmanPath,
                    cores,
                    forceCd,
                    forceDvd,
                    timeoutMinutes,
                    deleteOriginal
                );
            }
            else if (
                ext.Equals(FileExtensions.Mds, StringComparison.OrdinalIgnoreCase)
                || ext.Equals(FileExtensions.Mdx, StringComparison.OrdinalIgnoreCase)
            )
            {
                return await ProcessMdsFileForConversionAsync(
                    inputFile,
                    originalName,
                    inputFolder,
                    outputFolder,
                    tempDirs,
                    token,
                    chdmanPath,
                    cores,
                    forceCd,
                    forceDvd,
                    timeoutMinutes,
                    deleteOriginal
                );
            }
            else
            {
                // Try processing directly from source first to avoid unnecessary I/O
                fileToProcess = inputFile;

                var stagedCue = await TryStageCueForRawImageAsync(
                    inputFile,
                    originalName,
                    tempDirs,
                    token
                );
                if (stagedCue is not null) fileToProcess = stagedCue;
            }

            var isDependent = await ValidateDependentFilesAsync(
                ext,
                inputFile,
                originalName,
                token
            );
            if (!isDependent)
                return false;

            UpdateWriteSpeedDisplay(0);
            var outputDir = Path.GetDirectoryName(outputChd) ?? outputFolder;
            if (!PathUtils.TryCreateDirectory(outputDir, out var outputDirError))
            {
                LogError($" Output folder is not available: {outputDir} ({outputDirError}).");
                return false;
            }

            var success = await TryDirectConversionAsync(
                chdmanPath,
                fileToProcess,
                outputChd,
                cores,
                forceCd,
                forceDvd,
                timeoutMinutes,
                token,
                originalName,
                inputFile
            );

            // Fallback: If direct conversion failed and we haven't already extracted to temp (i.e. it was a direct file attempt),
            // try copying to temp and converting there. This handles network path issues or file locking quirks.
            if (
                !success
                && string.Equals(fileToProcess, inputFile, StringComparison.Ordinal)
                && !token.IsCancellationRequested
            )
            {
                success = await TryRetryConversionViaTempCopyAsync(
                    chdmanPath,
                    inputFile,
                    originalName,
                    ext,
                    outputFolder,
                    outputChd,
                    cores,
                    forceCd,
                    forceDvd,
                    timeoutMinutes,
                    tempDirs,
                    token
                );
            }

            return await HandleConversionResultAsync(
                success,
                inputFile,
                originalName,
                ext,
                inputFolder,
                outputChd,
                deleteOriginal,
                token
            );
        }
        catch (OperationCanceledException)
        {
            // Nothing to clean up at the destination: conversions write to a staging file and only
            // move into place after success, so a cancelled run never touched an existing CHD.
            throw;
        }
        catch (Exception ex)
        {
            if (IsDiskSpaceException(ex))
            {
                LogError(
                    $" Not enough disk space to process {originalName}. Free up disk space and try again."
                );
            }
            else if (IsCorruptionException(ex))
            {
                LogError($" Archive appears to be corrupt or unsupported: {originalName}");
            }
            else
            {
                LogError($"Processing {originalName}: {ex.Message}", ex);
            }

            // The destination is deliberately left alone. A failure here says nothing about the CHD
            // already sitting at that path, which may be a good conversion from another input.
            return false;
        }
        finally
        {
            foreach (var tempDir in tempDirs)
            {
                if (!string.IsNullOrEmpty(tempDir) && Directory.Exists(tempDir))
                    await TryDeleteDirectoryAsync(tempDir, "temp dir", CancellationToken.None);
            }
        }
    }

    /// <summary>
    ///     Checks the output drive has room before chdman starts, and returns false when it clearly does
    ///     not. Free space between the certain-failure floor and the full source size is allowed through
    ///     with a warning, because compression ratios vary and a hard block would refuse conversions
    ///     that would have succeeded.
    /// </summary>
    /// <param name="chdmanInputPath">The file chdman will actually read.</param>
    /// <param name="originalInputPath">The original input, used for log messages.</param>
    /// <param name="outputPath">Destination CHD path, which determines the drive checked.</param>
    /// <param name="token">Cancellation token.</param>
    private async Task<bool> HasRoomForOutputAsync(
        string chdmanInputPath,
        string originalInputPath,
        string outputPath,
        CancellationToken token
    )
    {
        long sourceBytes;
        try
        {
            sourceBytes = await EstimateSourceBytesAsync(chdmanInputPath, token);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return true;
        }

        if (sourceBytes <= 0) return true;

        long freeBytes;
        string driveName;
        try
        {
            var root = Path.GetPathRoot(Path.GetFullPath(outputPath));
            if (string.IsNullOrEmpty(root)) return true;

            var drive = new DriveInfo(root);
            if (drive.DriveType == DriveType.Network || !drive.IsReady) return true;

            freeBytes = drive.AvailableFreeSpace;
            driveName = root.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        }
        catch (Exception)
        {
            return true;
        }

        var name = Path.GetFileName(originalInputPath);

        if (
            freeBytes < MinimumOutputFreeBytes
            || freeBytes < (long)(sourceBytes * MinimumOutputSizeRatio)
        )
        {
            LogError(
                $" Not enough disk space on {driveName} to convert {name}: {freeBytes / (1024.0 * 1024.0 * 1024.0):F1} GB free for a {sourceBytes / (1024.0 * 1024.0 * 1024.0):F1} GB source. Skipping before starting the conversion."
            );
            return false;
        }

        if (freeBytes < sourceBytes)
        {
            LogMessage(
                $" {name}: only {freeBytes / (1024.0 * 1024.0 * 1024.0):F1} GB free on {driveName} for a {sourceBytes / (1024.0 * 1024.0 * 1024.0):F1} GB source. Proceeding, but the conversion will fail if it does not compress enough."
            );
        }

        return true;
    }

    /// <summary>
    ///     Estimates the bytes chdman will read: for a descriptor, the total of the files it references;
    ///     otherwise the file's own size.
    /// </summary>
    private static async Task<long> EstimateSourceBytesAsync(
        string chdmanInputPath,
        CancellationToken token
    )
    {
        var ext = Path.GetExtension(chdmanInputPath).ToLowerInvariant();
        if (ext is FileExtensions.Cue or FileExtensions.Toc or FileExtensions.Gdi)
        {
            var referenced = ext switch
            {
                FileExtensions.Cue => await GameFileParser.GetReferencedFilesFromCueAsync(
                    chdmanInputPath,
                    static _ => { },
                    token
                ),
                FileExtensions.Gdi => await GameFileParser.GetReferencedFilesFromGdiAsync(
                    chdmanInputPath,
                    static _ => { },
                    token
                ),
                _ => await GameFileParser.GetReferencedFilesFromTocAsync(
                    chdmanInputPath,
                    static _ => { },
                    token
                )
            };

            long total = 0;
            foreach (var file in referenced.Distinct(StringComparer.OrdinalIgnoreCase))
                try
                {
                    total += new FileInfo(file).Length;
                }
#pragma warning disable RCS1075
                catch (Exception)
#pragma warning restore RCS1075
                {
                    /* a missing reference is reported elsewhere */
                }

            return total;
        }

        return new FileInfo(chdmanInputPath).Length;
    }

    /// <summary>
    ///     Inspects an input's leading bytes and, where the extension is misleading, works out what
    ///     should actually be converted. Returns null when the normal extension-based dispatch is
    ///     correct, which is the common case.
    ///     Handles two families of problem: images split into numbered volumes, which have to be
    ///     rejoined before anything can read them, and files whose extension disagrees with their
    ///     content - a disc image called .rar, or an .isz that was never compressed.
    /// </summary>
    /// <param name="inputFile">Path of the input file.</param>
    /// <param name="originalName">File name used in log messages.</param>
    /// <param name="outputFolder">Conversion output folder, used to pick a temp location.</param>
    /// <param name="tempDirs">Temp directories to clean up when the file is done.</param>
    /// <param name="token">Cancellation token.</param>
    private async Task<ResolvedInput?> TryResolveByContentAsync(
        string inputFile,
        string originalName,
        string outputFolder,
        List<string> tempDirs,
        CancellationToken token
    )
    {
        var ext = Path.GetExtension(inputFile).ToLowerInvariant();

        // Descriptors are text and have their own handlers; there is nothing to sniff.
        if (
            ext
            is FileExtensions.Cue
            or FileExtensions.Gdi
            or FileExtensions.Toc
            or FileExtensions.Ccd
            or FileExtensions.Mds
            or FileExtensions.Mdx
        )
        {
            return null;
        }

        var kind = DiscImageSignature.Detect(inputFile);
        var extensionClaimsArchive = FileExtensions.ArchiveExtensionsSet.Contains(ext);
        var extensionClaimsIsz = ext.Equals(FileExtensions.Isz, StringComparison.OrdinalIgnoreCase);

        // An archive that really is an archive: leave it to the archive handler.
        if (extensionClaimsArchive && DiscImageSignature.IsArchive(kind)) return null;

        var volumeSet = SplitImageJoiner.TryGetVolumeSet(inputFile);
        if (volumeSet is not null)
        {
            return await ResolveSplitVolumeSetAsync(
                volumeSet,
                originalName,
                outputFolder,
                tempDirs,
                token
            );
        }

        // Formats that need a step this build cannot perform. Say so plainly instead of letting
        // chdman fail with a sector-size error.
        switch (kind)
        {
            case DiscImageKind.Ecm:
                return await ResolveEcmAsync(
                    inputFile,
                    originalName,
                    outputFolder,
                    tempDirs,
                    token
                );
            case DiscImageKind.Isz:
                return await ResolveIszAsync(
                    inputFile,
                    originalName,
                    outputFolder,
                    tempDirs,
                    token
                );
            case DiscImageKind.Chd:
                return ResolvedInput.Skip(
                    "this file is already a CHD. Copy it to the output folder rather than converting it."
                );
        }

        if (!extensionClaimsArchive && !extensionClaimsIsz)
        {
            // The extension is not lying about being a container, so the normal path applies.
            return null;
        }

        // The extension promises a container and the content is a plain image. Routine for .isz:
        // files get renamed to it to mean "a disc image" without UltraISO ever being involved, and
        // chdman picks its verb from the extension and knows nothing about .isz.
        return await ResolveMislabelledContainerAsync(
            inputFile,
            originalName,
            extensionClaimsIsz ? IszContainerDescription : "an archive",
            kind,
            tempDirs,
            token
        );
    }

    /// <summary>
    ///     Joins a split volume set into a temp file and decides how the result should be converted.
    /// </summary>
    /// <param name="volumeSet">Volumes in order, first part first.</param>
    /// <param name="originalName">File name used in log messages.</param>
    /// <param name="outputFolder">Conversion output folder, used to pick a temp location.</param>
    /// <param name="tempDirs">Temp directories to clean up when the file is done.</param>
    /// <param name="token">Cancellation token.</param>
    private async Task<ResolvedInput> ResolveSplitVolumeSetAsync(
        List<string> volumeSet,
        string originalName,
        string outputFolder,
        List<string> tempDirs,
        CancellationToken token
    )
    {
        var firstVolume = volumeSet[0];

        // A multi-part archive is a different thing entirely. 7-Zip and ZIP volume sets are
        // byte-splits of one archive stream, which the bundled 7za reads straight from the first
        // volume, so they convert end to end. RAR sets are decoded from their first volume by
        // SharpCompress, which can follow the whole set from that path.
        var firstKind = DiscImageSignature.Detect(firstVolume);
        if (DiscImageSignature.IsArchive(firstKind))
        {
            if (firstKind is DiscImageKind.Rar)
            {
                return await ResolveRarVolumeSetAsync(
                    volumeSet,
                    originalName,
                    outputFolder,
                    tempDirs,
                    token
                );
            }

            return await ResolveSplitArchiveSetAsync(
                volumeSet,
                originalName,
                outputFolder,
                tempDirs,
                token
            );
        }

        var totalBytes = SplitImageJoiner.GetTotalBytes(volumeSet);
        LogMessage(
            $" {originalName} is part 1 of a {volumeSet.Count}-part split image ({totalBytes:N0} bytes total); joining the parts."
        );

        var tempDir = PathUtils.GetBestTempDirectory(
            firstVolume,
            outputFolder,
            TempDirPrefix,
            totalBytes
        );
        await Task.Run(
            () =>
            {
                if (!PathUtils.TryCreateDirectory(tempDir, out var tempDirError))
                    throw new IOException(
                        $"the temporary folder is not available ({tempDirError})"
                    );
            },
            token
        );
        tempDirs.Add(tempDir);

        var joinedPath = Path.Combine(
            tempDir,
            Path.GetFileNameWithoutExtension(firstVolume) + FileExtensions.Bin
        );
        var joinedBytes = await SplitImageJoiner.JoinAsync(volumeSet, joinedPath, token);

        return await ClassifyRecoveredImageAsync(
            joinedPath,
            tempDir,
            "Joined image",
            $"the {volumeSet.Count} parts join to {joinedBytes:N0} bytes, which is not a whole number of 2352-byte CD sectors or 2048-byte data sectors. A part is missing or truncated, so the set needs re-downloading.",
            token
        );
    }

    /// <summary>
    ///     Extracts a numbered archive volume set (.7z.001/.002 or .zip.001/.002 style) with the
    ///     bundled 7za and decides how the extracted disc image should be converted.
    /// </summary>
    /// <param name="volumeSet">Volumes in order, first part first.</param>
    /// <param name="originalName">File name used in log messages.</param>
    /// <param name="outputFolder">Conversion output folder, used to pick a temp location.</param>
    /// <param name="tempDirs">Temp directories to clean up when the file is done.</param>
    /// <param name="token">Cancellation token.</param>
    private async Task<ResolvedInput> ResolveSplitArchiveSetAsync(
        List<string> volumeSet,
        string originalName,
        string outputFolder,
        List<string> tempDirs,
        CancellationToken token
    )
    {
        var firstVolume = volumeSet[0];
        var totalBytes = SplitImageJoiner.GetTotalBytes(volumeSet);
        LogMessage(
            $" {originalName} is part 1 of a {volumeSet.Count}-part archive ({totalBytes:N0} bytes total); extracting the set with 7za.exe."
        );

        var tempDir = PathUtils.GetBestTempDirectory(
            firstVolume,
            outputFolder,
            TempDirPrefix,
            totalBytes
        );
        await Task.Run(
            () =>
            {
                if (!PathUtils.TryCreateDirectory(tempDir, out var tempDirError))
                    throw new IOException(
                        $"the temporary folder is not available ({tempDirError})"
                    );
            },
            token
        );
        tempDirs.Add(tempDir);

        var extraction = await _archiveService.ExtractSplitArchiveWith7ZaAsync(
            firstVolume,
            tempDir,
            LogMessage,
            token,
            totalBytes
        );
        if (!extraction.Success)
        {
            return ResolvedInput.Skip(extraction.ErrorMessage);
        }

        return await ResolveExtractedArchiveContentsAsync(
            tempDir,
            originalName,
            outputFolder,
            tempDirs,
            token
        );
    }

    /// <summary>
    ///     Extracts a RAR volume set ("game.part01.rar" with the rest of the set beside it, or a RAR
    ///     renamed to ".001") and decides how the extracted disc image should be converted.
    ///     SharpCompress follows the whole set from its first volume, so the set is handed over as a
    ///     path rather than a stream; opening single parts is what used to crash its decoder.
    /// </summary>
    /// <param name="volumeSet">Volumes in order, first part first.</param>
    /// <param name="originalName">File name used in log messages.</param>
    /// <param name="outputFolder">Conversion output folder, used to pick a temp location.</param>
    /// <param name="tempDirs">Temp directories to clean up when the file is done.</param>
    /// <param name="token">Cancellation token.</param>
    private async Task<ResolvedInput> ResolveRarVolumeSetAsync(
        List<string> volumeSet,
        string originalName,
        string outputFolder,
        List<string> tempDirs,
        CancellationToken token
    )
    {
        var firstVolume = volumeSet[0];
        var totalBytes = SplitImageJoiner.GetTotalBytes(volumeSet);
        LogMessage(
            $" {originalName} is part 1 of a {volumeSet.Count}-part RAR archive ({totalBytes:N0} bytes total); extracting the set."
        );

        var tempDir = PathUtils.GetBestTempDirectory(
            firstVolume,
            outputFolder,
            TempDirPrefix,
            totalBytes
        );
        await Task.Run(
            () =>
            {
                if (!PathUtils.TryCreateDirectory(tempDir, out var tempDirError))
                    throw new IOException(
                        $"the temporary folder is not available ({tempDirError})"
                    );
            },
            token
        );
        tempDirs.Add(tempDir);

        var extraction = await _archiveService.ExtractArchiveAsync(
            firstVolume,
            tempDir,
            LogMessage,
            token,
            totalBytes
        );
        if (!extraction.Success)
        {
            return ResolvedInput.Skip(extraction.ErrorMessage);
        }

        return await ResolveExtractedArchiveContentsAsync(
            tempDir,
            originalName,
            outputFolder,
            tempDirs,
            token
        );
    }

    /// <summary>
    ///     Picks the convertible file out of an extracted archive volume set and routes it through
    ///     the same classification a loose input gets. Shared by the 7za (7z/ZIP) and RAR volume-set
    ///     paths.
    /// </summary>
    /// <param name="tempDir">Directory the set was extracted into.</param>
    /// <param name="originalName">File name used in log messages.</param>
    /// <param name="outputFolder">Conversion output folder, used to pick a temp location.</param>
    /// <param name="tempDirs">Temp directories to clean up when the file is done.</param>
    /// <param name="token">Cancellation token.</param>
    private async Task<ResolvedInput> ResolveExtractedArchiveContentsAsync(
        string tempDir,
        string originalName,
        string outputFolder,
        List<string> tempDirs,
        CancellationToken token
    )
    {
        var found = await ArchiveService.CollectExtractedPrimaryFilesAsync(
            tempDir,
            LogMessage,
            token
        );
        if (!found.Success)
        {
            return ResolvedInput.Skip(found.ErrorMessage);
        }

        // Drop raw images that a descriptor in the archive already covers, mirroring the loose
        // archive path, so a cue/bin set converts once, through its cue.
        var primaries = await InputFileFilter.RemoveCompanionDataFilesAsync(
            found.FilePaths,
            LogMessage,
            token
        );
        if (primaries.Count == 0)
        {
            return ResolvedInput.Skip(
                "the extracted set contained no supported disc image or descriptor."
            );
        }

        if (primaries.Count > 1)
        {
            LogWarning(
                $" The extracted set contains {primaries.Count} convertible files; converting {Path.GetFileName(primaries[0])} only. Extract the set manually to convert the others."
            );
        }

        var selected = primaries[0];
        var selectedExt = Path.GetExtension(selected).ToLowerInvariant();
        switch (selectedExt)
        {
            // An archived ISZ is decompressed exactly like a loose one before anything can read it.
            case FileExtensions.Isz:
                return await ResolveIszAsync(selected, originalName, outputFolder, tempDirs, token);
            // chdman cannot read these descriptors directly and their resolvers need a conversion
            // loop this single-path resolution cannot run, so they stay a manual job.
            case FileExtensions.Ccd or FileExtensions.Mds or FileExtensions.Mdx:
                return ResolvedInput.Skip(
                    $"the extracted set contains a {selectedExt.TrimStart('.')} descriptor. Extract the set manually and add the descriptor directly."
                );
            case FileExtensions.Cue or FileExtensions.Gdi or FileExtensions.Toc:
                return ResolvedInput.Convert(selected, false);
        }

        // A bare image needs the same treatment a joined one gets: a cue for raw sectors, or a
        // DVD classification for cooked ones.
        return await ClassifyRecoveredImageAsync(
            selected,
            tempDir,
            "Extracted image",
            "the extracted image is not a whole number of 2352-byte CD sectors or 2048-byte data sectors, so the archive is probably damaged.",
            token
        );
    }

    /// <summary>
    ///     Decodes an ECM-encoded image and decides how the result should be converted. Nothing external
    ///     is needed: the sector parity ECM strips out is regenerated in-process.
    /// </summary>
    /// <param name="inputFile">Path of the .ecm file.</param>
    /// <param name="originalName">File name used in log messages.</param>
    /// <param name="outputFolder">Conversion output folder, used to pick a temp location.</param>
    /// <param name="tempDirs">Temp directories to clean up when the file is done.</param>
    /// <param name="token">Cancellation token.</param>
    private async Task<ResolvedInput> ResolveEcmAsync(
        string inputFile,
        string originalName,
        string outputFolder,
        List<string> tempDirs,
        CancellationToken token
    )
    {
        // ECM typically halves an image, so allow for the decoded size being well above the input.
        long estimatedBytes;
        try
        {
            estimatedBytes = new FileInfo(inputFile).Length * 3;
        }
        catch (Exception)
        {
            estimatedBytes = 0;
        }

        var tempDir = PathUtils.GetBestTempDirectory(
            inputFile,
            outputFolder,
            TempDirPrefix,
            estimatedBytes
        );
        await Task.Run(
            () =>
            {
                if (!PathUtils.TryCreateDirectory(tempDir, out var tempDirError))
                    throw new IOException(
                        $"the temporary folder is not available ({tempDirError})"
                    );
            },
            token
        );
        tempDirs.Add(tempDir);

        var decodedPath = Path.Combine(tempDir, EcmImageDecoder.GetDecodedFileName(inputFile));
        LogMessage($" {originalName} is ECM-encoded; restoring the sectors it had stripped.");

        var decoded = await EcmImageDecoder.DecodeAsync(inputFile, decodedPath, LogMessage, token);
        if (!decoded.Success)
        {
            // A partial image would convert and look fine, so it does not survive a failure.
            await TryDeleteFileAsync(decodedPath, "incomplete ECM decode", CancellationToken.None);

            return ResolvedInput.Skip(decoded.FailureReason!);
        }

        return await ClassifyRecoveredImageAsync(
            decodedPath,
            tempDir,
            "Decoded image",
            "the decoded image is not a whole number of 2352-byte CD sectors or 2048-byte data sectors, so the .ecm file is probably damaged.",
            token
        );
    }

    /// <summary>
    ///     Decompresses an ISZ image into a temp directory and decides how the restored image should be
    ///     converted. Nothing external is needed: both ISZ compressors are already available in-process.
    /// </summary>
    /// <param name="inputFile">Path of the .isz file, the first segment when the image is split.</param>
    /// <param name="originalName">File name used in log messages.</param>
    /// <param name="outputFolder">Conversion output folder, used to pick a temp location.</param>
    /// <param name="tempDirs">Temp directories to clean up when the file is done.</param>
    /// <param name="token">Cancellation token.</param>
    private async Task<ResolvedInput> ResolveIszAsync(
        string inputFile,
        string originalName,
        string outputFolder,
        List<string> tempDirs,
        CancellationToken token
    )
    {
        var header = await IszDecoder.TryReadHeaderAsync(inputFile, token);
        if (header is null)
        {
            return ResolvedInput.Skip(
                "the file starts with an ISZ signature but its header could not be read, so it is damaged."
            );
        }

        var unusable = header.GetUnusableReason();
        if (unusable is not null) return ResolvedInput.Skip(unusable);

        // The restored image is the size the header declares, and it is written whole before chdman
        // reads it, so the temp location has to hold all of it.
        var tempDir = PathUtils.GetBestTempDirectory(
            inputFile,
            outputFolder,
            TempDirPrefix,
            header.ImageSizeBytes
        );
        await Task.Run(
            () =>
            {
                if (!PathUtils.TryCreateDirectory(tempDir, out var tempDirError))
                    throw new IOException(
                        $"the temporary folder is not available ({tempDirError})"
                    );
            },
            token
        );
        tempDirs.Add(tempDir);

        var decodedPath = Path.Combine(tempDir, IszDecoder.GetDecodedFileName(inputFile));
        LogMessage(
            $" {originalName} is a compressed ISZ image; decompressing it to {header.ImageSizeBytes / (1024.0 * 1024.0):F0} MB."
        );

        var decoded = await IszDecoder.DecodeAsync(inputFile, decodedPath, LogMessage, token);
        if (!decoded.Success)
        {
            // A partial image is worse than none: it would convert and look fine.
            await TryDeleteFileAsync(
                decodedPath,
                "incomplete ISZ decompression",
                CancellationToken.None
            );

            return ResolvedInput.Skip(decoded.FailureReason!);
        }

        return await ClassifyRecoveredImageAsync(
            decoded.OutputPath!,
            tempDir,
            "Decompressed image",
            "the decompressed image is not a whole number of 2352-byte CD sectors or 2048-byte data sectors, so the .isz file is probably damaged.",
            token
        );
    }

    /// <summary>
    ///     Works out how an image recovered into a temp directory - joined from parts, decoded from ECM
    ///     or decompressed from ISZ - should be handed to chdman, then wraps the classifier's answer
    ///     as a conversion request.
    /// </summary>
    /// <param name="imagePath">The recovered image.</param>
    /// <param name="workDir">Directory holding it, where any cue is written.</param>
    /// <param name="description">How to refer to the image in log messages.</param>
    /// <param name="misalignedReason">Skip reason when the size fits no known sector layout.</param>
    /// <param name="token">Cancellation token.</param>
    private async Task<ResolvedInput> ClassifyRecoveredImageAsync(
        string imagePath,
        string workDir,
        string description,
        string misalignedReason,
        CancellationToken token
    )
    {
        var result = await RecoveredImageClassifier
            .ClassifyAsync(imagePath, workDir, description, misalignedReason, LogMessage, token)
            .ConfigureAwait(false);

        if (!result.Success) return ResolvedInput.Skip(result.SkipReason!);

        return result.DvdImagePath is not null
            ? ResolvedInput.Convert(result.DvdImagePath, true)
            : ResolvedInput.Convert(result.CuePath!, false);
    }

    /// <summary>True when the file's size is a whole number of 2048-byte sectors.</summary>
    /// <param name="path">File to measure.</param>
    private static bool IsCookedImageSize(string path)
    {
        try
        {
            var length = new FileInfo(path).Length;
            return length > 0 && length % MdsDisc.CookedSectorSize == 0;
        }
        catch (Exception)
        {
            return false;
        }
    }

    /// <summary>
    ///     Creates a temp directory and writes a cue in it that references <paramref name="imagePath" />
    ///     where it lies. Returns the cue path, or null when the image cannot be referenced relatively.
    /// </summary>
    /// <param name="imagePath">Disc image to describe.</param>
    /// <param name="originalName">File name used in log messages.</param>
    /// <param name="trackMode">Cue track mode, e.g. "MODE2/2352".</param>
    /// <param name="tempDirs">Temp directories to clean up when the file is done.</param>
    /// <param name="token">Cancellation token.</param>
    private async Task<string?> StageCueForImageAsync(
        string imagePath,
        string originalName,
        string trackMode,
        List<string> tempDirs,
        CancellationToken token
    )
    {
        // The cue has to be on the image's volume, not merely somewhere with space, because chdman
        // joins a cue's FILE entry to the cue's own directory and cannot follow an absolute path.
        var tempDir = await Task.Run(
            () => PathUtils.CreateTempDirectoryOnSameVolume(imagePath, TempDirPrefix),
            token
        );
        if (tempDir is null)
        {
            // Informational: the image sits on read-only media, but the conversion still
            // proceeds with the image as-is, so this is not an error condition.
            LogMessage(
                $" {originalName}: no writable location on the same volume for a generated cue; converting the image as-is."
            );
            return null;
        }

        tempDirs.Add(tempDir);

        var cuePath = await RawCdImageDetector.TryWriteCueAsync(
            imagePath,
            trackMode,
            tempDir,
            token
        );
        if (cuePath is null)
        {
            LogMessage(
                $" {originalName}: a generated cue could not reference the image relatively; converting the image as-is."
            );
        }

        return cuePath;
    }

    /// <summary>
    ///     Builds a cue for a disc image that chdman cannot interpret from its extension alone, and
    ///     returns the cue path to convert instead of the image. Returns null when the image needs no
    ///     help, in which case the original input is converted unchanged.
    /// </summary>
    /// <param name="inputFile">Full path of the disc image.</param>
    /// <param name="originalName">File name used in log messages.</param>
    /// <param name="tempDirs">Temp directories to clean up when the file is done.</param>
    /// <param name="token">Cancellation token.</param>
    private async Task<string?> TryStageCueForRawImageAsync(
        string inputFile,
        string originalName,
        List<string> tempDirs,
        CancellationToken token
    )
    {
        var ext = Path.GetExtension(inputFile).ToLowerInvariant();
        if (!RawCdImageDetector.IsCandidateExtension(ext)) return null;

        // A companion cue already describes this image, and ConvertToChdAsync redirects to it.
        if (File.Exists(Path.ChangeExtension(inputFile, FileExtensions.Cue))) return null;

        var trackMode = RawCdImageDetector.DetectTrackMode(inputFile);
        if (trackMode is not null)
        {
            LogMessage(
                $" {originalName} holds raw {RawCdImageDetector.RawSectorSize}-byte CD sectors ({trackMode}); generating a cue so it converts as a CD."
            );
        }
        else if (ext.Equals(FileExtensions.Bin, StringComparison.OrdinalIgnoreCase))
        {
            // A bare .bin has no descriptor and chdman cannot read one directly, so fall back to the
            // same single-track assumption the archive path makes. If the mode guess is wrong the
            // alternate-mode retry settles it. Audio tracks cannot be recovered without a cue or
            // TOC, so a multi-track disc converted this way will be missing its CDDA.
            trackMode = BinCueGenerator.Mode2;
            // Informational, not a malfunction: this is the user's data shape (e.g. a console BIOS
            // dropped into the input folder), so it goes to the UI log only - no bug report.
            LogMessage(
                $" {originalName} has no cue and no readable sector header; assuming a single {trackMode} data track. Any CDDA audio tracks cannot be recovered without a cue. If this file is not a disc image (e.g. a console BIOS), remove it from the input folder."
            );
        }
        else
        {
            // A cooked 2048-byte image: the existing extension-based routing is correct.
            return null;
        }

        return await StageCueForImageAsync(inputFile, originalName, trackMode, tempDirs, token);
    }

    /// <summary>
    ///     Returns the CHD path a loose input file converts to, mirroring the input folder structure.
    ///     The batch collision preflight and the conversion itself must agree, so both call this.
    /// </summary>
    /// <param name="inputFile">Full path of the input file.</param>
    /// <param name="inputFolder">Root of the conversion input folder.</param>
    /// <param name="outputFolder">Root of the conversion output folder.</param>
    private static string ComputeOutputChdPath(
        string inputFile,
        string inputFolder,
        string outputFolder
    )
    {
        var chdBase = Path.GetFileNameWithoutExtension(inputFile);

        // Maintain directory structure if searching subfolders
        var relativePath = PathUtils.GetSafeRelativePath(
            inputFolder,
            Path.GetDirectoryName(inputFile) ?? inputFolder
        );
        var targetDir = string.Equals(relativePath, ".", StringComparison.Ordinal)
            ? outputFolder
            : Path.Join(outputFolder, relativePath);

        return Path.Combine(targetDir, PathUtils.SanitizeFileName(chdBase) + FileExtensions.Chd);
    }

    /// <summary>Returns whether two file paths refer to the same location after normalization.</summary>
    /// <param name="first">First path.</param>
    /// <param name="second">Second path.</param>
    /// <returns>True when both paths normalize to the same location.</returns>
    private static bool PathsEqual(string first, string second)
    {
        var comparison =
            OperatingSystem.IsWindows() || OperatingSystem.IsMacOS()
                ? StringComparison.OrdinalIgnoreCase
                : StringComparison.Ordinal;
        return string.Equals(
            Path.GetFullPath(first),
            Path.GetFullPath(second),
            comparison
        );
    }

    /// <summary>
    ///     Returns the longest staging path a destination can produce. The real staging name adds
    ///     an eight-character GUID and the <c>.chdtmp</c> suffix to the destination's base name;
    ///     this representative name lets the chdman path-safety check see the length chdman will
    ///     actually open before the staging file is created.
    /// </summary>
    /// <param name="outputFile">Destination CHD path.</param>
    /// <returns>The representative staging path.</returns>
    internal static string GetStagingOutputPath(string outputFile)
    {
        var stagingName = Path.GetFileNameWithoutExtension(outputFile)
                          + ".00000000"
                          + StagingExtension;
        var stagingDir = Path.GetDirectoryName(outputFile);
        return string.IsNullOrEmpty(stagingDir)
            ? stagingName
            : Path.Join(stagingDir, stagingName);
    }

    /// <summary>
    ///     True when the input is an archive (including split .001 and RAR volume sets), whose output
    ///     name is derived from its contents rather than the input's own base name.
    /// </summary>
    /// <param name="path">Full path of the input file.</param>
    /// <returns>True when the input is an archive.</returns>
    private static bool IsArchiveInput(string path)
    {
        return FileExtensions.ArchiveExtensionsSet.Contains(Path.GetExtension(path))
            || path.EndsWith(".zip.001", StringComparison.OrdinalIgnoreCase)
            || path.EndsWith(".7z.001", StringComparison.OrdinalIgnoreCase)
            || RarVolumeSet.TryGetPartInfo(path, out _, out _);
    }

    /// <summary>
    ///     Drops inputs whose output CHD path is already produced by another input in the batch.
    ///     Converting both would only overwrite one product with the other, so the redundant
    ///     conversion is skipped up front and the resolution is logged. Archives are left out of
    ///     the prediction: their product is named after a file inside them, which cannot be known
    ///     without extracting, so real archive collisions are caught when the output is moved.
    /// </summary>
    /// <param name="filesToConvert">The inputs about to be processed.</param>
    /// <param name="inputFolder">Root of the conversion input folder.</param>
    /// <param name="outputFolder">Root of the conversion output folder.</param>
    private string[] ResolveOutputCollisions(
        string[] filesToConvert,
        string inputFolder,
        string outputFolder
    )
    {
        var (kept, skipped) = InputFileFilter.ResolveOutputCollisions(
            filesToConvert,
            f => IsArchiveInput(f) ? f : ComputeOutputChdPath(f, inputFolder, outputFolder)
        );

        foreach (var duplicate in skipped)
        {
            LogMessage(
                $" {Path.GetFileName(duplicate.SkippedFile)} also converts to {Path.GetFileName(duplicate.OutputPath)}; skipping it because {Path.GetFileName(duplicate.KeptFile)} already targets the same output file."
            );
        }

        return kept;
    }

    /// <summary>
    ///     Computes the output CHD path for a file extracted from an archive, mirroring the original
    ///     input's folder structure plus the extracted file's own directory inside the archive.
    /// </summary>
    /// <param name="extractedFilePath">Full path of the extracted file.</param>
    /// <param name="extractionRoot">Directory the archive was extracted into.</param>
    /// <param name="originalInputFile">Full path of the archive the file came from.</param>
    /// <param name="inputFolder">Root of the conversion input folder.</param>
    /// <param name="outputFolder">Root of the conversion output folder.</param>
    /// <returns>The full output CHD path.</returns>
    private static string ComputeOutputChdPathForExtractedFile(
        string extractedFilePath,
        string extractionRoot,
        string originalInputFile,
        string inputFolder,
        string outputFolder
    )
    {
        // Use the original input file (e.g. the archive) to determine the relative path
        var archiveRelative = PathUtils.GetSafeRelativePath(
            inputFolder,
            Path.GetDirectoryName(originalInputFile) ?? inputFolder
        );

        // Discs with the same name in different archive subfolders (Disc1/game.cue and
        // Disc2/game.cue) must not both land on output/game.chd, where the second would overwrite
        // the first, so the archive's internal structure is preserved too.
        var innerRelative = PathUtils.GetSafeRelativePath(
            extractionRoot,
            Path.GetDirectoryName(extractedFilePath) ?? extractionRoot
        );

        var relativePath = (archiveRelative, innerRelative) switch
        {
            (".", ".") => ".",
            (".", _) => innerRelative,
            (_, ".") => archiveRelative,
            _ => Path.Join(archiveRelative, innerRelative)
        };

        var targetDir = string.Equals(relativePath, ".", StringComparison.Ordinal)
            ? outputFolder
            : Path.Join(outputFolder, relativePath);
        var chdBase = Path.GetFileNameWithoutExtension(extractedFilePath);
        return Path.Combine(targetDir, PathUtils.SanitizeFileName(chdBase) + FileExtensions.Chd);
    }

    /// <summary>Decompresses a CSO image to a temporary ISO and converts it to CHD.</summary>
    /// <param name="inputFile">Full path of the CSO file.</param>
    /// <param name="originalName">File name used in log messages.</param>
    /// <param name="outputFolder">Root of the conversion output folder.</param>
    /// <param name="tempDirs">Temp directories to clean up when the file is done.</param>
    /// <param name="token">Cancellation token.</param>
    /// <param name="chdmanPath">Path of the chdman executable.</param>
    /// <param name="outputChd">Destination CHD path.</param>
    /// <param name="cores">Worker threads to give the encoder.</param>
    /// <param name="forceCd">Whether to force the createcd verb.</param>
    /// <param name="forceDvd">Whether to force the createdvd verb.</param>
    /// <param name="timeoutMinutes">Per-file timeout in minutes, or null for none.</param>
    /// <param name="deleteOriginal">Whether to delete the source after a successful conversion.</param>
    /// <param name="inputFolder">Root of the conversion input folder.</param>
    /// <returns>True when the file was converted successfully.</returns>
    private async Task<bool> ProcessCsoFileForConversionAsync(
        string inputFile,
        string originalName,
        string outputFolder,
        List<string> tempDirs,
        CancellationToken token,
        string chdmanPath,
        string outputChd,
        int cores,
        bool forceCd,
        bool forceDvd,
        int? timeoutMinutes,
        bool deleteOriginal,
        string inputFolder
    )
    {
        long csoSize = 0;
        try
        {
            csoSize = new FileInfo(inputFile).Length;
        }
        catch
        {
            /* ignored */
        }

        var tempDir = PathUtils.GetBestTempDirectory(
            inputFile,
            outputFolder,
            TempDirPrefix,
            csoSize
        );
        tempDirs.Add(tempDir);
        await Task.Run(
            () =>
            {
                if (!PathUtils.TryCreateDirectory(tempDir, out var tempDirError))
                    throw new IOException(
                        $"the temporary folder is not available ({tempDirError})"
                    );
            },
            token
        );
        var tempIso = PathUtils.GetSafeTempFileName(originalName, "iso", tempDir);

        var result = await ArchiveService.ExtractCsoAsync(
            inputFile,
            tempIso,
            tempDir,
            LogMessage,
            token
        );
        if (!result.Success)
        {
            if (!string.IsNullOrWhiteSpace(result.ErrorMessage))
                LogError($" {result.ErrorMessage}");
            return false;
        }

        var fileToProcess = result.FilePath;
        UpdateWriteSpeedDisplay(0);
        var outputDir = Path.GetDirectoryName(outputChd) ?? outputFolder;
        if (!PathUtils.TryCreateDirectory(outputDir, out var outputDirError))
        {
            LogError($" Output folder is not available: {outputDir} ({outputDirError}).");
            return false;
        }

        var success = await TryDirectConversionAsync(
            chdmanPath,
            fileToProcess,
            outputChd,
            cores,
            forceCd,
            forceDvd,
            timeoutMinutes,
            token,
            originalName,
            inputFile
        );
        return await HandleConversionResultAsync(
            success,
            inputFile,
            originalName,
            Path.GetExtension(inputFile).ToLowerInvariant(),
            inputFolder,
            outputChd,
            deleteOriginal,
            token
        );
    }

    /// <summary>Extracts an archive and converts each supported disc image it contains.</summary>
    /// <param name="inputFile">Full path of the archive.</param>
    /// <param name="inputFolder">Root of the conversion input folder.</param>
    /// <param name="outputFolder">Root of the conversion output folder.</param>
    /// <param name="tempDirs">Temp directories to clean up when the file is done.</param>
    /// <param name="token">Cancellation token.</param>
    /// <param name="chdmanPath">Path of the chdman executable.</param>
    /// <param name="cores">Worker threads to give the encoder.</param>
    /// <param name="forceCd">Whether to force the createcd verb.</param>
    /// <param name="forceDvd">Whether to force the createdvd verb.</param>
    /// <param name="timeoutMinutes">Per-file timeout in minutes, or null for none.</param>
    /// <param name="deleteOriginal">Whether to delete the archive after all conversions succeed.</param>
    /// <param name="volumeSet">
    ///     Volumes of a numbered split archive set, first volume first, or null for a single archive.
    /// </param>
    /// <returns>True when every extracted image was converted successfully.</returns>
    private async Task<bool> ProcessArchiveFileForConversionAsync(
        string inputFile,
        string inputFolder,
        string outputFolder,
        List<string> tempDirs,
        CancellationToken token,
        string chdmanPath,
        int cores,
        bool forceCd,
        bool forceDvd,
        int? timeoutMinutes,
        bool deleteOriginal,
        IReadOnlyList<string>? volumeSet = null
    )
    {
        long archiveSize = 0;
        try
        {
            archiveSize = new FileInfo(inputFile).Length;
        }
        catch (Exception ex)
            when (ex is IOException
                or UnauthorizedAccessException
                or ArgumentException
                or NotSupportedException
                or SecurityException
            )
        {
            /* ignored */
        }

        var totalSourceSize =
            volumeSet is { Count: > 0 }
                ? SplitImageJoiner.GetTotalBytes(volumeSet)
                : archiveSize;
        var tempDir = PathUtils.GetBestTempDirectory(
            inputFile,
            outputFolder,
            TempDirPrefix,
            totalSourceSize
        );
        tempDirs.Add(tempDir);
        var archiveProgress = new ArchiveProgressLogger(LogMessage, "Extracting");
        IReadOnlyList<string> extractedFilePaths;
        if (volumeSet is null)
        {
            var result = await _archiveService.ExtractArchiveAsync(
                inputFile,
                tempDir,
                LogMessage,
                token,
                progress: archiveProgress
            );
            if (!result.Success)
            {
                LogArchiveExtractionError(result.ErrorMessage);
                return false;
            }

            extractedFilePaths = result.FilePaths;
        }
        else
        {
            var firstKind = DiscImageSignature.Detect(inputFile);
            if (firstKind is DiscImageKind.Rar)
            {
                var result = await _archiveService.ExtractArchiveAsync(
                    inputFile,
                    tempDir,
                    LogMessage,
                    token,
                    totalSourceSize,
                    archiveProgress
                );
                if (!result.Success)
                {
                    LogArchiveExtractionError(result.ErrorMessage);
                    return false;
                }

                extractedFilePaths = result.FilePaths;
            }
            else
            {
                var extraction = await _archiveService.ExtractSplitArchiveWith7ZaAsync(
                    inputFile,
                    tempDir,
                    LogMessage,
                    token,
                    totalSourceSize
                );
                if (!extraction.Success)
                {
                    LogArchiveExtractionError(extraction.ErrorMessage);
                    return false;
                }

                var collected = await ArchiveService.CollectExtractedPrimaryFilesAsync(
                    tempDir,
                    LogMessage,
                    token
                );
                if (!collected.Success)
                {
                    LogArchiveExtractionError(collected.ErrorMessage);
                    return false;
                }

                extractedFilePaths = collected.FilePaths;
            }
        }

        var allSucceeded = true;

        // Drop raw images that a descriptor in the archive already covers, so a cue/bin or CloneCD
        // set inside an archive converts once, through its descriptor, instead of once per file with
        // both attempts aimed at the same output name.
        var filesToConvert = await InputFileFilter.RemoveCompanionDataFilesAsync(
            extractedFilePaths,
            LogMessage,
            token
        );

        foreach (var extractedSource in filesToConvert)
        {
            token.ThrowIfCancellationRequested();
            var extractedFile = extractedSource;
            var extractedFileOutputChd = ComputeOutputChdPathForExtractedFile(
                extractedFile,
                tempDir,
                inputFile,
                inputFolder,
                outputFolder
            );
            if (BinCueGenerator.IsAutoCue(extractedFile))
            {
                // Auto-generated cue ("Game.autocue.cue") should produce "Game.chd", not "Game.autocue.chd".
                var outputDir = Path.GetDirectoryName(extractedFileOutputChd) ?? outputFolder;
                extractedFileOutputChd = Path.Combine(
                    outputDir,
                    Path.GetFileNameWithoutExtension(
                        Path.GetFileNameWithoutExtension(extractedFile)
                    ) + FileExtensions.Chd
                );
            }

            // Raw 2352-byte CD images extracted from an archive need the same generated cue a loose
            // one gets; without it chdman selects createdvd/createhd from the extension and either
            // fails on sector size or writes a corrupt CHD for aligned data.
            var extractedExt = Path.GetExtension(extractedFile).ToLowerInvariant();
            if (
                extractedExt
                    is not (
                        FileExtensions.Cue
                        or FileExtensions.Gdi
                        or FileExtensions.Toc
                        or FileExtensions.Ccd
                        or FileExtensions.Mds
                        or FileExtensions.Mdx
                        or FileExtensions.Isz
                        or FileExtensions.Pbp
                    )
            )
            {
                var stagedCue = await TryStageCueForRawImageAsync(
                    extractedFile,
                    Path.GetFileName(extractedFile),
                    tempDirs,
                    token
                );
                if (stagedCue is not null)
                {
                    extractedFile = stagedCue;
                    extractedExt = Path.GetExtension(stagedCue).ToLowerInvariant();
                }
            }

            // Archive extractions skip the regular dependency validation, so a cue whose bins are
            // missing (incomplete download, separate bin archive, CRC-skipped entries) would
            // otherwise fail deep inside chdman with a cryptic "couldn't find bin file" error.
            // Detect that up front and skip with a clear warning.
            if (extractedExt is FileExtensions.Cue or FileExtensions.Gdi or FileExtensions.Toc)
            {
                try
                {
                    var missingNames = await GetMissingDependentFileNamesAsync(
                        extractedExt,
                        extractedFile,
                        token
                    );
                    if (missingNames.Count > 0)
                    {
                        LogWarning(
                            $" {Path.GetFileName(extractedFile)} — referenced files are missing: {string.Join(", ", missingNames)}. Skipping (data files not found in the archive)."
                        );
                        allSucceeded = false;
                        continue;
                    }
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    LogWarning(
                        $" {Path.GetFileName(extractedFile)} — could not validate referenced files: {ex.Message}. Skipping."
                    );
                    allSucceeded = false;
                    continue;
                }
            }

            var extractedOutputDir = Path.GetDirectoryName(extractedFileOutputChd) ?? outputFolder;
            if (!PathUtils.TryCreateDirectory(extractedOutputDir, out var extractedOutputDirError))
            {
                LogError(
                    $" Output folder is not available: {extractedOutputDir} ({extractedOutputDirError})."
                );
                allSucceeded = false;
                continue;
            }

            LogMessage($"Converting extracted file: {Path.GetFileName(extractedFile)}");

            bool converted;
            if (extractedExt.Equals(FileExtensions.Ccd, StringComparison.OrdinalIgnoreCase))
            {
                // chdman cannot read a .ccd, so a CloneCD set inside an archive has to go through
                // CCDSharp exactly as a loose one does.
                converted = await ConvertCcdViaCueAsync(
                    chdmanPath,
                    extractedFile,
                    extractedFileOutputChd,
                    tempDirs,
                    outputFolder,
                    cores,
                    forceCd,
                    forceDvd,
                    timeoutMinutes,
                    token,
                    inputFile
                );
            }
            else if (
                extractedExt.Equals(FileExtensions.Mds, StringComparison.OrdinalIgnoreCase)
                || extractedExt.Equals(FileExtensions.Mdx, StringComparison.OrdinalIgnoreCase)
            )
            {
                // Same for an Alcohol set: the descriptor has to become a cue first.
                converted = await ConvertMdsViaCueAsync(
                    chdmanPath,
                    extractedFile,
                    extractedFileOutputChd,
                    tempDirs,
                    outputFolder,
                    cores,
                    forceCd,
                    forceDvd,
                    timeoutMinutes,
                    token,
                    inputFile
                );
            }
            else if (extractedExt.Equals(FileExtensions.Isz, StringComparison.OrdinalIgnoreCase))
            {
                // An archived ISZ has to be decompressed before anything can read it. It is treated
                // the same as a loose one, including the case where it is an ordinary image that was
                // merely given the extension.
                converted = await ConvertIszViaImageAsync(
                    chdmanPath,
                    extractedFile,
                    extractedFileOutputChd,
                    tempDirs,
                    outputFolder,
                    cores,
                    forceCd,
                    forceDvd,
                    timeoutMinutes,
                    token,
                    inputFile
                );
            }
            else
            {
                converted = await ConvertToChdAsync(
                    chdmanPath,
                    extractedFile,
                    extractedFileOutputChd,
                    cores,
                    forceCd,
                    forceDvd,
                    timeoutMinutes,
                    token,
                    sourceInputFile: inputFile
                );
            }

            if (!converted && BinCueGenerator.IsAutoCue(extractedFile))
            {
                // The auto-generated cue guessed the track mode; retry once with the alternate
                // mode (MODE2/2352 <-> MODE1/2352) before giving up.
                var mode = await BinCueGenerator.ReadTrackModeAsync(extractedFile, token);
                var alternateMode = BinCueGenerator.GetAlternateMode(mode);
                await BinCueGenerator.RewriteCueAsync(extractedFile, alternateMode, token);
                LogMessage(
                    $"Auto-generated cue failed with {mode}; retrying with {alternateMode}..."
                );
                converted = await ConvertToChdAsync(
                    chdmanPath,
                    extractedFile,
                    extractedFileOutputChd,
                    cores,
                    forceCd,
                    forceDvd,
                    timeoutMinutes,
                    token,
                    sourceInputFile: inputFile
                );
            }

            if (!converted) allSucceeded = false;
        }

        if (allSucceeded && deleteOriginal)
        {
            IReadOnlyList<string> filesToDelete;
            if (volumeSet is { Count: > 0 })
            {
                filesToDelete = volumeSet;
            }
            else if (inputFile.EndsWith(FileExtensions.Rar, StringComparison.OrdinalIgnoreCase))
            {
                var rarVolumes = RarVolumeSet.GetVolumePaths(inputFile);
                filesToDelete = rarVolumes.Count > 1 ? rarVolumes : [inputFile];
            }
            else
            {
                filesToDelete = [inputFile];
            }

            foreach (var fileToDelete in filesToDelete)
            {
                await TryDeleteFileAsync(
                    fileToDelete,
                    filesToDelete.Count > 1 ? "original archive volume" : "original archive",
                    token
                );
            }
        }

        return allSucceeded;
    }

    /// <summary>Logs an archive extraction failure, keeping missing-tool guidance informational.</summary>
    /// <param name="errorMessage">Failure message returned by the extraction service.</param>
    private void LogArchiveExtractionError(string? errorMessage)
    {
        if (string.IsNullOrWhiteSpace(errorMessage)) return;

        if (
            errorMessage.Contains(
                "the bundled 7-Zip extractor",
                StringComparison.OrdinalIgnoreCase
            )
        )
            LogWarning($" {errorMessage}");
        else
            LogError($" {errorMessage}");
    }

    /// <summary>
    ///     Extracts a PBP file's discs to cue/bin pairs and converts each disc to CHD, handling
    ///     mislabelled PBPs.
    /// </summary>
    /// <param name="inputFile">Full path of the PBP file.</param>
    /// <param name="originalName">File name used in log messages.</param>
    /// <param name="inputFolder">Root of the conversion input folder.</param>
    /// <param name="outputFolder">Root of the conversion output folder.</param>
    /// <param name="tempDirs">Temp directories to clean up when the file is done.</param>
    /// <param name="token">Cancellation token.</param>
    /// <param name="chdmanPath">Path of the chdman executable.</param>
    /// <param name="cores">Worker threads to give the encoder.</param>
    /// <param name="forceCd">Whether to force the createcd verb.</param>
    /// <param name="forceDvd">Whether to force the createdvd verb.</param>
    /// <param name="timeoutMinutes">Per-file timeout in minutes, or null for none.</param>
    /// <param name="deleteOriginal">Whether to delete the source after a successful conversion.</param>
    /// <returns>True when every extracted disc was converted successfully.</returns>
    private async Task<bool> ProcessPbpFileForConversionAsync(
        string inputFile,
        string originalName,
        string inputFolder,
        string outputFolder,
        List<string> tempDirs,
        CancellationToken token,
        string chdmanPath,
        int cores,
        bool forceCd,
        bool forceDvd,
        int? timeoutMinutes,
        bool deleteOriginal
    )
    {
        long pbpSize = 0;
        try
        {
            pbpSize = new FileInfo(inputFile).Length;
        }
        catch
        {
            /* ignored */
        }

        var extractionBytes = GetPbpExtractionSizeEstimate(inputFile, pbpSize);
        var tempDir = PathUtils.GetBestTempDirectory(
            inputFile,
            outputFolder,
            TempDirPrefix,
            extractionBytes
        );
        tempDirs.Add(tempDir);
        await Task.Run(
            () =>
            {
                if (!PathUtils.TryCreateDirectory(tempDir, out var tempDirError))
                    throw new IOException(
                        $"the temporary folder is not available ({tempDirError})"
                    );
            },
            token
        );

        if (!HasFreeSpaceForTempDirectory(tempDir, extractionBytes))
        {
            LogError(
                $" Not enough disk space to extract {originalName}: about {extractionBytes / (1024.0 * 1024.0 * 1024.0):F1} GB are needed on the temp drive. Free up disk space and try again."
            );
            return false;
        }

        var result = await ExtractPbpToCueBinAsync(inputFile, tempDir, LogMessage, token);
        if (!result.Success || result.CueFilePaths.Count == 0)
        {
            // A file whose PBP magic is wrong is not a PBP at all. Route it by what its bytes
            // actually are, so a mislabelled archive or disc image still converts.
            if (result.ErrorCode == PbpError.InvalidHeader)
            {
                var mislabelled = await TryConvertMislabelledPbpAsync(
                    inputFile,
                    originalName,
                    inputFolder,
                    outputFolder,
                    tempDirs,
                    token,
                    chdmanPath,
                    cores,
                    forceCd,
                    forceDvd,
                    timeoutMinutes,
                    deleteOriginal
                );
                if (mislabelled is not null)
                    return mislabelled.Value;
            }

            // PSP homebrew / application EBOOT.PBPs have no PlayStation disc image to convert,
            // a truncated PSX eboot has no readable index, and an unreadable header is a damaged
            // or unsupported user file. All are user-data conditions, so they are reported to the
            // user without raising a bug report.
            if (
                result.ErrorCode
                is PbpError.InvalidPsarHeader
                    or PbpError.TruncatedPsar
                    or PbpError.CorruptFile
                    or PbpError.InvalidSfo
            )
            {
                LogMessage(
                    result.ErrorCode switch
                    {
                        PbpError.TruncatedPsar =>
                            $" {originalName} does not contain a complete PlayStation disc image (the PBP is truncated or incomplete) — skipping. Re-download the file.",
                        PbpError.CorruptFile or PbpError.InvalidSfo =>
                            $" {originalName} does not contain a readable PlayStation disc image (PSP application, damaged file, or unsupported variant) — skipping. Re-download it if it should be a PSX image.",
                        _ =>
                            $" {originalName} does not contain a PlayStation disc image (PSP application, unsupported variant, or corrupt file) — skipping."
                    }
                );
            }
            else if (
                result.ErrorCode == PbpError.DecompressionError
                && IsDamagedPbpBlock(result.Error)
            )
            {
                // The container parsed but a PSAR block ends before its 16 sectors. That is
                // damage in the downloaded file (a truncated or altered PBP), not a decoder
                // defect: extracting the short block would shift every later block and produce
                // a corrupt image, so the file is skipped with actionable guidance instead of
                // filing a bug report for the user's data.
                LogMessage(
                    $" {originalName}: the PBP's disc data is damaged (a compressed block ends before a full 16-sector block) — skipping. Re-download the file."
                );
            }
            else if (result.ErrorCode == PbpError.InvalidHeader)
            {
                // The file does not start with PBP magic and content inspection could not route
                // it to any known image format. That is a property of the user's file (renamed,
                // incomplete, or unrelated data), not an application defect, so it belongs in
                // the activity log without a bug report.
                LogMessage(
                    $" {originalName} is not a PBP (its header is missing) and its content is not a disc image the app recognises — skipping."
                );
            }
            else
            {
                var errorDetail = string.IsNullOrWhiteSpace(result.Error)
                    ? string.Empty
                    : $" - {result.Error}";
                var sizeDetail = pbpSize > 0 ? $" ({pbpSize:N0} bytes)" : string.Empty;
                LogError($" Failed to extract PBP file: {originalName}{sizeDetail}{errorDetail}");

                switch (result.ErrorCode)
                {
                    case PbpError.CorruptFile or PbpError.DecompressionError or PbpError.InvalidSfo:
                        LogMessage(
                            "       The file may be truncated or corrupt (re-download it), or it may not be a PSX PBP."
                        );
                        break;
                    case PbpError.IoError:
                        LogMessage(
                            "       The file could not be read or written - close any program using it, check the drive for errors, and make sure it has enough free space."
                        );
                        break;
                }
            }

            return false;
        }

        var allSucceeded = true;
        foreach (var cueFile in result.CueFilePaths)
        {
            token.ThrowIfCancellationRequested();
            var cueFileOutputChd = ComputeOutputChdPathForExtractedFile(
                cueFile,
                tempDir,
                inputFile,
                inputFolder,
                outputFolder
            );
            var cueOutputDir = Path.GetDirectoryName(cueFileOutputChd) ?? outputFolder;
            if (!PathUtils.TryCreateDirectory(cueOutputDir, out var cueOutputDirError))
            {
                LogError(
                    $" Output folder is not available: {cueOutputDir} ({cueOutputDirError})."
                );
                allSucceeded = false;
                continue;
            }

            if (result.CueFilePaths.Count > 1)
                LogMessage($"Converting disc: {Path.GetFileName(cueFile)}");

            var converted = await ConvertToChdAsync(
                chdmanPath,
                cueFile,
                cueFileOutputChd,
                cores,
                forceCd,
                forceDvd,
                timeoutMinutes,
                token,
                sourceInputFile: inputFile
            );
            if (!converted) allSucceeded = false;
        }

        if (allSucceeded && deleteOriginal)
            await TryDeleteFileAsync(inputFile, "original PBP", token);

        return allSucceeded;
    }

    /// <summary>
    ///     Handles a .pbp whose content is not a PBP at all: an archive is extracted, a CSO is
    ///     decompressed, an ISZ/ECM is restored, and a plain disc image (including a cooked
    ///     ISO9660 image, which has no signature in its first sector) is converted directly.
    ///     Returns null only when the content is itself detected as a PBP, so the caller keeps
    ///     the original PBP error report.
    /// </summary>
    /// <param name="inputFile">The mislabelled .pbp input.</param>
    /// <param name="originalName">File name used in log messages.</param>
    /// <param name="inputFolder">Root of the conversion input folder.</param>
    /// <param name="outputFolder">Root of the conversion output folder.</param>
    /// <param name="tempDirs">Temp directories to clean up when the file is done.</param>
    /// <param name="token">Cancellation token.</param>
    /// <param name="chdmanPath">Path of chdman.exe.</param>
    /// <param name="cores">Worker threads to give chdman.</param>
    /// <param name="forceCd">Force the CD verb.</param>
    /// <param name="forceDvd">Force the DVD verb.</param>
    /// <param name="timeoutMinutes">Per-file timeout, or null for none.</param>
    /// <param name="deleteOriginal">Whether to delete the input after a successful conversion.</param>
    private async Task<bool?> TryConvertMislabelledPbpAsync(
        string inputFile,
        string originalName,
        string inputFolder,
        string outputFolder,
        List<string> tempDirs,
        CancellationToken token,
        string chdmanPath,
        int cores,
        bool forceCd,
        bool forceDvd,
        int? timeoutMinutes,
        bool deleteOriginal
    )
    {
        var kind = DiscImageSignature.Detect(inputFile);
        if (kind == DiscImageKind.Pbp) return null;

        var outputChd = ComputeOutputChdPath(inputFile, inputFolder, outputFolder);

        if (DiscImageSignature.IsArchive(kind))
        {
            LogMessage(
                $" {originalName} is named .pbp but contains {DiscImageSignature.Describe(kind)}; extracting it instead."
            );
            return await ProcessArchiveFileForConversionAsync(
                inputFile,
                inputFolder,
                outputFolder,
                tempDirs,
                token,
                chdmanPath,
                cores,
                forceCd,
                forceDvd,
                timeoutMinutes,
                deleteOriginal
            );
        }

        if (kind == DiscImageKind.Cso)
        {
            LogMessage(
                $" {originalName} is named .pbp but contains {DiscImageSignature.Describe(kind)}; decompressing it instead."
            );
            return await ProcessCsoFileForConversionAsync(
                inputFile,
                originalName,
                outputFolder,
                tempDirs,
                token,
                chdmanPath,
                outputChd,
                cores,
                forceCd,
                forceDvd,
                timeoutMinutes,
                deleteOriginal,
                inputFolder
            );
        }

        var resolved = kind switch
        {
            DiscImageKind.Ecm => await ResolveEcmAsync(
                inputFile,
                originalName,
                outputFolder,
                tempDirs,
                token
            ),
            DiscImageKind.Isz => await ResolveIszAsync(
                inputFile,
                originalName,
                outputFolder,
                tempDirs,
                token
            ),
            DiscImageKind.Chd => ResolvedInput.Skip(
                "this file is already a CHD. Copy it to the output folder rather than converting it."
            ),
            _ => await ResolveMislabelledContainerAsync(
                inputFile,
                originalName,
                "a PlayStation PBP",
                kind,
                tempDirs,
                token
            )
        };

        if (resolved.SkipReason is not null)
        {
            LogWarning($" {originalName}: {resolved.SkipReason}");
            return false;
        }

        if (resolved.PathToConvert is null)
        {
            LogWarning($" {originalName}: resolved path is null; skipping.");
            return false;
        }

        var outputDir = Path.GetDirectoryName(outputChd) ?? outputFolder;
        if (!PathUtils.TryCreateDirectory(outputDir, out var outputDirError))
        {
            LogError($" Output folder is not available: {outputDir} ({outputDirError}).");
            return false;
        }

        UpdateWriteSpeedDisplay(0);
        var success = await ConvertToChdAsync(
            chdmanPath,
            resolved.PathToConvert,
            outputChd,
            cores,
            forceCd,
            resolved.ForceDvd || forceDvd,
            timeoutMinutes,
            token,
            sourceInputFile: inputFile
        );

        return await HandleConversionResultAsync(
            success,
            inputFile,
            originalName,
            FileExtensions.Pbp,
            inputFolder,
            outputChd,
            deleteOriginal,
            token
        );
    }

    /// <summary>Converts a CloneCD (.ccd) set to CHD and optionally deletes the source files.</summary>
    /// <param name="inputFile">Full path of the .ccd descriptor.</param>
    /// <param name="inputFolder">Root of the conversion input folder.</param>
    /// <param name="outputFolder">Root of the conversion output folder.</param>
    /// <param name="tempDirs">Temp directories to clean up when the file is done.</param>
    /// <param name="token">Cancellation token.</param>
    /// <param name="chdmanPath">Path of the chdman executable.</param>
    /// <param name="cores">Worker threads to give the encoder.</param>
    /// <param name="forceCd">Whether to force the createcd verb.</param>
    /// <param name="forceDvd">Whether to force the createdvd verb.</param>
    /// <param name="timeoutMinutes">Per-file timeout in minutes, or null for none.</param>
    /// <param name="deleteOriginal">Whether to delete the source files after a successful conversion.</param>
    /// <returns>True when the file was converted successfully.</returns>
    private async Task<bool> ProcessCcdFileForConversionAsync(
        string inputFile,
        string inputFolder,
        string outputFolder,
        List<string> tempDirs,
        CancellationToken token,
        string chdmanPath,
        int cores,
        bool forceCd,
        bool forceDvd,
        int? timeoutMinutes,
        bool deleteOriginal
    )
    {
        long imgSize = 0;
        DiscImage? parsedDisc = null;
        try
        {
            parsedDisc = CcdConverter.Parse(inputFile);
            if (parsedDisc.ImgFilePath != null && File.Exists(parsedDisc.ImgFilePath))
                imgSize = new FileInfo(parsedDisc.ImgFilePath).Length;
        }
        catch
        {
            /* ignored - will fail later with a proper error */
        }

        var tempDir = PathUtils.GetBestTempDirectory(
            inputFile,
            outputFolder,
            TempDirPrefix,
            imgSize
        );
        tempDirs.Add(tempDir);
        await Task.Run(
            () =>
            {
                if (!PathUtils.TryCreateDirectory(tempDir, out var tempDirError))
                    throw new IOException(
                        $"the temporary folder is not available ({tempDirError})"
                    );
            },
            token
        );

        try
        {
            var cueFileOutputChd = ComputeOutputChdPath(inputFile, inputFolder, outputFolder);
            var cueOutputDir = Path.GetDirectoryName(cueFileOutputChd) ?? outputFolder;
            if (!PathUtils.TryCreateDirectory(cueOutputDir, out var cueOutputDirError))
            {
                LogError(
                    $" Output folder is not available: {cueOutputDir} ({cueOutputDirError})."
                );
                return false;
            }

            var converted = await ConvertCcdInTempDirAsync(
                chdmanPath,
                inputFile,
                cueFileOutputChd,
                tempDir,
                cores,
                forceCd,
                forceDvd,
                timeoutMinutes,
                token
            );
            if (!converted) return false;

            if (deleteOriginal)
            {
                // Parse the CCD before deleting it (if we didn't parse it earlier)
                parsedDisc ??= CcdConverter.Parse(inputFile);

                await TryDeleteFileAsync(inputFile, "original CCD", token);

                if (parsedDisc.ImgFilePath != null)
                    await TryDeleteReferencedFileAsync(
                        parsedDisc.ImgFilePath,
                        "original IMG",
                        inputFolder,
                        token
                    );
                if (parsedDisc.SubFilePath != null)
                    await TryDeleteReferencedFileAsync(
                        parsedDisc.SubFilePath,
                        "original SUB",
                        inputFolder,
                        token
                    );

                var cdtPath = Path.ChangeExtension(inputFile, ".cdt");
                if (File.Exists(cdtPath))
                    await TryDeleteReferencedFileAsync(cdtPath, "original CDT", inputFolder, token);
            }

            return true;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            if (ex is FileNotFoundException)
            {
                LogError(
                    $"CCDSharp: Conversion error - {ex.Message}. Ensure the .img file exists alongside the .ccd file with the same base name."
                );
            }
            else
            {
                LogError($"CCDSharp: Conversion error - {ex.Message}");
            }

            return false;
        }
    }

    /// <summary>
    ///     Estimates the bytes the MDS preparation step writes to its work directory: the decoded
    ///     track data for v2/MDX images, or a full copy of the source data when subchannel stripping,
    ///     pregap rebuilding or joining several data files needs one.
    /// </summary>
    /// <param name="disc">The parsed Alcohol descriptor.</param>
    /// <returns>The required bytes, or 0 when preparation works in place.</returns>
    private static long EstimateMdsWorkBytes(MdsDisc disc)
    {
        if (disc.HasEncryptedTrackData || disc.HasCompressedTrackData || disc.IsMdxContainer)
        {
            return disc.Tracks.Sum(static t => t.LengthSectors * t.SectorSize);
        }

        if (
            disc is { MdfPath: not null }
            && (disc.NeedsSubchannelStrip || disc.HasPregapInfo || disc.DataFilePaths.Count > 1)
        )
        {
            try
            {
                return disc.DataFilePaths.Count > 0
                    ? disc.DataFilePaths.Sum(f => new FileInfo(f).Length)
                    : new FileInfo(disc.MdfPath).Length;
            }
            catch
            {
                /* ignored */
            }
        }

        return 0;
    }

    /// <summary>
    ///     Converts an Alcohol 120% .mds/.mdf pair. chdman cannot read either file, so the descriptor's
    ///     track table is turned into a cue and, when the sectors carry subchannel data, the image is
    ///     repacked to plain 2352-byte sectors first.
    /// </summary>
    /// <param name="inputFile">Path of the .mds descriptor.</param>
    /// <param name="originalName">File name used in log messages.</param>
    /// <param name="inputFolder">Root of the conversion input folder.</param>
    /// <param name="outputFolder">Root of the conversion output folder.</param>
    /// <param name="tempDirs">Temp directories to clean up when the file is done.</param>
    /// <param name="token">Cancellation token.</param>
    /// <param name="chdmanPath">Path to chdman.exe.</param>
    /// <param name="cores">Processor count passed to chdman.</param>
    /// <param name="forceCd">Force the createcd verb.</param>
    /// <param name="forceDvd">Force the createdvd verb.</param>
    /// <param name="timeoutMinutes">Per-file timeout, or null for none.</param>
    /// <param name="deleteOriginal">Delete the source files after a successful conversion.</param>
    private async Task<bool> ProcessMdsFileForConversionAsync(
        string inputFile,
        string originalName,
        string inputFolder,
        string outputFolder,
        List<string> tempDirs,
        CancellationToken token,
        string chdmanPath,
        int cores,
        bool forceCd,
        bool forceDvd,
        int? timeoutMinutes,
        bool deleteOriginal
    )
    {
        MdsDisc disc;
        try
        {
            disc = await Task.Run(() => MdsParser.Parse(inputFile), token);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            LogError($" {originalName} could not be read as an Alcohol descriptor: {ex.Message}");
            return false;
        }

        LogMessage($"MDS: {originalName} - {disc.Summary}");

        // Stripping subchannel data, rebuilding pregaps or joining several data files writes a whole
        // second copy of the disc, so the work directory has to be chosen with room for it.
        var requiredBytes = EstimateMdsWorkBytes(disc);

        var tempDir = PathUtils.GetBestTempDirectory(
            inputFile,
            outputFolder,
            TempDirPrefix,
            requiredBytes
        );
        tempDirs.Add(tempDir);
        await Task.Run(
            () =>
            {
                if (!PathUtils.TryCreateDirectory(tempDir, out var tempDirError))
                    throw new IOException(
                        $"the temporary folder is not available ({tempDirError})"
                    );
            },
            token
        );

        MdsInputPreparer.Result prepared;
        try
        {
            prepared = await MdsInputPreparer.PrepareAsync(disc, tempDir, LogMessage, token);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            if (IsDiskSpaceException(ex))
            {
                LogError(
                    $" Not enough disk space to repack {originalName}. Free up space and try again."
                );
            }
            else
            {
                LogError($" Failed to prepare {originalName} for conversion: {ex.Message}", ex);
            }

            return false;
        }

        if (!prepared.Success)
        {
            LogError($" {originalName} cannot be converted: {prepared.FailureReason}.");
            if (
                prepared.FailureReason?.Contains("password", StringComparison.OrdinalIgnoreCase)
                == true
            )
            {
                LogMessage(
                    "       Password-protected MDS v2/MDX images cannot be prompted for; re-save the image without a password first."
                );
            }

            LogMdsPreparationGuidance(prepared.FailureReason);

            return false;
        }

        var outputChd = ComputeOutputChdPath(inputFile, inputFolder, outputFolder);
        var outputDir = Path.GetDirectoryName(outputChd) ?? outputFolder;
        if (!PathUtils.TryCreateDirectory(outputDir, out var outputDirError))
        {
            LogError($" Output folder is not available: {outputDir} ({outputDirError}).");
            return false;
        }

        UpdateWriteSpeedDisplay(0);

        // A 2048-byte-sector .mdf is an ISO in all but name, so it is converted as a DVD image.
        var success = prepared.DvdImagePath is not null
            ? await ConvertToChdAsync(
                chdmanPath,
                prepared.DvdImagePath,
                outputChd,
                cores,
                false,
                true,
                timeoutMinutes,
                token,
                sourceInputFile: inputFile
            )
            : await ConvertToChdAsync(
                chdmanPath,
                prepared.CuePath!,
                outputChd,
                cores,
                forceCd,
                forceDvd,
                timeoutMinutes,
                token,
                sourceInputFile: inputFile
            );

        if (!success)
        {
            if (deleteOriginal)
            {
                LogMessage(
                    $"KEEPING source: {originalName} (Conversion failed, skipping deletion for safety)"
                );
            }

            return false;
        }

        LogMessage($"Converted: {originalName}");

        if (deleteOriginal)
        {
            LogMessage($"Deleting source: {originalName} (Option 'Delete originals' is enabled)");
            await TryDeleteFileAsync(inputFile, "original MDS", token);

            // Every file the descriptor names is a source, and a first volume stands for its whole
            // set; deleting only the first would leave the rest of the image behind.
            var dataFiles = disc.DataFilePaths.Count > 0
                ? disc.DataFilePaths
                : disc.MdfPath is not null
                    ? [disc.MdfPath]
                    : [];
            var sources = new List<string>();
            foreach (var dataFile in dataFiles)
            {
                var volumeSet = SplitImageJoiner.TryGetVolumeSet(dataFile);
                if (volumeSet is null) sources.Add(dataFile);
                else sources.AddRange(volumeSet);
            }

            foreach (var source in sources.Distinct(StringComparer.OrdinalIgnoreCase))
                await TryDeleteReferencedFileAsync(source, "original MDF", inputFolder, token);

            var subfolder = Path.GetDirectoryName(inputFile);
            if (!string.IsNullOrEmpty(subfolder))
                await TryDeleteEmptySubfolderAsync(subfolder, inputFolder, token);
        }

        return true;
    }

    /// <summary>
    ///     Converts an ISZ found inside an archive, by the same route a loose one takes: decompress it,
    ///     or recognise that it is an ordinary image wearing the extension, then convert the result.
    /// </summary>
    /// <param name="chdmanPath">Path of chdman.exe.</param>
    /// <param name="iszPath">The extracted .isz file.</param>
    /// <param name="outputChd">Destination CHD path.</param>
    /// <param name="tempDirs">Temp directories to clean up when the archive is done.</param>
    /// <param name="outputFolder">Conversion output folder, used to pick a temp location.</param>
    /// <param name="cores">Worker threads to give chdman.</param>
    /// <param name="forceCd">Force the CD verb.</param>
    /// <param name="forceDvd">Force the DVD verb.</param>
    /// <param name="timeoutMinutes">Per-file timeout, or null for none.</param>
    /// <param name="token">Cancellation token.</param>
    /// <param name="sourceInputFile">User-selected source path for diagnostics and samples.</param>
    private async Task<bool> ConvertIszViaImageAsync(
        string chdmanPath,
        string iszPath,
        string outputChd,
        List<string> tempDirs,
        string outputFolder,
        int cores,
        bool forceCd,
        bool forceDvd,
        int? timeoutMinutes,
        CancellationToken token,
        string? sourceInputFile = null
    )
    {
        var name = Path.GetFileName(iszPath);

        var kind = DiscImageSignature.Detect(iszPath);

        var resolved =
            kind == DiscImageKind.Isz
                ? await ResolveIszAsync(iszPath, name, outputFolder, tempDirs, token)
                : await ResolveMislabelledContainerAsync(
                    iszPath,
                    name,
                    IszContainerDescription,
                    kind,
                    tempDirs,
                    token
                );

        if (resolved.SkipReason is not null)
        {
            LogWarning($" {name}: {resolved.SkipReason}");
            return false;
        }

        return await ConvertToChdAsync(
            chdmanPath,
            resolved.PathToConvert!,
            outputChd,
            cores,
            forceCd,
            resolved.ForceDvd || forceDvd,
            timeoutMinutes,
            token,
            sourceInputFile: sourceInputFile ?? iszPath
        );
    }

    /// <summary>
    ///     Handles a file whose extension promises a container - an archive, or a compressed ISZ - but
    ///     which holds an ordinary image. The image is converted where it lies, with a generated cue
    ///     when it is raw CD sectors.
    /// </summary>
    /// <param name="imagePath">The image with the misleading extension.</param>
    /// <param name="originalName">File name used in log messages.</param>
    /// <param name="claimed">What the extension claims, for the log message.</param>
    /// <param name="kind">What the content was detected as.</param>
    /// <param name="tempDirs">Temp directories to clean up when the file is done.</param>
    /// <param name="token">Cancellation token.</param>
    private async Task<ResolvedInput> ResolveMislabelledContainerAsync(
        string imagePath,
        string originalName,
        string claimed,
        DiscImageKind kind,
        List<string> tempDirs,
        CancellationToken token
    )
    {
        var trackMode = RawCdImageDetector.DetectTrackMode(imagePath);
        if (trackMode is not null)
        {
            LogMessage(
                $" {originalName} is named as {claimed} but contains {DiscImageSignature.Describe(kind)} ({trackMode}); converting it as a CD."
            );
            var cuePath = await StageCueForImageAsync(
                imagePath,
                originalName,
                trackMode,
                tempDirs,
                token
            );

            return cuePath is not null
                ? ResolvedInput.Convert(cuePath, false)
                : ResolvedInput.Skip(
                    "could not place a generated cue on the same volume as the image."
                );
        }

        if (IsCookedImageSize(imagePath))
        {
            LogMessage(
                $" {originalName} is named as {claimed} but contains a disc image; converting it as a DVD image."
            );
            return ResolvedInput.Convert(imagePath, true);
        }

        return ResolvedInput.Skip(
            $"the extension says {claimed} but the content is {DiscImageSignature.Describe(kind)}, and it is not a usable disc image. The download is probably incomplete."
        );
    }

    /// <summary>
    ///     Writes the user-facing hint for an Alcohol image the preparer could not turn into a
    ///     chdman-readable layout. A size that no track layout explains is a damaged or mismatched
    ///     .mdf, not an application failure, so the hint names the re-copy/re-download remedy.
    /// </summary>
    /// <param name="failureReason">Reason returned by <see cref="MdsInputPreparer" />, or null.</param>
    private void LogMdsPreparationGuidance(string? failureReason)
    {
        if (string.IsNullOrEmpty(failureReason)) return;

        if (
            failureReason.Contains("not a whole number of", StringComparison.OrdinalIgnoreCase)
            || failureReason.Contains("track lengths", StringComparison.OrdinalIgnoreCase)
            || failureReason.Contains("cannot be split into tracks", StringComparison.OrdinalIgnoreCase)
        )
        {
            LogMessage(
                "       The .mdf does not match the .mds descriptor's track layout. Re-copy or re-download the .mds/.mdf pair; a partially copied or mismatched image cannot be converted."
            );
        }
    }

    /// <summary>
    ///     Converts an extracted Alcohol .mds set by preparing it and converting the resulting cue or
    ///     image.
    /// </summary>
    /// <param name="chdmanPath">Path of the chdman executable.</param>
    /// <param name="mdsPath">Path of the .mds descriptor.</param>
    /// <param name="outputChd">Destination CHD path.</param>
    /// <param name="tempDirs">Temp directories to clean up when the file is done.</param>
    /// <param name="outputFolder">Root of the conversion output folder.</param>
    /// <param name="cores">Worker threads to give the encoder.</param>
    /// <param name="forceCd">Whether to force the createcd verb.</param>
    /// <param name="forceDvd">Whether to force the createdvd verb.</param>
    /// <param name="timeoutMinutes">Per-file timeout in minutes, or null for none.</param>
    /// <param name="token">Cancellation token.</param>
    /// <param name="sourceInputFile">User-selected source path for diagnostics and samples.</param>
    /// <returns>True when the file was converted successfully.</returns>
    private async Task<bool> ConvertMdsViaCueAsync(
        string chdmanPath,
        string mdsPath,
        string outputChd,
        List<string> tempDirs,
        string outputFolder,
        int cores,
        bool forceCd,
        bool forceDvd,
        int? timeoutMinutes,
        CancellationToken token,
        string? sourceInputFile = null
    )
    {
        MdsDisc disc;
        try
        {
            disc = await Task.Run(() => MdsParser.Parse(mdsPath), token);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            LogError(
                $" {Path.GetFileName(mdsPath)} could not be read as an Alcohol descriptor: {ex.Message}"
            );
            return false;
        }

        LogMessage($"MDS: {Path.GetFileName(mdsPath)} - {disc.Summary}");

        var requiredBytes = EstimateMdsWorkBytes(disc);

        var tempDir = PathUtils.GetBestTempDirectory(
            mdsPath,
            outputFolder,
            TempDirPrefix,
            requiredBytes
        );
        tempDirs.Add(tempDir);
        await Task.Run(
            () =>
            {
                if (!PathUtils.TryCreateDirectory(tempDir, out var tempDirError))
                    throw new IOException(
                        $"the temporary folder is not available ({tempDirError})"
                    );
            },
            token
        );

        MdsInputPreparer.Result prepared;
        try
        {
            prepared = await MdsInputPreparer.PrepareAsync(disc, tempDir, LogMessage, token);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            LogError(
                $" Failed to prepare {Path.GetFileName(mdsPath)} for conversion: {ex.Message}",
                ex
            );
            return false;
        }

        if (!prepared.Success)
        {
            LogError(
                $" {Path.GetFileName(mdsPath)} cannot be converted: {prepared.FailureReason}."
            );
            if (
                prepared.FailureReason?.Contains("password", StringComparison.OrdinalIgnoreCase)
                == true
            )
            {
                LogMessage(
                    "       Password-protected MDS v2/MDX images cannot be prompted for; re-save the image without a password first."
                );
            }

            LogMdsPreparationGuidance(prepared.FailureReason);

            return false;
        }

        return prepared.DvdImagePath is not null
            ? await ConvertToChdAsync(
                chdmanPath,
                prepared.DvdImagePath,
                outputChd,
                cores,
                false,
                true,
                timeoutMinutes,
                token,
                sourceInputFile: sourceInputFile ?? mdsPath
            )
            : await ConvertToChdAsync(
                chdmanPath,
                prepared.CuePath!,
                outputChd,
                cores,
                forceCd,
                forceDvd,
                timeoutMinutes,
                token,
                sourceInputFile: sourceInputFile ?? mdsPath
            );
    }

    /// <summary>
    ///     Converts a CloneCD set by generating a cue for it in a fresh temp directory. Used for both
    ///     loose .ccd files and .ccd files extracted from an archive, since chdman cannot read a .ccd.
    /// </summary>
    /// <param name="chdmanPath">Path to chdman.exe.</param>
    /// <param name="ccdPath">Path of the .ccd descriptor.</param>
    /// <param name="outputChd">Destination CHD path.</param>
    /// <param name="tempDirs">Temp directories to clean up when the file is done.</param>
    /// <param name="outputFolder">Conversion output folder, used to pick a temp location.</param>
    /// <param name="cores">Processor count passed to chdman.</param>
    /// <param name="forceCd">Force the createcd verb.</param>
    /// <param name="forceDvd">Force the createdvd verb.</param>
    /// <param name="timeoutMinutes">Per-file timeout, or null for none.</param>
    /// <param name="token">Cancellation token.</param>
    /// <param name="sourceInputFile">User-selected source path for diagnostics and samples.</param>
    private async Task<bool> ConvertCcdViaCueAsync(
        string chdmanPath,
        string ccdPath,
        string outputChd,
        List<string> tempDirs,
        string outputFolder,
        int cores,
        bool forceCd,
        bool forceDvd,
        int? timeoutMinutes,
        CancellationToken token,
        string? sourceInputFile = null
    )
    {
        var tempDir = PathUtils.GetBestTempDirectory(ccdPath, outputFolder, TempDirPrefix);
        tempDirs.Add(tempDir);
        await Task.Run(
            () =>
            {
                if (!PathUtils.TryCreateDirectory(tempDir, out var tempDirError))
                    throw new IOException(
                        $"the temporary folder is not available ({tempDirError})"
                    );
            },
            token
        );

        try
        {
            return await ConvertCcdInTempDirAsync(
                chdmanPath,
                ccdPath,
                outputChd,
                tempDir,
                cores,
                forceCd,
                forceDvd,
                timeoutMinutes,
                token,
                sourceInputFile
            );
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            LogError($"CCDSharp: Conversion error - {ex.Message}");
            return false;
        }
    }

    /// <summary>
    ///     Writes a cue for <paramref name="ccdPath" /> into <paramref name="tempDir" /> and converts it.
    ///     The .img is referenced from the cue rather than copied, so no extra disc-sized write happens.
    /// </summary>
    private async Task<bool> ConvertCcdInTempDirAsync(
        string chdmanPath,
        string ccdPath,
        string outputChd,
        string tempDir,
        int cores,
        bool forceCd,
        bool forceDvd,
        int? timeoutMinutes,
        CancellationToken token,
        string? sourceInputFile = null
    )
    {
        LogMessage($"CCDSharp: Converting {Path.GetFileName(ccdPath)}");

        var tempCuePath = Path.Combine(
            tempDir,
            Path.GetFileNameWithoutExtension(ccdPath) + FileExtensions.Cue
        );
        await Task.Run(() => CcdConverter.ConvertToCueBin(ccdPath, tempCuePath), token);

        return await ConvertToChdAsync(
            chdmanPath,
            tempCuePath,
            outputChd,
            cores,
            forceCd,
            forceDvd,
            timeoutMinutes,
            token,
            sourceInputFile: sourceInputFile ?? ccdPath
        );
    }

    /// <summary>Checks that the files referenced by a cue, gdi or toc descriptor exist next to it.</summary>
    /// <param name="ext">Descriptor extension.</param>
    /// <param name="inputFile">Path of the descriptor.</param>
    /// <param name="originalName">File name used in log messages.</param>
    /// <param name="token">Cancellation token.</param>
    /// <returns>True when all referenced files are present.</returns>
    private async Task<bool> ValidateDependentFilesAsync(
        string ext,
        string inputFile,
        string originalName,
        CancellationToken token
    )
    {
        var normalizedExt = ext.ToLowerInvariant();
        if (normalizedExt is not (FileExtensions.Cue or FileExtensions.Gdi or FileExtensions.Toc))
            return true;

        try
        {
            var missingNames = await GetMissingDependentFileNamesAsync(
                normalizedExt,
                inputFile,
                token
            );
            if (missingNames.Count > 0)
            {
                LogWarning(
                    $" {originalName} — referenced files are missing: {string.Join(", ", missingNames)}"
                );
                return false;
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            LogWarning($" {originalName} — could not validate referenced files: {ex.Message}");
            return false;
        }

        return true;
    }

    /// <summary>
    ///     Returns the names of files referenced by a .cue/.gdi/.toc descriptor that cannot be
    ///     resolved next to the descriptor. For cue files this uses the normalizer's resolution
    ///     (exact → case-insensitive → zero-padding-tolerant), for gdi/toc a plain existence check.
    /// </summary>
    private async Task<List<string>> GetMissingDependentFileNamesAsync(
        string ext,
        string filePath,
        CancellationToken token
    )
    {
        ext = ext.ToLowerInvariant();
        if (string.Equals(ext, FileExtensions.Cue, StringComparison.Ordinal))
        {
            var normalization = await CueNormalizer
                .NormalizeAsync(filePath, token)
                .ConfigureAwait(false);
            return [.. normalization.UnresolvedNames];
        }

        var referencedFiles = string.Equals(ext, FileExtensions.Gdi, StringComparison.Ordinal)
            ? await GameFileParser
                .GetReferencedFilesFromGdiAsync(filePath, LogMessage, token)
                .ConfigureAwait(false)
            : await GameFileParser
                .GetReferencedFilesFromTocAsync(filePath, LogMessage, token)
                .ConfigureAwait(false);

        return referencedFiles
            .Where(static f => !File.Exists(f))
            .Select(static f => Path.GetFileName(f))
            .ToList();
    }

    /// <summary>
    ///     True when the cue references any MP3 audio track. chdman cannot consume MP3 tracks, so
    ///     such cues must go through the MP3→WAV work-directory preparation; if that preparation
    ///     fails, running chdman on the raw cue would only produce a misleading error.
    /// </summary>
    private static async Task<bool> CueHasMp3TracksAsync(string cuePath, CancellationToken token)
    {
        try
        {
            var normalization = await CueNormalizer
                .NormalizeAsync(cuePath, token)
                .ConfigureAwait(false);
            return normalization.References.Any(static r =>
                string.Equals(r.TrackType, "MP3", StringComparison.Ordinal)
            );
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
            when (ex
                is IOException
                or UnauthorizedAccessException
                or ArgumentException
                or NotSupportedException
                or SecurityException
            )
        {
            return false;
        }
    }

    /// <summary>
    ///     True when the cue/toc descriptor could be read and declares no TRACK entries. chdman then
    ///     reads zero tracks and loops forever on an empty disc instead of failing, so such a file
    ///     has to be skipped before the encoder starts. An unreadable descriptor returns false and
    ///     is left to the encoder, whose message is the useful one.
    /// </summary>
    private static async Task<bool> CueDeclaresNoTracksAsync(string cuePath, CancellationToken token)
    {
        try
        {
            return !await GameFileParser
                .CueDeclaresTracksAsync(cuePath, token)
                .ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
            when (ex
                is IOException
                or UnauthorizedAccessException
                or ArgumentException
                or NotSupportedException
                or SecurityException
            )
        {
            return false;
        }
    }

    /// <summary>Runs a direct conversion and reports classified errors instead of letting them propagate.</summary>
    /// <param name="chdmanPath">Path of the chdman executable.</param>
    /// <param name="fileToProcess">File to hand to the encoder.</param>
    /// <param name="outputChd">Destination CHD path.</param>
    /// <param name="cores">Worker threads to give the encoder.</param>
    /// <param name="forceCd">Whether to force the createcd verb.</param>
    /// <param name="forceDvd">Whether to force the createdvd verb.</param>
    /// <param name="timeoutMinutes">Per-file timeout in minutes, or null for none.</param>
    /// <param name="token">Cancellation token.</param>
    /// <param name="originalName">File name used in log messages.</param>
    /// <param name="sourceInputFile">User-selected source path for diagnostics and samples.</param>
    /// <returns>True when the conversion succeeded.</returns>
    private async Task<bool> TryDirectConversionAsync(
        string chdmanPath,
        string fileToProcess,
        string outputChd,
        int cores,
        bool forceCd,
        bool forceDvd,
        int? timeoutMinutes,
        CancellationToken token,
        string originalName,
        string? sourceInputFile = null
    )
    {
        try
        {
            return await ConvertToChdAsync(
                chdmanPath,
                fileToProcess,
                outputChd,
                cores,
                forceCd,
                forceDvd,
                timeoutMinutes,
                token,
                sourceInputFile: sourceInputFile
            );
        }
        catch (Exception ex) when (!IsCancellationException(ex))
        {
            if (IsDiskSpaceException(ex))
            {
                LogError(
                    $" Not enough disk space to convert {originalName}. Free up disk space and try again."
                );
            }
            else if (
                ex is DriveNotFoundException or DirectoryNotFoundException
                || (
                    ex is IOException
                    && ex.Message.Contains(
                        "is not available",
                        StringComparison.OrdinalIgnoreCase
                    )
                )
            )
            {
                LogError(
                    $" Cannot convert {originalName}: the output folder is not available ({ex.Message})."
                );
            }
            else if (ex is IOException)
            {
                // A device or network error while reading the source or writing the output is an
                // environment condition (failing disk, dropped share, full volume), not app logic.
                LogError(
                    $" Cannot convert {originalName}: the source or output could not be read or written ({ex.Message})."
                );
            }
            else
            {
                LogError($"Direct conversion attempt error for {originalName}: {ex.Message}", ex);
            }

            return false;
        }
    }

    /// <summary>Retries a failed conversion from a temp copy of the input and its referenced files.</summary>
    /// <param name="chdmanPath">Path of the chdman executable.</param>
    /// <param name="inputFile">Full path of the input file.</param>
    /// <param name="originalName">File name used in log messages.</param>
    /// <param name="ext">Extension of the input file.</param>
    /// <param name="outputFolder">Root of the conversion output folder.</param>
    /// <param name="outputChd">Destination CHD path.</param>
    /// <param name="cores">Worker threads to give the encoder.</param>
    /// <param name="forceCd">Whether to force the createcd verb.</param>
    /// <param name="forceDvd">Whether to force the createdvd verb.</param>
    /// <param name="timeoutMinutes">Per-file timeout in minutes, or null for none.</param>
    /// <param name="tempDirs">Temp directories to clean up when the file is done.</param>
    /// <param name="token">Cancellation token.</param>
    /// <returns>True when the retry converted the file successfully.</returns>
    private async Task<bool> TryRetryConversionViaTempCopyAsync(
        string chdmanPath,
        string inputFile,
        string originalName,
        string ext,
        string outputFolder,
        string outputChd,
        int cores,
        bool forceCd,
        bool forceDvd,
        int? timeoutMinutes,
        List<string> tempDirs,
        CancellationToken token
    )
    {
        LogMessage(
            $"Direct conversion failed for {originalName}. Retrying via temporary directory copy..."
        );

        ext = ext.ToLowerInvariant();

        // A raw image described by a sibling cue must be retried through that cue. Copying only
        // the .img/.bin into temp would drop the descriptor and let the retry treat it as a bare
        // HDD/DVD image, which can succeed and then delete the original set.
        if (ext is FileExtensions.Bin or FileExtensions.Img)
        {
            var companionCue = Path.ChangeExtension(inputFile, FileExtensions.Cue);
            if (File.Exists(companionCue))
            {
                inputFile = companionCue;
                originalName = Path.GetFileName(companionCue);
                ext = FileExtensions.Cue;
            }
        }

        try
        {
            List<string> filesToCopy;
            if (ext is FileExtensions.Cue or FileExtensions.Gdi or FileExtensions.Toc)
            {
                filesToCopy = [inputFile];
                switch (ext)
                {
                    case FileExtensions.Cue:
                        filesToCopy.AddRange(
                            await GameFileParser.GetReferencedFilesFromCueAsync(
                                inputFile,
                                LogMessage,
                                token
                            )
                        );
                        break;
                    case FileExtensions.Gdi:
                        filesToCopy.AddRange(
                            await GameFileParser.GetReferencedFilesFromGdiAsync(
                                inputFile,
                                LogMessage,
                                token
                            )
                        );
                        break;
                    default:
                        filesToCopy.AddRange(
                            await GameFileParser.GetReferencedFilesFromTocAsync(
                                inputFile,
                                LogMessage,
                                token
                            )
                        );
                        break;
                }

                var missingFiles = filesToCopy
                    .Distinct(StringComparer.Ordinal)
                    .Where(static f => !File.Exists(f))
                    .ToList();
                if (missingFiles.Count > 0)
                {
                    var missingNames = string.Join(", ", missingFiles.Select(Path.GetFileName));
                    LogWarning(
                        $" Skipping temp retry for {originalName} because referenced files are missing: {missingNames}"
                    );
                    return false;
                }
            }
            else
            {
                filesToCopy = [inputFile];
            }

            long totalBytesNeeded = 0;
            foreach (var file in filesToCopy.Distinct(StringComparer.Ordinal))
            {
                try
                {
                    totalBytesNeeded += new FileInfo(file).Length;
                }
                catch
                {
                    /* skip */
                }
            }

            var tempDir = PathUtils.GetBestTempDirectory(
                inputFile,
                outputFolder,
                TempDirPrefix,
                totalBytesNeeded
            );
            tempDirs.Add(tempDir);
            await Task.Run(
            () =>
            {
                if (!PathUtils.TryCreateDirectory(tempDir, out var tempDirError))
                    throw new IOException(
                        $"the temporary folder is not available ({tempDirError})"
                    );
            },
            token
        );

            try
            {
                var tempDriveRoot = Path.GetPathRoot(tempDir);
                if (!string.IsNullOrEmpty(tempDriveRoot))
                {
                    var tempDrive = new DriveInfo(tempDriveRoot);
                    if (
                        tempDrive.DriveType != DriveType.Network
                        && tempDrive.IsReady
                        && tempDrive.AvailableFreeSpace < totalBytesNeeded
                    )
                    {
                        var availableGb = tempDrive.AvailableFreeSpace / (1024.0 * 1024.0 * 1024.0);
                        var neededGb = totalBytesNeeded / (1024.0 * 1024.0 * 1024.0);
                        LogError(
                            $" Not enough disk space for temp copy of {originalName}. Need {neededGb:F1} GB but only {availableGb:F1} GB available on {tempDriveRoot.TrimEnd('\\')}."
                        );
                        return false;
                    }
                }
            }
            catch
            {
                /* proceed */
            }

            string tempInputFile;
            if (ext is FileExtensions.Cue or FileExtensions.Gdi or FileExtensions.Toc)
            {
                LogMessage("Copying game with dependencies to temporary directory...");
                foreach (var file in filesToCopy.Distinct(StringComparer.Ordinal))
                {
                    var destPath = Path.Combine(tempDir, Path.GetFileName(file));
                    await CopyFileWithRetryAsync(file, destPath, token);
                }

                tempInputFile = Path.Combine(tempDir, Path.GetFileName(inputFile));

                // chdman's cue parser does not skip a UTF-8 BOM (it produces "couldn't find bin
                // file []"); the temp copy is ours, so strip the BOM in place to surface the real
                // conversion error instead of the confusing empty-bin failure.
                if (ext is FileExtensions.Cue or FileExtensions.Toc)
                    await StripUtf8BomIfPresentAsync(tempInputFile, token);
            }
            else
            {
                tempInputFile = Path.Combine(tempDir, originalName);
                await CopyFileWithRetryAsync(inputFile, tempInputFile, token);
            }

            return await ConvertToChdAsync(
                chdmanPath,
                tempInputFile,
                outputChd,
                cores,
                forceCd,
                forceDvd,
                timeoutMinutes,
                token,
                sourceInputFile: inputFile
            );
        }
        catch (Exception ex) when (!IsCancellationException(ex))
        {
            if (IsDiskSpaceException(ex))
            {
                LogError(
                    $" Not enough disk space to convert {originalName} (via temp). Free up disk space and try again."
                );
            }
            else if (IsCorruptionException(ex) || IsCrcErrorException(ex))
            {
                // A CRC/data error while copying the source is a damaged file or disk. The details
                // go to the local log; the bug-report filter drops the classified message (all
                // retry-via-temp outcomes are user-data/environment conditions).
                LogError($" Source file appears to be corrupt: {originalName}", ex);
            }
            else
            {
                LogError($"Retry via temp failed for {originalName}: {ex.Message}", ex);
            }

            return false;
        }
    }

    /// <summary>
    ///     Logs the conversion outcome and deletes the source files when requested and successful.
    /// </summary>
    /// <param name="success">Whether the conversion succeeded.</param>
    /// <param name="inputFile">Full path of the input file.</param>
    /// <param name="originalName">File name used in log messages.</param>
    /// <param name="ext">Extension of the input file.</param>
    /// <param name="inputFolder">Root of the conversion input folder.</param>
    /// <param name="outputChd">Destination CHD path.</param>
    /// <param name="deleteOriginal">Whether to delete the source after a successful conversion.</param>
    /// <param name="token">Cancellation token.</param>
    /// <returns>True when the conversion succeeded.</returns>
    private async Task<bool> HandleConversionResultAsync(
        bool success,
        string inputFile,
        string originalName,
        string ext,
        string inputFolder,
        string outputChd,
        bool deleteOriginal,
        CancellationToken token
    )
    {
        if (success)
        {
            LogMessage($"Converted: {originalName}");
            if (deleteOriginal)
            {
                LogMessage(
                    $"Deleting source: {originalName} (Option 'Delete originals' is enabled)"
                );

                if (
                    ext
                    is FileExtensions.Cue
                    or FileExtensions.Gdi
                    or FileExtensions.Toc
                    or FileExtensions.Ccd
                )
                {
                    await DeleteOriginalGameFilesAsync(inputFile, inputFolder, token);
                }
                else
                {
                    await TryDeleteFileAsync(inputFile, "original file", token);
                }

                var subfolder = Path.GetDirectoryName(inputFile);
                if (!string.IsNullOrEmpty(subfolder))
                    await TryDeleteEmptySubfolderAsync(subfolder, inputFolder, token);
            }

            return true;
        }

        if (deleteOriginal)
        {
            LogMessage(
                $"KEEPING source: {originalName} (Conversion failed, skipping deletion for safety)"
            );
        }

        // No delete at the destination. Conversions are staged and moved into place only on
        // success, so a failure leaves whatever was already there untouched - including a good
        // CHD produced by a different input that resolves to the same name.
        if (File.Exists(outputChd))
        {
            LogMessage(
                $"KEEPING existing output: {Path.GetFileName(outputChd)} (not produced by this attempt)"
            );
        }

        return false;
    }

    /// <summary>
    ///     Runs the verification batch and moves each file into the success or failed folder when
    ///     enabled.
    /// </summary>
    /// <param name="inputFolder">Root of the verification input folder.</param>
    /// <param name="includeSub">Whether subfolders were included in the scan.</param>
    /// <param name="moveSuccess">Whether verified files are moved into a success folder.</param>
    /// <param name="successFolder">Folder that receives verified files.</param>
    /// <param name="moveFailed">Whether failed files are moved into a failed folder.</param>
    /// <param name="failedFolder">Folder that receives failed files.</param>
    /// <param name="selectedFiles">Full paths of the CHD files to verify.</param>
    /// <param name="parentPath">Optional parent CHD used for differential child images.</param>
    /// <param name="autoDetectParent">True to search sibling CHD files for a matching parent.</param>
    /// <param name="repairHeaderHashes">True to repair V3-V5 header hash fields on standalone CHDs.</param>
    /// <param name="token">Cancellation token.</param>
    /// <returns>A task that completes when the batch has finished.</returns>
    private async Task PerformBatchVerificationAsync(
        string inputFolder,
        bool includeSub,
        bool moveSuccess,
        string successFolder,
        bool moveFailed,
        string failedFolder,
        string[] selectedFiles,
        string? parentPath,
        bool autoDetectParent,
        bool repairHeaderHashes,
        CancellationToken token
    )
    {
        _totalFilesProcessed = selectedFiles.Length;
        UpdateStatsDisplay();
        LogMessage($"Found {_totalFilesProcessed} CHD files to verify.");
        if (_totalFilesProcessed == 0) return;

        // Create success/failed folders if needed
        if (moveSuccess && !string.IsNullOrEmpty(successFolder) && !Directory.Exists(successFolder))
            Directory.CreateDirectory(successFolder);

        if (moveFailed && !string.IsNullOrEmpty(failedFolder) && !Directory.Exists(failedFolder))
            Directory.CreateDirectory(failedFolder);

        await Dispatcher.UIThread.InvokeAsync(() =>
            ProgressBar.Maximum = _totalFilesProcessed
        );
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

            if (!File.Exists(file))
            {
                LogWarning($" File no longer exists; skipping: {Path.GetFileName(file)}");
                processed++;
                continue;
            }

            // Show current file in text, but bar shows 'processed' (completed) count
            UpdateProgressDisplay(
                processed,
                _totalFilesProcessed,
                Path.GetFileName(file),
                "Verifying"
            );

            var resolution = plan.ResolutionFor(file);
            if (!string.IsNullOrWhiteSpace(resolution.Warning))
                LogWarning($" {resolution.Warning}");

            if (resolution.Error is not null)
            {
                LogMessage($"? Failed: {Path.GetFileName(file)}");
                LogMessage($"  Error: {resolution.Error}");
                Interlocked.Increment(ref _failedCount);

                if (moveFailed && !string.IsNullOrEmpty(failedFolder))
                    await MoveVerifiedFileAsync(file, failedFolder, inputFolder, includeSub, token);

                processed++;
                UpdateProgressDisplay(
                    processed,
                    _totalFilesProcessed,
                    Path.GetFileName(file),
                    "Finishing"
                );
                UpdateStatsDisplay();
                UpdateProcessingTimeDisplay();
                continue;
            }

            if (!string.IsNullOrWhiteSpace(resolution.ParentPath))
                LogMessage($"  Parent: {Path.GetFileName(resolution.ParentPath)}");

            var result = await VerifyChdAsync(
                file,
                resolution.ParentPath,
                repairHeaderHashes,
                token
            );
            var success = result is { IsSuccess: true };

            if (success)
            {
                LogMessage($"✓ Verified: {Path.GetFileName(file)}");
                Interlocked.Increment(ref _processedOkCount);

                // Move to success folder if option is enabled; the checksum report follows the
                // CHD so it lands next to the file wherever it ends up.
                var finalPath = file;
                if (moveSuccess && !string.IsNullOrEmpty(successFolder))
                {
                    finalPath =
                        await MoveVerifiedFileAsync(
                            file,
                            successFolder,
                            inputFolder,
                            includeSub,
                            token
                        )
                        ?? file;
                }

                if (ExportChecksumsCheckBox.IsChecked == true)
                    await WriteChecksumReportAsync(finalPath, resolution.ParentPath, token);
            }
            else
            {
                LogMessage($"✗ Failed: {Path.GetFileName(file)}");
                Interlocked.Increment(ref _failedCount);

                // Move to failed folder if option is enabled
                if (moveFailed && !string.IsNullOrEmpty(failedFolder))
                    await MoveVerifiedFileAsync(file, failedFolder, inputFolder, includeSub, token);
            }

            processed++;
            UpdateProgressDisplay(
                processed,
                _totalFilesProcessed,
                Path.GetFileName(file),
                "Finishing"
            );
            UpdateStatsDisplay();
            UpdateProcessingTimeDisplay();
            UpdateReadSpeedFromPerformanceCounter();
        }
    }

    /// <summary>Moves a verified CHD into the target folder, preserving subfolders when requested.</summary>
    /// <param name="sourceFile">Full path of the CHD to move.</param>
    /// <param name="targetFolder">Folder that receives the file.</param>
    /// <param name="inputFolder">Root of the verification input folder.</param>
    /// <param name="includeSub">Whether to preserve the subfolder structure.</param>
    /// <param name="token">Cancellation token.</param>
    /// <returns>The destination path on success, or <see langword="null" /> when the move failed.</returns>
    private async Task<string?> MoveVerifiedFileAsync(
        string sourceFile,
        string targetFolder,
        string inputFolder,
        bool includeSub,
        CancellationToken token
    )
    {
        try
        {
            string destFile;
            if (includeSub)
            {
                // Maintain directory structure
                var relativePath = PathUtils.GetSafeRelativePath(
                    inputFolder,
                    Path.GetDirectoryName(sourceFile) ?? inputFolder
                );
                var targetSubDir = string.Equals(relativePath, ".", StringComparison.Ordinal)
                    ? targetFolder
                    : Path.Join(targetFolder, relativePath);
                if (!Directory.Exists(targetSubDir)) Directory.CreateDirectory(targetSubDir);

                destFile = Path.Join(targetSubDir, Path.GetFileName(sourceFile));
            }
            else
            {
                destFile = Path.Join(targetFolder, Path.GetFileName(sourceFile));
            }

            // Verification must not silently replace a previously verified CHD in the success or
            // failed folder. Keep both copies and give the new arrival a free name instead.
            if (File.Exists(destFile))
            {
                var directory = Path.GetDirectoryName(destFile) ?? targetFolder;
                var baseName = Path.GetFileNameWithoutExtension(destFile);
                var extension = Path.GetExtension(destFile);
                for (var suffix = 1; ; suffix++)
                {
                    var candidate = Path.Join(directory, $"{baseName} ({suffix}){extension}");
                    if (File.Exists(candidate)) continue;
                    destFile = candidate;
                    break;
                }

                LogMessage(
                    $" Destination already exists; moving {Path.GetFileName(sourceFile)} to {Path.GetFileName(destFile)} instead."
                );
            }

            // The file may still be held open (antivirus, file indexer) right after verification,
            // so retry transient lock failures before giving up.
            var moved = await RetryingFileOperations
                .TryMoveAsync(sourceFile, destFile, token)
                .ConfigureAwait(false);
            if (!moved || !File.Exists(destFile))
            {
                throw new IOException(
                    $"Could not move '{sourceFile}' to '{destFile}' after retries."
                );
            }

            return destFile;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            // Log error but don't fail the verification
            LogError($"Failed to move file {sourceFile}", ex);
            UpdateStatusBarMessage("Failed to move a verified file");
            SafeFireAndForget(ReportBugAsync($"Failed to move file {sourceFile}", ex));
            return null;
        }
    }

    /// <summary>
    ///     Extracts a CHD with the built-in reader, falling back to chdman, and optionally deletes the
    ///     source.
    /// </summary>
    /// <param name="chdmanPath">Path of the chdman executable.</param>
    /// <param name="chdFile">Full path of the CHD file.</param>
    /// <param name="inputFolder">Root of the extraction input folder.</param>
    /// <param name="outputFolder">Root of the extraction output folder.</param>
    /// <param name="deleteOriginal">Whether to delete the CHD after a successful extraction.</param>
    /// <param name="parentPath">Optional parent CHD for a differential child image.</param>
    /// <param name="token">Cancellation token.</param>
    /// <returns>True when the CHD was extracted successfully.</returns>
    private async Task<bool> ExtractChdAsync(
        string chdmanPath,
        string chdFile,
        string inputFolder,
        string outputFolder,
        bool deleteOriginal,
        string? parentPath,
        CancellationToken token
    )
    {
        var fileName = Path.GetFileNameWithoutExtension(chdFile);

        // Maintain directory structure if searching subfolders
        var relativePath = PathUtils.GetSafeRelativePath(
            inputFolder,
            Path.GetDirectoryName(chdFile) ?? inputFolder
        );
        var targetDir = string.Equals(relativePath, ".", StringComparison.Ordinal)
            ? outputFolder
            : Path.Join(outputFolder, relativePath);
        if (!PathUtils.TryCreateDirectory(targetDir, out var targetDirError))
        {
            LogError(
                $" Output folder is not available: {targetDir} ({targetDirError}). Choose another output folder or check that it is writable."
            );
            return false;
        }

        // Get extraction type based on user-selected output format
        var selectedFormat = GetSelectedExtractionFormat();
        var extractCommand = await GetSelectedExtractCommandAsync(chdFile, parentPath, token);
        var isGdRom =
            string.Equals(extractCommand, "extractcd", StringComparison.Ordinal)
            && await IsGdRomChdAsync(chdFile, parentPath, token);
        var rawFrames = ExtractRawFramesCheckBox.IsChecked == true;
        var cueStyle = GetSelectedCueStyle(ExtractCueStyleComboBox);
        var cdLayout =
            string.Equals(extractCommand, "extractcd", StringComparison.Ordinal)
                ? ChdExtractionService.ResolveLayout(
                    selectedFormat,
                    extractCommand,
                    isGdRom
                )
                : (ChdExtractionLayout?)null;

        // Determine output extension based on selection or detected command
        var outputExt = selectedFormat switch
        {
            ChdExtractionFormat.Gdi => FileExtensions.Gdi,
            ChdExtractionFormat.Dvd => FileExtensions.Iso,
            ChdExtractionFormat.Hd => FileExtensions.Img,
            ChdExtractionFormat.Avi => FileExtensions.Avi,
            ChdExtractionFormat.Toc => FileExtensions.Toc,
            ChdExtractionFormat.Cd or ChdExtractionFormat.CdSplit => FileExtensions.Cue,
            _ => extractCommand switch
            {
                "extractdvd" => FileExtensions.Iso,
                "extracthd" => FileExtensions.Img,
                "extractld" => FileExtensions.Avi,
                _ => isGdRom ? FileExtensions.Gdi : FileExtensions.Cue
            }
        };

        var outputFile = Path.Combine(targetDir, fileName + outputExt);

        // An extracted file takes the CHD's own base name, so extracting into a folder that already
        // holds a set of that name - most often the folder the CHD was made in - would replace it.
        // Rather than overwrite, or ask, the disc goes into a subfolder of its own name. This covers
        // cue/gdi sets (their BIN is checked too) as well as single files, and targetDir is moved
        // with the output so the chdman fallback cannot replace the existing set either.
        if (ExtractionOutputExists(targetDir, fileName, outputExt))
        {
            var isolatedDir = PathUtils.ReserveFreeSubdirectory(targetDir, fileName);
            if (!PathUtils.TryCreateDirectory(isolatedDir, out var isolatedDirError))
            {
                LogError(
                    $" Output folder is not available: {isolatedDir} ({isolatedDirError})."
                );
                return false;
            }

            targetDir = isolatedDir;
            outputFile = Path.Combine(isolatedDir, fileName + outputExt);

            LogMessage(
                $" {fileName}{outputExt} already exists here; extracting into \"{Path.GetFileName(isolatedDir)}\" so the existing file is kept."
            );
        }

        if (
            extractCommand is "extractdvd" or "extracthd" or "extractraw"
            && (_extractionSliceStart > 0 || _extractionSliceLength is not null)
            && Chd.ReadHeader(chdFile, out var sliceHeader) == ChdError.Chderrnone
            && sliceHeader is not null
        )
        {
            var totalBytes = sliceHeader.TotalBytes;
            if (totalBytes > 0 && (ulong)_extractionSliceStart >= totalBytes)
            {
                LogError(
                    $" Invalid extraction slice for '{Path.GetFileName(chdFile)}': start {_extractionSliceStart.ToString("N0", CultureInfo.InvariantCulture)} is beyond the end of the image ({totalBytes.ToString("N0", CultureInfo.InvariantCulture)} bytes)."
                );
                return false;
            }

            var availableBytes = totalBytes - (ulong)_extractionSliceStart;
            if (
                _extractionSliceLength is { } requestedLength
                && ((ulong)requestedLength > availableBytes || requestedLength <= 0)
            )
            {
                LogError(
                    $" Invalid extraction slice for '{Path.GetFileName(chdFile)}': length {requestedLength.ToString("N0", CultureInfo.InvariantCulture)} is larger than the available image data from the start offset ({availableBytes.ToString("N0", CultureInfo.InvariantCulture)} bytes)."
                );
                return false;
            }
        }

        var success = false;
        var progress = new ChdSharpProgressLogger(LogMessage, "Extracting");
        try
        {
            success = await Task.Run(
                async () =>
                {
                    // Discard any diagnostic left by an earlier file so only this open's own
                    // warning can be attached to its failure message.
                    ChdSharpLoggerFactory.TakeLastWarning();

                    var err = ChdFile.Open(chdFile, parentPath, out var chd, token);
                    if (err != ChdError.Chderrnone || chd == null)
                    {
                        // CHDSharp logs the header/map reason at Warning level; without it the
                        // message carries only the bare error code. Throw into the outer handler so
                        // chdman still gets its chance to extract a CHD variant CHDSharp cannot open.
                        var openDetail = ChdSharpLoggerFactory.TakeLastWarning();
                        var openReason = string.IsNullOrWhiteSpace(openDetail)
                            ? err.GetMessage()
                            : $"{err.GetMessage()} ({openDetail})";

                        throw new InvalidDataException(
                            $"Failed to open '{Path.GetFileName(chdFile)}': {openReason}"
                        );
                    }

                    await using (chd)
                    {
                        try
                        {
                            // Extraction writes the whole decompressed image (or one file per
                            // track), which is always larger than the CHD and can be several
                            // gigabytes. Check the target volume up front so a full disk is
                            // reported as such instead of surfacing as an opaque
                            // "Chderrwriteerror" from the middle of the extraction.
                            var extractionBytes = (long)Math.Min(chd.TotalBytes, long.MaxValue);
                            if (
                                !PathUtils.HasFreeSpaceForDirectory(
                                    targetDir,
                                    extractionBytes
                                )
                            )
                            {
                                LogError(
                                    $" Not enough disk space to extract '{Path.GetFileName(chdFile)}': about {extractionBytes / (1024.0 * 1024.0 * 1024.0):F1} GB are needed on the output drive. Free up disk space and try again."
                                );
                                return false;
                            }

                            // Extraction reads hunks sequentially; pre-decompress the next hunks
                            // in the background so the disk write is not gated on one hunk at a time.
                            chd.ConfigureReadAhead(ExtractionReadAheadHunks);

                            // A CD CHD whose metadata contains no readable track entries cannot be
                            // split into cue/bin. This is the signature of a damaged CHT2/CHTR
                            // metadata section (or a CHD that was never a CD); fail with a precise
                            // message instead of letting CHDSharp return a bare Chderrinvaliddata.
                            if (
                                extractCommand is not ("extractld" or "extractdvd" or "extracthd")
                                && chd.IsCd
                                && (chd.Tracks is null || chd.Tracks.Count == 0)
                            )
                            {
                                throw new InvalidDataException(
                                    "The CHD's CD track metadata is missing or damaged (no tracks could be read)."
                                );
                            }

                            if (extractCommand is "extractld")
                            {
                                // A/V (laserdisc) CHDs have no CD/DVD/HDD metadata; the built-in
                                // encoder extracts them straight to AVI.
                                ChdEncoder.ExtractLaserDisc(
                                    chdFile,
                                    outputFile,
                                    parentPath,
                                    _extractionSliceStart,
                                    _extractionSliceLength,
                                    token
                                );
                            }
                            else if (extractCommand is "extractdvd" or "extracthd")
                            {
                                ExtractChdToSingleFile(
                                    chd,
                                    outputFile,
                                    _extractionSliceStart,
                                    _extractionSliceLength,
                                    progress,
                                    token
                                );
                            }
                            else
                            {
                                await ExtractChdTracksToDirectoryAsync(
                                    chd,
                                    chdFile,
                                    targetDir,
                                    fileName,
                                    cdLayout
                                        ?? throw new InvalidOperationException(
                                            "No CD extraction layout was selected."
                                        ),
                                    rawFrames,
                                    cueStyle,
                                    progress,
                                    token
                                );
                            }
                        }
                        catch (OperationCanceledException)
                        {
                            throw;
                        }
                        catch (OutputDirectoryUnavailableException)
                        {
                            // A folder the extraction could not create says nothing about the CHD,
                            // so keep the actionable filesystem message free of header noise.
                            throw;
                        }
                        catch (Exception ex)
                            when (
                                (ex is IOException && ex is not InvalidDataException)
                                || ex is UnauthorizedAccessException
                            )
                        {
                            // A disk-full, locked or permission failure while writing the output
                            // is an environment condition; keep its original type so the outer
                            // handler does not misclassify it as a CHDSharp decode failure.
                            throw;
                        }
                        catch (Exception ex)
                        {
                            // Attach the CHD header fields that identify the image while it is
                            // still open, then surface the enriched failure to the handler below
                            // for the chdman fallback. CHDSharp's own diagnostic (failing hunk,
                            // codec, file offset, codec reason) is included when it logged one,
                            // because the bare error code cannot be acted on.
                            var hunkDetail = ChdSharpLoggerFactory.TakeLastWarning();
                            var detail = string.IsNullOrWhiteSpace(hunkDetail)
                                ? BuildChdDiagnostics(chd)
                                : $"{BuildChdDiagnostics(chd)}; {hunkDetail}";

                            throw new InvalidDataException($"{ex.Message} [{detail}]", ex);
                        }
                    }

                    return true;
                },
                token
            );
        }
        catch (OperationCanceledException)
        {
            if (extractCommand is "extractdvd" or "extracthd" or "extractld")
            {
                await TryDeleteFileAsync(
                    outputFile,
                    "partially extracted file",
                    CancellationToken.None
                );
            }

            throw;
        }
        catch (Exception ex)
        {
            if (IsDiskSpaceException(ex))
            {
                LogError(
                    $" Not enough disk space to extract '{Path.GetFileName(chdFile)}'. Free up disk space on the output drive and try again."
                );
            }
            else
            {
                // CHDSharp could not decode this CHD (corrupt file, A/V laserdisc CHD, or a
                // library limitation). Fall back to chdman, which supports every CHD variant
                // (extractcd/dvd/hd, plus extractld/extractraw for laserdisc CHDs). The
                // CHDSharp failure is reported only when chdman cannot extract it either - a
                // successful fallback means the extraction worked and is not an app bug. The
                // reason still goes to the user's log at informational level.
                var outputUnavailable = ex is OutputDirectoryUnavailableException;
                var reason = GetChdExtractionErrorMessage(ex.Message);

                if (outputUnavailable)
                {
                    // The built-in reader never reached the image: the destination could not be
                    // prepared (permissions, read-only volume, Controlled folder access). chdman
                    // writes directly into the target folder, so it may still succeed where a
                    // staging subdirectory could not be created.
                    LogWarning(
                        $" Could not create the extraction folder for '{Path.GetFileName(chdFile)}': {ex.Message} Trying chdman..."
                    );
                }
                else
                {
                    LogMessage(
                        $" Built-in reader could not extract '{Path.GetFileName(chdFile)}': {reason} Trying chdman..."
                    );

                    if (
                        reason.Contains("Chderrinvaliddata", StringComparison.OrdinalIgnoreCase)
                        || reason.Contains(
                            "CD track metadata is missing or damaged",
                            StringComparison.OrdinalIgnoreCase
                        )
                    )
                    {
                        LogMessage(
                            "       This CHD is damaged: its CD track metadata cannot be parsed. Re-create it from the original cue/bin; a valid CHD from the same source extracts normally."
                        );
                    }
                }

                try
                {
                    var chdmanExtracted = await TryExtractWithChdmanAsync(
                            chdmanPath,
                            chdFile,
                            targetDir,
                            fileName,
                            extractCommand,
                            outputExt,
                            cdLayout,
                            rawFrames,
                            cueStyle,
                            _extractionSliceStart,
                            _extractionSliceLength,
                            parentPath,
                            token
                        )
                        .ConfigureAwait(false);
                    if (chdmanExtracted)
                    {
                        LogMessage(
                            outputUnavailable
                                ? $" Extracted '{Path.GetFileName(chdFile)}' using chdman fallback (the built-in reader could not create its staging folder)."
                                : $" Extracted '{Path.GetFileName(chdFile)}' using chdman fallback (the built-in reader could not decode this CHD)."
                        );
                        success = true;
                    }
                    else if (outputUnavailable || IsChdWriteFailure(reason))
                    {
                        // The built-in reader could not prepare or write the output (and chdman
                        // could not either). That is a full, disconnected, read-only or
                        // access-denied output volume, not an app defect, so it must not be
                        // filed as a bug report.
                        LogWarning(
                            $" Could not write the extracted files for '{Path.GetFileName(chdFile)}': {reason}"
                        );
                    }
                    else
                    {
                        LogError(
                            $" Failed to extract '{Path.GetFileName(chdFile)}': {reason}",
                            ex
                        );
                        LogError(
                            $" chdman could not extract '{Path.GetFileName(chdFile)}' either. The file may be corrupt or use an unsupported codec."
                        );
                    }
                }
                catch (OperationCanceledException)
                {
                    // Cancelled mid-fallback: still clean up partial direct-write output
                    // before propagating the cancellation.
                    if (extractCommand is "extractdvd" or "extracthd" or "extractld")
                        TryBestEffortDelete(outputFile);

                    throw;
                }
            }

            if (!success && extractCommand is "extractdvd" or "extracthd" or "extractld")
            {
                await TryDeleteFileAsync(
                    outputFile,
                    "partially extracted file",
                    CancellationToken.None
                );
            }
        }

        if (success && deleteOriginal) await TryDeleteFileAsync(chdFile, "original CHD file", token);

        return success;
    }

    /// <summary>
    ///     True when extracting into <paramref name="targetDir" /> would replace an existing file of
    ///     the same name: the descriptor itself for any format, or the BIN of a cue/gdi set.
    /// </summary>
    /// <param name="targetDir">Directory the extraction would write to.</param>
    /// <param name="fileName">Base name of the extraction.</param>
    /// <param name="outputExt">Extension of the descriptor being written.</param>
    /// <returns>True when a same-named extraction output already exists.</returns>
    private static bool ExtractionOutputExists(string targetDir, string fileName, string outputExt)
    {
        if (File.Exists(Path.Combine(targetDir, fileName + outputExt))) return true;

        return outputExt is FileExtensions.Cue or FileExtensions.Gdi or FileExtensions.Toc
            && File.Exists(Path.Join(targetDir, fileName + FileExtensions.Bin));
    }

    /// <summary>Writes a byte range of the CHD content to a single output file in chunks.</summary>
    /// <param name="chd">The opened CHD.</param>
    /// <param name="outputFile">Destination file path.</param>
    /// <param name="sliceStart">Starting byte offset within the decompressed image.</param>
    /// <param name="sliceLength">Number of bytes to write, or null for the remainder of the image.</param>
    /// <param name="progress">Receives byte-level extraction progress.</param>
    /// <param name="token">Cancellation token.</param>
    internal static void ExtractChdToSingleFile(
        ChdFile chd,
        string outputFile,
        long sliceStart,
        long? sliceLength,
        ChdSharpProgressLogger progress,
        CancellationToken token
    )
    {
        if (sliceStart < 0)
            throw new InvalidDataException("Extraction slice start must not be negative.");
        if (sliceLength is <= 0)
            throw new InvalidDataException("Extraction slice length must be greater than zero.");

        var totalBytes = chd.TotalBytes;
        var startOffset = (ulong)sliceStart;
        if (totalBytes > 0 && startOffset >= totalBytes)
        {
            throw new InvalidDataException(
                $"Extraction slice start {sliceStart.ToString("N0", CultureInfo.InvariantCulture)} is beyond the end of the image ({totalBytes.ToString("N0", CultureInfo.InvariantCulture)} bytes)."
            );
        }

        var available = totalBytes - startOffset;
        ulong length;
        if (sliceLength is { } requestedLength)
        {
            if ((ulong)requestedLength > available)
            {
                throw new InvalidDataException(
                    $"Extraction slice length {requestedLength.ToString("N0", CultureInfo.InvariantCulture)} is larger than the available image data from the start offset ({available.ToString("N0", CultureInfo.InvariantCulture)} bytes)."
                );
            }

            length = (ulong)requestedLength;
        }
        else
        {
            length = available;
        }

        if (length == 0)
        {
            throw new InvalidDataException(
                "The requested extraction slice is empty. Choose a smaller start offset or a positive length."
            );
        }

        using var fs = new FileStream(
            outputFile,
            FileMode.Create,
            FileAccess.Write,
            FileShare.None,
            4096
        );
        const int bufferSize = 4 * 1024 * 1024; // 4MB chunks
        var buffer = new byte[bufferSize];
        var remaining = length;
        var offset = startOffset;
        ulong written = 0;

        while (remaining > 0)
        {
            token.ThrowIfCancellationRequested();
            var toRead = (int)Math.Min((ulong)buffer.Length, remaining);
            chd.Read(offset, buffer, 0, toRead, token);
            fs.Write(buffer, 0, toRead);
            offset += (ulong)toRead;
            remaining -= (ulong)toRead;
            written += (ulong)toRead;
            progress.ReportBytes((long)written, (long)length);
        }
    }

    /// <summary>
    ///     Extracts a CHD's tracks into a temp directory and moves them into the destination, isolating
    ///     them when names would clash.
    /// </summary>
    /// <param name="chd">The opened CHD.</param>
    /// <param name="chdFile">Full path of the CHD file.</param>
    /// <param name="targetDir">Directory that receives the extracted tracks.</param>
    /// <param name="baseFileName">Base name for the extracted files.</param>
    /// <param name="layout">CD/GD-ROM extraction layout.</param>
    /// <param name="rawFrames">True to write raw 2448-byte frames instead of cooked sectors.</param>
    /// <param name="cueStyle">CUE sheet style for extracted CD/GD-ROM descriptors.</param>
    /// <param name="progress">Receives per-hunk extraction progress.</param>
    /// <param name="token">Cancellation token.</param>
    /// <returns>A task that completes when the tracks have been extracted.</returns>
    private async Task ExtractChdTracksToDirectoryAsync(
        ChdFile chd,
        string chdFile,
        string targetDir,
        string baseFileName,
        ChdExtractionLayout layout,
        bool rawFrames,
        ChdCueStyle cueStyle,
        ChdSharpProgressLogger progress,
        CancellationToken token
    )
    {
        var tempExtractDir = Path.Join(
            targetDir,
            "_extract_temp_" + Guid.NewGuid().ToString("N")
        );
        if (!PathUtils.TryCreateDirectory(tempExtractDir, out var tempExtractDirError))
        {
            throw new OutputDirectoryUnavailableException(targetDir, tempExtractDirError);
        }

        var allMoved = false;
        var destinationCreated = false;
        var destinationDir = targetDir;
        var movedDestinations = new List<string>();
        try
        {
            token.ThrowIfCancellationRequested();
            var extractedFiles = ChdExtractionService.ExtractCdToDirectory(
                chd,
                layout,
                rawFrames,
                tempExtractDir,
                baseFileName,
                progress,
                token,
                cueStyle
            );

            if (extractedFiles.Count == 0)
            {
                throw new InvalidOperationException(
                    $"No files extracted from '{Path.GetFileName(chdFile)}'."
                );
            }

            // A multi-track extraction writes a descriptor plus its track files, all named after the
            // CHD, so extracting into a folder that already holds that set would replace it. When any
            // of them would clash the whole set goes into a subfolder of its own name instead: the
            // descriptor's FILE entries are relative and the tracks travel with it, so the set stays
            // valid without rewriting anything.
            destinationDir = targetDir;
            if (extractedFiles.Any(f => File.Exists(Path.Combine(targetDir, Path.GetFileName(f)))))
            {
                destinationDir = PathUtils.ReserveFreeSubdirectory(targetDir, baseFileName);
                destinationCreated = true;
                if (!PathUtils.TryCreateDirectory(destinationDir, out var destinationDirError))
                {
                    throw new OutputDirectoryUnavailableException(
                        destinationDir,
                        destinationDirError
                    );
                }

                LogMessage(
                    $" Files named after this disc already exist here; extracting into \"{Path.GetFileName(destinationDir)}\" so they are kept."
                );
            }

            // Move files from temp to the destination. Retry transient lock failures
            // (antivirus/indexer) so a locked file doesn't abort the whole disc.
            foreach (var srcPath in extractedFiles)
            {
                token.ThrowIfCancellationRequested();
                var destPath = Path.Combine(destinationDir, Path.GetFileName(srcPath));
                if (File.Exists(destPath))
                {
                    var deleted = await RetryingFileOperations
                        .TryDeleteAsync(destPath, token)
                        .ConfigureAwait(false);
                    if (!deleted)
                    {
                        throw new IOException(
                            $"Could not delete existing destination '{destPath}'."
                        );
                    }
                }

                var moved = await RetryingFileOperations
                    .TryMoveAsync(srcPath, destPath, token)
                    .ConfigureAwait(false);
                if (!moved || !File.Exists(destPath))
                {
                    throw new IOException(
                        $"Failed to move extracted file '{srcPath}' to '{destPath}'."
                    );
                }

                movedDestinations.Add(destPath);
                LogMessage($" Extracted: {Path.GetFileName(destPath)}");
            }

            allMoved = true;
        }
        finally
        {
            if (!allMoved)
            {
                // Roll back files already moved into the destination so a failed multi-track
                // extraction does not leave a partial set that looks like a complete disc.
                foreach (var movedDestination in movedDestinations)
                {
                    try
                    {
                        if (File.Exists(movedDestination)) File.Delete(movedDestination);
                    }
                    catch (Exception ex)
                        when (ex is IOException
                            or UnauthorizedAccessException
                            or ArgumentException
                            or NotSupportedException
                            or SecurityException
                        )
                    {
                        /* best effort */
                    }
                }

                if (destinationCreated)
                {
                    try
                    {
                        if (Directory.Exists(destinationDir) && !Directory.EnumerateFileSystemEntries(destinationDir).Any())
                            Directory.Delete(destinationDir);
                    }
                    catch (Exception ex)
                        when (ex is IOException
                            or UnauthorizedAccessException
                            or ArgumentException
                            or NotSupportedException
                            or SecurityException
                        )
                    {
                        /* best effort */
                    }
                }
            }

            if (allMoved)
            {
                try
                {
                    Directory.Delete(tempExtractDir, true);
                }
                catch
                {
                    /* best effort */
                }
            }
            else
            {
                // Extraction failed: clean up leftover files best-effort. A single-shot delete
                // per file is intentional — the retrying delete (~45 s/file) would stall the
                // batch for files that are still locked; whatever cannot be removed now is
                // reported below.
                var cleanedCount = 0;
                try
                {
                    if (Directory.Exists(tempExtractDir))
                    {
                        foreach (
                            var leftover in Directory.GetFiles(
                                tempExtractDir,
                                "*.*",
                                SearchOption.AllDirectories
                            )
                        )
                        {
                            try
                            {
                                File.Delete(leftover);
                                cleanedCount++;
                            }
                            catch
                            {
                                // ignored; reported below if it truly remains
                            }
                        }

                        Directory.Delete(tempExtractDir, true);
                    }
                }
                catch
                {
                    // ignored
                }

                if (cleanedCount > 0)
                {
                    Log.Debug(
                        "Cleaned up {Count} leftover file(s) from failed extraction of {File}",
                        cleanedCount,
                        Path.GetFileName(chdFile)
                    );
                }

                try
                {
                    var remaining = Directory.Exists(tempExtractDir)
                        ? Directory.GetFiles(tempExtractDir, "*.*", SearchOption.AllDirectories)
                        : [];
                    if (remaining.Length > 0)
                    {
                        LogWarning(
                            $" Partial extraction: {remaining.Length} file(s) remain in temp directory: {tempExtractDir}"
                        );
                    }
                }
                catch
                {
                    // ignored
                }
            }
        }
    }

    /// <summary>
    ///     Returns the chdman extraction command for the selected output format, auto-detecting when
    ///     needed.
    /// </summary>
    /// <param name="chdFile">Full path of the CHD file.</param>
    /// <param name="parentPath">Optional parent CHD for a differential child image.</param>
    /// <param name="token">Cancellation token.</param>
    /// <returns>The chdman extraction command name.</returns>
    private async Task<string> GetSelectedExtractCommandAsync(
        string chdFile,
        string? parentPath,
        CancellationToken token
    )
    {
        if (ExtractAutoRadioButton.IsChecked == true)
            return await DetectChdExtractCommandAsync(chdFile, token, parentPath);
        if (ExtractDvdRadioButton.IsChecked == true)
            return "extractdvd";
        if (ExtractHdRadioButton.IsChecked == true)
            return "extracthd";
        if (ExtractAviRadioButton.IsChecked == true)
            return "extractld";

        // Both CD and GDI use the 'extractcd' command in chdman
        return "extractcd";
    }

    /// <summary>Returns whether the CHD is a GD-ROM image.</summary>
    /// <param name="chdFile">Full path of the CHD file.</param>
    /// <param name="parentPath">Optional parent CHD for a differential child image.</param>
    /// <param name="token">Cancellation token.</param>
    /// <returns>True when the CHD is a GD-ROM image.</returns>
    private static Task<bool> IsGdRomChdAsync(
        string chdFile,
        string? parentPath,
        CancellationToken token
    )
    {
        return Task.Run(
            () =>
            {
                try
                {
                    var err = ChdFile.Open(chdFile, parentPath, out var chd, token);
                    if (err != ChdError.Chderrnone || chd == null)
                        return false;

                    using (chd)
                    {
                        return chd.IsGdRom;
                    }
                }
                catch (OperationCanceledException)
                {
                    throw;
                }
                catch
                {
                    return false;
                }
            },
            token
        );
    }

    /// <summary>
    ///     Detects the chdman extraction command from the CHD's own flags (DVD, hard disk, CD/GD-ROM,
    ///     or A/V laserdisc when none of those metadata types are present).
    /// </summary>
    /// <param name="chdFile">Full path of the CHD file.</param>
    /// <param name="token">Cancellation token.</param>
    /// <param name="parentPath">Optional parent CHD for a differential child image.</param>
    /// <returns>The detected extraction command, defaulting to extractcd.</returns>
    internal static Task<string> DetectChdExtractCommandAsync(
        string chdFile,
        CancellationToken token,
        string? parentPath = null
    )
    {
        return Task.Run(
            () =>
            {
                try
                {
                    var err = ChdFile.Open(chdFile, parentPath, out var chd, token);
                    if (err != ChdError.Chderrnone || chd == null)
                        return "extractcd";

                    using (chd)
                    {
                        if (chd.IsDvd) return "extractdvd";
                        if (chd.IsHdd) return "extracthd";
                        if (chd.IsCd || chd.IsGdRom) return "extractcd";

                        // No CD/DVD/HDD metadata: an A/V (laserdisc) CHD.
                        return "extractld";
                    }
                }
                catch (OperationCanceledException)
                {
                    throw;
                }
                catch
                {
                    return "extractcd";
                }
            },
            token
        );
    }

    /// <summary>
    ///     When a cue/toc descriptor cannot be handed to chdman as-is (UTF-8 BOM, non-UTF-8 cue text,
    ///     non-ASCII names or paths, zero-padding name mismatches, MP3 audio tracks, or unresolved
    ///     references after correction), this creates an isolated ASCII work directory containing a
    ///     canonicalized cue plus every referenced file under safe ASCII names (MP3 tracks decoded to
    ///     WAV, which chdman requires), so chdman sees a self-contained cue set.
    ///     Returns (null, null) when the descriptor can be converted directly.
    /// </summary>
    private async Task<(string? WorkCuePath, string? WorkDir)> PrepareCueWorkDirAsync(
        string cuePath,
        CancellationToken token
    )
    {
        CueWorkDirectoryResult work;
        try
        {
            work = await CueWorkDirectory.PrepareAsync(
                cuePath,
                TempDirPrefix,
                Mp3Decoder,
                LogMessage,
                token
            );
        }
        catch (Exception ex) when (!IsCancellationException(ex))
        {
            // chdman cannot read MP3 tracks at all, so a failed work-dir preparation for an MP3
            // cue must not fall through to a direct chdman attempt ("Unhandled track type MP3").
            if (await CueHasMp3TracksAsync(cuePath, token))
            {
                LogError(
                    $" MP3 audio track could not be decoded to WAV for {Path.GetFileName(cuePath)}: {ex.Message}. The MP3 track(s) may be corrupt or in an unsupported format."
                );
            }
            else
            {
                LogMessage(
                    $" Cue normalization failed for {Path.GetFileName(cuePath)}: {ex.Message}"
                );
            }

            return (null, null);
        }

        if (work.UnresolvedNames.Count > 0)
        {
            LogWarning(
                $" {Path.GetFileName(cuePath)} — cue references could not be resolved: {string.Join(", ", work.UnresolvedNames)}"
            );
            return (null, null);
        }

        if (work.WorkCuePath is not null)
        {
            LogMessage(
                $" Prepared self-contained cue set for {Path.GetFileName(cuePath)} in a temporary directory."
            );
        }

        return (work.WorkCuePath, work.WorkDir);
    }


    /// <summary>
    ///     Converts a single input to CHD with chdman on Windows and the built-in CHDSharp encoder
    ///     elsewhere, staging the output and falling back between encoders.
    /// </summary>
    /// <param name="chdmanPath">Path of the chdman executable.</param>
    /// <param name="inputFile">Full path of the input file.</param>
    /// <param name="outputFile">Destination CHD path.</param>
    /// <param name="cores">Worker threads to give the encoder.</param>
    /// <param name="forceCd">Whether to force the createcd verb.</param>
    /// <param name="forceDvd">Whether to force the createdvd verb.</param>
    /// <param name="timeoutMinutes">Per-file timeout in minutes, or null for none.</param>
    /// <param name="token">Cancellation token.</param>
    /// <param name="recursionDepth">Retry depth used when switching from createcd to createdvd.</param>
    /// <param name="retryInSafeTempDirectory">
    ///     Whether this attempt was forced into an ASCII-safe temporary directory after chdman
    ///     failed to create its output file next to the destination.
    /// </param>
    /// <param name="sourceInputFile">
    ///     The user-selected source path when <paramref name="inputFile" /> is an internal prepared
    ///     copy, generated cue or extracted member; used for diagnostics and diagnostic samples.
    /// </param>
    /// <returns>True when the file was converted successfully.</returns>
    private async Task<bool> ConvertToChdAsync(
        string chdmanPath,
        string inputFile,
        string outputFile,
        int cores,
        bool forceCd,
        bool forceDvd,
        int? timeoutMinutes,
        CancellationToken token,
        int recursionDepth = 0,
        bool retryInSafeTempDirectory = false,
        string? sourceInputFile = null
    )
    {
        if (
            _createDeltaChd
            && !string.IsNullOrWhiteSpace(_conversionParentPath)
            && PathsEqual(outputFile, _conversionParentPath)
        )
        {
            LogError(
                $" Refusing to convert '{Path.GetFileName(inputFile)}': output '{outputFile}' would overwrite the selected parent CHD. Choose a different output folder."
            );
            return false;
        }

        // An .img or .bin sitting next to a .cue of the same name is the data half of a cue/bin
        // pair. The cue is the only file that carries the track layout, so hand chdman the cue:
        // passing the raw image instead selects createhd or a bare createcd and fails ("Data size
        // ... is not divisible by sector size 512" / "couldn't find bin file"). This also routes
        // the input through the cue work-directory preparation below.
        var companionCue = Path.ChangeExtension(inputFile, FileExtensions.Cue);
        if (
            (
                inputFile.EndsWith(FileExtensions.Img, StringComparison.OrdinalIgnoreCase)
                || inputFile.EndsWith(FileExtensions.Bin, StringComparison.OrdinalIgnoreCase)
            )
            && File.Exists(companionCue)
        )
        {
            LogMessage(
                $" {Path.GetFileName(inputFile)} is described by {Path.GetFileName(companionCue)}; converting the cue instead."
            );
            inputFile = companionCue;
        }

        var originalInputFile = inputFile;
        var emptyInputProblem = IsoSectorValidator.GetEmptyImageProblem(inputFile);
        if (emptyInputProblem is not null)
        {
            LogError($" {Path.GetFileName(originalInputFile)} {emptyInputProblem}");
            return false;
        }

        var isCueDescriptor =
            inputFile.EndsWith(FileExtensions.Cue, StringComparison.OrdinalIgnoreCase)
            || inputFile.EndsWith(FileExtensions.Toc, StringComparison.OrdinalIgnoreCase);

        if (
            Path.GetExtension(inputFile).Equals(FileExtensions.Cue, StringComparison.OrdinalIgnoreCase)
        )
        {
            string? cueStructureProblem;
            try
            {
                cueStructureProblem = await GameFileParser.GetCueStructureProblemAsync(
                    inputFile,
                    token
                );
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                cueStructureProblem = null;
            }

            if (cueStructureProblem is not null)
            {
                LogError(
                    $" {Path.GetFileName(originalInputFile)} cannot be converted: {cueStructureProblem}."
                );
                return false;
            }
        }

        if (inputFile.EndsWith(FileExtensions.Gdi, StringComparison.OrdinalIgnoreCase))
        {
            // Both encoders reject a GDI whose first line undercounts the tracks it lists with an
            // opaque "Track N is out of expected range" error. Name the descriptor problem first.
            string? gdiProblem;
            try
            {
                gdiProblem = await GameFileParser.GetGdiTrackCountProblemAsync(inputFile, token);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                gdiProblem = null;
            }

            if (gdiProblem is not null)
            {
                LogError(
                    $" {Path.GetFileName(inputFile)} cannot be converted: {gdiProblem}."
                );
                return false;
            }
        }

        var isImg = inputFile.EndsWith(FileExtensions.Img, StringComparison.OrdinalIgnoreCase);
        var isRaw = inputFile.EndsWith(FileExtensions.Raw, StringComparison.OrdinalIgnoreCase);
        var isIso = inputFile.EndsWith(FileExtensions.Iso, StringComparison.OrdinalIgnoreCase);
        var isAvi = inputFile.EndsWith(FileExtensions.Avi, StringComparison.OrdinalIgnoreCase);
        // PSP ISOs are 2048-byte-sector images and PPSSPP expects a createdvd CHD with a
        // 2048-byte hunk. Laserdisc input has its own verb/hunk layout, so the option does
        // not apply to it.
        var pspHunk = _pspHunkSize && !isAvi;
        var customHunk = _customHunkBytes;
        var customUnit = _customUnitBytes;

        string command;
        if (isAvi)
            command = "createld";
        else if (pspHunk)
            command = "createdvd";
        else if (forceCd)
            command = "createcd";
        else if (!forceDvd && !isIso && !isImg && !isRaw)
            command = "createcd";
        else if (forceDvd || isIso)
            command = "createdvd";
        else if (isImg)
            command = "createhd";
        else
            command = "createraw";

        if (isAvi && _createDeltaChd)
        {
            LogError(
                $" Failed to convert '{Path.GetFileName(inputFile)}': delta CHDs are not supported for laserdisc AVI input."
            );
            return false;
        }

        var chdSharpHunkOverride = pspHunk ? 2048u : customHunk;
        try
        {
            ChdSharpEncoderService.ValidateGeometry(
                command,
                isRaw,
                chdSharpHunkOverride,
                customUnit
            );
        }
        catch (ArgumentException ex)
        {
            LogError($" {Path.GetFileName(inputFile)} cannot be converted: {ex.Message}");
            return false;
        }

        var forceChdSharp =
            customUnit.HasValue
            && !string.Equals(command, "createraw", StringComparison.Ordinal);

        var effectivePreset = _conversionCompressionPreset;
        if (!ChdCompressionPresets.IsSupported(effectivePreset, command))
        {
            LogWarning(
                " Uncompressed output is not supported for laserdisc images; using the compatible codec set instead."
            );
            effectivePreset = ChdCompressionPreset.Compatible;
        }

        DiscPlatform? detectedPlatform = null;
        if (
            effectivePreset == ChdCompressionPreset.Auto
            && command is "createcd" or "createdvd"
        )
        {
            detectedPlatform = await ChdCompressionPresets.DetectPlatformAsync(inputFile, token);
            if (detectedPlatform is { } platform)
                LogMessage($"  Detected platform: {platform}");
        }

        var codecTags = ChdCompressionPresets.GetCodecTags(
            effectivePreset,
            command,
            detectedPlatform
        );
        var codecArgument = ChdCompressionPresets.GetChdmanCodecArgument(
            effectivePreset,
            command,
            detectedPlatform
        );

        var args = $"{command} -i \"{inputFile}\" -o \"{outputFile}\" -f -np {cores}";
        if (string.Equals(command, "createraw", StringComparison.Ordinal))
        {
            // Only createraw takes a unit size; createcd derives 2352 from the cue's track types
            // and createdvd/createhd reject "-us" ("Option '-us' not valid for this command").
            args += customUnit is { } rawUnit
                ? string.Create(CultureInfo.InvariantCulture, $" -us {rawUnit}")
                : " -us 2352";
        }

        args += BuildChdmanCreateSliceArguments(
            command,
            _conversionSliceStart,
            _conversionSliceLength
        );

        if (pspHunk)
            args += " -hs 2048";
        else if (customHunk is { } customHunkValue)
            args += string.Create(CultureInfo.InvariantCulture, $" -hs {customHunkValue}");

        if (codecArgument is not null)
            args += $" -c {codecArgument}";

        if (_createDeltaChd && !string.IsNullOrWhiteSpace(_conversionParentPath))
            args += $" -op \"{_conversionParentPath}\"";

        string? asciiTempDir = null;
        string? asciiInputFile = null;
        string? asciiOutputFile = null;
        var originalOutputFile = outputFile;
        var diagnosticInputFile = sourceInputFile ?? inputFile;
        var (chdSharpHunkBytes, chdSharpUnitBytes) = ChdSharpEncoderService.ResolveGeometry(
            command,
            isRaw,
            chdSharpHunkOverride,
            customUnit
        );
        string? chdmanFailureContext = null;

        void LogLaserDiscEncoding(LaserDiscEncodingInfo info)
        {
            LogMessage(" " + ChdSharpEncoderService.DescribeLaserDiscEncoding(info));
        }

        string BuildChdmanDiagnostics(int? exitCode, string? errorOutput)
        {
            return EncoderDiagnostics.BuildChdmanContext(
                _chdmanResolvedName,
                command,
                diagnosticInputFile,
                string.Equals(inputFile, diagnosticInputFile, StringComparison.OrdinalIgnoreCase)
                    ? null
                    : inputFile,
                cores,
                codecArgument,
                forceCd,
                forceDvd,
                pspHunk,
                _createDeltaChd,
                exitCode,
                errorOutput,
                !string.IsNullOrEmpty(outputFile) && File.Exists(outputFile)
                    ? EncoderDiagnostics.DescribeChdFile(outputFile)
                    : null
            );
        }

        string BuildChdSharpDiagnostics(
            string? firstFailure = null,
            string? retryFailure = null,
            string? uncompressedFailure = null,
            string? firstChd = null,
            string? retryChd = null,
            string? uncompressedChd = null
        )
        {
            return EncoderDiagnostics.BuildChdSharpContext(
                command,
                diagnosticInputFile,
                string.Equals(inputFile, diagnosticInputFile, StringComparison.OrdinalIgnoreCase)
                    ? null
                    : inputFile,
                cores,
                ChdSharpEncoderService.DescribeCodecs(command, false, codecTags),
                ChdSharpEncoderService.DescribeCodecs(command, true, codecTags),
                ChdSharpEncoderService.DescribeUncompressedCodecs(command),
                chdSharpHunkBytes,
                chdSharpUnitBytes,
                _createDeltaChd,
                chdmanFailureContext,
                firstFailure,
                retryFailure,
                uncompressedFailure,
                firstChd,
                retryChd,
                uncompressedChd
            );
        }

        // Skip a duplicate before any encoding work: an earlier input in this batch already
        // produced this CHD (typically an archive and the loose files it contains were both
        // queued; archive contents cannot be compared at the collision preflight). The first
        // product is kept. The recursive DVD retry runs with recursionDepth > 0 and must not
        // re-check the path it already reserved.
        if (recursionDepth == 0 && IsBatchOutputPathReserved(originalOutputFile))
        {
            LogMessage(
                $" {Path.GetFileName(originalOutputFile)} was already produced earlier in this batch; keeping the first one."
            );
            return false;
        }

        // Warn early about likely-corrupt disc images, but still let chdman try: some
        // legitimate images use non-standard sector layouts (e.g. 2448-byte sectors with
        // subchannel data) that chdman can convert. The post-failure check remains the hard gate.
        if (command is "createdvd" or "createcd")
        {
            var sectorWarning = IsoSectorValidator.GetSectorSizeWarning(originalInputFile);
            if (sectorWarning is not null)
            {
                LogWarning(
                    $" {Path.GetFileName(originalInputFile)}: {sectorWarning} Proceeding with conversion anyway."
                );
            }
        }

        // For cue/toc descriptors, hand chdman a canonicalized, self-contained cue set instead of the raw file:
        // this fixes UTF-8 BOMs, non-UTF-8 cue text (Korean/Cyrillic), zero-padding name mismatches, and
        // non-ASCII names/paths, which previously produced "couldn't find bin file" errors from chdman.
        // MP3 audio tracks are decoded to WAV in the work directory because chdman cannot read MP3.
        if (isCueDescriptor)
        {
            var work = await PrepareCueWorkDirAsync(inputFile, token);
            if (work.WorkDir is not null && work.WorkCuePath is not null)
            {
                asciiTempDir = work.WorkDir;
                asciiInputFile = work.WorkCuePath;
                inputFile = asciiInputFile;
                args = args.Replace($"\"{originalInputFile}\"", $"\"{inputFile}\"");
            }
            else if (await CueHasMp3TracksAsync(originalInputFile, token))
            {
                // The cue references MP3 tracks whose decode to WAV failed (the error was already
                // logged). chdman would only add a misleading "Unhandled track type MP3" error,
                // so stop here instead of attempting a direct conversion.
                return false;
            }
        }

        // chdman does not fail on a cue that declares no TRACK entries: it reads zero tracks and
        // then loops on an empty disc, printing "nan% complete" until the user cancels or the
        // timeout fires. Reject that descriptor up front. An unreadable cue is left to the encoder
        // so its own error message reaches the log.
        if (isCueDescriptor && await CueDeclaresNoTracksAsync(inputFile, token))
        {
            LogWarning(
                $" {Path.GetFileName(originalInputFile)} — the cue declares no TRACK entries, so there is nothing to convert. Skipping."
            );
            await TryCleanupAsciiTempAsync();
            return false;
        }

        // chdman converts its UTF-16 command line down to the ANSI code page, so ANY non-ASCII
        // character along the path (an accented user name, a non-Latin folder name) can be
        // mangled before it reaches chdman's file APIs; paths at or beyond MAX_PATH fail the
        // same way. Check the whole path - checking only the file name misses unsafe directories,
        // e.g. "D:\Emulátory\PS2\Iso\God of War.iso" or "C:\Users\Kauê Chacon\Temp\game.cue".
        // Computed here, after cue work-dir preparation above, so an input that was already staged
        // into a safe work directory is not flagged again.
        var pathNeedsAscii = !PathUtils.IsChdmanSafePath(inputFile);
        if (
            inputFile.EndsWith(FileExtensions.Gdi, StringComparison.OrdinalIgnoreCase)
            && pathNeedsAscii
        )
        {
            // Staging only the .gdi would leave its referenced track files behind at the
            // original Unicode path. Keep the descriptor in place so the built-in encoder can
            // still open the original set after chdman declines the unsafe path.
            pathNeedsAscii = false;
        }

        // The staging name chdman actually opens is longer than the destination name (a GUID
        // plus .chdtmp), so a destination just under MAX_PATH can still push the staging path
        // past the limit. Check the path that will really be handed to chdman.
        var pathNeedsAsciiOut =
            !PathUtils.IsChdmanSafePath(outputFile)
            || !PathUtils.IsChdmanSafePath(GetStagingOutputPath(outputFile));

        if (
            asciiTempDir == null
            && (retryInSafeTempDirectory || pathNeedsAscii || pathNeedsAsciiOut)
        )
        {
            // The staging location must itself be safe to hand to chdman: the system temp folder
            // lives under the user profile and can contain non-ASCII characters or be overlong,
            // which would reproduce the very failure this fallback exists to avoid.
            asciiTempDir = PathUtils.CreateAsciiSafeTempDirectory(TempDirPrefix);
            if (!PathUtils.TryCreateDirectory(asciiTempDir, out var asciiTempDirError))
            {
                throw new IOException(
                    $"the temporary folder is not available ({asciiTempDirError})"
                );
            }

            // Only the input needs staging when its own path is unsafe; an input chdman can read
            // in place (e.g. an ASCII cue whose destination path is overlong) keeps resolving its
            // FILE entries against its original directory.
            if (pathNeedsAscii)
            {
                asciiInputFile = Path.Combine(
                    asciiTempDir,
                    Guid.NewGuid().ToString("N") + Path.GetExtension(inputFile)
                );
                await CopyFileWithRetryAsync(inputFile, asciiInputFile, token);
                inputFile = asciiInputFile;
            }

            asciiOutputFile = Path.Combine(
                asciiTempDir,
                Guid.NewGuid().ToString("N") + FileExtensions.Chd
            );
            outputFile = asciiOutputFile;
            args = args.Replace($"\"{originalInputFile}\"", $"\"{inputFile}\"")
                .Replace($"\"{originalOutputFile}\"", $"\"{outputFile}\"");
        }
        else if (asciiTempDir != null && (retryInSafeTempDirectory || pathNeedsAsciiOut))
        {
            // Work directory already prepared for the input; only the output needs staging
            // (a non-ASCII/overlong destination, or a chdman output-creation failure).
            asciiOutputFile = Path.Combine(
                asciiTempDir,
                Guid.NewGuid().ToString("N") + FileExtensions.Chd
            );
            outputFile = asciiOutputFile;
            args = args.Replace($"\"{originalOutputFile}\"", $"\"{outputFile}\"");
        }

        // Otherwise write to a staging file beside the destination and only move it into place once
        // chdman has succeeded. chdman is invoked with -f, so aiming it straight at the destination
        // would truncate an existing CHD before failing - that is how a finished conversion could be
        // destroyed by a later, unrelated input that happened to resolve to the same output name.
        // Staging beside the destination keeps the move on one volume, so it stays a rename.
        if (asciiOutputFile == null)
        {
            var stagingDir = Path.GetDirectoryName(originalOutputFile);
            if (!string.IsNullOrEmpty(stagingDir))
            {
                if (!PathUtils.TryCreateDirectory(stagingDir, out var stagingDirError))
                {
                    throw new IOException(
                        $"the output folder is not available ({stagingDirError})"
                    );
                }

                asciiOutputFile = Path.Combine(
                    stagingDir,
                    Path.GetFileNameWithoutExtension(originalOutputFile)
                    + "."
                    + Guid.NewGuid().ToString("N")[..8]
                    + StagingExtension
                );
                outputFile = asciiOutputFile;
                args = args.Replace($"\"{originalOutputFile}\"", $"\"{outputFile}\"");
            }
        }

        if (!await HasRoomForOutputAsync(inputFile, originalInputFile, originalOutputFile, token))
        {
            await TryCleanupAsciiTempAsync();
            return false;
        }

        // chdSharpFailure carries the concrete reason the last CHDSharp attempt failed. Callers use
        // it to avoid logging a generic "did not produce a usable output" message that hides the
        // real cause (and files a bug report for a user-data problem that the specific message
        // already classified).
        string? chdSharpFailure = null;

        // --- Primary encoder: chdman on Windows; the built-in CHDSharp encoder elsewhere ---
        var chdmanAvailable = OperatingSystem.IsWindows() && File.Exists(chdmanPath);
        var useChdman =
            chdmanAvailable && !_chdmanUnusableThisBatch && !forceChdSharp;
        if (forceChdSharp && chdmanAvailable && !_chdmanUnusableThisBatch)
        {
            LogMessage(
                $" CHDSHARP: custom unit size requires the built-in encoder for '{Path.GetFileName(originalInputFile)}'."
            );
        }

        if (!useChdman)
        {
            try
            {
                if (await TryChdSharpInProcessAsync())
                {
                    await TryCleanupAsciiTempAsync();
                    return true;
                }
            }
            catch (OperationCanceledException)
            {
                await TryCleanupAsciiTempAsync();
                throw;
            }

            if (token.IsCancellationRequested)
            {
                await TryCleanupAsciiTempAsync();
                return false;
            }

            // The encoder logs the concrete reason (a truncated image, a cue both encoders reject,
            // an I/O error). Only when it failed without one does the generic summary add
            // information; otherwise it would hide the real cause and file a second, misleading
            // bug report for a condition the specific message already classified.
            if (chdSharpFailure is null)
            {
                LogError(
                    EncoderDiagnostics.Append(
                        $" Failed to convert '{Path.GetFileName(originalInputFile)}': the built-in CHDSharp encoder did not produce a usable output.",
                        BuildChdSharpDiagnostics()
                    )
                );
            }

            await TryCleanupAsciiTempAsync();
            return false;
        }

        LogMessage($"CHDMAN: {command} {Path.GetFileName(originalInputFile)}");

        using var process = new Process();

        process.StartInfo = new ProcessStartInfo
        {
            FileName = chdmanPath,
            Arguments = args,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
            ErrorDialog = false
        };

        var errorBuffer = new StringBuilder();
        process.OutputDataReceived += (_, a) =>
        {
            if (!string.IsNullOrEmpty(a.Data)) LogChdmanLine(a.Data);
        };

        process.ErrorDataReceived += (_, a) =>
        {
            if (string.IsNullOrEmpty(a.Data))
                return;

            errorBuffer.AppendLine(a.Data);
            LogChdmanLine(a.Data);
        };

        using var ctsSpeed = CancellationTokenSource.CreateLinkedTokenSource(token);

        try
        {
            process.Start();
            process.BeginOutputReadLine();
            process.BeginErrorReadLine();
        }
        catch (Exception ex) when (!IsCancellationException(ex))
        {
            await TryCleanupAsciiTempAsync();
            LogError(
                EncoderDiagnostics.Append(
                    $" Failed to start chdman: {ex.Message}",
                    BuildChdmanDiagnostics(null, $"failed to start: {ex.Message}")
                )
            );
            return false;
        }

        var speedToken = ctsSpeed.Token;

        // chdman runs out of process, so its disk writes do not show up in this app's own
        // counters; sample the child process instead, or the speed card would sit at 0 MB/s
        // for every chdman conversion.
        var chdmanSpeedCounter = IoThroughputCounter.CreateForProcess(process, writes: true);

        var speedMonitoringTask = Task.Run(
            async () =>
            {
                try
                {
                    while (!speedToken.IsCancellationRequested)
                    {
                        UpdateWriteSpeedFromPerformanceCounter(chdmanSpeedCounter);
                        await Task.Delay(AppConfig.WriteSpeedUpdateIntervalMs, speedToken);
                    }
                }
                catch (OperationCanceledException)
                {
                    // Expected when the conversion stops or the process exits.
                }
                finally
                {
                    chdmanSpeedCounter?.Dispose();
                }
            },
            CancellationToken.None
        );

        var cleanupAfterProcessKill = false;
        try
        {
            token.ThrowIfCancellationRequested();

            if (timeoutMinutes is > 0)
            {
                using var timeoutCts = new CancellationTokenSource();
                timeoutCts.CancelAfter(TimeSpan.FromMinutes(timeoutMinutes.Value));
                using var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(
                    token,
                    timeoutCts.Token
                );

                await process.WaitForExitAsync(linkedCts.Token);
            }
            else
            {
                await process.WaitForExitAsync(token);
            }
        }
        catch (Exception ex) when (ex is OperationCanceledException)
        {
            if (token.IsCancellationRequested)
            {
                cleanupAfterProcessKill = true;
                throw;
            }

            if (timeoutMinutes != null)
            {
                LogMessage(
                    EncoderDiagnostics.Append(
                        $"TIMEOUT: Conversion of '{Path.GetFileName(inputFile)}' exceeded {timeoutMinutes.Value} minute(s). Marking as failed.",
                        BuildChdmanDiagnostics(
                            null,
                            errorBuffer.ToString().TrimEnd()
                        )
                    )
                );
            }

            cleanupAfterProcessKill = true;
            return false;
        }
        finally
        {
            if (!process.HasExited)
            {
                process.Kill(true);
                await Task.Run(() => process.WaitForExit(5000), CancellationToken.None);
            }

            ctsSpeed.Cancel();
            // Wait for the sampler to stop reading before the counter is disposed.
            await speedMonitoringTask;
            process.CancelOutputRead();
            process.CancelErrorRead();

            // On cancellation/timeout the process was just killed; wait for it to release its
            // file handles before deleting the temp directory, otherwise the cleanup silently fails.
            if (cleanupAfterProcessKill)
            {
                await Task.Delay(300, CancellationToken.None);
                await TryCleanupAsciiTempAsync();
            }
        }

        try
        {
            var exitCode = process.ExitCode;
            var chdmanCrashed = false;
            var success = exitCode == 0 && !token.IsCancellationRequested;

            if (!success && !token.IsCancellationRequested && exitCode != 0)
            {
                var errorText = errorBuffer.ToString().TrimEnd();
                chdmanFailureContext = BuildChdmanDiagnostics(exitCode, errorText);
                var chdmanContext = chdmanFailureContext;

                // A negative exit code means Windows terminated chdman abnormally (illegal
                // instruction on a CPU without the build's SIMD extensions, a missing DLL entry
                // point, antivirus damage). A C++ runtime abort can also exit with a positive
                // code, so the error text is checked too. The startup probe cannot catch every
                // case - it only runs `chdman help` - so the first conversion that crashes
                // switches the rest of the batch to the built-in encoder instead of crashing
                // once per file.
                chdmanCrashed = exitCode < 0 || IsChdmanRuntimeCrashText(errorText);
                if (chdmanCrashed && !_chdmanUnusableThisBatch)
                {
                    _chdmanUnusableThisBatch = true;
                    LogWarning(
                        EncoderDiagnostics.Append(
                            $" chdman.exe crashed while converting '{Path.GetFileName(originalInputFile)}' (exit code {exitCode}{DescribeChdmanCrash(exitCode)}). It may be incompatible with this computer's CPU or Windows version, or its C++ runtime; the built-in CHDSharp encoder will be used for the rest of this batch.",
                            chdmanContext
                        )
                    );
                }

                if (
                    errorText.Contains(
                        "Unrecognized track type",
                        StringComparison.OrdinalIgnoreCase
                    )
                    && string.Equals(command, "createcd", StringComparison.Ordinal)
                    && !forceCd
                )
                {
                    if (recursionDepth >= 1)
                    {
                        LogError(
                            EncoderDiagnostics.Append(
                                $" Retry limit reached for {Path.GetFileName(originalInputFile)}; giving up.",
                                chdmanContext
                            )
                        );
                    }
                    else
                    {
                        LogMessage(
                            EncoderDiagnostics.Append(
                                $" Retrying with createdvd (unrecognized track type) for {Path.GetFileName(originalInputFile)}...",
                                chdmanContext
                            )
                        );
                        return await ConvertToChdAsync(
                            chdmanPath,
                            originalInputFile,
                            originalOutputFile,
                            cores,
                            false,
                            true,
                            timeoutMinutes,
                            token,
                            recursionDepth + 1,
                            retryInSafeTempDirectory,
                            diagnosticInputFile
                        );
                    }
                }

                // chdman could not open its output file even though the app could create the
                // destination folder. Its own file APIs can disagree with the app's view of the
                // path (a reparse point, a cloud-synced folder, a name that only grew past
                // MAX_PATH after the staging suffix, ...). Retry once with the output written in
                // an ASCII-safe temporary directory; on success the staged CHD is moved to the
                // real destination by the normal path.
                if (
                    !retryInSafeTempDirectory
                    && !token.IsCancellationRequested
                    && IsChdmanOutputCreationError(errorText)
                )
                {
                    LogMessage(
                        EncoderDiagnostics.Append(
                            $" chdman could not create the output file in '{Path.GetDirectoryName(originalOutputFile)}'; retrying with a temporary output folder...",
                            chdmanContext
                        )
                    );
                    return await ConvertToChdAsync(
                        chdmanPath,
                        originalInputFile,
                        originalOutputFile,
                        cores,
                        forceCd,
                        forceDvd,
                        timeoutMinutes,
                        token,
                        recursionDepth,
                        retryInSafeTempDirectory: true,
                        diagnosticInputFile
                    );
                }

                if (File.Exists(outputFile))
                {
                    try
                    {
                        // A nonzero exit with a non-empty file is not proof of success: a disk that
                        // fills mid-compression leaves a truncated CHD behind. The output is only
                        // accepted when it actually validates, otherwise it is deleted with the
                        // rest of the failed staging output and the source is kept.
                        var check = await Task.Run(
                            () =>
                            {
                                using var outputStream = File.OpenRead(outputFile);
                                return Chd.CheckFile(
                                    outputStream,
                                    Path.GetFileName(outputFile),
                                    true,
                                    cancellationToken: token
                                );
                            },
                            token
                        );
                        if (check.IsSuccess)
                        {
                            LogMessage(
                                EncoderDiagnostics.Append(
                                    $" chdman exited with code {exitCode} but produced a valid CHD ({new FileInfo(outputFile).Length} bytes). Treating as success.",
                                    chdmanContext
                                )
                            );
                            success = true;
                        }
                        else
                        {
                            LogError(
                                EncoderDiagnostics.Append(
                                    $" chdman exited with code {exitCode} and its output is not a valid CHD ({check.Error.GetMessage()}); discarding it.",
                                    chdmanContext
                                )
                            );
                        }
                    }
                    catch (Exception ex) when (!IsCancellationException(ex))
                    {
                        LogError(
                            EncoderDiagnostics.Append(
                                $" chdman exited with code {exitCode} and its output could not be validated: {ex.Message}; discarding it.",
                                chdmanContext
                            )
                        );
                    }
                }
            }

            if (success && (!File.Exists(outputFile) || new FileInfo(outputFile).Length == 0))
            {
                success = false;
                chdmanFailureContext = BuildChdmanDiagnostics(
                    exitCode,
                    errorBuffer.ToString().TrimEnd()
                );
                LogWarning(
                    EncoderDiagnostics.Append(
                        $" chdman exited with code 0 but produced no output file for '{Path.GetFileName(originalInputFile)}'; falling back to the built-in CHDSharp encoder.",
                        chdmanFailureContext
                    )
                );
            }

            if (success)
            {
                // Two inputs in one batch can still resolve to the same CHD (an archive's contents
                // are not known when the collision preflight runs). Keep the first product and
                // report the duplicate instead of silently replacing it.
                if (!TryReserveBatchOutputPath(originalOutputFile))
                {
                    LogMessage(
                        $" {Path.GetFileName(originalOutputFile)} was already produced earlier in this batch; keeping the first one."
                    );
                    TryBestEffortDelete(outputFile);
                    return false;
                }

                if (asciiOutputFile != null)
                {
                    try
                    {
                        var targetDir = Path.GetDirectoryName(originalOutputFile);
                        if (
                            !string.IsNullOrEmpty(targetDir)
                            && !PathUtils.TryCreateDirectory(targetDir, out var targetDirError)
                        )
                        {
                            throw new IOException(
                                $"the output folder is not available ({targetDirError})"
                            );
                        }
                        var moved = await RetryingFileOperations
                            .TryMoveAsync(
                                outputFile,
                                originalOutputFile,
                                token,
                                overwrite: true
                            )
                            .ConfigureAwait(false);
                        if (!moved || !File.Exists(originalOutputFile))
                        {
                            throw new IOException(
                                $"Could not move temp output '{outputFile}' to '{originalOutputFile}'."
                            );
                        }
                    }
                    catch (Exception ex)
                    {
                        LogError($" Failed to move temp output to destination: {ex.Message}");
                        ReleaseBatchOutputPath(originalOutputFile);
                        return false;
                    }
                }

                return true;
            }

            if (token.IsCancellationRequested) return false;

            // --- Fallback encoder: built-in CHDSharp ---
            // Informational only: chdman failing on a user file is routine and the fallback
            // usually succeeds. The diagnostic context is carried into any CHDSharp report so
            // the library maintainer can see why chdman was bypassed. When both encoders fail,
            // the classified LogError below reports.
            chdmanFailureContext ??= BuildChdmanDiagnostics(
                exitCode,
                errorBuffer.ToString().TrimEnd()
            );
            LogMessage(
                EncoderDiagnostics.Append(
                    $"chdman failed for '{Path.GetFileName(originalInputFile)}'. Falling back to the built-in CHDSharp encoder...",
                    chdmanFailureContext
                )
            );
            if (await TryChdSharpInProcessAsync())
                return true;

            if (token.IsCancellationRequested)
                return false;

            // --- Both encoders failed: report the chdman diagnostics ---
            var errorTextFinal = errorBuffer.ToString().TrimEnd();
            var chdmanFailureFinal = chdmanFailureContext;

            void LogFinalChdmanFailure(string message)
            {
                LogError(EncoderDiagnostics.Append(message, chdmanFailureFinal));
            }

            try
            {
                var effectiveInput = asciiInputFile ?? originalInputFile;
                var inputExt = Path.GetExtension(effectiveInput).ToLowerInvariant();

                // Skip sector-size check for text-based descriptor files (.cue/.gdi/.toc).
                // These are plain text files that reference separate data files (.bin/.iso/.raw);
                // their file size is irrelevant to sector alignment. chdman handles them
                // correctly when the referenced data files are present. An .avi is a laserdisc
                // container whose size has nothing to do with CD/DVD sectors either.
                if (inputExt is not (".cue" or ".gdi" or ".toc" or ".avi"))
                {
                    var fileSize = new FileInfo(effectiveInput).Length;
                    if (fileSize > 0)
                    {
                        // Standard CD/DVD sector sizes, including the subchannel-bearing
                        // 2368/2448-byte layouts used by Alcohol and CloneCD rips.
                        var isSectorAligned = IsoSectorValidator.StandardSectorSizes.Any(
                            sectorSize => fileSize % sectorSize == 0
                        );

                        if (!isSectorAligned)
                        {
                            var sectorWarning =
                                IsoSectorValidator.GetSectorSizeWarning(effectiveInput)
                                ?? $"file size ({fileSize:N0} bytes) is not divisible by any standard sector size (2048/2324/2336/2352/2368/2448). The file may be corrupt or truncated.";
                            LogFinalChdmanFailure(
                                $" Failed to convert '{Path.GetFileName(originalInputFile)}': {sectorWarning}"
                            );
                            return false;
                        }
                    }
                }
            }
            catch (Exception ex)
                when (ex
                      is IOException
                          or UnauthorizedAccessException
                          or ArgumentException
                          or NotSupportedException
                )
            {
                // ignored
            }

            if (IsDiskSpaceError(errorTextFinal))
            {
                LogFinalChdmanFailure(
                    $" Conversion of '{Path.GetFileName(originalInputFile)}' failed due to insufficient disk space."
                );
                LogMessage("       Free up disk space on the output drive and try again.");
            }
            else if (IsIoError(errorTextFinal))
            {
                LogFinalChdmanFailure(
                    $" Conversion of '{Path.GetFileName(originalInputFile)}' failed due to an I/O error. The source file may be on a failing disk, a disconnected network drive, or the file may be corrupt."
                );
                LogMessage(
                    "       Try copying the source file to a local drive and converting again."
                );
            }
            else if (IsPermissionError(errorTextFinal))
            {
                LogFinalChdmanFailure(
                    $" Conversion of '{Path.GetFileName(originalInputFile)}' failed due to a permission error. The output folder may be write-protected or require administrator rights."
                );
                LogMessage(
                    "       Choose a different output folder (e.g. Documents or a data drive) or run as administrator."
                );
            }
            else if (IsChdmanOutputCreationError(errorTextFinal))
            {
                var outputFolder = Path.GetDirectoryName(originalOutputFile) ?? originalOutputFile;
                LogFinalChdmanFailure(
                    $" Failed to convert '{Path.GetFileName(originalInputFile)}': chdman could not create the output file in '{outputFolder}'. The folder may have been moved, renamed or removed, or its drive may be disconnected."
                );
                LogMessage(
                    "       Check that the output folder exists and is writable, then try again."
                );
            }
            else if (IsMissingDeviceError(errorTextFinal))
            {
                LogFinalChdmanFailure(
                    $" Conversion of '{Path.GetFileName(originalInputFile)}' failed because a drive or device is no longer available. The source or output drive was disconnected or removed while converting (USB drive, network share, or virtual drive)."
                );
                LogMessage(
                    "       Reconnect the drive, or copy the source file to a local drive and convert again."
                );
            }
            else if (errorTextFinal.Length > 0)
            {
                if (chdmanCrashed)
                {
                    // The crash notice above already told the user what happened; the raw C++
                    // runtime line ("libc++abi: Pure virtual function called!") is not an
                    // actionable conversion error and must not become a bug report.
                    LogMessage(
                        "       chdman produced no usable error; see the crash notice above."
                    );
                }
                else
                {
                    var errorLine = SelectChdmanErrorLine(errorTextFinal);
                    LogFinalChdmanFailure(
                        $" Failed to convert '{Path.GetFileName(originalInputFile)}': {errorLine}"
                    );

                    if (
                        errorLine.Contains(
                            "couldn't find bin file",
                            StringComparison.OrdinalIgnoreCase
                        )
                        || errorLine.Contains("Unknown error", StringComparison.OrdinalIgnoreCase)
                    )
                    {
                        LogWarning(
                            EncoderDiagnostics.Append(
                                $"       Files found in input directory ({Path.GetDirectoryName(originalInputFile) ?? "?"}): {GetDirectoryDiagnostics(originalInputFile)}",
                                chdmanFailureFinal
                            )
                        );
                    }

                    if (errorLine.Contains("Unknown error", StringComparison.OrdinalIgnoreCase))
                    {
                        LogMessage(
                            "       'Unknown error' from chdman typically indicates a corrupt source file, an unsupported disc format, or an I/O issue. Try converting the file from a local drive."
                        );
                    }

                    if (errorLine.Contains("Input/output error", StringComparison.OrdinalIgnoreCase))
                    {
                        LogMessage(
                            "       An input/output error while reading the source usually means a failing or disconnected drive, a file locked by antivirus or cloud sync, or a damaged disc image. Check the drive for errors and try converting from a local drive."
                        );
                    }

                    if (
                        errorLine.StartsWith(
                            "Error opening AVI file",
                            StringComparison.OrdinalIgnoreCase
                        )
                    )
                    {
                        LogMessage(
                            "       The AVI could not be opened: the file is damaged, truncated, or not a valid AVI. Re-create or re-encode the capture as YUY2/VYUY/UYVY video with 8/16-bit PCM audio and try again."
                        );
                    }
                }
            }
            else if (exitCode < 0)
            {
                // A negative exit code means Windows terminated chdman abnormally - it crashed
                // before it could print anything. The most common cause is a CPU missing the
                // SIMD instruction sets (SSE4.2/AVX) that recent MAME-based builds compile in;
                // antivirus quarantine damage produces the same class of crash.
                LogFinalChdmanFailure(
                    $" Failed to convert '{Path.GetFileName(originalInputFile)}': chdman terminated abnormally (exit code {exitCode}{DescribeChdmanCrash(exitCode)})."
                );
                LogWarning(
                    "       The bundled chdman.exe may be incompatible with this computer's CPU or Windows version, or was damaged/quarantined by antivirus software."
                );
                LogMessage(
                    "       Replace chdman.exe with a build that matches your CPU and Windows version (e.g. an official MAME tools release) and add an antivirus exclusion for it."
                );
            }
            else
            {
                LogFinalChdmanFailure(
                    $" Failed to convert '{Path.GetFileName(originalInputFile)}': chdman exited with code {exitCode} but produced no error output. The file may be corrupted or in an unsupported format."
                );
            }

            return false;
        }
        finally
        {
            await TryCleanupAsciiTempAsync();
        }

        async Task TryCleanupAsciiTempAsync()
        {
            try
            {
                if (asciiInputFile != null && File.Exists(asciiInputFile))
                    await Task.Run(() => File.Delete(asciiInputFile), CancellationToken.None);
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                // ignored
            }

            try
            {
                if (asciiOutputFile != null && File.Exists(asciiOutputFile))
                    await Task.Run(() => File.Delete(asciiOutputFile), CancellationToken.None);
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                // ignored
            }

            if (asciiTempDir != null && Directory.Exists(asciiTempDir))
                await TryDeleteDirectoryAsync(
                    asciiTempDir,
                    "ASCII temp directory",
                    CancellationToken.None
                );
        }

        // Runs the built-in CHDSharp encoder for the same command the chdman attempt used, on a
        // fresh output staging path. The prepared input (ASCII copy or cue work directory) is kept
        // — only the stale output staging is replaced — so the encoder never re-prepares and a
        // cue's work set stays valid. Mutates asciiOutputFile/outputFile so the cleanup above
        // removes the path the encoder actually wrote to.
        async Task<bool> TryChdSharpInProcessAsync()
        {
            chdSharpFailure = null;
            if (asciiOutputFile != null)
            {
                try
                {
                    if (File.Exists(asciiOutputFile))
                        File.Delete(asciiOutputFile);
                }
                catch
                {
                    // ignored
                }
            }

            if (asciiTempDir != null)
            {
                asciiOutputFile = Path.Combine(
                    asciiTempDir,
                    Guid.NewGuid().ToString("N") + FileExtensions.Chd
                );
            }
            else
            {
                var stagingDir = Path.GetDirectoryName(originalOutputFile);
                if (string.IsNullOrEmpty(stagingDir))
                {
                    chdSharpFailure = "the output folder could not be determined";
                    LogError(
                        EncoderDiagnostics.Append(
                            $" Failed to convert '{Path.GetFileName(originalInputFile)}': the output folder for '{originalOutputFile}' could not be determined.",
                            BuildChdSharpDiagnostics(
                                firstFailure:
                                    $"the output folder for '{originalOutputFile}' could not be determined"
                            )
                        )
                    );
                    return false;
                }

                if (
                    !PathUtils.TryCreateDirectory(stagingDir, out var stagingDirError)
                )
                {
                    // The output drive vanished mid-batch (unplugged, unmounted, unready card
                    // reader) or is read-only. Report the folder rather than letting the raw
                    // exception surface as an app bug.
                    chdSharpFailure =
                        $"the output folder is not available: {stagingDir} ({stagingDirError})";
                    LogError(
                        EncoderDiagnostics.Append(
                            $" Output folder is not available: {stagingDir} ({stagingDirError}).",
                            BuildChdSharpDiagnostics(
                                firstFailure:
                                    $"the output folder is not available: {stagingDir} ({stagingDirError})"
                            )
                        )
                    );
                    return false;
                }

                asciiOutputFile = Path.Combine(
                    stagingDir,
                    Path.GetFileNameWithoutExtension(originalOutputFile)
                    + "."
                    + Guid.NewGuid().ToString("N")[..8]
                    + StagingExtension
                );
            }

            outputFile = asciiOutputFile;

            LogMessage($"CHDSHARP: {command} {Path.GetFileName(originalInputFile)}");

            // Same live speed display as the chdman path: sample the process write throughput for
            // as long as the encoder runs.
            using var fallbackSpeedCts = CancellationTokenSource.CreateLinkedTokenSource(token);
            var fallbackSpeedToken = fallbackSpeedCts.Token;
            var fallbackSpeedTask = Task.Run(
                async () =>
                {
                    try
                    {
                        while (!fallbackSpeedToken.IsCancellationRequested)
                        {
                            UpdateWriteSpeedFromPerformanceCounter();
                            await Task.Delay(AppConfig.WriteSpeedUpdateIntervalMs, fallbackSpeedToken);
                        }
                    }
                    catch (OperationCanceledException)
                    {
                        // Expected when the conversion stops.
                    }
                },
                fallbackSpeedToken
            );

            using var fallbackTimeoutCts = CancellationTokenSource.CreateLinkedTokenSource(token);
            if (timeoutMinutes is > 0)
                fallbackTimeoutCts.CancelAfter(TimeSpan.FromMinutes(timeoutMinutes.Value));

            var progress = new ChdSharpProgressLogger(LogMessage, "Compressing");

            try
            {
                await Task.Run(
                    () =>
                        ChdSharpEncoderService.Encode(
                            command,
                            inputFile,
                            outputFile,
                            isRaw,
                            cores,
                            fallbackTimeoutCts.Token,
                            progress.ReportHunk,
                            codecTags: codecTags,
                            parentPath: _createDeltaChd ? _conversionParentPath : null,
                            hunkBytesOverride: chdSharpHunkOverride,
                            unitBytesOverride: customUnit,
                            onLaserDiscEncoded: LogLaserDiscEncoding,
                            inputStartBytes: command
                                is "createraw" or "createhd" or "createdvd"
                                    ? _conversionSliceStart
                                    : 0,
                            inputLengthBytes: command
                                is "createraw" or "createhd" or "createdvd"
                                    ? _conversionSliceLength
                                    : null,
                            inputStartFrame: string.Equals(
                                command,
                                "createld",
                                StringComparison.Ordinal
                            )
                                ? _conversionSliceStart
                                : 0,
                            inputLengthFrames: string.Equals(
                                command,
                                "createld",
                                StringComparison.Ordinal
                            )
                                ? _conversionSliceLength
                                : null
                        ),
                    fallbackTimeoutCts.Token
                );
            }
            catch (OperationCanceledException)
            {
                if (!token.IsCancellationRequested && timeoutMinutes is not null)
                {
                    chdSharpFailure = "the encoder timed out";
                    var context = BuildChdSharpDiagnostics(
                        firstFailure: "the encoder timed out",
                        firstChd: EncoderDiagnostics.DescribeChdFile(outputFile)
                    );
                    LogMessage(
                        EncoderDiagnostics.Append(
                            $"TIMEOUT: Conversion of '{Path.GetFileName(originalInputFile)}' exceeded {timeoutMinutes.Value} minute(s). Marking as failed.",
                            context
                        )
                    );
                }

                return false;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // A device or permission error (drive unplugged, disk failing, full disk, denied
                // access) is an environment condition, not an encoder defect; report the OS error
                // without raising a bug report.
                chdSharpFailure = ex.Message;
                var context = BuildChdSharpDiagnostics(
                    firstFailure: ex.Message,
                    firstChd: EncoderDiagnostics.DescribeChdFile(outputFile)
                );
                LogError(
                    EncoderDiagnostics.Append(
                        $" CHDSharp could not read or write the image: {ex.Message}",
                        context
                    )
                );
                return false;
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                chdSharpFailure = ex.Message;
                var context = BuildChdSharpDiagnostics(
                    firstFailure: ex.Message,
                    firstChd: EncoderDiagnostics.DescribeChdFile(outputFile)
                );
                var failureMessage = EncoderDiagnostics.Append(
                    $" CHDSharp encoding failed: {ex.Message}",
                    context
                );
                LogError(failureMessage, ex);

                if (
                    ex.Message.Contains(
                        "session lead-out values leave a negative",
                        StringComparison.OrdinalIgnoreCase
                    )
                )
                {
                    LogMessage(
                        "       The cue's REM SESSION/LEAD-OUT values conflict with its INDEX positions. Remove or correct those REM lines (or use a verified cue) and try again."
                    );
                }
                else if (
                    ex.Message.Contains(
                        "TRACK command without a preceding FILE",
                        StringComparison.OrdinalIgnoreCase
                    )
                )
                {
                    LogMessage(
                        "       The cue has a TRACK entry before any FILE line. Put the FILE line above the first TRACK and try again."
                    );
                }
                else if (
                    ex.Message.Contains("Input image contains no data", StringComparison.OrdinalIgnoreCase)
                    || ex.Message.Contains("is empty (0 bytes)", StringComparison.OrdinalIgnoreCase)
                )
                {
                    LogMessage(
                        "       The source file is empty (0 bytes). Re-download or copy the complete file and try again."
                    );
                }
                else if (
                    ex.Message.Contains(
                        "unable to determine size of track",
                        StringComparison.OrdinalIgnoreCase
                    )
                )
                {
                    LogMessage(
                        "       The cue gives two tracks in the same image the same start position. Re-create the cue from the disc (or use a verified cue) and try again."
                    );
                }
                else if (
                    ex.Message.Contains(
                        "Unexpected end of file",
                        StringComparison.OrdinalIgnoreCase
                    )
                )
                {
                    LogMessage(
                        "       The image contains less data than the cue declares. Re-download or re-rip the disc; the source is truncated."
                    );
                }
                else if (
                    ex.Message.Contains("Couldn't find bin file", StringComparison.OrdinalIgnoreCase)
                    || ex.Message.Contains(
                        "CD image contains no data",
                        StringComparison.OrdinalIgnoreCase
                    )
                )
                {
                    LogMessage(
                        "       A track file referenced by the cue/descriptor is missing, empty or shorter than one CD sector. Restore or re-download the track files next to the cue and try again."
                    );
                }
                else if (
                    ex.Message.Contains(
                        "Unrecognized ISO sector size",
                        StringComparison.OrdinalIgnoreCase
                    )
                )
                {
                    LogMessage(
                        "       The ISO's size is not a whole number of 2048-, 2336- or 2352-byte sectors. The file is truncated or has a few non-sector bytes at the end; re-download it, or pad the final sector with zeros."
                    );
                }
                else if (
                    ex.Message.Contains("Unknown track type", StringComparison.OrdinalIgnoreCase)
                )
                {
                    LogMessage(
                        "       The cue uses a TRACK type the encoders do not recognize. Change it to MODE1/2048, MODE2/2352 or AUDIO (the usual types for a CD image)."
                    );
                }

                fallbackSpeedCts.Cancel();
                await Task.WhenAny(fallbackSpeedTask, Task.Delay(500, CancellationToken.None));

                if (!BugReportService.IsExcludedFromBugReport(failureMessage))
                {
                    await OfferDiagnosticSampleUploadAsync(
                        diagnosticInputFile,
                        $"CHDSharp encoding failure: {ex.Message}",
                        $"Automatic sample offer after CHDSharp failure. {context}",
                        token
                    );
                }

                return false;
            }
            finally
            {
                fallbackSpeedCts.Cancel();
                await Task.WhenAny(fallbackSpeedTask, Task.Delay(500, CancellationToken.None));
            }

            // The encoder returns only after it has written the whole file, but a failure in its
            // own output stage can still leave nothing usable behind. Validate the staging output
            // before moving it into place so a zero-length or truncated file is never reported as
            // a successful conversion. A delta output needs its parent to be verifiable, and the
            // deep pass is what makes the compatible-codec retry below meaningful.
            if (!File.Exists(outputFile))
            {
                chdSharpFailure = $"the encoder did not produce an output file at '{outputFile}'";
                var context = BuildChdSharpDiagnostics(
                    firstFailure: "output file missing after successful encode call"
                );
                var failureMessage = EncoderDiagnostics.Append(
                    $" CHDSharp reported success for '{Path.GetFileName(originalInputFile)}' but the output file is missing: {outputFile}",
                    context
                );
                LogError(failureMessage);
                if (!BugReportService.IsExcludedFromBugReport(failureMessage))
                {
                    await OfferDiagnosticSampleUploadAsync(
                        diagnosticInputFile,
                        "CHDSharp reported success but produced no output file",
                        $"Automatic sample offer after CHDSharp failure. {context}",
                        token
                    );
                }

                return false;
            }

            long outputLength;
            try
            {
                outputLength = new FileInfo(outputFile).Length;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                chdSharpFailure = $"the encoder output could not be read: {ex.Message}";
                var context = BuildChdSharpDiagnostics(
                    firstFailure: $"output file could not be read: {ex.Message}"
                );
                LogError(
                    EncoderDiagnostics.Append(
                        $" CHDSharp reported success for '{Path.GetFileName(originalInputFile)}' but its output could not be read: {ex.Message}",
                        context
                    )
                );
                return false;
            }

            if (outputLength == 0)
            {
                chdSharpFailure = $"the encoder produced an empty output file at '{outputFile}'";
                var context = BuildChdSharpDiagnostics(
                    firstFailure: "output file is empty",
                    firstChd: EncoderDiagnostics.DescribeChdFile(outputFile)
                );
                var failureMessage = EncoderDiagnostics.Append(
                    $" CHDSharp reported success for '{Path.GetFileName(originalInputFile)}' but produced an empty output file: {outputFile}",
                    context
                );
                LogError(failureMessage);
                if (!BugReportService.IsExcludedFromBugReport(failureMessage))
                {
                    await OfferDiagnosticSampleUploadAsync(
                        diagnosticInputFile,
                        "CHDSharp reported success but produced an empty output file",
                        $"Automatic sample offer after CHDSharp failure. {context}",
                        token
                    );
                }

                return false;
            }

            ChdResult stagedCheck;
            try
            {
                // Discard any diagnostic left by an earlier encode so this check's own failure
                // reason is the one attached to the message below.
                ChdSharpLoggerFactory.TakeLastWarning();
                stagedCheck = ValidateStagedChd(
                    outputFile,
                    _createDeltaChd ? _conversionParentPath : null,
                    token
                );
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                chdSharpFailure = ex.Message;
                var context = BuildChdSharpDiagnostics(
                    firstFailure: ex.Message,
                    firstChd: EncoderDiagnostics.DescribeChdFile(outputFile)
                );
                var failureMessage = EncoderDiagnostics.Append(
                    $" CHDSharp output could not be validated: {ex.Message}",
                    context
                );
                LogError(failureMessage);
                TryBestEffortDelete(outputFile);
                if (!BugReportService.IsExcludedFromBugReport(failureMessage))
                {
                    await OfferDiagnosticSampleUploadAsync(
                        diagnosticInputFile,
                        $"CHDSharp output validation exception: {ex.Message}",
                        $"Automatic sample offer after CHDSharp failure. {context}",
                        token
                    );
                }

                return false;
            }

            if (!stagedCheck.IsSuccess)
            {
                // The bare error code ("Decompression failed") cannot be acted on. CHDSharp logs
                // the failing hunk, its codec, offset and the codec's own reason; carry that into
                // the message so the report identifies the exact hunk.
                var verificationDetail = ChdSharpLoggerFactory.TakeLastWarning();
                var firstReason = string.IsNullOrWhiteSpace(verificationDetail)
                    ? stagedCheck.Error.GetMessage()
                    : $"{stagedCheck.Error.GetMessage()} ({verificationDetail})";
                var firstChd = EncoderDiagnostics.DescribeChdFile(outputFile);

                // A codec-specific encoder defect can make the first output unreadable while a
                // zlib-only encode of the same source is valid. Retry once before treating the
                // source as unencodable: reports described exactly this symptom ("CHDSharp
                // produced an unusable CHD ... Decompression failed").
                LogMessage(
                    EncoderDiagnostics.Append(
                        $" CHDSHARP: the CHD created for '{Path.GetFileName(originalInputFile)}' failed verification ({firstReason}). Retrying with the most compatible compression...",
                        BuildChdSharpDiagnostics(
                            firstFailure: firstReason,
                            firstChd: firstChd
                        )
                    )
                );
                TryBestEffortDelete(outputFile);

                string? retryReason = null;
                string? retryChd = null;
                try
                {
                    await Task.Run(
                        () =>
                            ChdSharpEncoderService.Encode(
                                command,
                                inputFile,
                                outputFile,
                                isRaw,
                                cores,
                                fallbackTimeoutCts.Token,
                                progress.ReportHunk,
                                conservativeCodecs: true,
                                parentPath: _createDeltaChd ? _conversionParentPath : null,
                                hunkBytesOverride: chdSharpHunkOverride,
                                unitBytesOverride: customUnit,
                                onLaserDiscEncoded: LogLaserDiscEncoding,
                                inputStartBytes: command
                                    is "createraw" or "createhd" or "createdvd"
                                        ? _conversionSliceStart
                                        : 0,
                                inputLengthBytes: command
                                    is "createraw" or "createhd" or "createdvd"
                                        ? _conversionSliceLength
                                        : null,
                                inputStartFrame: string.Equals(
                                    command,
                                    "createld",
                                    StringComparison.Ordinal
                                )
                                    ? _conversionSliceStart
                                    : 0,
                                inputLengthFrames: string.Equals(
                                    command,
                                    "createld",
                                    StringComparison.Ordinal
                                )
                                    ? _conversionSliceLength
                                    : null
                            ),
                        fallbackTimeoutCts.Token
                    );

                    ChdSharpLoggerFactory.TakeLastWarning();
                    var retryCheck = ValidateStagedChd(
                        outputFile,
                        _createDeltaChd ? _conversionParentPath : null,
                        fallbackTimeoutCts.Token
                    );
                    if (!retryCheck.IsSuccess)
                    {
                        var retryDetail = ChdSharpLoggerFactory.TakeLastWarning();
                        retryReason = string.IsNullOrWhiteSpace(retryDetail)
                            ? retryCheck.Error.GetMessage()
                            : $"{retryCheck.Error.GetMessage()} ({retryDetail})";
                        retryChd = EncoderDiagnostics.DescribeChdFile(outputFile);
                    }
                }
                catch (OperationCanceledException)
                {
                    TryBestEffortDelete(outputFile);
                    if (!token.IsCancellationRequested && timeoutMinutes is not null)
                    {
                        chdSharpFailure = "the encoder timed out";
                        var context = BuildChdSharpDiagnostics(
                            firstFailure: firstReason,
                            retryFailure: retryReason,
                            firstChd: firstChd,
                            retryChd: retryChd
                        );
                        LogMessage(
                            EncoderDiagnostics.Append(
                                $"TIMEOUT: Conversion of '{Path.GetFileName(originalInputFile)}' exceeded {timeoutMinutes.Value} minute(s). Marking as failed.",
                                context
                            )
                        );
                    }

                    return false;
                }
                catch (Exception retryEx) when (!IsCancellationException(retryEx))
                {
                    retryReason = retryEx.Message;
                    retryChd = EncoderDiagnostics.DescribeChdFile(outputFile);
                }

                // An unreadable hunk map is produced by the map writer/reader path, not by the
                // selected data codec, so switching codecs (above) cannot fix it. A last-resort
                // uncompressed encode uses the completely separate raw-map writer and often
                // succeeds; the file is much larger, but a valid CHD is better than none.
                var recoveredUncompressed = false;
                string? uncompressedReason = null;
                string? uncompressedChd = null;
                if (
                    retryReason is not null
                    && !_createDeltaChd
                    && !string.Equals(command, "createld", StringComparison.Ordinal)
                    && firstReason.Contains(
                        "Header/map read failed",
                        StringComparison.Ordinal
                    )
                )
                {
                    var mapContext = BuildChdSharpDiagnostics(
                        firstFailure: firstReason,
                        retryFailure: retryReason,
                        firstChd: firstChd,
                        retryChd: retryChd
                    );
                    LogWarning(
                        EncoderDiagnostics.Append(
                            $" CHDSHARP: both compressed attempts produced an unreadable hunk map for '{Path.GetFileName(originalInputFile)}'; retrying without compression (the result will be much larger).",
                            mapContext
                        )
                    );
                    TryBestEffortDelete(outputFile);

                    try
                    {
                        await Task.Run(
                            () =>
                                ChdSharpEncoderService.Encode(
                                    command,
                                    inputFile,
                                    outputFile,
                                    isRaw,
                                    cores,
                                    fallbackTimeoutCts.Token,
                                    progress.ReportHunk,
                                    conservativeCodecs: false,
                                    codecTags: [CodecTags.None],
                                    parentPath: null,
                                    hunkBytesOverride: chdSharpHunkOverride,
                                    unitBytesOverride: customUnit,
                                    onLaserDiscEncoded: LogLaserDiscEncoding,
                                    inputStartBytes: command
                                        is "createraw" or "createhd" or "createdvd"
                                            ? _conversionSliceStart
                                            : 0,
                                    inputLengthBytes: command
                                        is "createraw" or "createhd" or "createdvd"
                                            ? _conversionSliceLength
                                            : null,
                                    inputStartFrame: string.Equals(
                                        command,
                                        "createld",
                                        StringComparison.Ordinal
                                    )
                                        ? _conversionSliceStart
                                        : 0,
                                    inputLengthFrames: string.Equals(
                                        command,
                                        "createld",
                                        StringComparison.Ordinal
                                    )
                                        ? _conversionSliceLength
                                        : null
                                ),
                            fallbackTimeoutCts.Token
                        );

                        ChdSharpLoggerFactory.TakeLastWarning();
                        var uncompressedCheck = ValidateStagedChd(
                            outputFile,
                            null,
                            fallbackTimeoutCts.Token
                        );
                        if (uncompressedCheck.IsSuccess)
                        {
                            recoveredUncompressed = true;
                            uncompressedChd = EncoderDiagnostics.DescribeChdFile(outputFile);
                        }
                        else
                        {
                            var uncompressedDetail = ChdSharpLoggerFactory.TakeLastWarning();
                            uncompressedReason = string.IsNullOrWhiteSpace(uncompressedDetail)
                                ? uncompressedCheck.Error.GetMessage()
                                : $"{uncompressedCheck.Error.GetMessage()} ({uncompressedDetail})";
                            uncompressedChd = EncoderDiagnostics.DescribeChdFile(outputFile);
                        }
                    }
                    catch (OperationCanceledException)
                    {
                        TryBestEffortDelete(outputFile);
                        if (!token.IsCancellationRequested && timeoutMinutes is not null)
                        {
                            chdSharpFailure = "the encoder timed out";
                            var context = BuildChdSharpDiagnostics(
                                firstFailure: firstReason,
                                retryFailure: retryReason,
                                firstChd: firstChd,
                                retryChd: retryChd
                            );
                            LogMessage(
                                EncoderDiagnostics.Append(
                                    $"TIMEOUT: Conversion of '{Path.GetFileName(originalInputFile)}' exceeded {timeoutMinutes.Value} minute(s). Marking as failed.",
                                    context
                                )
                            );
                        }

                        return false;
                    }
                    catch (Exception uncompressedEx)
                        when (!IsCancellationException(uncompressedEx))
                    {
                        uncompressedReason = uncompressedEx.Message;
                        uncompressedChd = EncoderDiagnostics.DescribeChdFile(outputFile);
                        TryBestEffortDelete(outputFile);
                    }
                }

                if (retryReason is null)
                {
                    var context = BuildChdSharpDiagnostics(
                        firstFailure: firstReason,
                        firstChd: firstChd,
                        retryChd: EncoderDiagnostics.DescribeChdFile(outputFile)
                    );
                    var recoveredMessage = EncoderDiagnostics.Append(
                        $" CHDSHARP: the CHD created for '{Path.GetFileName(originalInputFile)}' failed verification ({firstReason}); the compatible-codec retry produced a valid CHD.",
                        context
                    );
                    LogWarning(recoveredMessage);
                    await OfferDiagnosticSampleUploadAsync(
                        diagnosticInputFile,
                        $"CHDSharp verification failure recovered by compatible-codec retry: {firstReason}",
                        $"Automatic sample offer after recovered CHDSharp defect. {context}",
                        token
                    );
                }
                else if (uncompressedReason is null && recoveredUncompressed)
                {
                    var context = BuildChdSharpDiagnostics(
                        firstFailure: firstReason,
                        retryFailure: retryReason,
                        firstChd: firstChd,
                        retryChd: retryChd,
                        uncompressedChd: uncompressedChd
                    );
                    await OfferDiagnosticSampleUploadAsync(
                        diagnosticInputFile,
                        $"CHDSharp hunk-map defect recovered by uncompressed retry: {firstReason}; {retryReason}",
                        $"Automatic sample offer after recovered CHDSharp defect. {context}",
                        token
                    );
                }

                if (retryReason is not null && uncompressedReason is not null)
                {
                    chdSharpFailure =
                        $"{firstReason}; the compatible-codec retry also failed: {retryReason}; the uncompressed retry also failed: {uncompressedReason}";
                    var context = BuildChdSharpDiagnostics(
                        firstFailure: firstReason,
                        retryFailure: retryReason,
                        uncompressedFailure: uncompressedReason,
                        firstChd: firstChd,
                        retryChd: retryChd,
                        uncompressedChd: uncompressedChd
                    );
                    var failureMessage = EncoderDiagnostics.Append(
                        $" CHDSharp produced an unusable CHD for '{Path.GetFileName(originalInputFile)}': {chdSharpFailure}.",
                        context
                    );
                    LogError(failureMessage);
                    TryBestEffortDelete(outputFile);
                    if (!BugReportService.IsExcludedFromBugReport(failureMessage))
                    {
                        await OfferDiagnosticSampleUploadAsync(
                            diagnosticInputFile,
                            $"CHDSharp produced an unusable CHD: {chdSharpFailure}",
                            $"Automatic sample offer after CHDSharp failure. {context}",
                            token
                        );
                    }

                    return false;
                }

                if (retryReason is not null && !recoveredUncompressed)
                {
                    chdSharpFailure =
                        $"{firstReason}; the compatible-codec retry also failed: {retryReason}";
                    var context = BuildChdSharpDiagnostics(
                        firstFailure: firstReason,
                        retryFailure: retryReason,
                        firstChd: firstChd,
                        retryChd: retryChd
                    );
                    var failureMessage = EncoderDiagnostics.Append(
                        $" CHDSharp produced an unusable CHD for '{Path.GetFileName(originalInputFile)}': {chdSharpFailure}.",
                        context
                    );
                    LogError(failureMessage);
                    TryBestEffortDelete(outputFile);
                    if (!BugReportService.IsExcludedFromBugReport(failureMessage))
                    {
                        await OfferDiagnosticSampleUploadAsync(
                            diagnosticInputFile,
                            $"CHDSharp produced an unusable CHD: {chdSharpFailure}",
                            $"Automatic sample offer after CHDSharp failure. {context}",
                            token
                        );
                    }

                    return false;
                }

                LogMessage(
                    recoveredUncompressed
                        ? " CHDSHARP: the uncompressed retry produced a valid CHD (the file is much larger than usual)."
                        : " CHDSHARP: the retry produced a valid CHD."
                );
            }

            // The same duplicate guard as the chdman path applies: keep the first product
            // produced in this batch.
            if (!TryReserveBatchOutputPath(originalOutputFile))
            {
                chdSharpFailure = "the output file was already produced earlier in this batch";
                LogMessage(
                    $" {Path.GetFileName(originalOutputFile)} was already produced earlier in this batch; keeping the first one."
                );
                TryBestEffortDelete(outputFile);
                return false;
            }

            try
            {
                var targetDir = Path.GetDirectoryName(originalOutputFile);
                if (
                    !string.IsNullOrEmpty(targetDir)
                    && !PathUtils.TryCreateDirectory(targetDir, out var targetDirError)
                )
                {
                    throw new IOException(
                        $"the output folder is not available ({targetDirError})"
                    );
                }
                var moved = await RetryingFileOperations
                    .TryMoveAsync(
                        outputFile,
                        originalOutputFile,
                        token,
                        overwrite: true
                    )
                    .ConfigureAwait(false);
                if (!moved || !File.Exists(originalOutputFile))
                {
                    throw new IOException(
                        $"Could not move temp output '{outputFile}' to '{originalOutputFile}'."
                    );
                }
            }
            catch (OperationCanceledException)
            {
                ReleaseBatchOutputPath(originalOutputFile);
                return false;
            }
            catch (Exception ex) when (!IsCancellationException(ex))
            {
                chdSharpFailure = $"move to destination failed: {ex.Message}";
                LogError(
                    EncoderDiagnostics.Append(
                        $" Failed to move CHDSharp output to destination: {ex.Message}",
                        BuildChdSharpDiagnostics(
                            firstFailure: chdSharpFailure
                        )
                    )
                );
                ReleaseBatchOutputPath(originalOutputFile);
                return false;
            }

            return true;
        }
    }

    /// <summary>
    ///     Writes one line of chdman output to the activity log, progress lines included. Completion
    ///     lines ("Compression complete"/"Extraction complete"/"final ratio") are marked with a
    ///     check so the end of a run stands out among the progress lines.
    /// </summary>
    /// <param name="data">The output line to log.</param>
    private void LogChdmanLine(string data)
    {
        var line = data.TrimEnd();

        if (
            line.Contains("Compression complete", StringComparison.Ordinal)
            || line.Contains("Extraction complete", StringComparison.Ordinal)
            || line.Contains("final ratio", StringComparison.Ordinal)
        )
        {
            LogMessage($"[CHDMAN ✓] {line}");
        }
        else
        {
            LogMessage($"[CHDMAN] {line}");
        }
    }

    /// <summary>
    ///     Returns whether a parent-resolution failure is only a header read failure for the
    ///     selected CHD itself. Such a failure must not stop a batch extraction: the condition can
    ///     be transient (a lock held by antivirus or an indexer) and the extraction path reports the
    ///     real error when the file is genuinely damaged or missing.
    /// </summary>
    /// <param name="resolutionError">Error text from <see cref="ParentChdResolver" />, or null.</param>
    internal static bool IsRecoverableHeaderReadFailure(string? resolutionError)
    {
        return resolutionError?.StartsWith(
                   "The CHD header could not be read",
                   StringComparison.Ordinal
               ) == true;
    }

    /// <summary>
    ///     Picks the most useful line from chdman's error output: the last non-empty line that is
    ///     not progress output. chdman streams progress ("Compressing, 0.0% complete... (ratio=100.0%)")
    ///     to stderr, so the first line of the error buffer is often a progress line rather than the
    ///     actual error; the real error (e.g. "couldn't find bin file [...]") comes last.
    ///     The final "Fatal error occurred: N" line is chdman's exit summary and is skipped as well,
    ///     because the actual cause is always printed on the line(s) before it.
    /// </summary>
    internal static string SelectChdmanErrorLine(string errorText)
    {
        var lines = errorText
            .Split('\n')
            .Select(static l => l.TrimEnd('\r').Trim())
            .Where(static l => l.Length > 0)
            .ToList();

        for (var i = lines.Count - 1; i >= 0; i--)
        {
            var line = lines[i];
            if (
                IsChdmanProgressLine(line)
                || line.StartsWith("Fatal error occurred", StringComparison.OrdinalIgnoreCase)
            )
            {
                continue;
            }

            return line;
        }

        return lines.Count > 0
            ? lines[^1].StartsWith("Fatal error occurred", StringComparison.OrdinalIgnoreCase)
                ? "chdman encountered an error. The file may be corrupted, in an unsupported format, or a required codec may be missing."
                : lines[^1]
            : string.Empty;
    }

    /// <summary>True for chdman progress/statistics lines that are not failure reasons.</summary>
    /// <param name="line">Log line to test.</param>
    /// <returns>True when the line is progress output.</returns>
    private static bool IsChdmanProgressLine(string line)
    {
        return line.Contains("% complete", StringComparison.OrdinalIgnoreCase)
               || line.Contains("Compressing,", StringComparison.OrdinalIgnoreCase)
               || line.Contains("Converting,", StringComparison.OrdinalIgnoreCase)
               || line.Contains("Output bytes", StringComparison.OrdinalIgnoreCase)
               || line.Contains("Compression ratio", StringComparison.OrdinalIgnoreCase)
               || line.Contains("ratio=", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    ///     Describes the NTSTATUS code behind a negative chdman exit code. chdman prints nothing when
    ///     Windows kills it outright, so the raw number is all the user sees; naming the common crash
    ///     codes turns it into something actionable (most often a CPU that lacks the instruction sets
    ///     the bundled build was compiled with).
    /// </summary>
    internal static string DescribeChdmanCrash(int exitCode)
    {
        return exitCode switch
        {
            -1073741795 =>
                "; 0xC000001D, STATUS_ILLEGAL_INSTRUCTION - the CPU executed an unsupported instruction",
            -1073741819 => "; 0xC0000005, STATUS_ACCESS_VIOLATION",
            -1073741676 => "; 0xC0000094, integer divide by zero",
            -1073741571 => "; 0xC00000FD, stack overflow",
            -1073741515 => "; 0xC0000135, a required DLL could not be found",
            -1073741511 =>
                "; 0xC0000139, STATUS_ENTRYPOINT_NOT_FOUND - a required DLL entry point is missing (the build is incompatible with this Windows version; install Windows updates / the latest Visual C++ redistributable or use a chdman build for your OS)",
            -1073740791 => "; 0xC0000409, stack buffer overrun / fail fast",
            _ => string.Empty
        };
    }

    /// <summary>
    ///     Returns whether chdman's error output is a C++ runtime abort rather than a conversion
    ///     error. An abort (a broken build calling a pure virtual function, an uncaught exception)
    ///     exits with a positive code on Windows, so it cannot be recognised from the exit code
    ///     alone; the runtime's message is the only signal. Detecting it marks chdman unusable for
    ///     the rest of the batch, exactly like a negative NTSTATUS exit.
    /// </summary>
    /// <param name="errorText">The captured standard-error text from the chdman process.</param>
    /// <returns><see langword="true" /> when the text is a C++ runtime abort message.</returns>
    internal static bool IsChdmanRuntimeCrashText(string errorText)
    {
        return errorText.Contains("libc++abi", StringComparison.OrdinalIgnoreCase)
               || errorText.Contains(
                   "pure virtual function called",
                   StringComparison.OrdinalIgnoreCase
               )
               || errorText.Contains(
                   "terminate called after throwing",
                   StringComparison.OrdinalIgnoreCase
               )
               || errorText.Contains(
                   "terminate called without an active exception",
                   StringComparison.OrdinalIgnoreCase
               );
    }

    /// <summary>
    ///     Maps CHDSharp extraction exception messages to user-friendly text. Decompression failures
    ///     ("Failed to read hunk N", Chderrdecompressionerror) occur when a CHD is corrupt or uses the
    ///     A/V (laserdisc) codec variant that the built-in reader cannot decode; the message says so
    ///     instead of showing a cryptic codec error. It is logged only when the chdman fallback has
    ///     also failed, so the guidance covers both causes.
    /// </summary>
    internal static string GetChdExtractionErrorMessage(string? message)
    {
        message ??= string.Empty;

        if (IsChdWriteFailure(message))
        {
            return message
                   + " The output drive could not be written: it may be full, disconnected, read-only, or access may be denied.";
        }

        if (
            message.Contains("Chderrdecompressionerror", StringComparison.OrdinalIgnoreCase)
            || message.Contains("Failed to read hunk", StringComparison.OrdinalIgnoreCase)
        )
        {
            return message
                   + " The CHD file may be corrupt, or it may be an A/V (laserdisc) CHD, which the built-in reader cannot decode.";
        }

        return message;
    }

    /// <summary>
    ///     Returns whether a PBP extraction failure is damage inside the PBP's PSAR data rather
    ///     than a decoder defect. A block whose deflate stream ends before its 16 sectors (or whose
    ///     index entry is impossible) is a truncated/altered download: writing the short block
    ///     would shift every later block, so the file cannot be repaired and must be re-downloaded.
    /// </summary>
    /// <param name="error">The extraction failure detail.</param>
    /// <returns>True when the failure is damaged PSAR data.</returns>
    internal static bool IsDamagedPbpBlock(string? error)
    {
        if (string.IsNullOrWhiteSpace(error)) return false;

        return error.Contains("the PSAR block did not inflate", StringComparison.OrdinalIgnoreCase)
               || error.Contains(
                   "Invalid ISO block length in PSAR index",
                   StringComparison.OrdinalIgnoreCase
               );
    }

    /// <summary>
    ///     Returns whether a CHDSharp extraction failure is a write failure
    ///     (<c>Chderrwriteerror</c>) rather than a decode failure. The built-in reader reports every
    ///     error raised while writing an extracted track with that code, so it identifies a full,
    ///     disconnected, read-only or access-denied output volume rather than a damaged CHD.
    /// </summary>
    /// <param name="message">The extraction failure message.</param>
    /// <returns>True when the failure is a write error.</returns>
    internal static bool IsChdWriteFailure(string? message)
    {
        return message?.Contains("Chderrwriteerror", StringComparison.OrdinalIgnoreCase) == true;
    }

    /// <summary>
    ///     Builds the diagnostic suffix attached to a CHDSharp extraction failure: the CHD header
    ///     fields that identify the image (version, codecs, geometry, hashes), so a report is
    ///     classifiable even when the library returns only a numeric error code.
    /// </summary>
    /// <param name="chd">The opened CHD.</param>
    private static string BuildChdDiagnostics(ChdFile chd)
    {
        var builder = new StringBuilder();
        builder
            .Append("CHD v")
            .Append(chd.Version)
            .Append(" compression=")
            .AppendJoin(",", chd.Compression)
            .Append(" secondary=")
            .Append(chd.SecondaryCodec)
            .Append(" hunks=")
            .Append(chd.HunkCount)
            .Append(" hunkBytes=")
            .Append(chd.HunkBytes)
            .Append(" totalBytes=")
            .Append(chd.TotalBytes)
            .Append(" cd=")
            .Append(chd.IsCd)
            .Append(" gdRom=")
            .Append(chd.IsGdRom)
            .Append(" dvd=")
            .Append(chd.IsDvd)
            .Append(" sha1=")
            .Append(chd.Sha1 is { Length: > 0 } sha1 ? Convert.ToHexString(sha1) : "n/a");

        // The track list and metadata tags distinguish a damaged CD metadata section from a
        // CHD that simply has no CD metadata. Access is defensive: a malformed metadata chain
        // can throw while being inspected, and diagnostics must never hide the original error.
        try
        {
            builder.Append(" tracks=").Append(chd.Tracks?.Count ?? -1);
            builder
                .Append(" metadata=")
                .AppendJoin(
                    ",",
                    chd.Metadata.Select(static entry =>
                        $"{entry.Tag}({entry.Data.Length})"
                    )
                );
        }
        catch
        {
            builder.Append(" metadata=unreadable");
        }

        return builder.ToString();
    }

    /// <summary>
    ///     Validates a staged CHD before it replaces the destination. A delta child is verified
    ///     against its parent; a standalone image gets the same full check used by the chdman path.
    /// </summary>
    /// <param name="outputFile">Path of the staged CHD.</param>
    /// <param name="parentPath">Parent path for delta output, or <c>null</c> for standalone.</param>
    /// <param name="token">Cancellation token.</param>
    /// <returns>The verification result.</returns>
    internal static ChdResult ValidateStagedChd(
        string outputFile,
        string? parentPath,
        CancellationToken token
    )
    {
        if (!string.IsNullOrWhiteSpace(parentPath))
            return Chd.CheckFileWithParent(outputFile, parentPath, cancellationToken: token);

        using var stream = File.OpenRead(outputFile);
        return Chd.CheckFile(
            stream,
            Path.GetFileName(outputFile),
            true,
            cancellationToken: token
        );
    }

    /// <summary>
    ///     Builds the chdman argument string for an extraction command, matching the app's existing
    ///     chdman arg style (short -i/-o flags, -f to force overwrite). extractcd pins the bin
    ///     output name (-ob); split-bin output uses a track-number template and -sb.
    /// </summary>
    /// <param name="command">chdman extraction command.</param>
    /// <param name="inputFile">Input CHD file.</param>
    /// <param name="outputPath">Descriptor or single-file output path.</param>
    /// <param name="parentPath">Optional parent CHD path.</param>
    /// <param name="splitBin">True to request one binary file per track for extractcd.</param>
    /// <param name="sliceStart">Starting byte offset (raw/HDD/DVD) or frame offset (extractld).</param>
    /// <param name="sliceLength">Number of bytes or frames to extract, or null for the rest.</param>
    /// <returns>The chdman argument string.</returns>
    internal static string BuildChdmanExtractArgs(
        string command,
        string inputFile,
        string outputPath,
        string? parentPath = null,
        bool splitBin = false,
        long sliceStart = 0,
        long? sliceLength = null
    )
    {
        var parentArgument = string.IsNullOrWhiteSpace(parentPath)
            ? string.Empty
            : $" -ip \"{parentPath}\"";

        if (!string.Equals(command, "extractcd", StringComparison.Ordinal))
        {
            var args = $"{command} -i \"{inputFile}\" -o \"{outputPath}\" -f{parentArgument}";
            if (string.Equals(command, "extractld", StringComparison.Ordinal))
            {
                if (sliceStart > 0)
                    args += string.Create(
                        CultureInfo.InvariantCulture,
                        $" -isf {sliceStart}"
                    );
                if (sliceLength is { } frames)
                    args += string.Create(CultureInfo.InvariantCulture, $" -if {frames}");
            }
            else if (command is "extractdvd" or "extracthd" or "extractraw")
            {
                if (sliceStart > 0)
                    args += string.Create(
                        CultureInfo.InvariantCulture,
                        $" -isb {sliceStart}"
                    );
                if (sliceLength is { } bytes)
                    args += string.Create(CultureInfo.InvariantCulture, $" -ib {bytes}");
            }

            return args;
        }

        if (splitBin)
        {
            var outputDir = Path.GetDirectoryName(outputPath) ?? string.Empty;
            var template = Path.Join(
                outputDir,
                Path.GetFileNameWithoutExtension(outputPath) + "%02t" + FileExtensions.Bin
            );
            return $"extractcd -i \"{inputFile}\" -o \"{outputPath}\" -ob \"{template}\" -sb -f{parentArgument}";
        }

        return $"extractcd -i \"{inputFile}\" -o \"{outputPath}\" -ob \"{Path.ChangeExtension(outputPath, FileExtensions.Bin)}\" -f{parentArgument}";
    }

    /// <summary>
    ///     Attempts to extract a CHD with chdman after the built-in CHDSharp reader failed.
    ///     A/V (laserdisc) CHDs — which have no CD/DVD/HDD metadata — are extracted with
    ///     <c>extractld</c> (AVI, MAME 0.285+); if that command is unavailable, <c>extractraw</c>
    ///     (raw dump) is tried. Returns true when chdman produced the expected output file(s).
    /// </summary>
    /// <param name="chdmanPath">Path of the chdman executable.</param>
    /// <param name="chdFile">Input CHD path.</param>
    /// <param name="targetDir">Output directory.</param>
    /// <param name="fileName">Base output name.</param>
    /// <param name="extractCommand">Selected chdman extraction command.</param>
    /// <param name="outputExt">Output descriptor or file extension.</param>
    /// <param name="cdLayout">CD/GD-ROM extraction layout, or null for non-CD commands.</param>
    /// <param name="rawFrames">True when raw 2448-byte frames were requested.</param>
    /// <param name="cueStyle">CUE sheet style for CD/GD-ROM extraction.</param>
    /// <param name="sliceStart">Starting byte offset (raw/HDD/DVD) or frame offset (extractld).</param>
    /// <param name="sliceLength">Number of bytes or frames to extract, or null for the rest.</param>
    /// <param name="parentPath">Optional parent CHD path.</param>
    /// <param name="token">Cancellation token.</param>
    /// <returns>True when chdman produced the expected output.</returns>
    private async Task<bool> TryExtractWithChdmanAsync(
        string chdmanPath,
        string chdFile,
        string targetDir,
        string fileName,
        string extractCommand,
        string outputExt,
        ChdExtractionLayout? cdLayout,
        bool rawFrames,
        ChdCueStyle cueStyle,
        long sliceStart,
        long? sliceLength,
        string? parentPath,
        CancellationToken token
    )
    {
        if (string.IsNullOrEmpty(chdmanPath) || !File.Exists(chdmanPath))
        {
            LogWarning(" chdman.exe not found; skipping fallback extraction.");
            return false;
        }

        if (
            string.Equals(extractCommand, "extractcd", StringComparison.Ordinal)
            && cdLayout == ChdExtractionLayout.Gdi
        )
        {
            LogWarning(
                " chdman cannot produce a GDI descriptor; the built-in CHDSharp reader is required for GDI extraction."
            );
            return false;
        }

        if (
            string.Equals(extractCommand, "extractcd", StringComparison.Ordinal)
            && rawFrames
            && cdLayout != ChdExtractionLayout.Toc
        )
        {
            LogWarning(
                " chdman cannot write raw 2448-byte frames; the built-in CHDSharp reader is required for raw-frame extraction."
            );
            return false;
        }

        var splitBin = cdLayout is ChdExtractionLayout.SplitCd or ChdExtractionLayout.GdRomCue;

        // Laserdisc CHDs have no CD/DVD/HDD metadata, so the selected extract command
        // (extractcd/dvd/hd) cannot handle them. Try the user's format first, then — when
        // the CHD is A/V — extractld (AVI, MAME 0.285+) and extractraw (raw dump).
        var isAvChd = await IsAvChdAsync(chdFile, parentPath, token).ConfigureAwait(false);

        var attempts = new List<(string Command, string OutputPath)>
        {
            (extractCommand, Path.Join(targetDir, fileName + outputExt))
        };

        if (isAvChd)
        {
            LogMessage(" CHD has no CD/DVD/HDD metadata; treating it as an A/V (laserdisc) CHD.");

            // The selected command may already be extractld (the auto-detected A/V route).
            if (
                attempts.All(static a =>
                    !string.Equals(a.Command, "extractld", StringComparison.Ordinal)
                )
            )
                attempts.Add(("extractld", Path.Combine(targetDir, fileName + FileExtensions.Avi)));
            if (
                attempts.All(static a =>
                    !string.Equals(a.Command, "extractraw", StringComparison.Ordinal)
                )
            )
                attempts.Add(("extractraw", Path.Combine(targetDir, fileName + FileExtensions.Raw)));
        }

        foreach (var (command, outputPath) in attempts)
        {
            LogMessage($" [CHDMAN fallback] {command} {Path.GetFileName(chdFile)}");

            try
            {
                var attemptSliceStart =
                    isAvChd
                    && string.Equals(command, "extractraw", StringComparison.Ordinal)
                        ? 0
                        : sliceStart;
                var attemptSliceLength =
                    isAvChd
                    && string.Equals(command, "extractraw", StringComparison.Ordinal)
                        ? null
                        : sliceLength;
                if (
                    await RunChdmanExtractAsync(
                            chdmanPath,
                            BuildChdmanExtractArgs(
                                command,
                                chdFile,
                                outputPath,
                                parentPath,
                                splitBin && string.Equals(command, "extractcd", StringComparison.Ordinal),
                                attemptSliceStart,
                                attemptSliceLength
                            ),
                            token
                        )
                        .ConfigureAwait(false)
                )
                {
                    var extractedOutputs = GetVerifiedChdmanOutputs(
                        command,
                        outputPath,
                        outputExt
                    );
                    if (extractedOutputs is null)
                    {
                        LogWarning(
                            $" chdman exited successfully but did not produce all expected files for {Path.GetFileName(chdFile)}; treating the attempt as failed."
                        );
                        CleanupChdmanOutputs(command, outputPath, outputExt);
                        continue;
                    }

                    foreach (var extractedOutput in extractedOutputs)
                        LogMessage($" Extracted: {Path.GetFileName(extractedOutput)}");

                    if (
                        string.Equals(extractCommand, "extractcd", StringComparison.Ordinal)
                        && string.Equals(
                            outputExt,
                            FileExtensions.Cue,
                            StringComparison.OrdinalIgnoreCase
                        )
                        && cueStyle != ChdCueStyle.Chdman
                    )
                    {
                        ApplyCueStyleToExtractedCue(outputPath, cueStyle);
                    }

                    return true;
                }
            }
            catch (OperationCanceledException)
            {
                // chdman ran with -f, so a cancelled run may have left truncated output behind.
                CleanupChdmanOutputs(command, outputPath, outputExt);
                throw;
            }

            // chdman ran with -f, so a failed attempt may have left truncated output behind.
            // Plain single-shot deletes only: the retrying delete would kill every chdman
            // process by name on lock, and our chdman has already exited.
            CleanupChdmanOutputs(command, outputPath, outputExt);
        }

        return false;
    }

    /// <summary>
    ///     Verifies the files a chdman extraction should have produced and returns their paths, or
    ///     null when an expected output is missing or empty.
    /// </summary>
    /// <param name="command">Executed chdman extraction command.</param>
    /// <param name="outputPath">Descriptor or single-file output path.</param>
    /// <param name="outputExt">Selected output extension.</param>
    /// <returns>The verified output paths, or null.</returns>
    internal static IReadOnlyList<string>? GetVerifiedChdmanOutputs(
        string command,
        string outputPath,
        string outputExt
    )
    {
        if (!IsNonEmptyFile(outputPath))
            return null;

        if (!string.Equals(command, "extractcd", StringComparison.Ordinal))
            return [outputPath];

        if (string.Equals(outputExt, FileExtensions.Toc, StringComparison.OrdinalIgnoreCase))
        {
            var binPath = Path.ChangeExtension(outputPath, FileExtensions.Bin);
            return IsNonEmptyFile(binPath) ? [outputPath, binPath] : null;
        }

        if (string.Equals(outputExt, FileExtensions.Gdi, StringComparison.OrdinalIgnoreCase))
            return [outputPath];

        var referencedFiles = ChdExtractionService.GetCueReferencedFiles(outputPath);
        if (referencedFiles.Count == 0 || referencedFiles.Any(static path => !IsNonEmptyFile(path)))
            return null;

        var outputs = new List<string> { outputPath };
        outputs.AddRange(referencedFiles);
        return outputs;
    }

    /// <summary>Deletes partial chdman extraction outputs, including CUE-referenced files.</summary>
    /// <param name="command">Executed chdman extraction command.</param>
    /// <param name="outputPath">Descriptor or single-file output path.</param>
    /// <param name="outputExt">Selected output extension.</param>
    private static void CleanupChdmanOutputs(
        string command,
        string outputPath,
        string outputExt
    )
    {
        if (string.Equals(command, "extractcd", StringComparison.Ordinal))
        {
            if (string.Equals(outputExt, FileExtensions.Cue, StringComparison.OrdinalIgnoreCase))
            {
                foreach (var referencedFile in ChdExtractionService.GetCueReferencedFiles(outputPath))
                    TryBestEffortDelete(referencedFile);
            }

            TryBestEffortDelete(Path.ChangeExtension(outputPath, FileExtensions.Bin));
        }

        TryBestEffortDelete(outputPath);
    }

    /// <summary>
    ///     Rewrites a CUE sheet produced by chdman in the selected output style. If the style change
    ///     also changes a referenced single-track file name, the extracted file is renamed to keep
    ///     the descriptor valid.
    /// </summary>
    /// <param name="cuePath">Path of the extracted CUE sheet.</param>
    /// <param name="cueStyle">Requested CUE style.</param>
    private static void ApplyCueStyleToExtractedCue(string cuePath, ChdCueStyle cueStyle)
    {
        if (cueStyle == ChdCueStyle.Chdman)
            return;

        var originalText = File.ReadAllText(cuePath);
        var converted = ChdExtractionService.ApplyCueStyle(originalText, cueStyle);
        if (string.Equals(originalText, converted, StringComparison.Ordinal))
            return;

        var originalReferences = ChdExtractionService.GetCueReferencedFiles(cuePath);
        File.WriteAllText(cuePath, converted, new UTF8Encoding(false));
        var newReferences = ChdExtractionService.GetCueReferencedFiles(cuePath);
        if (
            originalReferences.Count == 1
            && newReferences.Count == 1
            && !string.Equals(
                originalReferences[0],
                newReferences[0],
                StringComparison.OrdinalIgnoreCase
            )
            && File.Exists(originalReferences[0])
            && !File.Exists(newReferences[0])
        )
        {
            File.Move(originalReferences[0], newReferences[0]);
        }
    }

    /// <summary>Returns whether a file exists and is non-empty.</summary>
    /// <param name="path">File path to check.</param>
    /// <returns>True when the file exists and has at least one byte.</returns>
    private static bool IsNonEmptyFile(string path)
    {
        try
        {
            var info = new FileInfo(path);
            return info.Exists && info.Length > 0;
        }
        catch (Exception ex)
            when (ex is IOException or UnauthorizedAccessException or ArgumentException
                or NotSupportedException
            )
        {
            return false;
        }
    }

    /// <summary>
    ///     Reserves a batch output path, returning <see langword="false" /> when an earlier input
    ///     already produced it so the first product is kept.
    /// </summary>
    /// <param name="outputPath">The destination CHD path.</param>
    /// <returns><see langword="true" /> when the path was newly reserved.</returns>
    private bool TryReserveBatchOutputPath(string outputPath)
    {
        lock (_batchOutputPathsLock)
        {
            return _batchOutputPaths.Add(Path.GetFullPath(outputPath));
        }
    }

    /// <summary>
    ///     Returns whether an earlier input in this batch already produced the given output path,
    ///     without reserving it.
    /// </summary>
    /// <param name="outputPath">The destination CHD path.</param>
    /// <returns><see langword="true" /> when the path is already reserved.</returns>
    private bool IsBatchOutputPathReserved(string outputPath)
    {
        lock (_batchOutputPathsLock)
        {
            return _batchOutputPaths.Contains(Path.GetFullPath(outputPath));
        }
    }

    /// <summary>
    ///     Releases a batch output reservation after a failed move, so a later input resolving to
    ///     the same CHD is not blocked by a product that was never written.
    /// </summary>
    /// <param name="outputPath">The destination CHD path.</param>
    private void ReleaseBatchOutputPath(string outputPath)
    {
        lock (_batchOutputPathsLock)
        {
            _batchOutputPaths.Remove(Path.GetFullPath(outputPath));
        }
    }

    /// <summary>
    ///     Silently deletes a file if it exists. Used to clean up partial chdman fallback output.
    /// </summary>
    private static void TryBestEffortDelete(string path)
    {
        try
        {
            if (File.Exists(path)) File.Delete(path);
        }
        catch
        {
            // ignored — partial output may remain; the error log above already tells the user
        }
    }

    /// <summary>
    ///     Best-effort check for A/V (laserdisc) CHDs: the CHD header opens but carries no
    ///     CD/DVD/HDD metadata. Header parsing never decodes hunks, so this works even for
    ///     CHDs whose data CHDSharp cannot decompress. Any failure classifies as not-A/V.
    /// </summary>
    private static Task<bool> IsAvChdAsync(
        string chdFile,
        string? parentPath,
        CancellationToken token
    )
    {
        return Task.Run(
            () =>
            {
                try
                {
                    var err = ChdFile.Open(chdFile, parentPath, out var chd, token);
                    if (err != ChdError.Chderrnone || chd == null)
                        return false;

                    using (chd)
                    {
                        return chd is { IsCd: false, IsDvd: false, IsHdd: false, IsGdRom: false };
                    }
                }
                catch
                {
                    return false;
                }
            },
            token
        );
    }

    /// <summary>
    ///     Runs a chdman extraction command, logging its output, and returns whether it exited
    ///     successfully.
    /// </summary>
    private async Task<bool> RunChdmanExtractAsync(
        string chdmanPath,
        string args,
        CancellationToken token
    )
    {
        using var process = new Process();
        try
        {
            process.StartInfo = new ProcessStartInfo
            {
                FileName = chdmanPath,
                Arguments = args,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true,
                ErrorDialog = false
            };

            var errorBuffer = new StringBuilder();
            var errorBufferLock = new Lock();

            process.OutputDataReceived += (_, a) =>
            {
                if (string.IsNullOrEmpty(a.Data))
                    return;

                LogChdmanLine(a.Data);
                CaptureOutput(a.Data);
            };
            process.ErrorDataReceived += (_, a) =>
            {
                if (string.IsNullOrEmpty(a.Data))
                    return;

                LogChdmanLine(a.Data);
                CaptureOutput(a.Data);
            };

            process.Start();
            process.BeginOutputReadLine();
            process.BeginErrorReadLine();
            await process.WaitForExitAsync(token).ConfigureAwait(false);
            // WaitForExitAsync only waits for the process itself; the parameterless overload also
            // waits for the asynchronous output handlers to drain before the buffers are read.
            process.WaitForExit();

            var capturedOutput = errorBuffer.ToString().TrimEnd();
            if (process.ExitCode == 0)
                return true;

            Log.Warning(
                "chdman {Command} failed (exit {ExitCode}): {Output}",
                args.Split(' ')[0],
                process.ExitCode,
                capturedOutput
            );
            return false;

            void CaptureOutput(string? data)
            {
                if (string.IsNullOrEmpty(data))
                    return;

                lock (errorBufferLock)
                {
                    errorBuffer.AppendLine(data);
                }
            }
        }
        catch (OperationCanceledException)
        {
            // Disposing the Process wrapper does not stop the child; without a kill it keeps
            // writing (and holding the output file) after the user cancelled or closed the app.
            try
            {
                if (!process.HasExited)
                {
                    process.Kill(true);
                    process.WaitForExit(3000);
                }
            }
            catch
            {
                // Process already exited or access denied.
            }

            throw;
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "chdman extract could not be started");
            return false;
        }
    }

    /// <summary>
    ///     Returns a capped, sorted listing of file names in the directory containing <paramref name="filePath" />,
    ///     used as a diagnostic when chdman reports a missing bin file.
    /// </summary>
    private static string GetDirectoryDiagnostics(string filePath)
    {
        var directory = Path.GetDirectoryName(filePath);
        if (string.IsNullOrEmpty(directory) || !Directory.Exists(directory)) return "(input directory not accessible)";

        try
        {
            const int maxShown = 40;
            var names = Directory
                .GetFiles(directory)
                .Select(Path.GetFileName)
                .Where(static n => n is not null)
                .OrderBy(static n => n, StringComparer.OrdinalIgnoreCase)
                .ToList();

            var shown = names.Take(maxShown).ToList();
            var extra = names.Count - shown.Count;
            var suffix = extra > 0 ? $", ... and {extra} more" : string.Empty;
            return string.Join(", ", shown) + suffix;
        }
        catch (Exception ex)
        {
            return $"(directory listing failed: {ex.Message})";
        }
    }

    /// <summary>
    ///     Builds the failure message for a disc whose PSAR extraction failed, attaching the image
    ///     geometry and the library's block-level diagnostics so the report identifies the failing
    ///     block and the inflate errors rather than only the numeric code.
    /// </summary>
    /// <param name="pbpFile">The opened PBP container.</param>
    /// <param name="disc">The disc that failed to extract.</param>
    /// <param name="binPath">Partial BIN path, used to count the blocks written before the failure.</param>
    /// <param name="error">The error code the library returned.</param>
    private static string BuildPbpFailureDetail(
        PbpFile pbpFile,
        PbpDiscInfo disc,
        string binPath,
        PbpError error
    )
    {
        var builder = new StringBuilder();
        builder
            .Append("Failed to extract disc ")
            .Append(disc.Index)
            .Append(" of ")
            .Append(pbpFile.Discs.Count)
            .Append(": ")
            .Append(error)
            .Append(" (code ")
            .Append((int)error)
            .Append("); blocks=")
            .Append(disc.BlockCount)
            .Append(", isoSize=")
            .Append(disc.IsoSize)
            .Append(", discId=")
            .Append(disc.DiscId)
            .Append(", psarOffset=0x")
            .Append(pbpFile.Header.DataPsarOffset.ToString("X", CultureInfo.InvariantCulture));

        try
        {
            if (File.Exists(binPath))
            {
                builder
                    .Append(", blocksWritten=")
                    .Append(new FileInfo(binPath).Length / PbpDiscInfo.IsoBlockSize);
            }
        }
        catch
        {
            // Diagnostics must never mask the original failure.
        }

        var detail = PbpDiagnostics.TakeDetail();
        if (!string.IsNullOrWhiteSpace(detail)) builder.Append("; ").Append(detail);

        return builder.ToString();
    }

    /// <summary>
    ///     Estimates how much space the cue/bin extraction of a PBP needs. The PBP file itself is
    ///     compressed, so its size is not a safe estimate: a 2.2 GB four-disc PBP expands to
    ///     several gigabytes of BIN files. The discs' declared ISO sizes are used when the PBP can
    ///     be opened, with the file size as fallback.
    /// </summary>
    /// <param name="inputFile">Full path of the PBP file.</param>
    /// <param name="fallbackBytes">Size to use when the PBP cannot be opened.</param>
    /// <returns>The number of bytes to reserve on the temp drive.</returns>
    private static long GetPbpExtractionSizeEstimate(string inputFile, long fallbackBytes)
    {
        try
        {
            var error = PbpFile.Open(inputFile, out var pbpFile);
            if (error == PbpError.None && pbpFile is not null)
            {
                using (pbpFile)
                {
                    long total = 0;
                    foreach (var disc in pbpFile.Discs)
                        total += disc.IsoSize;

                    if (total > 0)
                        return total > long.MaxValue - PbpExtractionMarginBytes
                            ? long.MaxValue
                            : total + PbpExtractionMarginBytes;
                }
            }
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            // Fall back to the compressed file size; the extraction itself reports the real error.
        }
        finally
        {
            // This probe is only an estimate: any failure detail it recorded on this thread must
            // not be attached to a later, unrelated report.
            PbpDiagnostics.TakeDetail();
        }

        return fallbackBytes > 0 ? fallbackBytes : 0;
    }

    /// <summary>
    ///     Returns whether the drive holding <paramref name="directory" /> has at least
    ///     <paramref name="requiredBytes" /> free. The check is skipped when the drive cannot be
    ///     queried, so an unusual filesystem does not block a conversion that might succeed.
    /// </summary>
    /// <param name="directory">Directory whose volume is checked.</param>
    /// <param name="requiredBytes">Free space required, in bytes.</param>
    /// <returns>True when the volume appears to have enough free space.</returns>
    private static bool HasFreeSpaceForTempDirectory(string directory, long requiredBytes)
    {
        return PathUtils.HasFreeSpaceForDirectory(directory, requiredBytes);
    }

    /// <summary>Extracts every disc in a PBP file to cue/bin pairs.</summary>
    /// <param name="inputFile">Full path of the PBP file.</param>
    /// <param name="outputFolder">Folder that receives the cue/bin pairs.</param>
    /// <param name="onLog">Callback that receives progress messages.</param>
    /// <param name="token">Cancellation token.</param>
    /// <returns>The extraction result, including the cue paths on success.</returns>
    private static async Task<PbpExtractionResult> ExtractPbpToCueBinAsync(
        string inputFile,
        string outputFolder,
        Action<string> onLog,
        CancellationToken token
    )
    {
        onLog($"PBPSharp: Extracting {Path.GetFileName(inputFile)}");

        try
        {
            var extractionResult = await Task.Run(
                () =>
                {
                    var error = PbpFile.Open(inputFile, out var pbpFile);
                    if (error != PbpError.None || pbpFile == null)
                    {
                        var openError = $"Failed to open PBP file: {error} (code {(int)error})";
                        var detail = PbpDiagnostics.TakeDetail();
                        if (!string.IsNullOrWhiteSpace(detail)) openError += $"; {detail}";

                        return (
                            Success: false,
                            CuePaths: new List<string>(),
                            Error: openError,
                            ErrorCode: error
                        );
                    }

                    using (pbpFile)
                    {
                        var cuePaths = new List<string>();

                        foreach (var t in pbpFile.Discs)
                        {
                            token.ThrowIfCancellationRequested();

                            var suffix = pbpFile.IsMultiDisc ? $" - Disc {t.Index}" : "";
                            var binPath = Path.Combine(
                                outputFolder,
                                $"{Path.GetFileNameWithoutExtension(inputFile)}{suffix}.bin"
                            );
                            var cuePath = Path.ChangeExtension(binPath, ".cue");

                            var extractError = t.ExtractToBinCue(binPath, cuePath, null, token);
                            if (extractError != PbpError.None)
                            {
                                return (
                                    Success: false,
                                    CuePaths: new List<string>(),
                                    Error: BuildPbpFailureDetail(
                                        pbpFile,
                                        t,
                                        binPath,
                                        extractError
                                    ),
                                    ErrorCode: extractError
                                );
                            }

                            cuePaths.Add(cuePath);
                        }

                        return (
                            Success: true,
                            CuePaths: cuePaths,
                            Error: string.Empty,
                            ErrorCode: PbpError.None
                        );
                    }
                },
                token
            );

            if (!extractionResult.Success)
            {
                onLog($"PBPSharp: Extraction failed - {extractionResult.Error}");
                return new PbpExtractionResult
                {
                    Success = false,
                    ErrorCode = extractionResult.ErrorCode,
                    Error = extractionResult.Error
                };
            }

            onLog($"PBPSharp: Extracted {extractionResult.CuePaths.Count} disc(s)");
            return new PbpExtractionResult
            {
                Success = true,
                CueFilePaths = extractionResult.CuePaths,
                OutputFolder = outputFolder
            };
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            onLog($"PBPSharp: Extraction error - {ex.Message}");
            return new PbpExtractionResult
            {
                Success = false,
                ErrorCode = PbpError.IoError,
                Error = ex.Message
            };
        }
        catch (Exception ex)
        {
            onLog($"PBPSharp: Extraction error - {ex.Message}");
            return new PbpExtractionResult
            {
                Success = false,
                ErrorCode = PbpError.CorruptFile,
                Error = ex.Message
            };
        }
    }

    /// <summary>
    ///     Samples a write-throughput counter and updates the write speed display.
    /// </summary>
    /// <param name="counter">
    ///     Counter to sample, or null to use the app's own process counter. The chdman path passes
    ///     a counter for the child process, whose writes the app's counter cannot see.
    /// </param>
    private void UpdateWriteSpeedFromPerformanceCounter(IoThroughputCounter? counter = null)
    {
        try
        {
            double writeBytesPerSec;
            lock (_performanceCounterLock)
            {
                writeBytesPerSec = (counter ?? _writeBytesCounter)?.NextValue() ?? 0;
            }

            if (writeBytesPerSec > 0) UpdateWriteSpeedDisplay(writeBytesPerSec / 1048576.0); // Convert to MB/s
        }
        catch
        {
            // Ignore performance counter errors
        }
    }

    /// <summary>Samples the read-throughput counter and updates the read speed display.</summary>
    private void UpdateReadSpeedFromPerformanceCounter()
    {
        try
        {
            double readBytesPerSec;
            lock (_performanceCounterLock)
            {
                readBytesPerSec = _readBytesCounter?.NextValue() ?? 0;
            }

            if (readBytesPerSec > 0) UpdateReadSpeedDisplay(readBytesPerSec / 1048576.0); // Convert to MB/s
        }
        catch
        {
            // ignored
        }
    }

    /// <summary>Verifies a CHD file and logs its version and SHA1.</summary>
    /// <param name="chdFile">Full path of the CHD file.</param>
    /// <param name="parentPath">Optional parent CHD for a differential child image.</param>
    /// <param name="repairHeaderHashes">
    ///     True to repair V3-V5 header hash fields when they no longer match the data (standalone
    ///     CHDs only; child CHDs are verified against their parent and never rewritten here).
    /// </param>
    /// <param name="token">Cancellation token.</param>
    /// <returns>The verification result, or <see langword="null" /> when verification threw.</returns>
    private Task<ChdResult?> VerifyChdAsync(
        string chdFile,
        string? parentPath,
        bool repairHeaderHashes,
        CancellationToken token
    )
    {
        return Task.Run<ChdResult?>(
            () =>
            {
                try
                {
                    var progress = new ChdSharpProgressLogger(LogMessage, "Verifying");
                    ChdResult result;

                    if (!string.IsNullOrWhiteSpace(parentPath))
                    {
                        result = Chd.CheckFileWithParent(
                            chdFile,
                            parentPath,
                            progress,
                            token
                        );

                        if (repairHeaderHashes)
                            LogMessage(
                                "  Header repair is skipped for child CHDs; they are verified against their parent."
                            );
                    }
                    else if (repairHeaderHashes)
                    {
                        result = Chd.CheckFileAndRepair(
                            chdFile,
                            out var repaired,
                            progress,
                            token
                        );
                        if (repaired)
                            LogMessage("  Repaired CHD header hash fields.");
                    }
                    else
                    {
                        using var stream = File.OpenRead(chdFile);
                        result = Chd.CheckFile(
                            stream,
                            Path.GetFileName(chdFile),
                            true,
                            progress,
                            token
                        );
                    }

                    if (result.IsSuccess)
                    {
                        LogMessage($"  V{result.Version} - SHA1: {result.Sha1Hex}");
                        return result;
                    }

                    if (result.Error == ChdError.Chderrrequiresparent)
                    {
                        LogMessage(
                            "  Error: this is a child CHD. Select its parent CHD (or place the parent in the same folder) and verify again."
                        );
                    }
                    else if (result.Error == ChdError.Chderrdecompressionerror)
                    {
                        LogMessage(
                            "  Error: Decompression failed - the decompressed data does not match the SHA-1/MD5 hashes stored in the CHD header. The file is corrupt or was modified after it was created; re-create it from a known-good source."
                        );
                        var detail = ChdSharpLoggerFactory.TakeLastWarning();
                        if (!string.IsNullOrWhiteSpace(detail)) LogMessage($"  Detail: {detail}");
                    }
                    else
                    {
                        LogMessage($"  Error: {result.Error.GetMessage()}");
                    }

                    return result;
                }
                catch (OperationCanceledException)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    LogMessage($"  Verification error: {ex.Message}");
                    return null;
                }
            },
            token
        );
    }

    /// <summary>
    ///     Writes the checksum report for a verified CHD next to it. A report failure is reported
    ///     as a warning and never fails the verification.
    /// </summary>
    /// <param name="chdFile">Full path of the verified CHD.</param>
    /// <param name="parentPath">Optional parent CHD for a differential child image.</param>
    /// <param name="token">Cancellation token.</param>
    private async Task WriteChecksumReportAsync(
        string chdFile,
        string? parentPath,
        CancellationToken token
    )
    {
        try
        {
            var progress = new ChdSharpProgressLogger(LogMessage, "Hashing");
            var reportPath = await Task.Run(
                () => ChdChecksumReport.Write(chdFile, parentPath, progress, token),
                token
            );
            LogMessage($"  Checksums written: {Path.GetFileName(reportPath)}");
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            LogWarning(
                $" Could not write the checksum report for '{Path.GetFileName(chdFile)}': {ex.Message}"
            );
        }
    }

    /// <summary>Resets the operation statistics, timer and progress display.</summary>
    private void ResetOperationStats()
    {
        _totalFilesProcessed = 0;
        _processedOkCount = 0;
        _failedCount = 0;
        _conversionSourceBytes = 0;
        _conversionOutputBytes = 0;
        _conversionDeleteOriginals = false;
        _conversionFailedInputs.Clear();
        _operationTimer.Reset();
        UpdateStatsDisplay();
        UpdateProcessingTimeDisplay();
        ResetSpeedCounters();
        ClearProgressDisplay();
    }

    /// <summary>
    ///     Starts the operation stopwatch and the one-second UI tick that keeps the elapsed-time
    ///     stat card counting while the operation runs.
    /// </summary>
    private void StartOperationTimer()
    {
        _operationTimer.Restart();
        _elapsedTimeTimer.Start();
    }

    /// <summary>Updates the total, success and failed counters in the UI.</summary>
    private void UpdateStatsDisplay()
    {
        _ = Dispatcher.UIThread.InvokeAsync(() =>
        {
            TotalFilesValue.Text = $"{_totalFilesProcessed}";
            SuccessValue.Text = $"{_processedOkCount}";
            FailedValue.Text = $"{_failedCount}";
        });
    }

    /// <summary>Updates the elapsed processing time in the UI.</summary>
    private void UpdateProcessingTimeDisplay()
    {
        _ = Dispatcher.UIThread.InvokeAsync(() =>
            ProcessingTimeValue.Text = $@"{_operationTimer.Elapsed:hh\:mm\:ss}"
        );
    }

    /// <summary>Updates the write speed label and status message.</summary>
    /// <param name="speed">Speed in megabytes per second.</param>
    private void UpdateWriteSpeedDisplay(double speed)
    {
        _ = Dispatcher.UIThread.InvokeAsync(() =>
        {
            // Update the actual label
            SpeedValue.Text = $"{speed:F1} MB/s";

            if (speed > 0 && !StartConversionButton.IsEnabled) StatusBarMessage.Text = "Converting...";
        });
    }

    /// <summary>Updates the read speed label and status message for the active operation.</summary>
    /// <param name="speed">Speed in megabytes per second.</param>
    private void UpdateReadSpeedDisplay(double speed)
    {
        _ = Dispatcher.UIThread.InvokeAsync(() =>
        {
            SpeedValue.Text = $"{speed:F1} MB/s";
            StatusBarMessage.Text = speed switch
            {
                > 0 when string.Equals(_activeOperation, "Extraction", StringComparison.Ordinal) =>
                    "Extracting...",
                > 0 when string.Equals(_activeOperation, "Verification", StringComparison.Ordinal) =>
                    "Verifying...",
                _ => StatusBarMessage.Text
            };
        });
    }

    /// <summary>Updates the progress bar and text for the file currently being processed.</summary>
    /// <param name="completedCount">Number of finished files.</param>
    /// <param name="tot">Total number of files.</param>
    /// <param name="name">Name of the file being processed.</param>
    /// <param name="verb">Verb describing the operation.</param>
    private void UpdateProgressDisplay(int completedCount, int tot, string name, string verb)
    {
        _ = Dispatcher.UIThread.InvokeAsync(() =>
        {
            // If we haven't finished all files, show the next one in the text (completed + 1)
            var displayIndex = Math.Min(completedCount + 1, tot);
            ProgressText.Text =
                completedCount < tot
                    ? $"{verb} {displayIndex}/{tot}: {name}"
                    : $"{verb} process complete.";

            ProgressBar.IsIndeterminate = false;
            ProgressBar.Value = completedCount;
            ProgressBar.Maximum = tot > 0 ? tot : 1;
            ProgressText.IsVisible = true;
            ProgressBar.IsVisible = true;
        });
    }

    /// <summary>Hides the progress bar and clears the progress text.</summary>
    private void ClearProgressDisplay()
    {
        _ = Dispatcher.UIThread.InvokeAsync(() =>
        {
            ProgressBar.Value = 0;
            ProgressBar.IsVisible = false;
            ProgressText.Text = "";
            ProgressText.IsVisible = false;
        });
    }

    /// <summary>
    ///     Deletes the source files of a successfully converted game, including those referenced by its
    ///     descriptor.
    /// </summary>
    /// <param name="inputFile">Full path of the descriptor or image.</param>
    /// <param name="inputFolder">Root of the conversion input folder; referenced files outside it are kept.</param>
    /// <param name="token">Cancellation token.</param>
    private async Task DeleteOriginalGameFilesAsync(
        string inputFile,
        string inputFolder,
        CancellationToken token
    )
    {
        try
        {
            var files = new List<string>();
            var ext = Path.GetExtension(inputFile);
            if (ext.Equals(FileExtensions.Cue, StringComparison.OrdinalIgnoreCase))
            {
                files.AddRange(
                    await GameFileParser.GetReferencedFilesFromCueAsync(
                        inputFile,
                        LogMessage,
                        token
                    )
                );
            }
            else if (ext.Equals(FileExtensions.Gdi, StringComparison.OrdinalIgnoreCase))
            {
                files.AddRange(
                    await GameFileParser.GetReferencedFilesFromGdiAsync(
                        inputFile,
                        LogMessage,
                        token
                    )
                );
            }
            else if (ext.Equals(FileExtensions.Toc, StringComparison.OrdinalIgnoreCase))
            {
                files.AddRange(
                    await GameFileParser.GetReferencedFilesFromTocAsync(
                        inputFile,
                        LogMessage,
                        token
                    )
                );
            }
            else if (ext.Equals(FileExtensions.Ccd, StringComparison.OrdinalIgnoreCase))
            {
                try
                {
                    var disc = CcdConverter.Parse(inputFile);
                    if (disc.ImgFilePath != null)
                        files.Add(disc.ImgFilePath);
                    if (disc.SubFilePath != null)
                        files.Add(disc.SubFilePath);
                }
                catch
                {
                    /* ignore parse errors, just delete what we can */
                }

                var cdtPath = Path.ChangeExtension(inputFile, ".cdt");
                if (File.Exists(cdtPath))
                    files.Add(cdtPath);
            }

            await TryDeleteReferencedFileAsync(inputFile, "game file", inputFolder, token);

            foreach (var f in files.Distinct(StringComparer.Ordinal))
                await TryDeleteReferencedFileAsync(f, "game file", inputFolder, token);
        }
        catch (Exception ex)
        {
            LogError($"Delete error: {ex.Message}", ex);
        }
    }

    /// <summary>
    ///     Rewrites <paramref name="filePath" /> without its UTF-8 BOM when present. chdman's cue parser
    ///     does not skip a BOM (the first token becomes "\uFEFFFILE", so the FILE directive is never
    ///     parsed and chdman reports "couldn't find bin file []"). Best effort — failures are ignored
    ///     so the real conversion error still surfaces.
    /// </summary>
    internal static async Task StripUtf8BomIfPresentAsync(string filePath, CancellationToken token)
    {
        try
        {
            var bytes = await File.ReadAllBytesAsync(filePath, token).ConfigureAwait(false);
            if (bytes is [0xEF, 0xBB, 0xBF, ..])
                await File.WriteAllBytesAsync(filePath, bytes[3..], token).ConfigureAwait(false);
        }
        catch
        {
            // best effort — the conversion will surface the real error otherwise
        }
    }

    /// <summary>Copies a file with exponential-backoff retries for transient I/O failures.</summary>
    /// <param name="source">Source file path.</param>
    /// <param name="dest">Destination file path.</param>
    /// <param name="token">Cancellation token.</param>
    /// <returns>A task that completes when the copy has finished.</returns>
    private static async Task CopyFileWithRetryAsync(
        string source,
        string dest,
        CancellationToken token
    )
    {
        const int baseDelayMs = 500;

        for (var attempt = 0; attempt < MaxFileOperationRetries; attempt++)
        {
            token.ThrowIfCancellationRequested();

            try
            {
                await Task.Run(() => File.Copy(source, dest, true), token);
                return;
            }
            catch (IOException ex)
                when (attempt < MaxFileOperationRetries - 1
                      && !IsDiskSpaceException(ex)
                      && !IsCrcErrorException(ex)
                     )
            {
                await Task.Delay(baseDelayMs * (1 << attempt), token);
            }
        }
    }

    /// <summary>
    ///     Determines whether the given exception represents an operation cancellation
    ///     (either user-requested or timeout-based).
    /// </summary>
    /// <param name="ex">The exception to check.</param>
    /// <returns><c>true</c> if the exception is an <see cref="OperationCanceledException" />; otherwise, <c>false</c>.</returns>
    internal static bool IsCancellationException(Exception ex)
    {
        return ex is OperationCanceledException;
    }

    /// <summary>
    ///     Determines whether the given exception indicates a disk-full condition
    ///     by checking the Windows error codes ERROR_DISK_FULL (0x80070070) or ERROR_SEM_TIMEOUT (0x80070079).
    /// </summary>
    /// <param name="ex">The exception to check.</param>
    /// <returns>
    ///     <c>true</c> if the exception is an <see cref="IOException" /> with a disk-full HRESULT; otherwise,
    ///     <c>false</c>.
    /// </returns>
    internal static bool IsDiskSpaceException(Exception ex)
    {
        // HResult 0x80070070 = ERROR_DISK_FULL, 0x80070079 = ERROR_SEM_TIMEOUT (can indicate disk issues)
        return ex is IOException { HResult: -2147024784 or -2147024775 };
    }

    /// <summary>
    ///     Determines whether the given exception indicates a CRC (cyclic redundancy check) error,
    ///     typically caused by corrupted files or failing storage media.
    ///     Checks for Windows error code ERROR_CRC (0x80070017) and relevant message keywords.
    /// </summary>
    /// <param name="ex">The exception to check.</param>
    /// <returns><c>true</c> if the exception indicates a CRC error; otherwise, <c>false</c>.</returns>
    internal static bool IsCrcErrorException(Exception ex)
    {
        // HResult 0x80070017 = ERROR_CRC (cyclic redundancy check)
        // Also check message as fallback for cases where HResult may differ
        return ex is IOException
               && (
                   ex.HResult == -2147024873
                   || ex.Message.Contains(
                       "cyclic redundancy check",
                       StringComparison.OrdinalIgnoreCase
                   )
                   || ex.Message.Contains("data error", StringComparison.OrdinalIgnoreCase)
               );
    }

    /// <summary>
    ///     Determines whether the given exception indicates data corruption in an archive or
    ///     compressed file, checking for known SharpCompress corruption exception types and
    ///     standard .NET corruption-related exceptions.
    /// </summary>
    /// <param name="ex">The exception to check.</param>
    /// <returns><c>true</c> if the exception type indicates data corruption; otherwise, <c>false</c>.</returns>
    internal static bool IsCorruptionException(Exception ex)
    {
        return ex
                   is InvalidDataException
                   or IndexOutOfRangeException
                   or NullReferenceException
                   or CryptographicException
               || ex.GetType().FullName
                   is "SharpCompress.Common.IncompleteArchiveException"
                   or "SharpCompress.Common.ArchiveOperationException"
                   or "SharpCompress.Common.InvalidFormatException"
                   or "SharpCompress.Compressors.LZMA.DataErrorException";
    }

    /// <summary>Returns whether chdman's error output indicates a disk-full condition.</summary>
    /// <param name="errorOutput">Captured chdman error output.</param>
    /// <returns>True when the output mentions a lack of disk space.</returns>
    private static bool IsDiskSpaceError(string? errorOutput)
    {
        if (string.IsNullOrEmpty(errorOutput))
            return false;

        return errorOutput.Contains("not enough space", StringComparison.OrdinalIgnoreCase)
               || errorOutput.Contains("not enough disk space", StringComparison.OrdinalIgnoreCase)
               || errorOutput.Contains("disk full", StringComparison.OrdinalIgnoreCase)
               || errorOutput.Contains("no space left", StringComparison.OrdinalIgnoreCase)
               || errorOutput.Contains("insufficient disk space", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Returns whether chdman's error output indicates an I/O error.</summary>
    /// <param name="errorOutput">Captured chdman error output.</param>
    /// <returns>True when the output mentions an I/O failure.</returns>
    private static bool IsIoError(string? errorOutput)
    {
        if (string.IsNullOrEmpty(errorOutput))
            return false;

        return errorOutput.Contains("Input/output error", StringComparison.OrdinalIgnoreCase)
               || errorOutput.Contains("I/O error", StringComparison.OrdinalIgnoreCase)
               || errorOutput.Contains("read error", StringComparison.OrdinalIgnoreCase)
               || errorOutput.Contains("write error", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Returns whether chdman's error output indicates a permission error.</summary>
    /// <param name="errorOutput">Captured chdman error output.</param>
    /// <returns>True when the output mentions denied access.</returns>
    internal static bool IsPermissionError(string? errorOutput)
    {
        if (string.IsNullOrEmpty(errorOutput))
            return false;

        return errorOutput.Contains("Permission denied", StringComparison.OrdinalIgnoreCase)
               || errorOutput.Contains("Access denied", StringComparison.OrdinalIgnoreCase)
               || errorOutput.Contains("UnauthorizedAccess", StringComparison.OrdinalIgnoreCase)
               || errorOutput.Contains(
                   "A required privilege is not held by the client",
                   StringComparison.OrdinalIgnoreCase
               );
    }

    /// <summary>
    ///     True when chdman failed to open its output file
    ///     (<c>Error creating CHD file (...)</c>). The message does not identify the cause: chdman
    ///     maps a missing directory, an invalid name, a removed drive and some reparse-point or
    ///     cloud-folder quirks to the same line, so the caller retries in a safe temporary folder
    ///     before reporting it.
    /// </summary>
    /// <param name="errorOutput">Captured chdman error output.</param>
    /// <returns>True when chdman could not create its output file.</returns>
    internal static bool IsChdmanOutputCreationError(string? errorOutput)
    {
        return errorOutput?.Contains("Error creating CHD file", StringComparison.OrdinalIgnoreCase)
               == true;
    }

    /// <summary>
    ///     True when chdman reports a Win32 "device does not exist" class of failure, which means the
    ///     source or output drive disappeared mid-conversion (an unplugged USB drive, a dropped network
    ///     share, or a removed virtual drive) rather than the disc image being at fault.
    /// </summary>
    internal static bool IsMissingDeviceError(string? errorOutput)
    {
        if (string.IsNullOrEmpty(errorOutput))
            return false;

        return errorOutput.Contains(
                   "A device which does not exist was specified",
                   StringComparison.OrdinalIgnoreCase
               )
               || errorOutput.Contains("The device is not ready", StringComparison.OrdinalIgnoreCase)
               || errorOutput.Contains(
                   "The system cannot find the drive specified",
                   StringComparison.OrdinalIgnoreCase
               );
    }

    /// <summary>
    ///     Probes the output folder once by creating and deleting a uniquely named file. Returns false
    ///     only on a definitive access denial; other probe failures (transient locks, network quirks)
    ///     return true so a flaky probe never blocks a batch that would in fact have worked.
    /// </summary>
    private static bool IsOutputFolderWritable(string outputFolder)
    {
        var probePath = Path.Combine(outputFolder, $".write_test_{Guid.NewGuid():N}.tmp");
        try
        {
            File.WriteAllText(probePath, string.Empty);
            return true;
        }
        catch (UnauthorizedAccessException)
        {
            return false;
        }
        catch (SecurityException)
        {
            return false;
        }
        catch
        {
            return true;
        }
        finally
        {
            try
            {
                if (File.Exists(probePath))
                    File.Delete(probePath);
            }
            catch
            {
                // ignored - a leftover zero-byte probe file is harmless
            }
        }
    }

    /// <summary>
    ///     Logs a warning when the output or temp drive has less free space than the batch may need.
    ///     The file-size scan and drive queries run off the UI thread because a slow or disconnected
    ///     volume can block for several seconds.
    /// </summary>
    /// <param name="outputFolder">Root of the output folder.</param>
    /// <param name="filesToProcess">Files that will be processed.</param>
    /// <param name="isConversion">True for conversion, false for extraction.</param>
    /// <param name="token">Cancellation token.</param>
    private async Task CheckDiskSpaceAsync(
        string outputFolder,
        string[] filesToProcess,
        bool isConversion,
        CancellationToken token
    )
    {
        await Task.Run(
                () =>
                {
                    try
                    {
                        var outputRoot = Path.GetPathRoot(Path.GetFullPath(outputFolder));
                        if (string.IsNullOrEmpty(outputRoot))
                            return;

                        var driveInfo = new DriveInfo(outputRoot);
                        if (driveInfo.DriveType == DriveType.Network || !driveInfo.IsReady)
                            return;

                        var availableGb =
                            driveInfo.AvailableFreeSpace / (1024.0 * 1024.0 * 1024.0);
                        var totalInputSize = 0L;
                        foreach (var file in filesToProcess)
                        {
                            token.ThrowIfCancellationRequested();
                            try
                            {
                                totalInputSize += new FileInfo(file).Length;
                            }
                            catch (Exception ex) when (ex is not OutOfMemoryException)
                            {
                                /* skip inaccessible files */
                            }
                        }

                        var totalInputGb = totalInputSize / (1024.0 * 1024.0 * 1024.0);

                        if (isConversion)
                        {
                            // CHD compression typically reduces size, but warn if available space < 50% of input
                            if (availableGb < totalInputGb * 0.5)
                            {
                                LogMessage(
                                    $" Output drive ({outputRoot.TrimEnd('\\')}) has {availableGb:F1} GB free, input files total {totalInputGb:F1} GB."
                                );
                                LogMessage(
                                    "         CHD compression usually reduces file size, but you may run out of disk space."
                                );
                            }
                        }
                        else
                        {
                            // Extraction: output can be larger than CHD input
                            if (availableGb < totalInputGb)
                            {
                                LogMessage(
                                    $" Output drive ({outputRoot.TrimEnd('\\')}) has {availableGb:F1} GB free, CHD files total {totalInputGb:F1} GB."
                                );
                                LogMessage(
                                    "         Extracted files are typically larger than CHD files. You may run out of disk space."
                                );
                            }
                        }

                        // Also check temp drive if conversion (temp files are created)
                        if (isConversion)
                        {
                            var tempRoot = Path.GetPathRoot(Path.GetTempPath());
                            if (
                                !string.IsNullOrEmpty(tempRoot)
                                && !string.Equals(
                                    tempRoot,
                                    outputRoot,
                                    StringComparison.OrdinalIgnoreCase
                                )
                            )
                            {
                                var tempDrive = new DriveInfo(tempRoot);
                                if (
                                    tempDrive.DriveType != DriveType.Network
                                    && tempDrive.IsReady
                                )
                                {
                                    var tempFreeGb =
                                        tempDrive.AvailableFreeSpace
                                        / (1024.0 * 1024.0 * 1024.0);
                                    if (tempFreeGb < totalInputGb)
                                    {
                                        LogMessage(
                                            $" Temp drive ({tempRoot.TrimEnd('\\')}) has {tempFreeGb:F1} GB free, input files total {totalInputGb:F1} GB."
                                        );
                                        LogMessage(
                                            "         Temporary files are created during conversion. You may run out of disk space."
                                        );
                                    }
                                }
                            }
                        }
                    }
                    catch (OperationCanceledException)
                    {
                        throw;
                    }
                    catch (Exception ex) when (ex is not OutOfMemoryException)
                    {
                        // Best effort - don't fail the operation if disk check itself fails
                    }
                },
                token
            )
            .ConfigureAwait(false);
    }

    /// <summary>Deletes a file with retries and logs the result.</summary>
    /// <param name="path">Full path of the file.</param>
    /// <param name="desc">Description used in log messages.</param>
    /// <param name="token">Cancellation token.</param>
    /// <returns>A task that completes when the delete attempt has finished.</returns>
    private async Task TryDeleteFileAsync(string path, string desc, CancellationToken token)
    {
        Exception? finalFailure = null;
        var deleted = await RetryingFileOperations.TryDeleteAsync(
            path,
            token,
            attempt =>
            {
                if (attempt >= 2)
                    KillChdmanProcesses();
            },
            onFinalFailure: ex => finalFailure = ex
        );

        if (deleted)
            LogMessage($"Deleted {desc}: {Path.GetFileName(path)}");
        else
            LogWarning(
                $" Could not delete {desc}: {path} - {RetryingFileOperations.DescribeDeleteFailure(finalFailure)}. "
                    + "This does not affect the result; close any program using the file, unmount it, or delete it manually."
            );
    }

    /// <summary>
    ///     Deletes a file referenced by a descriptor only when it lives inside the batch's input
    ///     folder. A descriptor can name a path anywhere ("..\..\other\game.bin", an absolute path),
    ///     and deleting outside the folder the user chose would destroy files the batch never owned.
    /// </summary>
    /// <param name="path">Full path of the referenced file.</param>
    /// <param name="desc">Description used in log messages.</param>
    /// <param name="inputFolder">Root of the conversion input folder.</param>
    /// <param name="token">Cancellation token.</param>
    /// <returns>A task that completes when the delete attempt has finished.</returns>
    private async Task TryDeleteReferencedFileAsync(
        string path,
        string desc,
        string inputFolder,
        CancellationToken token
    )
    {
        if (!PathUtils.IsSameOrInsideDirectory(inputFolder, path))
        {
            LogMessage(
                $" Skipping delete of {Path.GetFileName(path)} ({desc}) - it is outside the input folder."
            );
            return;
        }

        await TryDeleteFileAsync(path, desc, token);
    }

    /// <summary>Process names (without extension) of the bundled chdman builds.</summary>
    private static readonly string[] ChdmanProcessNames = ["chdman", "chdman_arm64"];

    /// <summary>Process names (without extension) of every bundled tool, across architectures.</summary>
    private static readonly string[] OrphanedToolProcessNames =
    [
        "chdman",
        "chdman_arm64",
        "7za",
        "7za_arm64",
        "7zz"
    ];

    /// <summary>Kills any chdman processes other than the current process.</summary>
    private static void KillChdmanProcesses()
    {
        KillProcessesByName(ChdmanProcessNames);
    }

    /// <summary>
    ///     Kills running processes with one of <paramref name="processNames" /> only when their
    ///     executable lives in this application's own directory. This cleans up leftovers from
    ///     this app without touching unrelated chdman/7-Zip processes elsewhere on the machine.
    /// </summary>
    /// <param name="processNames">Process names without extension.</param>
    private static void KillProcessesByName(string[] processNames)
    {
        try
        {
            var currentPid = Environment.ProcessId;
            var comparison = OperatingSystem.IsWindows()
                ? StringComparison.OrdinalIgnoreCase
                : StringComparison.Ordinal;
            var applicationDirectory =
                Path.TrimEndingDirectorySeparator(Path.GetFullPath(AppContext.BaseDirectory))
                + Path.DirectorySeparatorChar;

            foreach (var processName in processNames)
            {
                try
                {
                    foreach (var process in Process.GetProcessesByName(processName))
                    {
                        try
                        {
                            if (process.Id == currentPid) continue;

                            var executablePath = process.MainModule?.FileName;
                            if (
                                string.IsNullOrWhiteSpace(executablePath)
                                || !Path.GetFullPath(executablePath)
                                    .StartsWith(applicationDirectory, comparison)
                            )
                            {
                                continue;
                            }

                            process.Kill(true);
                            process.WaitForExit(3000);
                        }
                        catch
                        {
                            // Process already exited or access denied.
                        }
                    }
                }
                catch
                {
                    // Process name not found or access denied.
                }
            }
        }
        catch
        {
            // Best-effort cleanup.
        }
    }

    /// <summary>
    ///     Deletes a directory with retries, clearing read-only attributes first and logging the result.
    /// </summary>
    /// <param name="path">Full path of the directory.</param>
    /// <param name="desc">Description used in log messages.</param>
    /// <param name="token">Cancellation token.</param>
    /// <returns>A task that completes when the delete attempt has finished.</returns>
    private async Task TryDeleteDirectoryAsync(string path, string desc, CancellationToken token)
    {
        for (var attempt = 0; attempt < MaxFileOperationRetries; attempt++)
        {
            try
            {
                await Task.Run(
                    () =>
                    {
                        // Files staged into temp dirs can carry the ReadOnly attribute (copied
                        // from read-only sources or set by other tools); Directory.Delete
                        // refuses those and reports "access denied" naming the file itself.
                        // Clear the attributes first so the real delete can proceed.
                        ClearDirectoryAttributes(path);
                        Directory.Delete(path, true);
                    },
                    token
                );
                PathUtils.TryDeleteEmptyTempParent(path);
                return;
            }
            catch (DirectoryNotFoundException)
            {
                LogMessage($"{desc} already deleted: {Path.GetFileName(path)}");
                return;
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch when (attempt < MaxFileOperationRetries - 1)
            {
                await Task.Delay(500 * (attempt + 1), token);
            }
            catch
            {
                // Final attempt failed. Cleanup is best effort: rethrowing here would abort
                // the whole run and report an app bug for what is a leftover temp folder the
                // OS will happily reclaim later.
                break;
            }
        }

        LogWarning($"Could not delete {desc}: {Path.GetFileName(path)}");
    }

    /// <summary>Clears the read-only attribute on every file and directory under a path before deletion.</summary>
    /// <param name="path">Root directory to clear.</param>
    private static void ClearDirectoryAttributes(string path)
    {
        try
        {
            foreach (
                var file in Directory.EnumerateFiles(
                    path,
                    "*",
                    SearchOption.AllDirectories
                )
            )
            {
                try
                {
                    File.SetAttributes(file, FileAttributes.Normal);
                }
                catch
                {
                    // ignored - the delete attempt reports the real cause
                }
            }

            // Read-only directories also make Directory.Delete fail; clear them, including
            // the root itself, so nothing the delete touches can stay protected.
            var directoriesToClear = new List<string> { path };
            try
            {
                directoriesToClear.AddRange(
                    Directory.EnumerateDirectories(
                        path,
                        "*",
                        SearchOption.AllDirectories
                    )
                );
            }
            catch
            {
                // ignored - the files above were cleared and the delete attempt reports the rest
            }

            foreach (var directory in directoriesToClear)
            {
                try
                {
                    File.SetAttributes(directory, FileAttributes.Normal);
                }
                catch
                {
                    // ignored - the delete attempt reports the real cause
                }
            }
        }
        catch
        {
            // ignored
        }
    }

    /// <summary>Deletes a subfolder when it is empty, unless it is the input folder itself.</summary>
    /// <param name="subfolderPath">Folder to delete when empty.</param>
    /// <param name="inputFolder">Root of the input folder, which is never deleted.</param>
    /// <param name="token">Cancellation token.</param>
    /// <returns>A task that completes when the delete attempt has finished.</returns>
    private async Task TryDeleteEmptySubfolderAsync(
        string subfolderPath,
        string inputFolder,
        CancellationToken token
    )
    {
        try
        {
            // Don't delete the root input folder
            if (
                string.Equals(
                    Path.GetFullPath(subfolderPath),
                    Path.GetFullPath(inputFolder),
                    StringComparison.OrdinalIgnoreCase
                )
            )
            {
                return;
            }

            if (
                Directory.Exists(subfolderPath)
                && !Directory.EnumerateFileSystemEntries(subfolderPath).Any()
            )
            {
                await Task.Run(() => Directory.Delete(subfolderPath, false), token);
                LogMessage($"Deleted empty folder: {Path.GetFileName(subfolderPath)}");
            }
        }
        catch
        {
            // Ignore folder deletion errors
        }
    }

    /// <summary>Reloads the active tab's file list when the search-subfolders option changes.</summary>
    private void SearchSubfoldersCheckBox_Changed(object sender, RoutedEventArgs e)
    {
        if (IsLoaded) RefreshFileListForActiveTab();
    }

    /// <summary>Clears the force-DVD and PSP options when force-CD is checked.</summary>
    private void ForceCreateCdCheckBox_IsCheckedChanged(object? sender, RoutedEventArgs e)
    {
        // Only react to the box becoming checked: IsCheckedChanged also fires when it is
        // unchecked, and clearing the other box then would undo the user's selection.
        if (ForceCreateCdCheckBox.IsChecked == true)
        {
            ForceCreateDvdCheckBox.IsChecked = false;
            PspHunkSizeCheckBox.IsChecked = false;
        }
    }

    /// <summary>Clears the force-CD option when force-DVD is checked.</summary>
    private void ForceCreateDvdCheckBox_IsCheckedChanged(object? sender, RoutedEventArgs e)
    {
        if (ForceCreateDvdCheckBox.IsChecked == true)
        {
            ForceCreateCdCheckBox.IsChecked = false;
        }
        else if (PspHunkSizeCheckBox.IsChecked == true)
        {
            PspHunkSizeCheckBox.IsChecked = false;
        }
    }

    /// <summary>Forces DVD mode when the PSP 2048-byte hunk option is checked.</summary>
    private void PspHunkSizeCheckBox_IsCheckedChanged(object? sender, RoutedEventArgs e)
    {
        if (PspHunkSizeCheckBox.IsChecked == true)
        {
            ForceCreateCdCheckBox.IsChecked = false;
            ForceCreateDvdCheckBox.IsChecked = true;
        }
    }

    /// <summary>Logs the operation result summary and awaits the completion message box.</summary>
    /// <param name="op">Name of the operation.</param>
    private async Task LogOperationSummaryAsync(string op)
    {
        var verb = _wasCancelled ? "canceled" : "completed";
        LogMessage(
            $"--- {op} {verb}. Total: {_totalFilesProcessed}, OK: {_processedOkCount}, Failed: {_failedCount}"
        );
        UpdateStatusBarMessage($"{op} {verb}" + (_failedCount > 0 ? " with errors" : ""));

        var summary =
            $"{op} {verb}.\nTotal: {_totalFilesProcessed}\nOK: {_processedOkCount}\nFailed: {_failedCount}";

        if (
            string.Equals(op, "Conversion", StringComparison.Ordinal)
            && _conversionSourceBytes > 0
        )
        {
            // Recompute here so a cancelled batch reports only the CHDs that actually exist,
            // instead of the zero left by the loop's early exit.
            _conversionOutputBytes = GetProducedChdBytes();
            var savedBytes = _conversionSourceBytes - _conversionOutputBytes;
            summary +=
                $"\n\nConverted source: {ChdExplorerItem.FormatSize((ulong)_conversionSourceBytes)}"
                + $"\nCHD output: {ChdExplorerItem.FormatSize((ulong)_conversionOutputBytes)}";

            if (_conversionOutputBytes == 0)
            {
                const string noOutputNotice =
                    "No CHD output was produced, so the source files still occupy their original space.";
                LogMessage($" {noOutputNotice}");
                summary += $"\n\n{noOutputNotice}";
            }
            else
            {
                summary +=
                    $"\n{ConversionReport.FormatSavings(_conversionSourceBytes, _conversionOutputBytes)}";
            }

            if (_conversionOutputBytes > 0 && savedBytes <= 0)
            {
                var explanation =
                    _conversionCompressionPreset == ChdCompressionPreset.Uncompressed
                        ? "The 'Uncompressed (none)' compression preset is selected, so the CHD "
                            + "stores the image without compression. Choose Default or Smallest to "
                            + "let the encoder compress it."
                        : "The CHD output is not smaller than the source. CHD stores the image data and "
                            + "compresses it, but it cannot shrink data that is already compressed (PBP, "
                            + "CSO, ISZ, ECM or an archive) or an image whose payload is largely incompressible.";
                LogMessage($" {explanation}");
                summary += $"\n\n{explanation}";
            }
            else if (_conversionOutputBytes > 0 && !_conversionDeleteOriginals)
            {
                const string keptNotice =
                    "The source files were kept. Enable 'Delete originals after a successful "
                    + "conversion' (or remove the sources manually) to actually reclaim the space.";
                LogMessage($" {keptNotice}");
                summary += $"\n\n{keptNotice}";
            }
        }

        if (
            string.Equals(op, "Conversion", StringComparison.Ordinal)
            && _conversionFailedInputs.Count > 0
        )
        {
            var failedNotice =
                $"{_conversionFailedInputs.Count} failed file(s) are marked 'Failed' in the list; "
                + "the Reason column shows why each one failed. Use 'Select Failed' to retry only "
                + "those, 'Move Failed' to set them aside, or see 'failed-conversions.txt' in "
                + "the output folder for the full list with reasons.";
            LogMessage($" {failedNotice}");
            summary += $"\n\n{failedNotice}";
        }

        await ShowMessageBoxAsync(
            summary,
            "Complete",
            MessageBoxButton.Ok,
            _failedCount > 0 ? MessageBoxImage.Warning : MessageBoxImage.Information
        );
    }

    /// <summary>Shows a message box owned by this window.</summary>
    /// <param name="msg">Message text.</param>
    /// <param name="title">Window title.</param>
    /// <param name="btns">Buttons to show.</param>
    /// <param name="icon">Icon to show.</param>
    /// <returns>The result chosen by the user.</returns>
    private Task<MessageBoxResult> ShowMessageBoxAsync(
        string msg,
        string title,
        MessageBoxButton btns,
        MessageBoxImage icon
    )
    {
        return MessageBox.ShowAsync(this, msg, title, btns, icon);
    }

    /// <summary>Shows an error message box on the UI thread.</summary>
    /// <param name="msg">Error message text.</param>
    private void ShowError(string msg)
    {
        _ = Dispatcher.UIThread.InvokeAsync(() =>
            _ = MessageBox.ShowAsync(
                this,
                msg,
                "Error",
                MessageBoxButton.Ok,
                MessageBoxImage.Error
            )
        );
    }

    /// <summary>
    ///     Prompts the user about an available update, downloads and installs it automatically when
    ///     possible, and falls back to the release page for installation types that cannot
    ///     self-update. Invoked by <see cref="UpdateService" /> when a newer GitHub release is
    ///     detected; the callback may arrive on a background thread, so the UI work is marshalled
    ///     explicitly.
    /// </summary>
    /// <param name="release">The detected release.</param>
    /// <returns>A task that completes when the prompt has been handled.</returns>
    private async Task ShowUpdatePromptAsync(GitHubRelease release)
    {
        await Dispatcher.UIThread.InvokeAsync(() => ShowUpdatePromptCoreAsync(release));
    }

    /// <summary>
    ///     Prompts the user to automatically install an available update, or offers the manual
    ///     download page when this installation cannot update itself.
    /// </summary>
    /// <param name="release">The detected release.</param>
    /// <returns>A task that completes when the prompt has been handled.</returns>
    private async Task ShowUpdatePromptCoreAsync(GitHubRelease release)
    {
        var platform = UpdatePlatformInfo.DetectCurrent();
        if (
            !UpdatePackageSelector.TrySelect(release, platform, out var plan, out var selectionError)
            || plan is null
        )
        {
            LogMessage($"Automatic update unavailable: {selectionError}");
            await PromptForManualUpdateAsync(release, selectionError);
            return;
        }

        var remoteVersionString = UpdateService.ParseVersionFromTag(release.TagName);
        var result = await MessageBox.ShowAsync(
            this,
            $"A new version ({remoteVersionString}) of {AppConfig.ApplicationName} is available!\n\nWould you like to download and install it now? {AppConfig.ApplicationName} will restart automatically.",
            "New Version Available",
            MessageBoxButton.YesNo,
            MessageBoxImage.Information
        );

        if (result != MessageBoxResult.Yes) return;

        if (Interlocked.CompareExchange(ref _operationRunningState, 0, 0) != 0)
        {
            await MessageBox.ShowAsync(
                this,
                "Another operation is currently running. Finish or cancel it before installing the update.",
                "Update Unavailable",
                MessageBoxButton.Ok,
                MessageBoxImage.Information
            );
            return;
        }

        PreparedUpdate? prepared = null;
        var scheduled = false;
        var operationAcquired = false;
        try
        {
            SetControlsState(false);
            operationAcquired = true;

            var sizeText =
                plan.Asset.Size > 0
                    ? $" ({ChdExplorerItem.FormatSize((ulong)plan.Asset.Size)})"
                    : string.Empty;
            LogMessage($"Downloading update {plan.Asset.Name}{sizeText}...");
            UpdateStatusBarMessage("Downloading update...");

            var progress = new Progress<UpdateInstallProgress>(UpdateInstallProgressChanged);
            prepared = await _updateInstallerService.PrepareUpdateAsync(
                plan,
                progress,
                _updateCancellation.Token
            );

            UpdateStatusBarMessage("Update ready; restarting...");
            LogMessage(
                $"Update {remoteVersionString} is ready; restarting {AppConfig.ApplicationName} to install it."
            );
            _updateInstallerService.ScheduleInstallAndRestart(prepared);
            scheduled = true;
            SetControlsState(true);
            operationAcquired = false;
            Close();
        }
        catch (OperationCanceledException)
        {
            CleanupUnusedPreparedUpdate(prepared, scheduled);
            if (operationAcquired) SetControlsState(true);
            LogMessage("Update cancelled.");
            UpdateStatusBarMessage("Update cancelled");
            if (_pendingClose)
            {
                _pendingClose = false;
                Close();
            }
        }
        catch (Exception ex)
            when (ex is HttpRequestException
                or IOException
                or TimeoutException
                or InvalidDataException
                or UnauthorizedAccessException
                or InvalidOperationException
                or PlatformNotSupportedException
                or NotSupportedException
                or ArgumentException
                or Win32Exception
                or SecurityException
            )
        {
            CleanupUnusedPreparedUpdate(prepared, scheduled);
            if (operationAcquired) SetControlsState(true);
            LogMessage($"Update failed: {ex.Message}");
            Log.Debug(ex, "Automatic update failed.");
            UpdateStatusBarMessage("Update failed");
            if (_pendingClose)
            {
                _pendingClose = false;
                Close();
                return;
            }

            await ShowUpdateFailureAsync(release, ex.Message);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            CleanupUnusedPreparedUpdate(prepared, scheduled);
            if (operationAcquired) SetControlsState(true);
            LogError($"Update failed: {ex.Message}", ex);
            UpdateStatusBarMessage("Update failed");
            if (_pendingClose)
            {
                _pendingClose = false;
                Close();
                return;
            }

            await ShowUpdateFailureAsync(release, ex.Message);
        }
    }

    /// <summary>Deletes a prepared update when the restart helper was never started.</summary>
    /// <param name="prepared">The prepared update, or null when preparation did not complete.</param>
    /// <param name="scheduled">Whether the restart helper was scheduled successfully.</param>
    private static void CleanupUnusedPreparedUpdate(PreparedUpdate? prepared, bool scheduled)
    {
        if (!scheduled && prepared is not null)
        {
            UpdateInstallerService.CleanupPreparedUpdate(prepared);
        }
    }

    /// <summary>Updates the status bar with update download and preparation progress.</summary>
    /// <param name="progress">The reported update progress.</param>
    private void UpdateInstallProgressChanged(UpdateInstallProgress progress)
    {
        switch (progress.Stage)
        {
            case UpdateInstallStage.Downloading:
                UpdateStatusBarMessage(
                    progress.TotalBytes > 0
                        ? FormattableString.Invariant(
                            $"Downloading update... {progress.PercentComplete:0}%"
                        )
                        : $"Downloading update... {ChdExplorerItem.FormatSize((ulong)Math.Max(0, progress.BytesReceived))}"
                );
                break;
            case UpdateInstallStage.Verifying:
                UpdateStatusBarMessage("Verifying update...");
                break;
            case UpdateInstallStage.Extracting:
                UpdateStatusBarMessage("Preparing update...");
                break;
            case UpdateInstallStage.Ready:
                UpdateStatusBarMessage("Update ready");
                break;
        }
    }

    /// <summary>
    ///     Prompts the user about an available update and opens the release page when accepted.
    /// </summary>
    /// <param name="release">The detected release.</param>
    /// <param name="reason">Optional explanation of why automatic updating is unavailable.</param>
    /// <returns>A task that completes when the prompt has been handled.</returns>
    private async Task PromptForManualUpdateAsync(GitHubRelease release, string? reason = null)
    {
        var remoteVersionString = UpdateService.ParseVersionFromTag(release.TagName);
        var reasonText = string.IsNullOrWhiteSpace(reason) ? string.Empty : $"\n\n{reason}";

        var result = await MessageBox.ShowAsync(
            this,
            $"A new version ({remoteVersionString}) of {AppConfig.ApplicationName} is available!{reasonText}\n\nWould you like to go to the download page?",
            "New Version Available",
            MessageBoxButton.YesNo,
            MessageBoxImage.Information
        );

        if (result == MessageBoxResult.Yes) await OpenReleasePageAsync(release);
    }

    /// <summary>Shows an update failure and offers to open the manual download page.</summary>
    /// <param name="release">The release that could not be installed.</param>
    /// <param name="error">The failure reason.</param>
    /// <returns>A task that completes when the dialog has been handled.</returns>
    private async Task ShowUpdateFailureAsync(GitHubRelease release, string error)
    {
        var result = await MessageBox.ShowAsync(
            this,
            $"The update could not be installed automatically.\n\n{error}\n\nWould you like to open the download page to update manually?",
            "Update Failed",
            MessageBoxButton.YesNo,
            MessageBoxImage.Warning
        );

        if (result == MessageBoxResult.Yes) await OpenReleasePageAsync(release);
    }

    /// <summary>Opens the release page in the browser, copying its URL if the browser cannot launch.</summary>
    /// <param name="release">The release to open.</param>
    /// <returns>A task that completes when the release page has been opened or reported.</returns>
    private async Task OpenReleasePageAsync(GitHubRelease release)
    {
        if (UrlLauncher.TryOpen(release.HtmlUrl, out var urlError)) return;

        LogMessage($"Failed to open browser: {urlError}");

        try
        {
            var clipboard = GetTopLevel(this)?.Clipboard;
            if (clipboard is not null)
            {
                await clipboard.SetTextAsync(release.HtmlUrl);
            }
        }
        catch (Exception clipboardEx)
            when (clipboardEx is InvalidOperationException or NotSupportedException
                or ObjectDisposedException or ExternalException or IOException
            )
        {
            LogMessage($"Failed to copy URL to clipboard: {clipboardEx.Message}");
        }

        await MessageBox.ShowAsync(
            this,
            $"Unable to open browser automatically. The update URL has been copied to your clipboard.\n\nURL: {release.HtmlUrl}\n\nPlease paste it into your browser manually.",
            "Browser Launch Failed",
            MessageBoxButton.Ok,
            MessageBoxImage.Information
        );
    }

    /// <summary>
    ///     Observes a fire-and-forget task and logs its exception instead of letting it go unobserved.
    /// </summary>
    /// <param name="task">The task to observe.</param>
    private static void SafeFireAndForget(Task task)
    {
        _ = task.ContinueWith(
            static t =>
            {
                if (t.Exception is not null)
                    Log.Debug(t.Exception.Flatten(), "Fire-and-forget task failed");
            },
            TaskContinuationOptions.OnlyOnFaulted
        );
    }

    /// <summary>
    ///     Awaits a folder-scan task, treating cancellation as a normal outcome. A scan started
    ///     with an already-cancelled token otherwise completes as a cancelled task, and the
    ///     exception escapes through an async-void event handler.
    /// </summary>
    /// <param name="task">The folder-scan task to await.</param>
    internal static async Task AwaitFileScanAsync(Task task)
    {
        try
        {
            await task.ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            // The folder changed, the tab switched, or the window closed.
        }
    }

    /// <summary>Sends a bug report through the shared bug report service, ignoring failures.</summary>
    /// <param name="msg">Description of the problem.</param>
    /// <param name="ex">Optional exception that caused the report.</param>
    /// <returns>A task that completes when the report has been sent.</returns>
    private static async Task ReportBugAsync(string msg, Exception? ex = null)
    {
        try
        {
            if (App.SharedBugReportService != null) await App.SharedBugReportService.SendBugReportAsync(msg, ex);
        }
        catch
        {
            // ignored
        }
    }

    /// <summary>Resets the read and write performance counters to take fresh readings.</summary>
    private void ResetSpeedCounters()
    {
        // Reset performance counters to get fresh readings
        lock (_performanceCounterLock)
        {
            _writeBytesCounter?.NextValue();
            _readBytesCounter?.NextValue();
        }
    }

    /// <summary>Closes the window from the Exit menu item.</summary>
    private void ExitMenuItem_Click(object sender, RoutedEventArgs e)
    {
        // Ensure the window close process is initiated
        // The Window_Closing event will handle proper cleanup and shutdown
        Close();
    }

    /// <summary>Opens the CHD Studio donation page in the default browser.</summary>
    /// <param name="sender">The event sender.</param>
    /// <param name="e">The click event arguments.</param>
    private void DonationDonateButton_Click(object? sender, RoutedEventArgs e)
    {
        try
        {
            var uri = DonationService.CreateDonationPageUri(_donationState.Email);
            if (!UrlLauncher.TryOpen(uri.AbsoluteUri, out var error))
            {
                LogMessage($"Failed to open the donation page: {error}");
                return;
            }

            _lastDonationCheckUtc = DateTime.MinValue;
            if (_donationState.HasDonated)
            {
                return;
            }

            _donationBannerDismissed = false;
            _donationBannerMessage =
                "After donating, click 'I already donated' to check your support.";
            UpdateDonationBanner();
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            LogError("Failed to open the donation page", ex);
        }
    }

    /// <summary>Asks for the donation email and checks whether a completed donation exists.</summary>
    /// <param name="sender">The event sender.</param>
    /// <param name="e">The click event arguments.</param>
    private void DonationStatusButton_Click(object? sender, RoutedEventArgs e)
    {
        SafeFireAndForget(ShowDonationStatusAsync());
    }

    /// <summary>Hides the donation banner for the rest of this session.</summary>
    /// <param name="sender">The event sender.</param>
    /// <param name="e">The click event arguments.</param>
    private void DismissDonationBanner_Click(object? sender, RoutedEventArgs e)
    {
        _donationBannerDismissed = true;
        UpdateDonationBanner();
    }

    /// <summary>Shows the donation email dialog and checks the entered address.</summary>
    /// <returns>A task that completes when the check has finished.</returns>
    private async Task ShowDonationStatusAsync()
    {
        if (_donationCheckInProgress)
        {
            return;
        }

        string? email;
        try
        {
            email = await DonationEmailWindow
                .ShowAsync(this, _donationState.Email)
                .ConfigureAwait(true);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            LogError("The donation email dialog failed", ex);
            return;
        }

        if (email is null)
        {
            return;
        }

        SaveDonationEmail(email);
        _donationBannerDismissed = false;
        await RefreshDonationStatusAsync(showMessages: true).ConfigureAwait(true);
    }

    /// <summary>Stores a new donation email and clears the previous recognition result.</summary>
    /// <param name="email">Email address used on purelogiccode.com.</param>
    private void SaveDonationEmail(string email)
    {
        var trimmed = email.Trim();
        if (string.Equals(_donationState.Email, trimmed, StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        _donationState.Email = trimmed;
        _donationState.HasDonated = false;
        _donationState.LastCheckedUtc = null;
        _donationBannerMessage = null;
        DonationStateStore.Save(_donationState);
        UpdateDonationBanner();
    }

    /// <summary>Checks the saved email against the website's donation verification API.</summary>
    /// <param name="showMessages">True to report the result in the banner; false for silent refreshes.</param>
    /// <returns>A task that completes when the check has finished.</returns>
    private async Task RefreshDonationStatusAsync(bool showMessages)
    {
        if (_donationCheckInProgress)
        {
            return;
        }

        var email = _donationState.Email;
        if (string.IsNullOrWhiteSpace(email))
        {
            return;
        }

        if (_donationState.HasDonated)
        {
            return;
        }

        if (!showMessages
            && DateTime.UtcNow - _lastDonationCheckUtc < TimeSpan.FromMinutes(2))
        {
            return;
        }

        _donationCheckInProgress = true;
        _lastDonationCheckUtc = DateTime.UtcNow;
        if (showMessages)
        {
            _donationBannerMessage = "Checking donation status...";
        }

        UpdateDonationBanner();
        var token = GetCancellationToken();
        try
        {
            var result = await DonationService
                .VerifyAsync(email, token)
                .ConfigureAwait(true);
            switch (result.Status)
            {
                case DonationVerificationStatus.Donated:
                    _donationState.HasDonated = true;
                    _donationState.LastCheckedUtc = DateTime.UtcNow;
                    DonationStateStore.Save(_donationState);
                    _donationBannerMessage = null;
                    LogMessage("Donation confirmed. Thank you for supporting CHD Studio!");
                    UpdateStatusBarMessage("Thank you for supporting CHD Studio!");
                    break;

                case DonationVerificationStatus.NotDonated:
                    _donationState.HasDonated = false;
                    _donationState.LastCheckedUtc = DateTime.UtcNow;
                    DonationStateStore.Save(_donationState);
                    if (showMessages)
                    {
                        _donationBannerMessage =
                            "No donation was found for that email yet. If you just donated, try again in a moment.";
                    }

                    break;

                default:
                    if (showMessages)
                    {
                        _donationBannerMessage =
                            "Could not check donation status. Please try again later.";
                    }

                    break;
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            // The window is closing; the result no longer matters.
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            LogWarning("Unexpected donation verification failure", ex);
            if (showMessages)
            {
                _donationBannerMessage =
                    "Could not check donation status. Please try again later.";
            }
        }
        finally
        {
            _donationCheckInProgress = false;
            UpdateDonationBanner();
        }
    }

    /// <summary>Shows or hides the donation banner and refreshes its state-dependent controls.</summary>
    private void UpdateDonationBanner()
    {
        DonationBanner.IsVisible = !_donationState.HasDonated && !_donationBannerDismissed;
        if (!DonationBanner.IsVisible)
        {
            return;
        }

        DonationBannerText.Text = string.IsNullOrWhiteSpace(_donationBannerMessage)
            ? "CHD Studio is free donationware. If it helps you, please consider supporting development."
            : _donationBannerMessage;
        DonationDonateButton.IsEnabled = !_donationCheckInProgress;
        DonationStatusButton.IsEnabled = !_donationCheckInProgress;
    }

    /// <summary>Opens the About window.</summary>
    private void AboutMenuItem_Click(object? sender, RoutedEventArgs e)
    {
        _ = new AboutWindow().ShowDialog(this);
    }

    /// <summary>Opens the application's local AppData folder in the file manager.</summary>
    private void OpenAppDataFolderMenuItem_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var appDataPath = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                AppConfig.ApplicationName
            );
            Directory.CreateDirectory(appDataPath);
            Process.Start(new ProcessStartInfo { FileName = appDataPath, UseShellExecute = true });
        }
        catch (Exception ex)
        {
            LogError("Failed to open AppData folder", ex);
        }
    }

    /// <summary>Kills leftover chdman and 7-Zip processes from previous runs.</summary>
    private static void KillOrphanedProcesses()
    {
        KillProcessesByName(OrphanedToolProcessNames);
    }

    /// <summary>
    ///     What content inspection decided about an input: something to convert, or a reason to skip.
    /// </summary>
    /// <param name="PathToConvert">File to hand chdman, or null when skipping.</param>
    /// <param name="ForceDvd">True when the resolved file must be converted as a DVD image.</param>
    /// <param name="SkipReason">User-facing explanation, or null when there is something to convert.</param>
    private sealed record ResolvedInput(string? PathToConvert, bool ForceDvd, string? SkipReason)
    {
        /// <summary>Creates a result that converts the given path.</summary>
        /// <param name="path">File to convert.</param>
        /// <param name="forceDvd">True when the file must be converted as a DVD image.</param>
        /// <returns>A conversion result.</returns>
        internal static ResolvedInput Convert(string path, bool forceDvd)
        {
            return new ResolvedInput(path, forceDvd, null);
        }

        /// <summary>Creates a result that skips the input with the given reason.</summary>
        /// <param name="reason">User-facing explanation for the skip.</param>
        /// <returns>A skip result.</returns>
        internal static ResolvedInput Skip(string reason)
        {
            return new ResolvedInput(null, false, reason);
        }
    }
}
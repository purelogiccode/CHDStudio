using System.Globalization;
using System.Reflection;
using System.Text;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Avalonia.Threading;
using CHDSharp;
using CHDStudio.Dialogs;
using CHDStudio.Models;
using CHDStudio.Services;
using Serilog;
using Serilog.Events;

namespace CHDStudio;

/// <summary>
///     Application class for CHDStudio. Handles startup, exception handling,
///     single-instance enforcement and service initialization.
/// </summary>
public class App : Application
{
    private BugReportService? _bugReportService;
    private FileStream? _singleInstanceLock;
    private Mutex? _singleInstanceMutex;
    private StatsService? _statsService;

    /// <summary>
    ///     Provides a shared, static instance of the <see cref="BugReportService" /> for the entire
    ///     application, allowing any component to submit bug reports without dependency injection.
    ///     May be null before or after the application lifecycle.
    /// </summary>
    internal static BugReportService? SharedBugReportService { get; private set; }

    /// <inheritdoc />
    public override void Initialize()
    {
        AvaloniaXamlLoader.Load(this);
    }

    /// <inheritdoc />
    public override void OnFrameworkInitializationCompleted()
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);

        // Initialize services
        SharedBugReportService = new BugReportService(
            AppConfig.BugReportApiUrl,
            AppConfig.BugReportApiKey,
            AppConfig.ApplicationName
        );
        _bugReportService = SharedBugReportService;

        _statsService = new StatsService(
            AppConfig.ApplicationStatsApiUrl,
            AppConfig.ApplicationStatsApiKey,
            AppConfig.ApplicationName
        );

        ConfigureSerilog();

        // Set up global exception handling
        AppDomain.CurrentDomain.UnhandledException += CurrentDomain_UnhandledException;
        TaskScheduler.UnobservedTaskException += TaskScheduler_UnobservedTaskException;
        Dispatcher.UIThread.UnhandledException += DispatchUnhandledException;

        DeleteOldDllFiles();

        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            desktop.Exit += App_Exit;

            if (!TryAcquireSingleInstance())
            {
                // Another instance owns the mutex: show a notice and shut down after it closes.
                var dialog = new MessageDialog(
                    $"Another instance of {AppConfig.ApplicationName} is already running.",
                    AppConfig.ApplicationName,
                    MessageBoxButton.Ok,
                    MessageBoxImage.Information
                );
                dialog.Closed += (_, _) => desktop.Shutdown();
                desktop.MainWindow = dialog;
                base.OnFrameworkInitializationCompleted();
                return;
            }

            // A damaged installation (a partial copy of the single-file bundle, an interrupted
            // download) makes the compiled XAML fail with FileNotFoundException while the main
            // window is built. Probe the bundled libraries first so the user gets an explanation
            // and a remedy instead of an anonymous crash report.
            if (!StartupDiagnostics.TryVerifyBundledAssemblies(out var startupError))
            {
                var message = StartupDiagnostics.BuildMissingAssemblyMessage(startupError);
                Log.Error("{Message}", message);
                Program.WriteStartupFailure(message);

                var dialog = new MessageDialog(
                    message,
                    AppConfig.ApplicationName,
                    MessageBoxButton.Ok,
                    MessageBoxImage.Error
                );
                dialog.Closed += (_, _) => desktop.Shutdown();
                desktop.MainWindow = dialog;
                base.OnFrameworkInitializationCompleted();
                return;
            }

            desktop.ShutdownMode = ShutdownMode.OnMainWindowClose;
            desktop.MainWindow = new MainWindow();
        }

        base.OnFrameworkInitializationCompleted();

        // Record usage statistics on a background thread
        _ = _statsService?.RecordUsageAsync();
    }

    /// <summary>
    ///     Gracefully shuts down the desktop application from UI code.
    /// </summary>
    internal static void ShutdownApp()
    {
        if (Current?.ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            desktop.Shutdown();
        }
    }

    private bool TryAcquireSingleInstance()
    {
        var name = OperatingSystem.IsWindows()
            ? $"Global\\{AppConfig.ApplicationName}_SingleInstance"
            : $"{AppConfig.ApplicationName}_SingleInstance";

        try
        {
            var mutex = new Mutex(false, name, out _);
            var keepMutex = false;
            try
            {
                bool acquired;
                try
                {
                    acquired = mutex.WaitOne(0);
                }
                catch (AbandonedMutexException)
                {
                    // Previous instance terminated abnormally; we now own the mutex
                    acquired = true;
                }

                if (!acquired) return false;

                _singleInstanceMutex = mutex;
                keepMutex = true;
                return true;
            }
            finally
            {
                // Ownership transfers to _singleInstanceMutex on success; otherwise the
                // handle is released here on failure or when WaitOne throws.
                if (!keepMutex) DisposeMutex(mutex);
            }
        }
        catch (Exception ex)
            when (ex is IOException
                or UnauthorizedAccessException
                or PlatformNotSupportedException
                or WaitHandleCannotBeOpenedException
                or ArgumentException
                or System.Security.SecurityException
            )
        {
            Log.Information(
                ex,
                "Named single-instance mutex is unavailable; using a lock file instead."
            );
            return TryAcquireSingleInstanceLockFile();
        }
    }

    private static void DisposeMutex(Mutex mutex)
    {
        mutex.Dispose();
    }

    private bool TryAcquireSingleInstanceLockFile()
    {
        var baseDirectory = Environment.GetFolderPath(
            Environment.SpecialFolder.LocalApplicationData
        );
        if (string.IsNullOrWhiteSpace(baseDirectory))
            baseDirectory = Path.GetTempPath();

        var lockPath = Path.Join(
            baseDirectory,
            AppConfig.ApplicationName,
            "instance.lock"
        );
        if (TryAcquireSingleInstanceFileLock(lockPath, out var lockStream))
        {
            _singleInstanceLock = lockStream;
            return true;
        }

        return false;
    }

    /// <summary>
    ///     Acquires an exclusive lock file as a fallback for platforms where a named mutex cannot
    ///     be created (for example WSL running as root with an incompatible runtime directory).
    /// </summary>
    /// <param name="lockPath">Path of the lock file to open exclusively.</param>
    /// <param name="lockStream">The held lock stream when acquired, otherwise null.</param>
    /// <returns>
    ///     True when the application may start (lock acquired, or lock-file enforcement is
    ///     unavailable); false when another instance holds the lock.
    /// </returns>
    internal static bool TryAcquireSingleInstanceFileLock(
        string lockPath,
        out FileStream? lockStream
    )
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(lockPath);
        lockStream = null;

        var directory = Path.GetDirectoryName(lockPath);
        if (!string.IsNullOrEmpty(directory))
        {
            try
            {
                Directory.CreateDirectory(directory);
            }
            catch (Exception ex)
                when (ex is IOException
                    or UnauthorizedAccessException
                    or ArgumentException
                    or NotSupportedException
                )
            {
                Log.Information(
                    ex,
                    "Could not create the single-instance lock directory '{Directory}'; continuing without single-instance enforcement.",
                    directory
                );
                return true;
            }
        }

        try
        {
            lockStream = new FileStream(
                lockPath,
                FileMode.OpenOrCreate,
                FileAccess.ReadWrite,
                FileShare.None
            );
            return true;
        }
        catch (IOException ex)
        {
            Log.Information(
                ex,
                "Single-instance lock file is already held or unavailable; not starting another instance."
            );
            return false;
        }
        catch (Exception ex)
            when (ex is UnauthorizedAccessException
                or ArgumentException
                or NotSupportedException
            )
        {
            Log.Information(
                ex,
                "Single-instance lock file could not be used; continuing without single-instance enforcement."
            );
            return true;
        }
    }

    private void ConfigureSerilog()
    {
        var logDir = Path.Join(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            AppConfig.ApplicationName,
            "logs"
        );
        var fileLoggingAvailable = true;
        try
        {
            Directory.CreateDirectory(logDir);
        }
        catch (Exception ex)
            when (ex is IOException
                or UnauthorizedAccessException
                or ArgumentException
                or NotSupportedException
            )
        {
            fileLoggingAvailable = false;
        }

        var loggerConfiguration = new LoggerConfiguration()
            .MinimumLevel.Debug()
            .Enrich.FromLogContext()
            .Enrich.WithProperty("Application", AppConfig.ApplicationName)
            .Enrich.WithProperty(
                "Version",
                Assembly.GetExecutingAssembly().GetName().Version?.ToString() ?? "0.0.0.0"
            )
            .WriteTo.Debug(LogEventLevel.Debug, formatProvider: CultureInfo.InvariantCulture);

        if (fileLoggingAvailable)
        {
            loggerConfiguration.WriteTo.File(
                Path.Join(logDir, "CHDStudio-.log"),
                LogEventLevel.Debug,
                "{Timestamp:yyyy-MM-dd HH:mm:ss.fff} [{Level:u3}] {Message:lj}{NewLine}{Exception}",
                CultureInfo.InvariantCulture,
                rollingInterval: RollingInterval.Day,
                rollOnFileSizeLimit: true,
                retainedFileCountLimit: 7
            );
        }

        Log.Logger = loggerConfiguration
            .WriteTo.Sink(new BugReportApiSink(_bugReportService!))
            .CreateLogger();

        Log.Information("=== Serilog initialized ===");

        // CHDSharp logs into a null logger unless a factory is supplied. Bridging it here puts
        // its hunk-level diagnostics (failing hunk, codec, offset, codec message) into the same
        // log file and bug reports as the rest of the app, instead of losing them.
        Chd.LoggerFactory = new ChdSharpLoggerFactory();

        // Verification and hashing use this global worker count. Match the encoder's core
        // setting so a long deep verification uses the machine instead of the library default.
        Chd.TaskCount = Math.Clamp(Environment.ProcessorCount, 1, 64);
    }

    private static void DeleteOldDllFiles()
    {
        try
        {
            string[] dllFilesToDelete = ["7z_x64.dll", "7z_arm64.dll"];
            var baseDirectory = AppDomain.CurrentDomain.BaseDirectory;

            foreach (
                var filePath in dllFilesToDelete
                    .Select(dllFile => Path.Join(baseDirectory, dllFile))
                    .Where(File.Exists)
            )
            {
                File.Delete(filePath);
            }
        }
        catch (Exception ex)
            when (ex is IOException
                or UnauthorizedAccessException
                or ArgumentException
                or NotSupportedException
            )
        {
            // Silently ignore errors when deleting old DLL files
        }
    }

    private void App_Exit(object? sender, ControlledApplicationLifetimeExitEventArgs e)
    {
        try
        {
            _singleInstanceMutex?.ReleaseMutex();
        }
        catch (Exception ex)
            when (ex is ApplicationException or ObjectDisposedException or UnauthorizedAccessException)
        {
            // ignored
        }

        _singleInstanceMutex?.Dispose();
        _singleInstanceMutex = null;
        _singleInstanceLock?.Dispose();
        _singleInstanceLock = null;

        AppDomain.CurrentDomain.UnhandledException -= CurrentDomain_UnhandledException;
        TaskScheduler.UnobservedTaskException -= TaskScheduler_UnobservedTaskException;
        Dispatcher.UIThread.UnhandledException -= DispatchUnhandledException;

        Log.CloseAndFlush();

        AppHttpClient.Dispose();
        UpdateHttpClient.Dispose();

        _bugReportService = null;
        SharedBugReportService = null;
        _statsService = null;
    }

    private void CurrentDomain_UnhandledException(object sender, UnhandledExceptionEventArgs e)
    {
        if (e.ExceptionObject is Exception exception)
        {
            Log.Fatal(exception, "AppDomain.UnhandledException");
            ReportException(exception, "AppDomain.UnhandledException");
        }
    }

    private void DispatchUnhandledException(object? sender, DispatcherUnhandledExceptionEventArgs e)
    {
        Log.Error(e.Exception, "Dispatcher.UnhandledException");
        ReportException(e.Exception, "Dispatcher.UnhandledException");
        e.Handled = true;
    }

    private void TaskScheduler_UnobservedTaskException(
        object? sender,
        UnobservedTaskExceptionEventArgs e
    )
    {
        Log.Error(e.Exception, "TaskScheduler.UnobservedTaskException");
        ReportException(e.Exception, "TaskScheduler.UnobservedTaskException");
        e.SetObserved();
    }

    private void ReportException(Exception exception, string source)
    {
        try
        {
            if (string.Equals(source, "AppDomain.UnhandledException", StringComparison.Ordinal))
            {
                // Block synchronously — the process is about to terminate.
                Task.Run(() =>
                    {
                        var x = _bugReportService;
                        if (x != null)
                        {
                            return x.SendBugReportAsync(
                                $"Unhandled Exception from {source}",
                                exception
                            );
                        }

                        return Task.FromResult(false);
                    })
                    .GetAwaiter()
                    .GetResult();
            }
            else
            {
                // Fire-and-forget for dispatcher/task exceptions — blocking would freeze the UI.
                _ = Task.Run(() =>
                {
                    var x = _bugReportService;
                    if (x != null)
                    {
                        return x.SendBugReportAsync(
                            $"Unhandled Exception from {source}",
                            exception
                        );
                    }

                    return Task.FromResult(false);
                });
            }
        }
        catch
        {
            // Silently ignore any errors in the reporting process
        }
    }
}
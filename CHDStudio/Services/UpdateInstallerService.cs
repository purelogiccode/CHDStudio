using System.Buffers;
using System.ComponentModel;
using System.Diagnostics;
using System.Formats.Tar;
using System.Globalization;
using System.IO.Compression;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using CHDStudio.Models;
using Serilog;

namespace CHDStudio.Services;

/// <summary>
///     Downloads, verifies and prepares release assets, then starts a detached helper that installs
///     the prepared update after the current process exits and restarts the application.
/// </summary>
internal sealed class UpdateInstallerService
{
    private static readonly ILogger Logger = Log.ForContext<UpdateInstallerService>();
    private static readonly TimeSpan DownloadTimeout = TimeSpan.FromMinutes(30);
    private const int CopyBufferSize = 64 * 1024;
    private const int ProgressByteInterval = 256 * 1024;

    private readonly string _applicationName;
    private readonly HttpClient _httpClient;
    private readonly string _applicationDirectory;
    private readonly string _executablePath;
    private readonly string? _appImagePath;

    /// <summary>
    ///     Initializes a service for the currently running application.
    /// </summary>
    /// <param name="applicationName">Application name sent in the User-Agent header.</param>
    /// <param name="httpClient">HTTP client used to download update assets.</param>
    internal UpdateInstallerService(string applicationName, HttpClient httpClient)
        : this(
            applicationName,
            httpClient,
            AppContext.BaseDirectory,
            ResolveCurrentExecutablePath(),
            Environment.GetEnvironmentVariable("APPIMAGE")
        ) { }

    /// <summary>
    ///     Initializes a service with explicit application paths, used by tests.
    /// </summary>
    /// <param name="applicationName">Application name sent in the User-Agent header.</param>
    /// <param name="httpClient">HTTP client used to download update assets.</param>
    /// <param name="applicationDirectory">Directory containing the installed application.</param>
    /// <param name="executablePath">Path of the application executable.</param>
    /// <param name="appImagePath">Path of the running AppImage, or null when not running from an AppImage.</param>
    internal UpdateInstallerService(
        string applicationName,
        HttpClient httpClient,
        string applicationDirectory,
        string executablePath,
        string? appImagePath
    )
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(applicationName);
        ArgumentNullException.ThrowIfNull(httpClient);
        ArgumentException.ThrowIfNullOrWhiteSpace(applicationDirectory);
        ArgumentException.ThrowIfNullOrWhiteSpace(executablePath);

        _applicationName = applicationName;
        _httpClient = httpClient;
        _applicationDirectory = Path.TrimEndingDirectorySeparator(
            Path.GetFullPath(applicationDirectory)
        );
        _executablePath = Path.GetFullPath(executablePath);
        _appImagePath = string.IsNullOrWhiteSpace(appImagePath)
            ? null
            : Path.GetFullPath(appImagePath);
    }

    /// <summary>Gets the application name used in download requests.</summary>
    internal string ApplicationName => _applicationName;

    /// <summary>Gets the HTTP client used for downloads.</summary>
    internal HttpClient Client => _httpClient;

    /// <summary>
    ///     Downloads the selected release asset, verifies its SHA-256 digest when GitHub provides
    ///     one, and stages it for installation.
    /// </summary>
    /// <param name="plan">The selected update package.</param>
    /// <param name="progress">Optional progress receiver.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The prepared update ready to be scheduled for installation.</returns>
    internal async Task<PreparedUpdate> PrepareUpdateAsync(
        UpdateInstallPlan plan,
        IProgress<UpdateInstallProgress>? progress,
        CancellationToken cancellationToken
    )
    {
        ArgumentNullException.ThrowIfNull(plan);

        var updateDirectory = Path.Join(
            Path.GetTempPath(),
            "CHDStudio_Update_" + Guid.NewGuid().ToString("N")
        );
        CreatePrivateDirectory(updateDirectory);

        try
        {
            var assetFileName = plan.Kind switch
            {
                UpdateInstallKind.WindowsSetup => "update-setup.exe",
                UpdateInstallKind.WindowsZip => "update.zip",
                UpdateInstallKind.LinuxAppImage => "update.AppImage",
                UpdateInstallKind.LinuxTarGz => "update.tar.gz",
                UpdateInstallKind.MacDmg => "update.dmg",
                _ => null
            };
            if (assetFileName is null)
            {
                throw new InvalidOperationException(
                    $"Unsupported update installation kind: {plan.Kind}."
                );
            }

            var assetPath = Path.Join(updateDirectory, assetFileName);
            progress?.Report(
                new UpdateInstallProgress(
                    UpdateInstallStage.Downloading,
                    0,
                    Math.Max(0, plan.Asset.Size)
                )
            );
            await DownloadAssetAsync(plan.Asset, assetPath, progress, cancellationToken)
                .ConfigureAwait(false);

            switch (plan.Kind)
            {
                case UpdateInstallKind.WindowsSetup:
                    progress?.Report(
                        new UpdateInstallProgress(UpdateInstallStage.Ready, 0, 0)
                    );
                    return new PreparedUpdate
                    {
                        Plan = plan,
                        UpdateDirectory = updateDirectory,
                        LaunchPath = _executablePath,
                        TargetDirectory = _applicationDirectory,
                        InstallerPath = assetPath,
                        IsPerUserInstall = IsPerUserWindowsInstall(
                            _applicationDirectory,
                            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData)
                        )
                    };

                case UpdateInstallKind.WindowsZip:
                {
                    var stagingDirectory = Path.Join(updateDirectory, "staging");
                    progress?.Report(
                        new UpdateInstallProgress(UpdateInstallStage.Extracting, 0, 0)
                    );
                    await Task.Run(
                            () => ExtractWindowsZip(assetPath, stagingDirectory),
                            cancellationToken
                        )
                        .ConfigureAwait(false);
                    cancellationToken.ThrowIfCancellationRequested();
                    EnsureDirectoryWritable(_applicationDirectory);
                    progress?.Report(
                        new UpdateInstallProgress(UpdateInstallStage.Ready, 0, 0)
                    );
                    return new PreparedUpdate
                    {
                        Plan = plan,
                        UpdateDirectory = updateDirectory,
                        LaunchPath = _executablePath,
                        TargetDirectory = _applicationDirectory,
                        StagingDirectory = stagingDirectory
                    };
                }

                case UpdateInstallKind.LinuxAppImage:
                {
                    progress?.Report(
                        new UpdateInstallProgress(UpdateInstallStage.Extracting, 0, 0)
                    );
                    var appImagePath = GetRunningAppImagePath();
                    var appImageDirectory =
                        Path.GetDirectoryName(appImagePath) ?? _applicationDirectory;
                    var stagedReplacement = StageAppImageReplacement(
                        appImagePath,
                        appImageDirectory,
                        assetPath,
                        cancellationToken
                    );
                    progress?.Report(
                        new UpdateInstallProgress(UpdateInstallStage.Ready, 0, 0)
                    );
                    return new PreparedUpdate
                    {
                        Plan = plan,
                        UpdateDirectory = updateDirectory,
                        LaunchPath = appImagePath,
                        TargetDirectory = appImageDirectory,
                        StagedReplacementPath = stagedReplacement
                    };
                }

                case UpdateInstallKind.LinuxTarGz:
                {
                    var stagingDirectory = Path.Join(updateDirectory, "staging");
                    progress?.Report(
                        new UpdateInstallProgress(UpdateInstallStage.Extracting, 0, 0)
                    );
                    await Task.Run(
                            () => ExtractLinuxTarGz(assetPath, stagingDirectory),
                            cancellationToken
                        )
                        .ConfigureAwait(false);
                    cancellationToken.ThrowIfCancellationRequested();
                    var payloadDirectory = Path.Join(stagingDirectory, "CHDStudio");
                    if (!File.Exists(Path.Join(payloadDirectory, "CHDStudio")))
                    {
                        throw new InvalidDataException(
                            "The update archive does not contain the CHDStudio executable."
                        );
                    }

                    EnsureDirectoryWritable(_applicationDirectory);
                    progress?.Report(
                        new UpdateInstallProgress(UpdateInstallStage.Ready, 0, 0)
                    );
                    return new PreparedUpdate
                    {
                        Plan = plan,
                        UpdateDirectory = updateDirectory,
                        LaunchPath = _executablePath,
                        TargetDirectory = _applicationDirectory,
                        StagingDirectory = payloadDirectory
                    };
                }

                case UpdateInstallKind.MacDmg:
                {
                    var stagingDirectory = Path.Join(updateDirectory, "staging");
                    progress?.Report(
                        new UpdateInstallProgress(UpdateInstallStage.Extracting, 0, 0)
                    );
                    await ExtractMacDmgAsync(assetPath, stagingDirectory, cancellationToken)
                        .ConfigureAwait(false);
                    cancellationToken.ThrowIfCancellationRequested();
                    var payloadDirectory = Path.Join(stagingDirectory, "CHDStudio");
                    if (!File.Exists(Path.Join(payloadDirectory, "CHDStudio")))
                    {
                        throw new InvalidDataException(
                            "The update disk image does not contain the CHDStudio executable."
                        );
                    }

                    EnsureDirectoryWritable(_applicationDirectory);
                    progress?.Report(
                        new UpdateInstallProgress(UpdateInstallStage.Ready, 0, 0)
                    );
                    return new PreparedUpdate
                    {
                        Plan = plan,
                        UpdateDirectory = updateDirectory,
                        LaunchPath = _executablePath,
                        TargetDirectory = _applicationDirectory,
                        StagingDirectory = payloadDirectory
                    };
                }

                default:
                    throw new InvalidOperationException(
                        $"Unsupported update installation kind: {plan.Kind}."
                    );
            }
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            TryDeleteDirectory(updateDirectory);
            throw;
        }
    }

    /// <summary>
    ///     Downloads <paramref name="asset" /> to <paramref name="destinationPath" /> while
    ///     computing its SHA-256 hash and optionally comparing it with the release digest.
    /// </summary>
    /// <param name="asset">The release asset to download.</param>
    /// <param name="destinationPath">The file path to write.</param>
    /// <param name="progress">Optional progress receiver.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>A task that completes when the verified file is in place.</returns>
    internal async Task DownloadAssetAsync(
        GitHubReleaseAsset asset,
        string destinationPath,
        IProgress<UpdateInstallProgress>? progress,
        CancellationToken cancellationToken
    )
    {
        ArgumentNullException.ThrowIfNull(asset);
        ArgumentException.ThrowIfNullOrWhiteSpace(destinationPath);

        if (!UpdatePackageSelector.TryGetDownloadUri(asset, out var downloadUri) || downloadUri is null)
        {
            throw new InvalidDataException(
                "The update download URL is not a trusted GitHub HTTPS address."
            );
        }

        var expectedDigest = ParseExpectedSha256Digest(asset.Digest);
        if (expectedDigest is null)
        {
            throw new InvalidDataException(
                "The release asset does not include a SHA-256 digest; automatic update was refused."
            );
        }

        var destinationDirectory = Path.GetDirectoryName(destinationPath);
        if (!string.IsNullOrEmpty(destinationDirectory))
        {
            Directory.CreateDirectory(destinationDirectory);
        }

        var partialPath = destinationPath + ".download";
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, downloadUri);
            request.Headers.UserAgent.ParseAdd(_applicationName);
            request.Headers.Accept.Clear();
            request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/octet-stream"));

            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(
                cancellationToken
            );
            timeoutCts.CancelAfter(DownloadTimeout);
            var token = timeoutCts.Token;

            using var response = await _httpClient
                .SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token)
                .ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
            {
                throw new HttpRequestException(
                    $"The update download server returned HTTP {(int)response.StatusCode} ({response.ReasonPhrase}).",
                    null,
                    response.StatusCode
                );
            }

            var totalBytes =
                asset.Size > 0 ? asset.Size : response.Content.Headers.ContentLength ?? 0;
            progress?.Report(new UpdateInstallProgress(UpdateInstallStage.Downloading, 0, totalBytes));

            using var sha256 = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            var buffer = ArrayPool<byte>.Shared.Rent(CopyBufferSize);
            try
            {
                long received = 0;
                await using (
                    var responseStream = await response
                        .Content.ReadAsStreamAsync(token)
                        .ConfigureAwait(false)
                )
                await using (
                    var output = new FileStream(
                        partialPath,
                        FileMode.Create,
                        FileAccess.Write,
                        FileShare.None,
                        CopyBufferSize,
                        FileOptions.Asynchronous | FileOptions.SequentialScan
                    )
                )
                {
                    var lastPercent = -1;
                    var lastReportedBytes = 0L;
                    while (true)
                    {
                        var read = await responseStream
                            .ReadAsync(buffer.AsMemory(0, buffer.Length), token)
                            .ConfigureAwait(false);
                        if (read == 0) break;

                        await output.WriteAsync(buffer.AsMemory(0, read), token).ConfigureAwait(false);
                        sha256.AppendData(buffer, 0, read);
                        received += read;

                        if (totalBytes > 0)
                        {
                            var percent = (int)Math.Clamp(received * 100 / totalBytes, 0, 100);
                            if (percent != lastPercent)
                            {
                                progress?.Report(
                                    new UpdateInstallProgress(
                                        UpdateInstallStage.Downloading,
                                        received,
                                        totalBytes
                                    )
                                );
                                lastPercent = percent;
                            }
                        }
                        else if (received - lastReportedBytes >= ProgressByteInterval)
                        {
                            progress?.Report(
                                new UpdateInstallProgress(
                                    UpdateInstallStage.Downloading,
                                    received,
                                    totalBytes
                                )
                            );
                            lastReportedBytes = received;
                        }
                    }

                    await output.FlushAsync(token).ConfigureAwait(false);
                }

                progress?.Report(
                    new UpdateInstallProgress(UpdateInstallStage.Downloading, received, totalBytes)
                );

                if (totalBytes > 0 && received != totalBytes)
                {
                    throw new InvalidDataException(
                        $"The update download was incomplete ({received} of {totalBytes} bytes)."
                    );
                }

                progress?.Report(
                    new UpdateInstallProgress(UpdateInstallStage.Verifying, received, totalBytes)
                );
                var actualHash = sha256.GetHashAndReset();
                if (!CryptographicOperations.FixedTimeEquals(actualHash, expectedDigest))
                {
                    throw new InvalidDataException(
                        "The downloaded update failed SHA-256 verification and was discarded."
                    );
                }
            }
            finally
            {
                ArrayPool<byte>.Shared.Return(buffer);
            }

            File.Move(partialPath, destinationPath, overwrite: true);
        }
        catch (OperationCanceledException ex) when (!cancellationToken.IsCancellationRequested)
        {
            TryDeleteFile(partialPath);
            throw new TimeoutException("The update download timed out.", ex);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            TryDeleteFile(partialPath);
            throw;
        }
    }

    /// <summary>
    ///     Starts a detached helper process that waits for this process to exit, installs the
    ///     prepared update, and restarts the application.
    /// </summary>
    /// <param name="prepared">The prepared update to install.</param>
    internal void ScheduleInstallAndRestart(PreparedUpdate prepared)
    {
        ArgumentNullException.ThrowIfNull(prepared);

        var logPath = GetUpdateLogPath();
        switch (prepared.Plan.Kind)
        {
            case UpdateInstallKind.WindowsSetup:
                ScheduleWindowsSetupHelper(prepared, logPath);
                break;
            case UpdateInstallKind.WindowsZip:
                ScheduleWindowsPortableHelper(prepared, logPath);
                break;
            case UpdateInstallKind.LinuxAppImage:
                SchedulePosixAppImageHelper(prepared, logPath);
                break;
            case UpdateInstallKind.LinuxTarGz:
            case UpdateInstallKind.MacDmg:
                SchedulePosixOverlayHelper(prepared, logPath);
                break;
            default:
                throw new InvalidOperationException(
                    $"Unsupported update installation kind: {prepared.Plan.Kind}."
                );
        }
    }

    /// <summary>Deletes the temporary directory and staged replacement for a prepared update.</summary>
    /// <param name="prepared">The prepared update to clean up.</param>
    internal static void CleanupPreparedUpdate(PreparedUpdate prepared)
    {
        ArgumentNullException.ThrowIfNull(prepared);
        TryDeleteDirectory(prepared.UpdateDirectory);
        if (!string.IsNullOrWhiteSpace(prepared.StagedReplacementPath))
        {
            TryDeleteFile(prepared.StagedReplacementPath);
        }
    }

    /// <summary>
    ///     Determines whether a Windows installation lives under the current user's local
    ///     application data folder and should therefore be updated with <c>/CURRENTUSER</c>.
    /// </summary>
    /// <param name="applicationDirectory">The application directory.</param>
    /// <param name="localApplicationData">The local application data folder.</param>
    /// <returns><see langword="true" /> for a per-user installation.</returns>
    internal static bool IsPerUserWindowsInstall(
        string applicationDirectory,
        string localApplicationData
    )
    {
        if (
            string.IsNullOrWhiteSpace(applicationDirectory)
            || string.IsNullOrWhiteSpace(localApplicationData)
        )
        {
            return false;
        }

        var localRoot =
            Path.TrimEndingDirectorySeparator(Path.GetFullPath(localApplicationData))
            + Path.DirectorySeparatorChar;
        var applicationRoot =
            Path.TrimEndingDirectorySeparator(Path.GetFullPath(applicationDirectory))
            + Path.DirectorySeparatorChar;
        return applicationRoot.StartsWith(localRoot, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Gets the current executable path, falling back to the app directory.</summary>
    /// <returns>The executable path.</returns>
    private static string ResolveCurrentExecutablePath()
    {
        var processPath = Environment.ProcessPath;
        if (!string.IsNullOrWhiteSpace(processPath)) return processPath;

        return Path.Join(
            AppContext.BaseDirectory,
            OperatingSystem.IsWindows() ? "CHDStudio.exe" : "CHDStudio"
        );
    }

    /// <summary>
    ///     Gets a working directory outside the temporary update folder so the helper can delete
    ///     that folder after installing and restarting the app.
    /// </summary>
    /// <param name="prepared">The prepared update.</param>
    /// <returns>A persistent directory for the helper process.</returns>
    private static string GetHelperWorkingDirectory(PreparedUpdate prepared)
    {
        var launchDirectory = Path.GetDirectoryName(prepared.LaunchPath);
        return string.IsNullOrEmpty(launchDirectory) ? Path.GetTempPath() : launchDirectory;
    }

    /// <summary>Parses and validates a GitHub SHA-256 asset digest.</summary>
    /// <param name="digest">The digest value, such as <c>sha256:abc...</c>, or null.</param>
    /// <returns>The expected hash bytes, or null when no digest was supplied.</returns>
    private static byte[]? ParseExpectedSha256Digest(string? digest)
    {
        if (string.IsNullOrWhiteSpace(digest)) return null;

        const string prefix = "sha256:";
        var value = digest.Trim();
        if (!value.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidDataException(
                "The release asset uses an unsupported digest algorithm."
            );
        }

        var hex = value[prefix.Length..];
        if (hex.Length != 64)
        {
            throw new InvalidDataException("The release asset SHA-256 digest is malformed.");
        }

        try
        {
            return Convert.FromHexString(hex);
        }
        catch (FormatException ex)
        {
            throw new InvalidDataException(
                "The release asset SHA-256 digest is malformed.",
                ex
            );
        }
    }

    /// <summary>Extracts a portable Windows ZIP into a staging directory.</summary>
    /// <param name="archivePath">The ZIP archive path.</param>
    /// <param name="stagingDirectory">The destination staging directory.</param>
    private static void ExtractWindowsZip(string archivePath, string stagingDirectory)
    {
        Directory.CreateDirectory(stagingDirectory);
        ZipFile.ExtractToDirectory(archivePath, stagingDirectory, overwriteFiles: true);
        if (!File.Exists(Path.Join(stagingDirectory, "CHDStudio.exe")))
        {
            throw new InvalidDataException(
                "The update archive does not contain CHDStudio.exe."
            );
        }
    }

    /// <summary>Extracts a portable Linux tar.gz archive into a staging directory.</summary>
    /// <param name="archivePath">The tar.gz archive path.</param>
    /// <param name="stagingDirectory">The destination staging directory.</param>
    private static void ExtractLinuxTarGz(string archivePath, string stagingDirectory)
    {
        Directory.CreateDirectory(stagingDirectory);
        try
        {
            using var archive = File.OpenRead(archivePath);
            using var gzip = new GZipStream(archive, CompressionMode.Decompress);
            TarFile.ExtractToDirectory(gzip, stagingDirectory, overwriteFiles: true);
        }
        catch (ArgumentException ex) when (ex is not ArgumentNullException)
        {
            throw new InvalidDataException(
                "The update archive contains invalid paths.",
                ex
            );
        }

        var payloadDirectory = Path.Join(stagingDirectory, "CHDStudio");
        if (!File.Exists(Path.Join(payloadDirectory, "CHDStudio")))
        {
            throw new InvalidDataException(
                "The update archive does not contain the CHDStudio executable."
            );
        }

        SetExecutableMode(Path.Join(payloadDirectory, "CHDStudio"));
        var sevenZipPath = Path.Join(payloadDirectory, "7zz");
        if (File.Exists(sevenZipPath)) SetExecutableMode(sevenZipPath);
    }

    /// <summary>Ensures a file has execute bits set on Unix-like systems.</summary>
    /// <param name="path">The file path.</param>
    private static void SetExecutableMode(string path)
    {
        if (OperatingSystem.IsWindows()) return;

        var mode = File.GetUnixFileMode(path);
        File.SetUnixFileMode(
            path,
            mode
                | UnixFileMode.UserExecute
                | UnixFileMode.GroupExecute
                | UnixFileMode.OtherExecute
        );
    }

    /// <summary>Gets the running AppImage path, validating that it still exists.</summary>
    /// <returns>The full path of the running AppImage.</returns>
    private string GetRunningAppImagePath()
    {
        var appImagePath = _appImagePath;
        if (string.IsNullOrWhiteSpace(appImagePath) || !File.Exists(appImagePath))
        {
            throw new InvalidOperationException(
                "The running AppImage file could not be located for updating."
            );
        }

        if (string.IsNullOrEmpty(Path.GetDirectoryName(appImagePath)))
        {
            throw new InvalidOperationException(
                "The running AppImage has no parent directory."
            );
        }

        return appImagePath;
    }

    /// <summary>
    ///     Stages the verified AppImage replacement next to the target file so the detached helper
    ///     can atomically move it into place after the current process exits.
    /// </summary>
    /// <param name="appImagePath">Path of the running AppImage.</param>
    /// <param name="appImageDirectory">Directory containing the running AppImage.</param>
    /// <param name="assetPath">The verified downloaded AppImage path.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The adjacent staged replacement path.</returns>
    private static string StageAppImageReplacement(
        string appImagePath,
        string appImageDirectory,
        string assetPath,
        CancellationToken cancellationToken
    )
    {
        var stagedPath = Path.Join(
            appImageDirectory,
            "." + Path.GetFileName(appImagePath) + "." + Guid.NewGuid().ToString("N") + ".update"
        );
        try
        {
            File.Copy(assetPath, stagedPath, overwrite: true);
            if (!OperatingSystem.IsWindows())
            {
                var mode = File.GetUnixFileMode(appImagePath);
                File.SetUnixFileMode(
                    stagedPath,
                    mode
                        | UnixFileMode.UserExecute
                        | UnixFileMode.GroupExecute
                        | UnixFileMode.OtherExecute
                );
            }

            cancellationToken.ThrowIfCancellationRequested();
            return stagedPath;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            TryDeleteFile(stagedPath);
            throw;
        }
    }

    /// <summary>Mounts a macOS DMG, copies its CHDStudio folder into staging, and detaches it.</summary>
    /// <param name="dmgPath">The downloaded DMG path.</param>
    /// <param name="stagingDirectory">The staging root directory.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>A task that completes when the payload is staged and the image is detached.</returns>
    private static async Task ExtractMacDmgAsync(
        string dmgPath,
        string stagingDirectory,
        CancellationToken cancellationToken
    )
    {
        if (!OperatingSystem.IsMacOS())
        {
            throw new PlatformNotSupportedException(
                "Extracting a macOS update disk image is only supported on macOS."
            );
        }

        var mountDirectory = Path.Join(
            Path.GetTempPath(),
            "CHDStudio_Dmg_" + Guid.NewGuid().ToString("N")
        );
        Directory.CreateDirectory(mountDirectory);
        var attached = false;
        try
        {
            var attach = await RunProcessAsync(
                    "hdiutil",
                    ["attach", "-nobrowse", "-readonly", "-mountpoint", mountDirectory, dmgPath],
                    cancellationToken
                )
                .ConfigureAwait(false);
            if (attach.ExitCode != 0)
            {
                throw new InvalidDataException(
                    $"Could not mount the update disk image (hdiutil exit code {attach.ExitCode}): {attach.StandardError.Trim()}"
                );
            }

            attached = true;
            var sourceDirectory = Path.Join(mountDirectory, "CHDStudio");
            if (!Directory.Exists(sourceDirectory))
            {
                throw new InvalidDataException(
                    "The update disk image does not contain the CHDStudio folder."
                );
            }

            CopyDirectory(
                sourceDirectory,
                Path.Join(stagingDirectory, "CHDStudio")
            );
        }
        finally
        {
            if (attached)
            {
                try
                {
                    var detach = await RunProcessAsync(
                            "hdiutil",
                            ["detach", mountDirectory, "-quiet"],
                            CancellationToken.None
                        )
                        .ConfigureAwait(false);
                    if (detach.ExitCode != 0)
                    {
                        Logger.Debug(
                            "hdiutil detach exited with code {ExitCode}: {Error}",
                            detach.ExitCode,
                            detach.StandardError
                        );
                    }
                }
                catch (Exception ex)
                    when (ex is Win32Exception or InvalidOperationException or IOException)
                {
                    Logger.Debug(ex, "Could not detach the update disk image.");
                }
            }

            TryDeleteDirectory(mountDirectory);
        }
    }

    /// <summary>Copies all files in a directory tree into another directory.</summary>
    /// <param name="sourceDirectory">The source directory.</param>
    /// <param name="destinationDirectory">The destination directory.</param>
    private static void CopyDirectory(string sourceDirectory, string destinationDirectory)
    {
        Directory.CreateDirectory(destinationDirectory);
        foreach (
            var sourceFile in Directory.EnumerateFiles(
                sourceDirectory,
                "*",
                SearchOption.AllDirectories
            )
        )
        {
            var relativePath = Path.GetRelativePath(sourceDirectory, sourceFile);
            var destinationFile = Path.Join(destinationDirectory, relativePath);
            var parentDirectory = Path.GetDirectoryName(destinationFile);
            if (!string.IsNullOrEmpty(parentDirectory))
            {
                Directory.CreateDirectory(parentDirectory);
            }

            File.Copy(sourceFile, destinationFile, overwrite: true);
        }
    }

    /// <summary>Runs an external command and captures its output.</summary>
    /// <param name="fileName">The executable to start.</param>
    /// <param name="arguments">Arguments to pass.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The exit code and captured output.</returns>
    private static async Task<(int ExitCode, string StandardOutput, string StandardError)> RunProcessAsync(
        string fileName,
        IReadOnlyList<string> arguments,
        CancellationToken cancellationToken
    )
    {
        var startInfo = new ProcessStartInfo(fileName)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };
        foreach (var argument in arguments)
        {
            startInfo.ArgumentList.Add(argument);
        }

        using var process =
            Process.Start(startInfo)
            ?? throw new InvalidOperationException($"Could not start {fileName}.");
        var stdoutTask = process.StandardOutput.ReadToEndAsync(CancellationToken.None);
        var stderrTask = process.StandardError.ReadToEndAsync(CancellationToken.None);
        try
        {
            await process.WaitForExitAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            try
            {
                process.Kill(entireProcessTree: true);
            }
            catch (Exception ex)
                when (ex is InvalidOperationException or NotSupportedException or Win32Exception)
            {
                Logger.Debug(ex, "Could not terminate {FileName} after cancellation.", fileName);
            }

            await Task.WhenAll(stdoutTask, stderrTask).ConfigureAwait(false);
            throw;
        }

        var stdout = await stdoutTask.ConfigureAwait(false);
        var stderr = await stderrTask.ConfigureAwait(false);
        return (process.ExitCode, stdout, stderr);
    }

    /// <summary>Verifies that a directory exists and accepts new files.</summary>
    /// <param name="directory">The directory to probe.</param>
    private static void EnsureDirectoryWritable(string directory)
    {
        if (!Directory.Exists(directory))
        {
            throw new DirectoryNotFoundException(
                $"The application folder does not exist: {directory}"
            );
        }

        var probePath = Path.Join(
            directory,
            ".chdstudio-update-probe-" + Guid.NewGuid().ToString("N")
        );
        try
        {
            using (File.Create(probePath)) { }
            File.Delete(probePath);
        }
        catch (Exception ex)
            when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            TryDeleteFile(probePath);
            throw new InvalidOperationException(
                $"The application folder is not writable: {directory}",
                ex
            );
        }
    }

    /// <summary>Returns a persistent log path for helper scripts.</summary>
    /// <returns>The helper log path.</returns>
    private static string GetUpdateLogPath()
    {
        var baseDirectory = Environment.GetFolderPath(
            Environment.SpecialFolder.LocalApplicationData
        );
        if (string.IsNullOrWhiteSpace(baseDirectory))
        {
            baseDirectory = Path.GetTempPath();
        }

        var directory = Path.Join(baseDirectory, AppConfig.ApplicationName);
        try
        {
            Directory.CreateDirectory(directory);
            return Path.Join(directory, "update.log");
        }
        catch (Exception ex)
            when (ex is IOException
                or UnauthorizedAccessException
                or NotSupportedException
                or System.Security.SecurityException
                or ArgumentException
            )
        {
            Logger.Debug(ex, "Could not create the update log directory; using the temp folder.");
            return Path.Join(Path.GetTempPath(), "CHDStudio_update.log");
        }
    }

    /// <summary>Creates a temporary helper script owned and readable only by the current user.</summary>
    /// <param name="extension">The file extension, including the dot.</param>
    /// <param name="content">The script content.</param>
    /// <returns>The temporary script path.</returns>
    private static string WriteTempScript(string extension, string content)
    {
        var scriptPath = Path.Join(
            Path.GetTempPath(),
            "chdstudio-update-" + Guid.NewGuid().ToString("N") + extension
        );
        var options = new FileStreamOptions
        {
            Mode = FileMode.CreateNew,
            Access = FileAccess.Write,
            Share = FileShare.None
        };
        if (!OperatingSystem.IsWindows())
        {
            options.UnixCreateMode =
                UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute;
        }

        using var stream = new FileStream(scriptPath, options);
        using var writer = new StreamWriter(stream, new UTF8Encoding(false));
        writer.Write(content);
        return scriptPath;
    }

    /// <summary>Creates a private temporary directory (0700 on Unix) or a normal directory on Windows.</summary>
    /// <param name="path">Directory path to create.</param>
    private static void CreatePrivateDirectory(string path)
    {
        if (OperatingSystem.IsWindows())
        {
            Directory.CreateDirectory(path);
            return;
        }

        Directory.CreateDirectory(
            path,
            UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute
        );
    }

    /// <summary>Schedules the Windows setup helper script.</summary>
    /// <param name="prepared">The prepared update.</param>
    /// <param name="logPath">The helper log path.</param>
    private static void ScheduleWindowsSetupHelper(PreparedUpdate prepared, string logPath)
    {
        if (!OperatingSystem.IsWindows())
        {
            throw new PlatformNotSupportedException(
                "The Windows setup helper can only run on Windows."
            );
        }

        var installerPath =
            prepared.InstallerPath
            ?? throw new InvalidOperationException("The Windows installer path is missing.");
        const string script = """
            param(
                [int]$WaitPid,
                [string]$InstallerPath,
                [string]$InstallDirectory,
                [string]$LaunchPath,
                [string]$LogPath,
                [string]$UpdateDirectory,
                [switch]$PerUser
            )
            $ErrorActionPreference = 'Stop'
            function Write-UpdateLog([string]$Message) {
                try {
                    Add-Content -LiteralPath $LogPath -Value ("{0:yyyy-MM-dd HH:mm:ss} {1}" -f (Get-Date), $Message) -ErrorAction Stop
                }
                catch { }
            }
            try {
                while ($null -ne (Get-Process -Id $WaitPid -ErrorAction SilentlyContinue)) {
                    Start-Sleep -Milliseconds 250
                }
            }
            catch { }
            $installerArgs = @('/VERYSILENT', '/SUPPRESSMSGBOXES', '/NORESTART', ('/DIR="' + $InstallDirectory + '"'))
            if ($PerUser) {
                $installerArgs += '/CURRENTUSER'
            }
            try {
                $installer = Start-Process -FilePath $InstallerPath -ArgumentList $installerArgs -Wait -PassThru -ErrorAction Stop
                Write-UpdateLog ("Installer exit code: " + $installer.ExitCode)
            }
            catch {
                Write-UpdateLog ("Installer failed: " + $_.Exception.Message)
            }
            try {
                if (Test-Path -LiteralPath $LaunchPath -PathType Leaf) {
                    Start-Process -FilePath $LaunchPath -WorkingDirectory (Split-Path -Parent $LaunchPath) -ErrorAction Stop
                }
                else {
                    Write-UpdateLog ("Launch path not found: " + $LaunchPath)
                }
            }
            catch {
                Write-UpdateLog ("Could not restart application: " + $_.Exception.Message)
            }
            try {
                Remove-Item -LiteralPath $UpdateDirectory -Recurse -Force -ErrorAction SilentlyContinue
            }
            catch { }
            try {
                Remove-Item -LiteralPath $PSCommandPath -Force -ErrorAction SilentlyContinue
            }
            catch { }
            """;

        var scriptPath = WriteTempScript(".ps1", script);
        try
        {
            var startInfo = CreatePowerShellStartInfo(scriptPath, GetHelperWorkingDirectory(prepared));
            AddPowerShellArgument(startInfo, "-WaitPid", Environment.ProcessId.ToString(CultureInfo.InvariantCulture));
            AddPowerShellArgument(startInfo, "-InstallerPath", installerPath);
            AddPowerShellArgument(startInfo, "-InstallDirectory", prepared.TargetDirectory);
            AddPowerShellArgument(startInfo, "-LaunchPath", prepared.LaunchPath);
            AddPowerShellArgument(startInfo, "-LogPath", logPath);
            AddPowerShellArgument(startInfo, "-UpdateDirectory", prepared.UpdateDirectory);
            if (prepared.IsPerUserInstall) startInfo.ArgumentList.Add("-PerUser");
            using var process =
                Process.Start(startInfo)
                ?? throw new InvalidOperationException("The update helper process did not start.");
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            TryDeleteFile(scriptPath);
            throw;
        }
    }

    /// <summary>Schedules the Windows portable ZIP overlay helper script.</summary>
    /// <param name="prepared">The prepared update.</param>
    /// <param name="logPath">The helper log path.</param>
    private static void ScheduleWindowsPortableHelper(PreparedUpdate prepared, string logPath)
    {
        if (!OperatingSystem.IsWindows())
        {
            throw new PlatformNotSupportedException(
                "The Windows portable helper can only run on Windows."
            );
        }

        var stagingDirectory =
            prepared.StagingDirectory
            ?? throw new InvalidOperationException("The Windows update staging directory is missing.");
        const string script = """
            param(
                [int]$WaitPid,
                [string]$SourceDirectory,
                [string]$TargetDirectory,
                [string]$LaunchPath,
                [string]$LogPath,
                [string]$UpdateDirectory
            )
            $ErrorActionPreference = 'Stop'
            function Write-UpdateLog([string]$Message) {
                try {
                    Add-Content -LiteralPath $LogPath -Value ("{0:yyyy-MM-dd HH:mm:ss} {1}" -f (Get-Date), $Message) -ErrorAction Stop
                }
                catch { }
            }
            try {
                while ($null -ne (Get-Process -Id $WaitPid -ErrorAction SilentlyContinue)) {
                    Start-Sleep -Milliseconds 250
                }
            }
            catch { }
            $backupDirectory = Join-Path ([IO.Path]::GetTempPath()) ("chdstudio-update-backup-" + [Guid]::NewGuid().ToString('N'))
            $changed = New-Object System.Collections.Generic.List[string]
            $added = New-Object System.Collections.Generic.List[string]
            try {
                $sourceFiles = @(Get-ChildItem -LiteralPath $SourceDirectory -File -ErrorAction Stop)
                if ($sourceFiles.Count -eq 0) { throw 'No update files were staged.' }
                New-Item -ItemType Directory -Path $backupDirectory -Force | Out-Null
                foreach ($file in $sourceFiles) {
                    $destination = Join-Path $TargetDirectory $file.Name
                    if (Test-Path -LiteralPath $destination -PathType Leaf) {
                        Copy-Item -LiteralPath $destination -Destination (Join-Path $backupDirectory $file.Name) -Force -ErrorAction Stop
                        $changed.Add($file.Name)
                    }
                    else {
                        $added.Add($file.Name)
                    }
                    Copy-Item -LiteralPath $file.FullName -Destination $destination -Force -ErrorAction Stop
                }
            }
            catch {
                Write-UpdateLog ("Update copy failed: " + $_.Exception.Message)
                foreach ($name in $changed) {
                    try {
                        Copy-Item -LiteralPath (Join-Path $backupDirectory $name) -Destination (Join-Path $TargetDirectory $name) -Force -ErrorAction Stop
                    }
                    catch { Write-UpdateLog ("Could not restore " + $name + ": " + $_.Exception.Message) }
                }
                foreach ($name in $added) {
                    try {
                        Remove-Item -LiteralPath (Join-Path $TargetDirectory $name) -Force -ErrorAction Stop
                    }
                    catch { }
                }
            }
            try {
                if (Test-Path -LiteralPath $LaunchPath -PathType Leaf) {
                    Start-Process -FilePath $LaunchPath -WorkingDirectory $TargetDirectory -ErrorAction Stop
                }
                else {
                    Write-UpdateLog ("Launch path not found: " + $LaunchPath)
                }
            }
            catch {
                Write-UpdateLog ("Could not restart application: " + $_.Exception.Message)
            }
            try { Remove-Item -LiteralPath $backupDirectory -Recurse -Force -ErrorAction SilentlyContinue } catch { }
            try { Remove-Item -LiteralPath $UpdateDirectory -Recurse -Force -ErrorAction SilentlyContinue } catch { }
            try { Remove-Item -LiteralPath $PSCommandPath -Force -ErrorAction SilentlyContinue } catch { }
            """;

        var scriptPath = WriteTempScript(".ps1", script);
        try
        {
            var startInfo = CreatePowerShellStartInfo(scriptPath, GetHelperWorkingDirectory(prepared));
            AddPowerShellArgument(startInfo, "-WaitPid", Environment.ProcessId.ToString(CultureInfo.InvariantCulture));
            AddPowerShellArgument(startInfo, "-SourceDirectory", stagingDirectory);
            AddPowerShellArgument(startInfo, "-TargetDirectory", prepared.TargetDirectory);
            AddPowerShellArgument(startInfo, "-LaunchPath", prepared.LaunchPath);
            AddPowerShellArgument(startInfo, "-LogPath", logPath);
            AddPowerShellArgument(startInfo, "-UpdateDirectory", prepared.UpdateDirectory);
            using var process =
                Process.Start(startInfo)
                ?? throw new InvalidOperationException("The update helper process did not start.");
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            TryDeleteFile(scriptPath);
            throw;
        }
    }

    /// <summary>
    ///     Schedules a POSIX helper that atomically moves a staged AppImage replacement into place
    ///     after the current process exits, then restarts the AppImage.
    /// </summary>
    /// <param name="prepared">The prepared update.</param>
    /// <param name="logPath">The helper log path.</param>
    private static void SchedulePosixAppImageHelper(PreparedUpdate prepared, string logPath)
    {
        if (OperatingSystem.IsWindows())
        {
            throw new PlatformNotSupportedException(
                "The POSIX update helper cannot run on Windows."
            );
        }

        var stagedReplacement =
            prepared.StagedReplacementPath
            ?? throw new InvalidOperationException("The AppImage replacement path is missing.");
        const string script = """
            #!/bin/sh
            pid="$1"
            staged_path="$2"
            launch_path="$3"
            log_path="$4"
            update_dir="$5"

            while kill -0 "$pid" 2>/dev/null; do
                sleep 0.2
            done

            if [ -f "$staged_path" ] && mv -f "$staged_path" "$launch_path" 2>/dev/null; then
                chmod 755 "$launch_path" 2>/dev/null || true
            else
                printf '%s\n' "Could not replace the AppImage at $launch_path" >> "$log_path" 2>/dev/null
                rm -f "$staged_path" 2>/dev/null || true
            fi
            if [ -x "$launch_path" ]; then
                nohup "$launch_path" >/dev/null 2>&1 &
            else
                printf '%s\n' "Updated executable is missing or not executable: $launch_path" >> "$log_path" 2>/dev/null
            fi
            if [ -n "$update_dir" ] && [ -d "$update_dir" ]; then
                rm -rf "$update_dir" 2>/dev/null || true
            fi
            rm -f "$0" 2>/dev/null || true
            exit 0
            """;

        var scriptPath = WriteTempScript(".sh", script);
        try
        {
            StartPosixHelper(
                scriptPath,
                prepared.TargetDirectory,
                Environment.ProcessId.ToString(CultureInfo.InvariantCulture),
                stagedReplacement,
                prepared.LaunchPath,
                logPath,
                prepared.UpdateDirectory
            );
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            TryDeleteFile(scriptPath);
            throw;
        }
    }

    /// <summary>Schedules a POSIX helper that overlays a staged payload and restarts the app.</summary>
    /// <param name="prepared">The prepared update.</param>
    /// <param name="logPath">The helper log path.</param>
    private static void SchedulePosixOverlayHelper(PreparedUpdate prepared, string logPath)
    {
        if (OperatingSystem.IsWindows())
        {
            throw new PlatformNotSupportedException(
                "The POSIX update helper cannot run on Windows."
            );
        }

        var stagingDirectory =
            prepared.StagingDirectory
            ?? throw new InvalidOperationException("The POSIX update staging directory is missing.");
        const string script = """
            #!/bin/sh
            umask 077
            pid="$1"
            source_dir="$2"
            target_dir="$3"
            launch_path="$4"
            log_path="$5"
            update_dir="$6"

            while kill -0 "$pid" 2>/dev/null; do
                sleep 0.2
            done

            backup_dir=""
            rollback_failed=0
            failed=0
            backup_dir=$(mktemp -d "${TMPDIR:-/tmp}/chdstudio-update-backup.XXXXXX" 2>/dev/null) || backup_dir=""
            if [ -z "$backup_dir" ] || [ ! -d "$backup_dir" ]; then
                printf '%s\n' "Update backup directory could not be created" >> "$log_path" 2>/dev/null
                failed=1
            else
                added_dir="$backup_dir/.added"
                if ! mkdir "$added_dir" 2>/dev/null; then
                    printf '%s\n' "Update backup directory is not usable" >> "$log_path" 2>/dev/null
                    failed=1
                fi
            fi
            if [ "$failed" -eq 0 ]; then
                for source in "$source_dir"/* "$source_dir"/.[!.]* "$source_dir"/..?*; do
                    [ -f "$source" ] || continue
                    name=$(basename "$source")
                    destination="$target_dir/$name"
                    if [ -f "$destination" ]; then
                        if ! cp -p "$destination" "$backup_dir/$name" 2>/dev/null; then
                            printf '%s\n' "Update backup failed for $name" >> "$log_path" 2>/dev/null
                            failed=1
                            break
                        fi
                    else
                        if ! : > "$added_dir/$name" 2>/dev/null; then
                            printf '%s\n' "Update tracking failed for $name" >> "$log_path" 2>/dev/null
                            failed=1
                            break
                        fi
                    fi
                    temporary_destination="$target_dir/.$name.update.$$"
                    if cp -p "$source" "$temporary_destination" 2>/dev/null && mv -f "$temporary_destination" "$destination" 2>/dev/null; then
                        :
                    else
                        rm -f "$temporary_destination" 2>/dev/null || true
                        printf '%s\n' "Update copy failed for $name" >> "$log_path" 2>/dev/null
                        failed=1
                        break
                    fi
                done
            fi
            if [ "$failed" -ne 0 ]; then
                if [ -n "$backup_dir" ] && [ -d "$backup_dir" ]; then
                    if [ -d "$backup_dir/.added" ]; then
                        for marker in "$backup_dir/.added"/* "$backup_dir/.added"/.[!.]* "$backup_dir/.added"/..?*; do
                            [ -f "$marker" ] || continue
                            name=$(basename "$marker")
                            rm -f "$target_dir/$name" 2>/dev/null || rollback_failed=1
                        done
                    fi
                    for backup in "$backup_dir"/* "$backup_dir"/.[!.]* "$backup_dir"/..?*; do
                        [ -f "$backup" ] || continue
                        name=$(basename "$backup")
                        cp -p "$backup" "$target_dir/$name" 2>/dev/null || rollback_failed=1
                    done
                fi
            fi
            if [ -n "$backup_dir" ] && [ -d "$backup_dir" ]; then
                rm -rf "$backup_dir" 2>/dev/null || true
            fi
            if [ "$failed" -eq 0 ] || [ "$rollback_failed" -eq 0 ]; then
                chmod 755 "$target_dir/CHDStudio" 2>/dev/null || true
                if [ -f "$target_dir/7zz" ]; then
                    chmod 755 "$target_dir/7zz" 2>/dev/null || true
                fi
                if [ -x "$launch_path" ]; then
                    nohup "$launch_path" >/dev/null 2>&1 &
                else
                    printf '%s\n' "Updated executable is missing or not executable: $launch_path" >> "$log_path" 2>/dev/null
                fi
            else
                printf '%s\n' "Update failed and rollback was incomplete; not restarting the application" >> "$log_path" 2>/dev/null
            fi
            if [ -n "$update_dir" ] && [ -d "$update_dir" ]; then
                rm -rf "$update_dir" 2>/dev/null || true
            fi
            rm -f "$0" 2>/dev/null || true
            exit 0
            """;

        var scriptPath = WriteTempScript(".sh", script);
        try
        {
            StartPosixHelper(
                scriptPath,
                prepared.TargetDirectory,
                Environment.ProcessId.ToString(CultureInfo.InvariantCulture),
                stagingDirectory,
                prepared.TargetDirectory,
                prepared.LaunchPath,
                logPath,
                prepared.UpdateDirectory
            );
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            TryDeleteFile(scriptPath);
            throw;
        }
    }

    /// <summary>Creates a hidden PowerShell process start configuration for a helper script.</summary>
    /// <param name="scriptPath">The helper script path.</param>
    /// <param name="workingDirectory">The working directory.</param>
    /// <returns>The process configuration.</returns>
    private static ProcessStartInfo CreatePowerShellStartInfo(
        string scriptPath,
        string workingDirectory
    )
    {
        var startInfo = new ProcessStartInfo("powershell.exe")
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            WorkingDirectory = workingDirectory
        };
        startInfo.ArgumentList.Add("-NoProfile");
        startInfo.ArgumentList.Add("-NonInteractive");
        startInfo.ArgumentList.Add("-ExecutionPolicy");
        startInfo.ArgumentList.Add("Bypass");
        startInfo.ArgumentList.Add("-File");
        startInfo.ArgumentList.Add(scriptPath);
        return startInfo;
    }

    /// <summary>Adds a named argument and its value to a process start configuration.</summary>
    /// <param name="startInfo">The process start configuration.</param>
    /// <param name="name">The parameter name.</param>
    /// <param name="value">The parameter value.</param>
    private static void AddPowerShellArgument(
        ProcessStartInfo startInfo,
        string name,
        string value
    )
    {
        startInfo.ArgumentList.Add(name);
        startInfo.ArgumentList.Add(value);
    }

    /// <summary>Starts a detached POSIX shell helper script.</summary>
    /// <param name="scriptPath">The script path.</param>
    /// <param name="workingDirectory">The working directory.</param>
    /// <param name="arguments">Arguments passed to the script.</param>
    private static void StartPosixHelper(
        string scriptPath,
        string workingDirectory,
        params string[] arguments
    )
    {
        var startInfo = new ProcessStartInfo("/bin/sh")
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            WorkingDirectory = workingDirectory
        };
        startInfo.ArgumentList.Add(scriptPath);
        foreach (var argument in arguments) startInfo.ArgumentList.Add(argument);
        using var process =
            Process.Start(startInfo)
            ?? throw new InvalidOperationException("The update helper process did not start.");
    }

    /// <summary>Deletes a file, ignoring expected cleanup failures.</summary>
    /// <param name="path">The file path.</param>
    private static void TryDeleteFile(string path)
    {
        try
        {
            if (File.Exists(path)) File.Delete(path);
        }
        catch (Exception ex)
            when (ex is IOException
                or UnauthorizedAccessException
                or ArgumentException
                or NotSupportedException
                or System.Security.SecurityException
            )
        {
            Logger.Debug(ex, "Could not delete a temporary update file.");
        }
    }

    /// <summary>Deletes a directory tree, ignoring expected cleanup failures.</summary>
    /// <param name="path">The directory path.</param>
    private static void TryDeleteDirectory(string path)
    {
        try
        {
            if (Directory.Exists(path)) Directory.Delete(path, recursive: true);
        }
        catch (Exception ex)
            when (ex is IOException
                or UnauthorizedAccessException
                or ArgumentException
                or NotSupportedException
                or System.Security.SecurityException
            )
        {
            Logger.Debug(ex, "Could not delete temporary update directory.");
        }
    }
}

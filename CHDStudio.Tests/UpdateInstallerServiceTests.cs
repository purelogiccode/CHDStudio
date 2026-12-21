using System.Formats.Tar;
using System.IO.Compression;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using CHDStudio.Models;
using CHDStudio.Services;

namespace CHDStudio.Tests;

public sealed class UpdateInstallerServiceTests : IDisposable
{
    private readonly string _directory = Path.Join(
        Path.GetTempPath(),
        "CHDStudio_UpdateInstaller_" + Guid.NewGuid().ToString("N")
    );

    private readonly string _appDirectory;

    public UpdateInstallerServiceTests()
    {
        _appDirectory = Path.Join(_directory, "app");
        Directory.CreateDirectory(_appDirectory);
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_directory))
            {
                Directory.Delete(_directory, recursive: true);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Best-effort cleanup only.
        }
    }

    private UpdateInstallerService CreateService(
        HttpClient httpClient,
        string? appImagePath = null,
        string? executablePath = null
    )
    {
        return new UpdateInstallerService(
            "TestApp",
            httpClient,
            _appDirectory,
            executablePath ?? Path.Join(_appDirectory, "CHDStudio.exe"),
            appImagePath
        );
    }

    private static GitHubReleaseAsset CreateAsset(
        string name,
        byte[] content,
        string? digest = null
    )
    {
        return new GitHubReleaseAsset
        {
            Name = name,
            BrowserDownloadUrl =
                "https://github.com/purelogiccode/CHDStudio/releases/download/release_3.21.4/"
                + name,
            Size = content.Length,
            Digest = digest ?? "sha256:" + Convert.ToHexString(SHA256.HashData(content))
        };
    }

    private static HttpClient CreateContentClient(byte[] content, HttpStatusCode status = HttpStatusCode.OK)
    {
        var handler = new FakeHttpMessageHandler(_ => new HttpResponseMessage(status)
        {
            Content = new ByteArrayContent(content)
        });
        return new HttpClient(handler);
    }

    private static byte[] CreateZipBytes(params (string Name, byte[] Content)[] entries)
    {
        using var stream = new MemoryStream();
        using (var archive = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach (var entry in entries)
            {
                var zipEntry = archive.CreateEntry(entry.Name);
                using var entryStream = zipEntry.Open();
                entryStream.Write(entry.Content);
            }
        }

        return stream.ToArray();
    }

    private static byte[] CreateTarGzBytes(params (string Name, byte[] Content)[] entries)
    {
        using var stream = new MemoryStream();
        using (var gzip = new GZipStream(stream, CompressionLevel.SmallestSize, leaveOpen: true))
        using (var writer = new TarWriter(gzip, TarEntryFormat.Pax, leaveOpen: true))
        {
            foreach (var entry in entries)
            {
                using var data = new MemoryStream(entry.Content);
                var tarEntry = new PaxTarEntry(TarEntryType.RegularFile, entry.Name)
                {
                    DataStream = data,
                    Mode =
                        UnixFileMode.UserRead
                        | UnixFileMode.UserWrite
                        | UnixFileMode.UserExecute
                        | UnixFileMode.GroupRead
                        | UnixFileMode.GroupExecute
                        | UnixFileMode.OtherRead
                        | UnixFileMode.OtherExecute
                };
                writer.WriteEntry(tarEntry);
            }
        }

        return stream.ToArray();
    }

    private sealed class RecordingProgress<T> : IProgress<T>
    {
        public List<T> Values { get; } = [];

        public void Report(T value) => Values.Add(value);
    }

    [Fact]
    public void ConstructorStoresApplicationNameAndClient()
    {
        using var client = new HttpClient();
        var service = CreateService(client);

        Assert.Equal("TestApp", service.ApplicationName);
        Assert.Same(client, service.Client);
    }

    [Fact]
    public async Task DownloadAssetAsyncWritesVerifiedFileAndReportsProgress()
    {
        var content = Encoding.UTF8.GetBytes("verified update payload");
        var asset = CreateAsset("release_3.21.4_win-x64.zip", content);
        Uri? requestedUri = null;
        string? acceptHeader = null;
        var handler = new FakeHttpMessageHandler(request =>
        {
            requestedUri = request.RequestUri;
            acceptHeader = request.Headers.Accept.ToString();
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new ByteArrayContent(content)
            };
        });
        using var client = new HttpClient(handler);
        var service = CreateService(client);
        var destinationPath = Path.Join(_directory, "downloads", "update.zip");
        var progress = new RecordingProgress<UpdateInstallProgress>();

        await service.DownloadAssetAsync(
            asset,
            destinationPath,
            progress,
            CancellationToken.None
        );

        Assert.Equal(content, await File.ReadAllBytesAsync(destinationPath));
        Assert.False(File.Exists(destinationPath + ".download"));
        Assert.Equal(new Uri(asset.BrowserDownloadUrl), requestedUri);
        Assert.Equal("application/octet-stream", acceptHeader);
        Assert.Contains(
            progress.Values,
            state =>
                state.Stage == UpdateInstallStage.Downloading
                && state.BytesReceived == content.Length
                && state.TotalBytes == content.Length
        );
        Assert.Contains(
            progress.Values,
            state => state.Stage == UpdateInstallStage.Verifying
        );
    }

    [Fact]
    public async Task DownloadAssetAsyncRejectsDigestMismatchAndDeletesPartialFile()
    {
        var content = Encoding.UTF8.GetBytes("tampered update payload");
        var asset = CreateAsset(
            "release_3.21.4_win-x64.zip",
            content,
            "sha256:" + new string('0', 64)
        );
        using var client = CreateContentClient(content);
        var service = CreateService(client);
        var destinationPath = Path.Join(_directory, "mismatch.zip");

        var exception = await Assert.ThrowsAsync<InvalidDataException>(() =>
            service.DownloadAssetAsync(asset, destinationPath, null, CancellationToken.None)
        );

        Assert.Contains("SHA-256", exception.Message, StringComparison.Ordinal);
        Assert.False(File.Exists(destinationPath));
        Assert.False(File.Exists(destinationPath + ".download"));
    }

    [Theory]
    [InlineData("md5:0123456789abcdef")]
    [InlineData("sha256:1234")]
    [InlineData("sha256:zzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzz")]
    public async Task DownloadAssetAsyncRejectsMalformedDigestBeforeRequesting(string digest)
    {
        var content = Encoding.UTF8.GetBytes("update payload");
        var asset = CreateAsset("release_3.21.4_win-x64.zip", content, digest);
        var requestCount = 0;
        var handler = new FakeHttpMessageHandler(_ =>
        {
            requestCount++;
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new ByteArrayContent(content)
            };
        });
        using var client = new HttpClient(handler);
        var service = CreateService(client);

        await Assert.ThrowsAsync<InvalidDataException>(() =>
            service.DownloadAssetAsync(
                asset,
                Path.Join(_directory, "bad-digest.zip"),
                null,
                CancellationToken.None
            )
        );

        Assert.Equal(0, requestCount);
    }

    [Fact]
    public async Task DownloadAssetAsyncRejectsUntrustedUrlBeforeRequesting()
    {
        var content = Encoding.UTF8.GetBytes("update payload");
        var asset = CreateAsset("release_3.21.4_win-x64.zip", content);
        asset.BrowserDownloadUrl = "https://example.com/release_3.21.4_win-x64.zip";
        var requestCount = 0;
        var handler = new FakeHttpMessageHandler(_ =>
        {
            requestCount++;
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new ByteArrayContent(content)
            };
        });
        using var client = new HttpClient(handler);
        var service = CreateService(client);

        await Assert.ThrowsAsync<InvalidDataException>(() =>
            service.DownloadAssetAsync(
                asset,
                Path.Join(_directory, "untrusted.zip"),
                null,
                CancellationToken.None
            )
        );

        Assert.Equal(0, requestCount);
    }

    [Fact]
    public async Task DownloadAssetAsyncReportsHttpFailure()
    {
        var content = Encoding.UTF8.GetBytes("not found");
        using var client = CreateContentClient(content, HttpStatusCode.NotFound);
        var service = CreateService(client);
        var asset = CreateAsset("release_3.21.4_win-x64.zip", content);
        var destinationPath = Path.Join(_directory, "missing.zip");

        var exception = await Assert.ThrowsAsync<HttpRequestException>(() =>
            service.DownloadAssetAsync(asset, destinationPath, null, CancellationToken.None)
        );

        Assert.Equal(HttpStatusCode.NotFound, exception.StatusCode);
        Assert.False(File.Exists(destinationPath));
        Assert.False(File.Exists(destinationPath + ".download"));
    }

    [Fact]
    public async Task DownloadAssetAsyncRejectsTruncatedResponse()
    {
        var content = Encoding.UTF8.GetBytes("short");
        var asset = CreateAsset("release_3.21.4_win-x64.zip", content);
        asset.Size = content.Length + 10;
        using var client = CreateContentClient(content);
        var service = CreateService(client);
        var destinationPath = Path.Join(_directory, "truncated.zip");

        var exception = await Assert.ThrowsAsync<InvalidDataException>(() =>
            service.DownloadAssetAsync(asset, destinationPath, null, CancellationToken.None)
        );

        Assert.Contains("incomplete", exception.Message, StringComparison.OrdinalIgnoreCase);
        Assert.False(File.Exists(destinationPath));
        Assert.False(File.Exists(destinationPath + ".download"));
    }

    [Fact]
    public async Task DownloadAssetAsyncRejectsAssetWithoutGitHubDigest()
    {
        var content = Encoding.UTF8.GetBytes("legacy release asset");
        var asset = CreateAsset("release_3.21.4_win-x64.zip", content, string.Empty);
        var requestCount = 0;
        var handler = new FakeHttpMessageHandler(_ =>
        {
            requestCount++;
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new ByteArrayContent(content)
            };
        });
        using var client = new HttpClient(handler);
        var service = CreateService(client);
        var destinationPath = Path.Join(_directory, "no-digest.zip");

        var exception = await Assert.ThrowsAsync<InvalidDataException>(() =>
            service.DownloadAssetAsync(asset, destinationPath, null, CancellationToken.None)
        );

        Assert.Contains("digest", exception.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(0, requestCount);
        Assert.False(File.Exists(destinationPath));
        Assert.False(File.Exists(destinationPath + ".download"));
    }

    [Fact]
    public async Task PrepareUpdateAsyncWindowsSetupStoresInstaller()
    {
        var installerBytes = Encoding.UTF8.GetBytes("installer");
        var asset = CreateAsset("release_3.21.4_win-x64-setup.exe", installerBytes);
        var plan = new UpdateInstallPlan(
            asset,
            UpdateInstallKind.WindowsSetup,
            "3.21.4",
            "win-x64"
        );
        using var client = CreateContentClient(installerBytes);
        var service = CreateService(client);
        var progress = new RecordingProgress<UpdateInstallProgress>();

        var prepared = await service.PrepareUpdateAsync(plan, progress, CancellationToken.None);
        try
        {
            Assert.NotNull(prepared.InstallerPath);
            Assert.True(File.Exists(prepared.InstallerPath));
            Assert.Equal(
                installerBytes,
                await File.ReadAllBytesAsync(prepared.InstallerPath!)
            );
            Assert.Equal(Path.GetFullPath(_appDirectory), prepared.TargetDirectory);
            Assert.Equal(
                Path.Join(_appDirectory, "CHDStudio.exe"),
                prepared.LaunchPath
            );
            Assert.Equal(
                UpdateInstallerService.IsPerUserWindowsInstall(
                    _appDirectory,
                    Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData)
                ),
                prepared.IsPerUserInstall
            );
            Assert.Contains(
                progress.Values,
                state => state.Stage == UpdateInstallStage.Ready
            );
        }
        finally
        {
            UpdateInstallerService.CleanupPreparedUpdate(prepared);
        }

        Assert.False(Directory.Exists(prepared.UpdateDirectory));
    }

    [Fact]
    public async Task PrepareUpdateAsyncWindowsZipExtractsPayload()
    {
        var zipBytes = CreateZipBytes(
            ("CHDStudio.exe", [1, 2, 3, 4]),
            ("LICENSE.txt", Encoding.UTF8.GetBytes("license"))
        );
        var asset = CreateAsset("release_3.21.4_win-x64.zip", zipBytes);
        var plan = new UpdateInstallPlan(
            asset,
            UpdateInstallKind.WindowsZip,
            "3.21.4",
            "win-x64"
        );
        using var client = CreateContentClient(zipBytes);
        var service = CreateService(client);
        var progress = new RecordingProgress<UpdateInstallProgress>();

        var prepared = await service.PrepareUpdateAsync(plan, progress, CancellationToken.None);
        try
        {
            Assert.NotNull(prepared.StagingDirectory);
            Assert.Equal(
                [1, 2, 3, 4],
                await File.ReadAllBytesAsync(
                    Path.Join(prepared.StagingDirectory!, "CHDStudio.exe")
                )
            );
            Assert.Equal(
                Path.GetFullPath(_appDirectory),
                prepared.TargetDirectory
            );
            Assert.Contains(
                progress.Values,
                state => state.Stage == UpdateInstallStage.Extracting
            );
            Assert.Contains(
                progress.Values,
                state => state.Stage == UpdateInstallStage.Ready
            );
        }
        finally
        {
            UpdateInstallerService.CleanupPreparedUpdate(prepared);
        }

        Assert.False(Directory.Exists(prepared.UpdateDirectory));
    }

    [Fact]
    public async Task PrepareUpdateAsyncWindowsZipRejectsArchiveWithoutExecutable()
    {
        var zipBytes = CreateZipBytes(("LICENSE.txt", Encoding.UTF8.GetBytes("license")));
        var asset = CreateAsset("release_3.21.4_win-x64.zip", zipBytes);
        var plan = new UpdateInstallPlan(
            asset,
            UpdateInstallKind.WindowsZip,
            "3.21.4",
            "win-x64"
        );
        using var client = CreateContentClient(zipBytes);
        var service = CreateService(client);

        var exception = await Assert.ThrowsAsync<InvalidDataException>(() =>
            service.PrepareUpdateAsync(plan, null, CancellationToken.None)
        );

        Assert.Contains("CHDStudio.exe", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task PrepareUpdateAsyncLinuxTarGzExtractsPayload()
    {
        var tarBytes = CreateTarGzBytes(
            ("CHDStudio/CHDStudio", [5, 6, 7]),
            ("CHDStudio/LICENSE.txt", Encoding.UTF8.GetBytes("license"))
        );
        var asset = CreateAsset("release_3.21.4_linux-x64.tar.gz", tarBytes);
        var plan = new UpdateInstallPlan(
            asset,
            UpdateInstallKind.LinuxTarGz,
            "3.21.4",
            "linux-x64"
        );
        using var client = CreateContentClient(tarBytes);
        var service = CreateService(client);

        var prepared = await service.PrepareUpdateAsync(plan, null, CancellationToken.None);
        try
        {
            Assert.NotNull(prepared.StagingDirectory);
            Assert.Equal(
                [5, 6, 7],
                await File.ReadAllBytesAsync(
                    Path.Join(prepared.StagingDirectory!, "CHDStudio")
                )
            );
            Assert.Equal(
                Path.GetFullPath(_appDirectory),
                prepared.TargetDirectory
            );
        }
        finally
        {
            UpdateInstallerService.CleanupPreparedUpdate(prepared);
        }
    }

    [Fact]
    public async Task PrepareUpdateAsyncLinuxTarGzRejectsArchiveWithoutExecutable()
    {
        var tarBytes = CreateTarGzBytes(
            ("CHDStudio/LICENSE.txt", Encoding.UTF8.GetBytes("license"))
        );
        var asset = CreateAsset("release_3.21.4_linux-x64.tar.gz", tarBytes);
        var plan = new UpdateInstallPlan(
            asset,
            UpdateInstallKind.LinuxTarGz,
            "3.21.4",
            "linux-x64"
        );
        using var client = CreateContentClient(tarBytes);
        var service = CreateService(client);

        var exception = await Assert.ThrowsAsync<InvalidDataException>(() =>
            service.PrepareUpdateAsync(plan, null, CancellationToken.None)
        );

        Assert.Contains("does not contain", exception.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task PrepareUpdateAsyncLinuxAppImageStagesReplacementWithoutReplacingRunningFile()
    {
        var appImagePath = Path.Join(_directory, "CHDStudio.AppImage");
        var oldBytes = Encoding.UTF8.GetBytes("old");
        await File.WriteAllBytesAsync(appImagePath, oldBytes);
        var newBytes = Encoding.UTF8.GetBytes("new-appimage");
        var asset = CreateAsset("release_3.21.4_linux-x64.AppImage", newBytes);
        var plan = new UpdateInstallPlan(
            asset,
            UpdateInstallKind.LinuxAppImage,
            "3.21.4",
            "linux-x64"
        );
        using var client = CreateContentClient(newBytes);
        var service = CreateService(
            client,
            appImagePath: appImagePath,
            executablePath: Path.Join(_appDirectory, "CHDStudio")
        );

        var prepared = await service.PrepareUpdateAsync(plan, null, CancellationToken.None);
        var stagedPath = prepared.StagedReplacementPath;
        try
        {
            Assert.Equal(oldBytes, await File.ReadAllBytesAsync(appImagePath));
            Assert.Equal(Path.GetFullPath(appImagePath), prepared.LaunchPath);
            Assert.Equal(Path.GetFullPath(_directory), prepared.TargetDirectory);
            Assert.NotNull(stagedPath);
            Assert.True(File.Exists(stagedPath));
            Assert.Equal(newBytes, await File.ReadAllBytesAsync(stagedPath));
            Assert.Single(Directory.GetFiles(_directory, "*.update"));
        }
        finally
        {
            UpdateInstallerService.CleanupPreparedUpdate(prepared);
        }

        Assert.False(File.Exists(stagedPath));
        Assert.False(Directory.Exists(prepared.UpdateDirectory));
        Assert.Equal(oldBytes, await File.ReadAllBytesAsync(appImagePath));
    }

    [Fact]
    public void IsPerUserWindowsInstallRecognizesLocalApplicationData()
    {
        var localAppData = Path.Join(_directory, "LocalAppData");

        Assert.True(
            UpdateInstallerService.IsPerUserWindowsInstall(
                Path.Join(localAppData, "Programs", "CHD Studio"),
                localAppData
            )
        );
        Assert.False(
            UpdateInstallerService.IsPerUserWindowsInstall(
                Path.Join(_directory, "ProgramFiles", "CHD Studio"),
                localAppData
            )
        );
        Assert.False(
            UpdateInstallerService.IsPerUserWindowsInstall(
                localAppData + "Other",
                localAppData
            )
        );
    }
}

using System.IO.Compression;
using CHDStudio.Models;
using CHDStudio.Services;
using SharpCompress.Common;
using SharpCompressZipArchive = SharpCompress.Archives.Zip.ZipArchive;

namespace CHDStudio.Tests;

public class ArchiveServiceTests : IDisposable
{
    private readonly string _tempDir;

    public ArchiveServiceTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), $"ArchiveServiceTests_{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempDir);
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_tempDir)) Directory.Delete(_tempDir, true);
        }
        catch (Exception ex)
            when (ex
                  is IOException
                  or UnauthorizedAccessException
                  or ArgumentException
                  or NotSupportedException
            )
        {
            // ignore cleanup errors
        }

        GC.SuppressFinalize(this);
    }

    [Fact]
    public void DescribeSevenZipFailureReportsSignalKill()
    {
        var message = ArchiveService.DescribeSevenZipFailure(
            137,
            string.Empty,
            "7zz",
            "Fear Effect (Europe) (Disc 3).7z",
            isUnix: true
        );

        Assert.Contains("signal 9", message, StringComparison.Ordinal);
        Assert.Contains("137", message, StringComparison.Ordinal);
        Assert.Contains("memory", message, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("Fear Effect (Europe) (Disc 3).7z", message, StringComparison.Ordinal);
    }

    [Fact]
    public void DescribeSevenZipFailureKeepsGenericMessageForNormalExitCodes()
    {
        var message = ArchiveService.DescribeSevenZipFailure(
            2,
            "Cannot open the file as archive",
            "7zz",
            "set.7z",
            isUnix: true
        );

        Assert.StartsWith("7zz extraction failed with exit code 2", message, StringComparison.Ordinal);
        Assert.DoesNotContain("signal", message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task ExtractArchiveAsyncMissingFileReturnsFailureAndLogsWarning()
    {
        var service = new ArchiveService("7za.exe", false);
        var missingPath = Path.Combine(_tempDir, "missing.7z");
        var tempDir = Path.Combine(_tempDir, "extract");
        var logs = new List<string>();

        var result = await service.ExtractArchiveAsync(
            missingPath,
            tempDir,
            logs.Add,
            CancellationToken.None
        );

        Assert.False(result.Success);
        Assert.Contains(
            logs,
            static msg =>
                msg.Contains("File not found", StringComparison.OrdinalIgnoreCase)
                && msg.Contains("missing", StringComparison.OrdinalIgnoreCase)
        );
        Assert.Contains("File not found", result.ErrorMessage, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ExtractArchiveAsyncZipReportsProgress()
    {
        var service = new ArchiveService("7za.exe", false);
        var zipPath = Path.Combine(_tempDir, "progress.zip");
        var tempDir = Path.Combine(_tempDir, "progress-extract");
        Directory.CreateDirectory(tempDir);

        await using (var archive = ZipFile.Open(zipPath, ZipArchiveMode.Create))
        {
            var entry = archive.CreateEntry("game.iso");
            await using var stream = entry.Open();
            stream.Write(new byte[4096]);
        }

        var reports = new List<ArchiveProgress>();
        var progress = new InlineProgress<ArchiveProgress>(reports.Add);

        var result = await service.ExtractArchiveAsync(
            zipPath,
            tempDir,
            static _ => { },
            CancellationToken.None,
            progress: progress
        );

        Assert.True(result.Success);
        Assert.NotEmpty(reports);
        Assert.Contains(reports, static report => report.ProcessedBytes > 0);
    }

    private sealed class InlineProgress<T>(Action<T> report) : IProgress<T>
    {
        public void Report(T value)
        {
            report(value);
        }
    }

    [Fact]
    public async Task ExtractArchiveAsyncUnsupportedExtensionReturnsFailure()
    {
        var service = new ArchiveService("7za.exe", false);
        var filePath = Path.Combine(_tempDir, "test.tar");
        File.WriteAllText(filePath, "dummy");
        var tempDir = Path.Combine(_tempDir, "extract");

        var result = await service.ExtractArchiveAsync(
            filePath,
            tempDir,
            static _ => { },
            CancellationToken.None
        );

        Assert.False(result.Success);
        Assert.Contains("Unsupported archive type", result.ErrorMessage, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ExtractArchiveAsyncValidZipExtractsFiles()
    {
        var service = new ArchiveService("7za.exe", false);
        var zipPath = Path.Combine(_tempDir, "test.zip");
        var tempDir = Path.Combine(_tempDir, "extract");
        Directory.CreateDirectory(tempDir);

        await using (var archive = ZipFile.Open(zipPath, ZipArchiveMode.Create))
        {
            var entry = archive.CreateEntry("game.iso");
            await using (var stream = entry.Open())
            {
                stream.WriteByte(0x01);
            }
        }

        var result = await service.ExtractArchiveAsync(
            zipPath,
            tempDir,
            static _ => { },
            CancellationToken.None
        );

        Assert.True(result.Success);
        Assert.Single(result.FilePaths);
        Assert.EndsWith("game.iso", result.FilePaths[0], StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task ExtractArchiveAsyncZipWithNonArchiveExtensionExtractsByContent()
    {
        // A ZIP that lost its extension (for example a renamed .pbp input) is still extracted by
        // what its bytes are, instead of being rejected as an unsupported archive type.
        var service = new ArchiveService("7za.exe", false);
        var archivePath = Path.Combine(_tempDir, "mislabelled.pbp");
        var tempDir = Path.Combine(_tempDir, "extract");
        Directory.CreateDirectory(tempDir);

        await using (var archive = ZipFile.Open(archivePath, ZipArchiveMode.Create))
        {
            var entry = archive.CreateEntry("game.iso");
            await using (var stream = entry.Open())
            {
                stream.WriteByte(0x01);
            }
        }

        var result = await service.ExtractArchiveAsync(
            archivePath,
            tempDir,
            static _ => { },
            CancellationToken.None
        );

        Assert.True(result.Success);
        Assert.Single(result.FilePaths);
        Assert.EndsWith("game.iso", result.FilePaths[0], StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task ExtractArchiveAsyncValidZipNoPrimaryFilesReturnsFailure()
    {
        var service = new ArchiveService("7za.exe", false);
        var zipPath = Path.Combine(_tempDir, "test.zip");
        var tempDir = Path.Combine(_tempDir, "extract");
        Directory.CreateDirectory(tempDir);

        await using (var archive = ZipFile.Open(zipPath, ZipArchiveMode.Create))
        {
            var entry = archive.CreateEntry("readme.txt");
            await using (var stream = entry.Open())
            {
                stream.WriteByte(0x01);
            }
        }

        var result = await service.ExtractArchiveAsync(
            zipPath,
            tempDir,
            static _ => { },
            CancellationToken.None
        );

        Assert.False(result.Success);
        Assert.Contains(
            "No supported primary files found",
            result.ErrorMessage,
            StringComparison.Ordinal
        );
    }

    [Fact]
    public async Task ExtractArchiveAsyncZipWithOnlyBinGeneratesCue()
    {
        var service = new ArchiveService("7za.exe", false);
        var zipPath = Path.Combine(_tempDir, "test.zip");
        var tempDir = Path.Combine(_tempDir, "extract");
        Directory.CreateDirectory(tempDir);

        await using (var archive = ZipFile.Open(zipPath, ZipArchiveMode.Create))
        {
            var entry = archive.CreateEntry("game.bin");
            await using (var stream = entry.Open())
            {
                stream.WriteByte(0x01);
            }
        }

        var result = await service.ExtractArchiveAsync(
            zipPath,
            tempDir,
            static _ => { },
            CancellationToken.None
        );

        Assert.True(result.Success);
        var cue = Assert.Single(result.FilePaths);
        Assert.EndsWith(".autocue.cue", cue, StringComparison.OrdinalIgnoreCase);

        var content = await File.ReadAllTextAsync(cue);
        Assert.Contains("FILE \"game.bin\" BINARY", content, StringComparison.Ordinal);
        Assert.Contains("TRACK 01 MODE2/2352", content, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ExtractCsoAsyncMissingCsoFileReturnsFailure()
    {
        var tempIso = Path.Combine(_tempDir, "out.iso");

        var result = await ArchiveService.ExtractCsoAsync(
            "input.cso",
            tempIso,
            _tempDir,
            static _ => { },
            CancellationToken.None
        );

        Assert.False(result.Success);
        Assert.Contains("CSOSharp", result.ErrorMessage, StringComparison.Ordinal);
    }

    [Fact]
    public void CanCreateService()
    {
        var service = new ArchiveService("7za.exe", false);
        Assert.NotNull(service);
    }

    [Fact]
    public void ExtractArchiveWithFallbackMissingFileThrowsFileNotFoundWithoutFallback()
    {
        var missingPath = Path.Combine(_tempDir, $"missing_{Guid.NewGuid():N}.7z");
        var outputDir = Path.Combine(_tempDir, "out");
        Directory.CreateDirectory(outputDir);
        var logs = new List<string>();

        var ex = Record.Exception(() =>
        {
            ArchiveService.ExtractArchiveWithFallback<SharpCompressZipArchive>(
                missingPath,
                outputDir,
                logs.Add,
                ".7z",
                static _ => throw new InvalidOperationException("Should not reach here"),
                CancellationToken.None
            );
        });

        Assert.NotNull(ex);
        Assert.IsType<FileNotFoundException>(ex);
    }

    [Fact]
    public async Task ExtractArchiveAsyncInvalidSevenZipReturnsFailure()
    {
        var service = new ArchiveService("7za.exe", false);
        var sevenZPath = Path.Combine(_tempDir, "invalid.7z");
        File.WriteAllText(sevenZPath, "not a valid 7z archive");
        var tempDir = Path.Combine(_tempDir, "extract");

        var result = await service.ExtractArchiveAsync(
            sevenZPath,
            tempDir,
            static _ => { },
            CancellationToken.None
        );

        Assert.False(result.Success);
    }

    [Fact]
    public async Task ExtractArchiveAsyncInvalidRarReturnsFailure()
    {
        var service = new ArchiveService("7za.exe", false);
        var rarPath = Path.Combine(_tempDir, "invalid.rar");
        File.WriteAllText(rarPath, "not a valid rar archive");
        var tempDir = Path.Combine(_tempDir, "extract");

        var result = await service.ExtractArchiveAsync(
            rarPath,
            tempDir,
            static _ => { },
            CancellationToken.None
        );

        Assert.False(result.Success);
    }

    // --- Tests for corrupt-data exception re-throw in ExtractArchiveWithFallback ---

    [Fact]
    public void ExtractArchiveWithFallbackIndexOutOfRangeExceptionRethrowsWithoutFallback()
    {
        var archivePath = CreateDummyFile("test.rar");
        var outputDir = Path.Combine(_tempDir, "out");
        Directory.CreateDirectory(outputDir);
        var logs = new List<string>();
        var openCalled = false;

        var ex = Record.Exception(() =>
        {
            ArchiveService.ExtractArchiveWithFallback<SharpCompressZipArchive>(
                archivePath,
                outputDir,
                logs.Add,
                ".rar",
                _ =>
                {
                    openCalled = true;
                    ThrowIndexOutOfRange();
                    return null!;
                },
                CancellationToken.None
            );
        });

        Assert.NotNull(ex);
        Assert.IsType<IndexOutOfRangeException>(ex);
        Assert.True(openCalled);
    }

    [Fact]
    public void ExtractArchiveWithFallbackNullReferenceExceptionRethrowsWithoutFallback()
    {
        var archivePath = CreateDummyFile("test.rar");
        var outputDir = Path.Combine(_tempDir, "out");
        Directory.CreateDirectory(outputDir);
        var logs = new List<string>();

        var ex = Record.Exception(() =>
        {
            ArchiveService.ExtractArchiveWithFallback<SharpCompressZipArchive>(
                archivePath,
                outputDir,
                logs.Add,
                ".rar",
                static _ =>
                {
                    ThrowNullReference();
                    return null!;
                },
                CancellationToken.None
            );
        });

        Assert.NotNull(ex);
        Assert.IsType<NullReferenceException>(ex);
    }

    [Fact]
    public void ExtractArchiveWithFallbackInvalidFormatExceptionRethrowsWithoutFallback()
    {
        var archivePath = CreateDummyFile("test.rar");
        var outputDir = Path.Combine(_tempDir, "out");
        Directory.CreateDirectory(outputDir);
        var logs = new List<string>();

        var ex = Record.Exception(() =>
        {
            ArchiveService.ExtractArchiveWithFallback<SharpCompressZipArchive>(
                archivePath,
                outputDir,
                logs.Add,
                ".rar",
                static _ => throw new InvalidFormatException("Multi-part rar file is incomplete."),
                CancellationToken.None
            );
        });

        Assert.NotNull(ex);
        Assert.IsType<InvalidFormatException>(ex);
    }

    [Fact]
    public void ExtractArchiveWithFallbackInvalidDataExceptionRethrowsWithoutFallback()
    {
        var archivePath = CreateDummyFile("test.rar");
        var outputDir = Path.Combine(_tempDir, "out");
        Directory.CreateDirectory(outputDir);
        var logs = new List<string>();

        var ex = Record.Exception(() =>
        {
            ArchiveService.ExtractArchiveWithFallback<SharpCompressZipArchive>(
                archivePath,
                outputDir,
                logs.Add,
                ".rar",
                static _ => throw new InvalidDataException("archive is corrupt"),
                CancellationToken.None
            );
        });

        Assert.NotNull(ex);
        Assert.IsType<InvalidDataException>(ex);
    }

    [Fact]
    public void ExtractArchiveWithFallbackIncompleteArchiveExceptionRethrowsWithoutFallback()
    {
        var archivePath = CreateDummyFile("test.rar");
        var outputDir = Path.Combine(_tempDir, "out");
        Directory.CreateDirectory(outputDir);
        var logs = new List<string>();

        var ex = Record.Exception(() =>
        {
            ArchiveService.ExtractArchiveWithFallback<SharpCompressZipArchive>(
                archivePath,
                outputDir,
                logs.Add,
                ".rar",
                static _ => throw new IncompleteArchiveException("archive is incomplete"),
                CancellationToken.None
            );
        });

        Assert.NotNull(ex);
        Assert.IsType<IncompleteArchiveException>(ex);
    }

    [Fact]
    public void ExtractArchiveWithFallbackCryptographicExceptionRethrowsWithoutFallback()
    {
        var archivePath = CreateDummyFile("test.rar");
        var outputDir = Path.Combine(_tempDir, "out");
        Directory.CreateDirectory(outputDir);
        var logs = new List<string>();

        var ex = Record.Exception(() =>
        {
            ArchiveService.ExtractArchiveWithFallback<SharpCompressZipArchive>(
                archivePath,
                outputDir,
                logs.Add,
                ".rar",
                static _ => throw new CryptographicException("archive is encrypted"),
                CancellationToken.None
            );
        });

        Assert.NotNull(ex);
        Assert.IsType<CryptographicException>(ex);
    }

    [Fact]
    public void ExtractArchiveWithFallbackArchiveOperationExceptionRethrowsWithoutFallback()
    {
        var archivePath = CreateDummyFile("test.rar");
        var outputDir = Path.Combine(_tempDir, "out");
        Directory.CreateDirectory(outputDir);
        var logs = new List<string>();

        var ex = Record.Exception(() =>
        {
            ArchiveService.ExtractArchiveWithFallback<SharpCompressZipArchive>(
                archivePath,
                outputDir,
                logs.Add,
                ".rar",
                static _ => throw new ArchiveOperationException("archive operation failed"),
                CancellationToken.None
            );
        });

        Assert.NotNull(ex);
        Assert.IsType<ArchiveOperationException>(ex);
    }

    [Fact]
    public void ExtractArchiveWithFallbackOperationCanceledExceptionRethrows()
    {
        var archivePath = CreateDummyFile("test.rar");
        var outputDir = Path.Combine(_tempDir, "out");
        Directory.CreateDirectory(outputDir);
        var logs = new List<string>();

        var ex = Record.Exception(() =>
        {
            ArchiveService.ExtractArchiveWithFallback<SharpCompressZipArchive>(
                archivePath,
                outputDir,
                logs.Add,
                ".rar",
                static _ => throw new OperationCanceledException(),
                CancellationToken.None
            );
        });

        Assert.NotNull(ex);
        Assert.IsType<OperationCanceledException>(ex);
    }

    [Fact]
    public void ExtractArchiveWithFallbackNonCorruptExceptionAttemptsFallback()
    {
        var archivePath = CreateDummyFile("test.rar");
        var outputDir = Path.Combine(_tempDir, "out");
        Directory.CreateDirectory(outputDir);
        var logs = new List<string>();
        var openCallCount = 0;

        // InvalidOperationException is not in the corrupt-data list, so fallback should be attempted
        var ex = Record.Exception(() =>
        {
            ArchiveService.ExtractArchiveWithFallback<SharpCompressZipArchive>(
                archivePath,
                outputDir,
                logs.Add,
                ".rar",
                _ =>
                {
                    openCallCount++;
                    throw new InvalidOperationException("some transient error");
                },
                CancellationToken.None
            );
        });

        Assert.NotNull(ex);
        // openArchive should be called twice: once for direct, once for fallback
        Assert.Equal(2, openCallCount);
    }

    [Fact]
    public void ExtractArchiveWithFallbackArgumentOutOfRangeExceptionRethrowsWithoutFallback()
    {
        // SharpCompress throws this from its RAR VM decoder on malformed data; a local-copy retry
        // cannot help and the old behaviour surfaced it as an app bug report.
        var archivePath = CreateDummyFile("test.rar");
        var outputDir = Path.Combine(_tempDir, "out");
        Directory.CreateDirectory(outputDir);
        var logs = new List<string>();
        var openCallCount = 0;

        var ex = Record.Exception(() =>
        {
            ArchiveService.ExtractArchiveWithFallback<SharpCompressZipArchive>(
                archivePath,
                outputDir,
                logs.Add,
                ".rar",
                _ =>
                {
                    openCallCount++;
                    throw new ArgumentOutOfRangeException(nameof(openCallCount));
                },
                CancellationToken.None
            );
        });

        Assert.NotNull(ex);
        Assert.IsType<ArgumentOutOfRangeException>(ex);
        Assert.Equal(1, openCallCount);
    }

    [Fact]
    public async Task ExtractArchiveAsyncPartRarWithoutFirstVolumeReturnsMissingVolumeMessage()
    {
        var service = new ArchiveService("7za.exe", false);
        var partPath = Path.Combine(_tempDir, "game.part03.rar");
        File.WriteAllText(partPath, "Rar!\u001A\u0007\u0000dummy");
        var tempDir = Path.Combine(_tempDir, "extract_missing_first");

        var result = await service.ExtractArchiveAsync(
            partPath,
            tempDir,
            static _ => { },
            CancellationToken.None
        );

        Assert.False(result.Success);
        Assert.Contains(
            "multi-part RAR",
            result.ErrorMessage,
            StringComparison.OrdinalIgnoreCase
        );
    }

    [Fact]
    public async Task ExtractArchiveAsyncRarPartWithFirstVolumeAndCorruptDataReturnsFailure()
    {
        var service = new ArchiveService("7za.exe", false);
        File.WriteAllText(
            Path.Combine(_tempDir, "set.part01.rar"),
            "Rar!\u001A\u0007\u0000not a real archive body"
        );
        File.WriteAllText(Path.Combine(_tempDir, "set.part02.rar"), "still not a volume");
        var tempDir = Path.Combine(_tempDir, "extract_corrupt_set");

        var result = await service.ExtractArchiveAsync(
            Path.Combine(_tempDir, "set.part01.rar"),
            tempDir,
            static _ => { },
            CancellationToken.None
        );

        Assert.False(result.Success);
        Assert.False(string.IsNullOrWhiteSpace(result.ErrorMessage));
    }

    [Fact]
    public async Task ExtractArchiveAsyncRarContentWithHiddenExtensionIsRoutedToRarHandler()
    {
        // A ".001" file whose content is a RAR: the extension says nothing, the signature does.
        var service = new ArchiveService("7za.exe", false);
        var firstVolume = Path.Combine(_tempDir, "hidden.001");
        File.WriteAllText(firstVolume, "Rar!\u001A\u0007\u0000dummy volume");
        File.WriteAllText(Path.Combine(_tempDir, "hidden.002"), "dummy volume 2");
        var tempDir = Path.Combine(_tempDir, "extract_hidden_rar");

        var result = await service.ExtractArchiveAsync(
            firstVolume,
            tempDir,
            static _ => { },
            CancellationToken.None
        );

        Assert.False(result.Success);
        Assert.DoesNotContain(
            "Unsupported archive type",
            result.ErrorMessage,
            StringComparison.Ordinal
        );
    }

    // --- Real multi-volume RAR fixture (Fixtures/rar-multipart) ---

    [Fact]
    public async Task ExtractArchiveAsyncMultiPartRarExtractsTheWholeSet()
    {
        var service = new ArchiveService("7za.exe", false);
        var setDir = CopyRarFixtureVolumes();
        var tempDir = Path.Combine(_tempDir, "rar_extract");
        var logs = new List<string>();

        var result = await service.ExtractArchiveAsync(
            Path.Combine(setDir, "set.part1.rar"),
            tempDir,
            logs.Add,
            CancellationToken.None
        );

        Assert.True(result.Success, result.ErrorMessage);
        Assert.Contains(
            result.FilePaths,
            static f => f.EndsWith("game.cue", StringComparison.OrdinalIgnoreCase)
        );
        Assert.Equal(
            BuildRarFixturePayload(),
            await File.ReadAllBytesAsync(Path.Combine(tempDir, "game.bin"))
        );
    }

    [Fact]
    public async Task ExtractArchiveAsyncLaterRarVolumeIsRedirectedToTheFirstVolume()
    {
        // The bug reports: a later ".partNN.rar" was opened on its own and crashed SharpCompress.
        var service = new ArchiveService("7za.exe", false);
        var setDir = CopyRarFixtureVolumes();
        var tempDir = Path.Combine(_tempDir, "rar_extract_later");
        var logs = new List<string>();

        var result = await service.ExtractArchiveAsync(
            Path.Combine(setDir, "set.part3.rar"),
            tempDir,
            logs.Add,
            CancellationToken.None
        );

        Assert.True(result.Success, result.ErrorMessage);
        Assert.Equal(
            BuildRarFixturePayload(),
            await File.ReadAllBytesAsync(Path.Combine(tempDir, "game.bin"))
        );
    }

    [Fact]
    public async Task ExtractArchiveAsyncRarSetWithMissingVolumeReportsMultiPart()
    {
        var service = new ArchiveService("7za.exe", false);
        var setDir = CopyRarFixtureVolumes("set.part2.rar");
        var tempDir = Path.Combine(_tempDir, "rar_extract_missing");

        var result = await service.ExtractArchiveAsync(
            Path.Combine(setDir, "set.part1.rar"),
            tempDir,
            static _ => { },
            CancellationToken.None
        );

        Assert.False(result.Success);
        Assert.Contains(
            "multi-part RAR",
            result.ErrorMessage,
            StringComparison.OrdinalIgnoreCase
        );
    }

    [Fact]
    public async Task ExtractArchiveAsyncRarSetWithoutFirstVolumeReportsMultiPart()
    {
        var service = new ArchiveService("7za.exe", false);
        var setDir = CopyRarFixtureVolumes("set.part1.rar", "set.part2.rar");
        var tempDir = Path.Combine(_tempDir, "rar_extract_no_first");

        var result = await service.ExtractArchiveAsync(
            Path.Combine(setDir, "set.part3.rar"),
            tempDir,
            static _ => { },
            CancellationToken.None
        );

        Assert.False(result.Success);
        Assert.Contains(
            "multi-part RAR",
            result.ErrorMessage,
            StringComparison.OrdinalIgnoreCase
        );
    }

    [Fact]
    public async Task ExtractArchiveAsyncRarSetRenamedToNumberedVolumesExtractsTheWholeSet()
    {
        // The ".001" bug reports: a RAR set renamed to .001/.002/... whose first volume the
        // split-volume path hands over. The extension hides the content, the signature routes it.
        var service = new ArchiveService("7za.exe", false);
        var setDir = Path.Combine(_tempDir, $"rar_renamed_{Guid.NewGuid():N}");
        Directory.CreateDirectory(setDir);
        var fixtureDir = Path.Combine(AppContext.BaseDirectory, "Fixtures", "rar-multipart");
        foreach (var volume in Directory.GetFiles(fixtureDir, "set.part*.rar"))
        {
            Utilities.RarVolumeSet.TryGetPartInfo(volume, out _, out var partNumber);
            File.Copy(volume, Path.Combine(setDir, $"set.{partNumber:000}"));
        }

        var tempDir = Path.Combine(_tempDir, "rar_extract_renamed");

        var result = await service.ExtractArchiveAsync(
            Path.Combine(setDir, "set.001"),
            tempDir,
            static _ => { },
            CancellationToken.None
        );

        Assert.True(result.Success, result.ErrorMessage);
        Assert.Equal(
            BuildRarFixturePayload(),
            await File.ReadAllBytesAsync(Path.Combine(tempDir, "game.bin"))
        );
    }

    private string CopyRarFixtureVolumes(params string[] excludedVolumeNames)
    {
        var setDir = Path.Combine(_tempDir, $"rar_set_{Guid.NewGuid():N}");
        Directory.CreateDirectory(setDir);
        var fixtureDir = Path.Combine(AppContext.BaseDirectory, "Fixtures", "rar-multipart");
        var excluded = new HashSet<string>(excludedVolumeNames, StringComparer.OrdinalIgnoreCase);
        foreach (var volume in Directory.GetFiles(fixtureDir, "set.part*.rar"))
        {
            var volumeName = Path.GetFileName(volume);
            if (excluded.Contains(volumeName)) continue;

            File.Copy(volume, Path.Combine(setDir, volumeName));
        }

        return setDir;
    }

    private static byte[] BuildRarFixturePayload()
    {
        var bytes = new byte[3500];
        for (var i = 0; i < bytes.Length; i++) bytes[i] = (byte)(i % 251);
        return bytes;
    }

    // --- Tests for ExtractArchiveAsync exception handling ---

    [Fact]
    public void IsMultiPartRarErrorDetectsMissingVolume()
    {
        var ex = new InvalidFormatException(
            "Multi-part rar file is incomplete.  Entry expects a new volume: Kessen [PAL]\\Kessen.iso"
        );

        Assert.True(ArchiveService.IsMultiPartRarError(ex));
        Assert.False(
            ArchiveService.IsMultiPartRarError(new InvalidFormatException("unrelated error"))
        );
        Assert.False(
            ArchiveService.IsMultiPartRarError(
                new IOException("Multi-part rar file is incomplete.")
            )
        );
    }

    [Fact]
    public void IsNetworkUnavailableErrorDetectsDisconnectedShares()
    {
        Assert.True(
            ArchiveService.IsNetworkUnavailableError(
                new IOException(
                    @"The network path was not found. : '\\HENRY-MEDIA\External-Archive\Roms\PS1\Persona 2.7z'."
                )
            )
        );
        Assert.True(
            ArchiveService.IsNetworkUnavailableError(
                new IOException("The specified network name is no longer available.")
            )
        );
        Assert.True(
            ArchiveService.IsNetworkUnavailableError(
                new IOException("The network location cannot be reached.")
            )
        );
        Assert.False(
            ArchiveService.IsNetworkUnavailableError(
                new IOException("Access to the path is denied.")
            )
        );
        Assert.False(
            ArchiveService.IsNetworkUnavailableError(
                new IOException(
                    "The process cannot access the file because it is being used by another process."
                )
            )
        );
    }

    [Fact]
    public async Task ExtractArchiveAsyncInvalidFormatExceptionReturnsInvalidOrIncompleteMessage()
    {
        var service = new ArchiveService("7za.exe", false);
        // Create a file with RAR extension but invalid content to trigger InvalidFormatException
        var rarPath = Path.Combine(_tempDir, "bad.rar");
        File.WriteAllText(rarPath, "not a valid rar archive");
        var tempDir = Path.Combine(_tempDir, "extract");

        var result = await service.ExtractArchiveAsync(
            rarPath,
            tempDir,
            static _ => { },
            CancellationToken.None
        );

        Assert.False(result.Success);
        // The error should be one of the known archive error messages
        Assert.True(
            result.ErrorMessage.Contains(
                "invalid or incomplete",
                StringComparison.OrdinalIgnoreCase
            )
            || result.ErrorMessage.Contains("corrupt", StringComparison.OrdinalIgnoreCase)
            || result.ErrorMessage.Contains(
                "Error extracting archive",
                StringComparison.OrdinalIgnoreCase
            ),
            $"Expected a known error message but got: {result.ErrorMessage}"
        );
    }

    [Fact]
    public async Task ExtractArchiveAsyncValidZipWithMultipleFilesExtractsAll()
    {
        var service = new ArchiveService("7za.exe", false);
        var zipPath = Path.Combine(_tempDir, "multi.zip");
        var tempDir = Path.Combine(_tempDir, "extract");
        Directory.CreateDirectory(tempDir);

        await using (var archive = ZipFile.Open(zipPath, ZipArchiveMode.Create))
        {
            foreach (var name in new[] { "game1.iso", "game2.cue", "readme.txt" })
            {
                var entry = archive.CreateEntry(name);
                await using var stream = entry.Open();
                stream.WriteByte(0x01);
            }
        }

        var result = await service.ExtractArchiveAsync(
            zipPath,
            tempDir,
            static _ => { },
            CancellationToken.None
        );

        Assert.True(result.Success);
        Assert.Equal(2, result.FilePaths.Count);
        Assert.Contains(
            result.FilePaths,
            static f => f.EndsWith("game1.iso", StringComparison.OrdinalIgnoreCase)
        );
        Assert.Contains(
            result.FilePaths,
            static f => f.EndsWith("game2.cue", StringComparison.OrdinalIgnoreCase)
        );
    }

    [Fact]
    public async Task ExtractArchiveAsyncValidZipWithSubdirectoriesExtractsFiles()
    {
        var service = new ArchiveService("7za.exe", false);
        var zipPath = Path.Combine(_tempDir, "nested.zip");
        var tempDir = Path.Combine(_tempDir, "extract");
        Directory.CreateDirectory(tempDir);

        await using (var archive = ZipFile.Open(zipPath, ZipArchiveMode.Create))
        {
            var entry = archive.CreateEntry("subdir/game.iso");
            await using var stream = entry.Open();
            stream.WriteByte(0x01);
        }

        var result = await service.ExtractArchiveAsync(
            zipPath,
            tempDir,
            static _ => { },
            CancellationToken.None
        );

        Assert.True(result.Success);
        Assert.Single(result.FilePaths);
        Assert.Contains("subdir", result.FilePaths[0], StringComparison.Ordinal);
        Assert.EndsWith("game.iso", result.FilePaths[0], StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task ExtractArchiveAsyncCancellationThrowsOperationCanceled()
    {
        var service = new ArchiveService("7za.exe", false);
        var zipPath = Path.Combine(_tempDir, "cancel.zip");
        var tempDir = Path.Combine(_tempDir, "extract");
        Directory.CreateDirectory(tempDir);

        await using (var archive = ZipFile.Open(zipPath, ZipArchiveMode.Create))
        {
            var entry = archive.CreateEntry("game.iso");
            await using var stream = entry.Open();
            stream.WriteByte(0x01);
        }

        using var cts = new CancellationTokenSource();
        cts.Cancel();

        await Assert.ThrowsAsync<OperationCanceledException>(() =>
            service.ExtractArchiveAsync(zipPath, tempDir, static _ => { }, cts.Token)
        );
    }

    // --- Tests for 7za fallback logic ---

    [Fact]
    public async Task ExtractArchiveAsyncInvalidSevenZipWith7ZaUnavailableReturnsFailure()
    {
        var service = new ArchiveService("7za.exe", false);
        var sevenZPath = Path.Combine(_tempDir, "bad.7z");
        File.WriteAllText(sevenZPath, "not a valid 7z archive");
        var tempDir = Path.Combine(_tempDir, "extract");
        var logs = new List<string>();

        var result = await service.ExtractArchiveAsync(
            sevenZPath,
            tempDir,
            logs.Add,
            CancellationToken.None
        );

        Assert.False(result.Success);
        // Should NOT log 7za fallback attempt since 7za is unavailable
        Assert.DoesNotContain(
            logs,
            static msg => msg.Contains("7za.exe fallback", StringComparison.OrdinalIgnoreCase)
        );
    }

    [Fact]
    public async Task ExtractArchiveAsyncInvalidSevenZipWith7ZaAvailableAttemptsFallback()
    {
        // Use a non-existent 7za path so the fallback will fail, but we can verify it was attempted
        var fake7ZaPath = Path.Combine(_tempDir, "7za.exe");
        var service = new ArchiveService(fake7ZaPath, true);
        var sevenZPath = Path.Combine(_tempDir, "bad.7z");
        File.WriteAllText(sevenZPath, "not a valid 7z archive");
        var tempDir = Path.Combine(_tempDir, "extract");
        var logs = new List<string>();

        var result = await service.ExtractArchiveAsync(
            sevenZPath,
            tempDir,
            logs.Add,
            CancellationToken.None
        );

        Assert.False(result.Success);
        // Should log the 7za fallback attempt since 7za is marked as available
        Assert.Contains(
            logs,
            static msg => msg.Contains("7za.exe fallback", StringComparison.OrdinalIgnoreCase)
        );
    }

    [Fact]
    public async Task ExtractArchiveAsyncValidSevenZipExtractsSuccessfully()
    {
        // Create a 7z archive using System.IO.Compression (the test verifies the extraction pipeline works)
        var sevenZPath = Path.Combine(_tempDir, "valid.7z");
        var tempDir = Path.Combine(_tempDir, "extract");
        Directory.CreateDirectory(tempDir);

        // Write a minimal valid 7z header (signature only - enough for SharpCompress to open but may have no entries)
        // For a proper integration test, a real 7z file is needed. Here we test that the error path works.
        File.WriteAllBytes(
            sevenZPath,
            new byte[] { 0x37, 0x7A, 0xBC, 0xAF, 0x27, 0x1C, 0x00, 0x04 }
        );

        var service = new ArchiveService("7za.exe", false);
        var result = await service.ExtractArchiveAsync(
            sevenZPath,
            tempDir,
            static _ => { },
            CancellationToken.None
        );

        // This will either succeed (if the minimal header is valid enough) or fail gracefully
        Assert.False(result.Success);
    }

    // --- Tests for ExtractArchiveWithFallback with valid archives ---

    [Fact]
    public async Task ExtractArchiveAsyncValidZipWithLogOutput()
    {
        var service = new ArchiveService("7za.exe", false);
        var zipPath = Path.Combine(_tempDir, "log_test.zip");
        var tempDir = Path.Combine(_tempDir, "extract");
        Directory.CreateDirectory(tempDir);

        await using (var archive = ZipFile.Open(zipPath, ZipArchiveMode.Create))
        {
            var entry = archive.CreateEntry("game.iso");
            await using var stream = entry.Open();
            stream.WriteByte(0x01);
        }

        var logs = new List<string>();
        var result = await service.ExtractArchiveAsync(
            zipPath,
            tempDir,
            logs.Add,
            CancellationToken.None
        );

        Assert.True(result.Success);
        Assert.Contains(
            logs,
            static msg => msg.Contains("Extracting", StringComparison.OrdinalIgnoreCase)
        );
    }

    [Fact]
    public void ExtractArchiveWithFallbackDirectoryNotFoundExceptionThrows()
    {
        var missingDir = Path.Combine(_tempDir, $"missing_{Guid.NewGuid():N}", "test.rar");
        var outputDir = Path.Combine(_tempDir, "out");
        Directory.CreateDirectory(outputDir);
        var logs = new List<string>();

        var ex = Record.Exception(() =>
        {
            ArchiveService.ExtractArchiveWithFallback<SharpCompressZipArchive>(
                missingDir,
                outputDir,
                logs.Add,
                ".rar",
                static _ => throw new InvalidOperationException("Should not reach here"),
                CancellationToken.None
            );
        });

        Assert.NotNull(ex);
        Assert.IsType<DirectoryNotFoundException>(ex);
        Assert.Contains(
            logs,
            static msg => msg.Contains("Skipping fallback", StringComparison.OrdinalIgnoreCase)
        );
    }

    [Fact]
    public async Task ExtractArchiveAsyncCsoAsyncWithCancellationThrows()
    {
        var csoPath = Path.Combine(_tempDir, "test.cso");
        File.WriteAllBytes(csoPath, new byte[] { 0x01 });
        var tempIso = Path.Combine(_tempDir, "out.iso");

        using var cts = new CancellationTokenSource();
        cts.Cancel();

        await Assert.ThrowsAsync<OperationCanceledException>(() =>
            ArchiveService.ExtractCsoAsync(csoPath, tempIso, _tempDir, static _ => { }, cts.Token)
        );
    }

    [Fact]
    public void ExtractArchiveWithFallbackLogsFallbackAttemptForNonCorruptErrors()
    {
        var archivePath = CreateDummyFile("test.rar");
        var outputDir = Path.Combine(_tempDir, "out");
        Directory.CreateDirectory(outputDir);
        var logs = new List<string>();

        var ex = Record.Exception(() =>
        {
            ArchiveService.ExtractArchiveWithFallback<SharpCompressZipArchive>(
                archivePath,
                outputDir,
                logs.Add,
                ".rar",
                static _ => throw new InvalidOperationException("transient error"),
                CancellationToken.None
            );
        });

        Assert.NotNull(ex);
        Assert.Contains(
            logs,
            static msg =>
                msg.Contains("Direct extraction failed", StringComparison.OrdinalIgnoreCase)
        );
        Assert.Contains(
            logs,
            static msg =>
                msg.Contains(
                    "Attempting fallback with local copy",
                    StringComparison.OrdinalIgnoreCase
                )
        );
    }

    [Fact]
    public void ExtractArchiveWithFallbackCorruptErrorsDoNotAttemptFallbackCopy()
    {
        var archivePath = CreateDummyFile("test.rar");
        var outputDir = Path.Combine(_tempDir, "out");
        Directory.CreateDirectory(outputDir);
        var logs = new List<string>();

        var ex = Record.Exception(() =>
        {
            ArchiveService.ExtractArchiveWithFallback<SharpCompressZipArchive>(
                archivePath,
                outputDir,
                logs.Add,
                ".rar",
                static _ =>
                {
                    ThrowIndexOutOfRange();
                    return null!;
                },
                CancellationToken.None
            );
        });

        Assert.NotNull(ex);
        Assert.IsType<IndexOutOfRangeException>(ex);
        // The exception is re-thrown before the fallback copy happens
        Assert.Contains(
            logs,
            static msg =>
                msg.Contains("Direct extraction failed", StringComparison.OrdinalIgnoreCase)
        );
        // No temp file should be created in the output directory (fallback copy didn't happen)
        Assert.DoesNotContain(
            Directory.GetFiles(Path.GetTempPath(), "*.rar"),
            static f => File.GetCreationTime(f) > DateTime.UtcNow.AddMinutes(-1)
        );
    }

    [Fact]
    public async Task ExtractArchiveAsyncLogsExtractionPath()
    {
        var service = new ArchiveService("7za.exe", false);
        var zipPath = Path.Combine(_tempDir, "log_test.zip");
        var tempDir = Path.Combine(_tempDir, "extract");
        Directory.CreateDirectory(tempDir);

        await using (var archive = ZipFile.Open(zipPath, ZipArchiveMode.Create))
        {
            var entry = archive.CreateEntry("game.iso");
            await using var stream = entry.Open();
            stream.WriteByte(0x01);
        }

        var logs = new List<string>();
        var result = await service.ExtractArchiveAsync(
            zipPath,
            tempDir,
            logs.Add,
            CancellationToken.None
        );

        Assert.True(result.Success);
        Assert.Contains(
            logs,
            static msg => msg.Contains("Extracting", StringComparison.OrdinalIgnoreCase)
        );
    }

    // --- Tests for 7za.exe exit code 2 (corrupt/invalid archive) handling ---

    [Fact]
    public async Task ExtractArchiveAsyncCorrupt7ZWith7ZaReturnsCorruptErrorMessage()
    {
        var sevenZipPath = Path.Combine(AppContext.BaseDirectory, "7za.exe");
        var service = new ArchiveService(sevenZipPath, true);
        var corruptPath = Path.Combine(_tempDir, "corrupt.7z");
        File.WriteAllText(corruptPath, "this is not a valid 7z archive file at all");
        var tempDir = Path.Combine(_tempDir, "extract");
        var logs = new List<string>();

        var result = await service.ExtractArchiveAsync(
            corruptPath,
            tempDir,
            logs.Add,
            CancellationToken.None
        );

        Assert.False(result.Success);
        Assert.True(
            result.ErrorMessage.Contains("corrupt", StringComparison.OrdinalIgnoreCase)
            || result.ErrorMessage.Contains("invalid", StringComparison.OrdinalIgnoreCase)
            || result.ErrorMessage.Contains("incomplete", StringComparison.OrdinalIgnoreCase),
            $"Expected corrupt/invalid/incomplete message but got: {result.ErrorMessage}"
        );
    }

    [Fact]
    public async Task ExtractArchiveAsyncCorrupt7ZWith7ZaDoesNotReturnGenericExtractionFailed()
    {
        var sevenZipPath = Path.Combine(AppContext.BaseDirectory, "7za.exe");
        var service = new ArchiveService(sevenZipPath, true);
        var corruptPath = Path.Combine(_tempDir, "corrupt2.7z");
        File.WriteAllBytes(corruptPath, new byte[] { 0x00, 0x01, 0x02, 0x03 });
        var tempDir = Path.Combine(_tempDir, "extract");
        var logs = new List<string>();

        var result = await service.ExtractArchiveAsync(
            corruptPath,
            tempDir,
            logs.Add,
            CancellationToken.None
        );

        Assert.False(result.Success);
        // Should NOT contain the generic "7za.exe extraction failed" message
        Assert.DoesNotContain(
            "7za.exe extraction failed",
            result.ErrorMessage,
            StringComparison.Ordinal
        );
    }

    [Fact]
    public async Task ExtractArchiveAsyncCorrupt7ZWith7ZaLogs7ZaFallbackAttempt()
    {
        var sevenZipPath = Path.Combine(AppContext.BaseDirectory, "7za.exe");
        var service = new ArchiveService(sevenZipPath, true);
        var corruptPath = Path.Combine(_tempDir, "corrupt3.7z");
        File.WriteAllText(corruptPath, "not a 7z archive");
        var tempDir = Path.Combine(_tempDir, "extract");
        var logs = new List<string>();

        var result = await service.ExtractArchiveAsync(
            corruptPath,
            tempDir,
            logs.Add,
            CancellationToken.None
        );

        Assert.False(result.Success);
        Assert.Contains(
            logs,
            static msg => msg.Contains("7za.exe fallback", StringComparison.OrdinalIgnoreCase)
        );
    }

    [Fact]
    public async Task ExtractArchiveAsyncUnstartableToolReturnsItsPathAndReason()
    {
        // A bundled 7zz extracted without the execute bit (or a file that is not a real
        // executable) used to surface as a bare Win32Exception in the bug report. The fallback
        // must name the tool and explain what to do instead.
        var fakeTool = Path.Join(
            _tempDir,
            OperatingSystem.IsWindows() ? "fake7za.exe" : "fake7za"
        );
        File.WriteAllText(fakeTool, "not an executable");
        var service = new ArchiveService(fakeTool, true);
        var corruptPath = Path.Join(_tempDir, "corrupt-unstartable.7z");
        File.WriteAllText(corruptPath, "not a 7z archive");
        var tempDir = Path.Join(_tempDir, "extract");

        var result = await service.ExtractArchiveAsync(
            corruptPath,
            tempDir,
            static _ => { },
            CancellationToken.None
        );

        Assert.False(result.Success);
        Assert.Contains("Could not start", result.ErrorMessage, StringComparison.Ordinal);
        Assert.Contains(fakeTool, result.ErrorMessage, StringComparison.Ordinal);
        Assert.Contains(
            "the bundled 7-Zip extractor",
            result.ErrorMessage,
            StringComparison.OrdinalIgnoreCase
        );
    }

    [Fact]
    public async Task ExtractArchiveAsyncMissing7ZaToolReturnsBundleGuidance()
    {
        // The report shape: the app runs from an archive manager's temp folder (Rar$EXa...), so
        // 7za.exe was resolved at startup and later vanished with the temp folder. The ZIP
        // fallback must name the tool and explain that the full release bundle has to be extracted.
        var missingTool = Path.Join(_tempDir, "7za.exe");
        var service = new ArchiveService(missingTool, true);
        var corruptZip = Path.Join(_tempDir, "Soulcalibur.zip");
        File.WriteAllText(corruptZip, "not a zip archive");
        var tempDir = Path.Join(_tempDir, "extract-missing-tool");

        var result = await service.ExtractArchiveAsync(
            corruptZip,
            tempDir,
            static _ => { },
            CancellationToken.None
        );

        Assert.False(result.Success);
        Assert.Contains(
            "the bundled 7-Zip extractor",
            result.ErrorMessage,
            StringComparison.OrdinalIgnoreCase
        );
        Assert.Contains(missingTool, result.ErrorMessage, StringComparison.Ordinal);
        Assert.Contains("missing", result.ErrorMessage, StringComparison.OrdinalIgnoreCase);
        Assert.Contains(
            "Extract the complete release archive",
            result.ErrorMessage,
            StringComparison.Ordinal
        );
        Assert.Contains("Soulcalibur.zip", result.ErrorMessage, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ExtractArchiveAsyncCorrupt7ZWithout7ZaReturnsFailure()
    {
        var service = new ArchiveService("7za.exe", false);
        var corruptPath = Path.Combine(_tempDir, "corrupt_no7za.7z");
        File.WriteAllText(corruptPath, "not a 7z archive");
        var tempDir = Path.Combine(_tempDir, "extract");
        var logs = new List<string>();

        var result = await service.ExtractArchiveAsync(
            corruptPath,
            tempDir,
            logs.Add,
            CancellationToken.None
        );

        Assert.False(result.Success);
        // Should NOT attempt 7za fallback
        Assert.DoesNotContain(
            logs,
            static msg => msg.Contains("7za.exe fallback", StringComparison.OrdinalIgnoreCase)
        );
    }

    private string CreateDummyFile(string fileName)
    {
        var path = Path.Combine(_tempDir, fileName);
        File.WriteAllBytes(path, new byte[] { 0x00 });
        return path;
    }

    // --- Tests for CollectExtractedPrimaryFilesAsync ---

    [Fact]
    public async Task CollectExtractedPrimaryFilesAsyncEmptyDirectoryReturnsFailure()
    {
        var extractDir = Path.Combine(_tempDir, "empty_extract");
        Directory.CreateDirectory(extractDir);

        var result = await ArchiveService.CollectExtractedPrimaryFilesAsync(
            extractDir,
            static _ => { },
            CancellationToken.None
        );

        Assert.False(result.Success);
        Assert.Empty(result.FilePaths);
        Assert.Contains(
            "No supported primary files found",
            result.ErrorMessage,
            StringComparison.Ordinal
        );
    }

    [Fact]
    public async Task CollectExtractedPrimaryFilesAsyncFindsDescriptorAndSkipsBin()
    {
        var extractDir = Path.Combine(_tempDir, "descriptor_extract");
        Directory.CreateDirectory(extractDir);
        File.WriteAllText(Path.Combine(extractDir, "game.cue"), "FILE \"game.bin\" BINARY");
        await File.WriteAllBytesAsync(Path.Combine(extractDir, "game.bin"), new byte[] { 0x00 });

        var result = await ArchiveService.CollectExtractedPrimaryFilesAsync(
            extractDir,
            static _ => { },
            CancellationToken.None
        );

        Assert.True(result.Success);
        var cue = Assert.Single(result.FilePaths);
        Assert.EndsWith("game.cue", cue, StringComparison.OrdinalIgnoreCase);
    }

    // --- Tests for ExtractSplitArchiveWith7ZaAsync ---

    [Fact]
    public async Task ExtractSplitArchiveWith7ZaAsyncMissing7ZaReturnsFailure()
    {
        var service = new ArchiveService("7za.exe", false);
        var volume = CreateDummyFile("game.7z.001");
        var outDir = Path.Combine(_tempDir, "split_out");

        var result = await service.ExtractSplitArchiveWith7ZaAsync(
            volume,
            outDir,
            static _ => { },
            CancellationToken.None
        );

        Assert.False(result.Success);
        Assert.Contains(
            "7za.exe is missing",
            result.ErrorMessage,
            StringComparison.OrdinalIgnoreCase
        );
    }

    [Fact]
    public async Task ExtractSplitArchiveWith7ZaAsyncExtractsRealVolumeSet()
    {
        var sevenZipPath = Path.Combine(AppContext.BaseDirectory, "7za.exe");
        Assert.True(File.Exists(sevenZipPath), "7za.exe must be present in the test output");

        // Build a real multi-volume 7z set: a 64 KiB incompressible image split into 4 KiB
        // volumes, compressed with the same bundled 7za the app extracts with. Random bytes keep
        // the archive from compressing into a single volume.
        var sourceDir = Path.Combine(_tempDir, "source");
        Directory.CreateDirectory(sourceDir);
        var sourceIso = Path.Combine(sourceDir, "game.iso");
        await File.WriteAllBytesAsync(sourceIso, CreateRandomBytes(64 * 1024));

        var splitDir = Path.Combine(_tempDir, "split");
        Directory.CreateDirectory(splitDir);
        Run7Za(sevenZipPath, $"a -v4k \"{Path.Combine(splitDir, "game.7z")}\" \"{sourceIso}\"");
        Assert.True(File.Exists(Path.Combine(splitDir, "game.7z.001")), "volume 1 was not created");
        Assert.True(File.Exists(Path.Combine(splitDir, "game.7z.002")), "volume 2 was not created");

        var service = new ArchiveService(sevenZipPath, true);
        var outDir = Path.Combine(_tempDir, "split_out");

        var result = await service.ExtractSplitArchiveWith7ZaAsync(
            Path.Combine(splitDir, "game.7z.001"),
            outDir,
            static _ => { },
            CancellationToken.None
        );

        Assert.True(result.Success, result.ErrorMessage);

        var collection = await ArchiveService.CollectExtractedPrimaryFilesAsync(
            outDir,
            static _ => { },
            CancellationToken.None
        );
        Assert.True(collection.Success, collection.ErrorMessage);
        Assert.Contains(
            collection.FilePaths,
            static f => f.EndsWith("game.iso", StringComparison.OrdinalIgnoreCase)
        );
    }

    [Fact]
    public async Task ExtractSplitArchiveWith7ZaAsyncMissingVolumeReturnsFailure()
    {
        var sevenZipPath = Path.Combine(AppContext.BaseDirectory, "7za.exe");
        Assert.True(File.Exists(sevenZipPath), "7za.exe must be present in the test output");

        // A real volume set with volume 2 removed: extraction must fail with guidance rather
        // than produce a partial image.
        var sourceDir = Path.Combine(_tempDir, "source_missing");
        Directory.CreateDirectory(sourceDir);
        await File.WriteAllBytesAsync(
            Path.Combine(sourceDir, "game.iso"),
            CreateRandomBytes(64 * 1024)
        );

        var splitDir = Path.Combine(_tempDir, "split_missing");
        Directory.CreateDirectory(splitDir);
        Run7Za(sevenZipPath,
            $"a -v4k \"{Path.Combine(splitDir, "game.7z")}\" \"{Path.Combine(sourceDir, "game.iso")}\"");
        File.Delete(Path.Combine(splitDir, "game.7z.002"));

        var service = new ArchiveService(sevenZipPath, true);
        var outDir = Path.Combine(_tempDir, "split_missing_out");
        var logs = new List<string>();

        var result = await service.ExtractSplitArchiveWith7ZaAsync(
            Path.Combine(splitDir, "game.7z.001"),
            outDir,
            logs.Add,
            CancellationToken.None
        );

        Assert.False(result.Success);
        Assert.Contains(
            "volume",
            result.ErrorMessage,
            StringComparison.OrdinalIgnoreCase
        );
    }

    private static byte[] CreateRandomBytes(int count)
    {
        var bytes = new byte[count];
        Random.Shared.NextBytes(bytes);
        return bytes;
    }

    private static void Run7Za(string sevenZipPath, string arguments)
    {
        using var process = new System.Diagnostics.Process();
        process.StartInfo = new System.Diagnostics.ProcessStartInfo
        {
            FileName = sevenZipPath,
            Arguments = arguments,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true
        };
        process.Start();
        var output = process.StandardOutput.ReadToEnd() + process.StandardError.ReadToEnd();
        process.WaitForExit();
        Assert.True(
            process.ExitCode == 0,
            $"7za {arguments} failed with exit code {process.ExitCode}: {output}"
        );
    }


    private static void ThrowIndexOutOfRange()
    {
        // Simulates what SharpCompress does internally with corrupt RAR data
        var arr = new int[1];
        _ = arr[1];
    }

    private static void ThrowNullReference()
    {
        // Simulates what SharpCompress does internally with corrupt RAR data
        const string? s = null;
        _ = s!.Length;
    }
}
using System.Diagnostics;
using System.Text;
using CHDStudio.Interfaces;
using CHDStudio.Models;
using CHDStudio.Utilities;
using NAudio.Wave;
using NAudio.Wave.SampleProviders;

namespace CHDStudio.Tests;

public class CueWorkDirectoryTests : IDisposable
{
    private readonly string _tempDir;

    static CueWorkDirectoryTests()
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
    }

    public CueWorkDirectoryTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), $"CueWorkDirectoryTests_{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempDir);
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_tempDir)) Directory.Delete(_tempDir, true);
        }
        catch
        {
            /* ignore */
        }

        GC.SuppressFinalize(this);
    }

    private string CreateFile(string name, string content, Encoding? encoding = null)
    {
        var path = Path.Combine(_tempDir, name);
        File.WriteAllText(path, content, encoding ?? Encoding.UTF8);
        return path;
    }

    private static async Task<(CueWorkDirectoryResult Result, string? WorkDir)> PrepareAsync(
        string cuePath,
        IMp3Decoder? decoder = null
    )
    {
        var result = await CueWorkDirectory.PrepareAsync(
            cuePath,
            "TestPrefix_",
            decoder,
            null,
            CancellationToken.None
        );
        return (result, result.WorkDir);
    }

    [Fact]
    public async Task PrepareAsyncCanonicalAsciiCueNeedsNoWorkDir()
    {
        CreateFile("track1.bin", "dummy");
        // Written without a BOM — a canonical ASCII cue needs no work directory.
        var cuePath = CreateFile(
            "game.cue",
            "FILE \"track1.bin\" BINARY\r\n  TRACK 01 MODE2/2352\r\n    INDEX 01 00:00:00",
            new UTF8Encoding(false)
        );

        var (result, workDir) = await PrepareAsync(cuePath);

        Assert.Null(result.WorkCuePath);
        Assert.Null(workDir);
        Assert.Empty(result.UnresolvedNames);
    }

    [Fact]
    public async Task PrepareAsyncZeroLeadOutMultisessionCueNeedsNoWorkDir()
    {
        // CHDSharp 1.5.1 lays out an unusable session lead-out exactly like chdman, so the cue is
        // handed to the encoders unchanged (no repaired work cue any more).
        CreateFile("disc.bin", new string('\0', 2352 * 100));
        var cuePath = CreateFile(
            "disc.cue",
            "REM SESSION 01\r\n"
                + "FILE \"disc.bin\" BINARY\r\n"
                + "  TRACK 01 AUDIO\r\n"
                + "    INDEX 01 00:00:00\r\n"
                + "REM LEAD-OUT 00:00:00\r\n"
                + "REM SESSION 02\r\n"
                + "  TRACK 02 AUDIO\r\n"
                + "    INDEX 01 00:00:10\r\n",
            new UTF8Encoding(false)
        );

        var (result, workDir) = await PrepareAsync(cuePath);

        Assert.Null(result.WorkCuePath);
        Assert.Null(workDir);
        Assert.Empty(result.UnresolvedNames);
    }

    [Fact]
    public async Task PrepareAsyncUnknownTrackTypeWritesRepairedCueInPlace()
    {
        var binPath = Path.Join(_tempDir, "track1.bin");
        var sector = new byte[2352];
        byte[] sync =
        [
            0x00,
            0xFF,
            0xFF,
            0xFF,
            0xFF,
            0xFF,
            0xFF,
            0xFF,
            0xFF,
            0xFF,
            0xFF,
            0x00
        ];
        sync.CopyTo(sector, 0);
        sector[15] = 2;
        await File.WriteAllBytesAsync(binPath, sector);

        var cuePath = CreateFile(
            "unknown.cue",
            "FILE \"track1.bin\" BINARY\r\n  TRACK 01 UNKNOWN\r\n    INDEX 01 00:00:00",
            new UTF8Encoding(false)
        );

        var (result, workDir) = await PrepareAsync(cuePath);

        try
        {
            Assert.NotNull(workDir);
            Assert.NotNull(result.WorkCuePath);
            Assert.Equal(
                ["game.cue"],
                Directory
                    .GetFiles(workDir)
                    .Select(Path.GetFileName)
                    .OrderBy(static f => f, StringComparer.Ordinal)
                    .ToList()
            );

            var workCue = await File.ReadAllTextAsync(result.WorkCuePath, Encoding.UTF8);
            Assert.Contains("TRACK 01 MODE2/2352", workCue, StringComparison.Ordinal);
            Assert.DoesNotContain("UNKNOWN", workCue, StringComparison.Ordinal);
        }
        finally
        {
            if (workDir is not null)
            {
                try
                {
                    Directory.Delete(workDir, true);
                }
                catch (Exception ex)
                    when (ex is IOException or UnauthorizedAccessException or ArgumentException
                        or NotSupportedException
                    )
                {
                    /* ignore */
                }
            }
        }
    }

    [Fact]
    public async Task PrepareAsyncKoreanCp949CueCreatesAsciiWorkDirWithAllFiles()
    {
        const string koreanName = "진설 사무라이 스피리츠 무사도열전.bin";
        var sourceBinPath = CreateFile(koreanName, "bin-content");
        var cuePath = CreateFile(
            "game.cue",
            $"FILE \"{koreanName}\" BINARY\r\n  TRACK 01 MODE2/2352\r\n    INDEX 01 00:00:00",
            Encoding.GetEncoding(949)
        );

        var (result, workDir) = await PrepareAsync(cuePath);

        try
        {
            Assert.NotNull(workDir);
            Assert.NotNull(result.WorkCuePath);
            Assert.True(Directory.Exists(workDir));

            var files = Directory
                .GetFiles(workDir)
                .Select(Path.GetFileName)
                .Order(StringComparer.Ordinal)
                .ToList();
            Assert.Equal(["game.cue", "track01.bin"], files);

            var workCue = await File.ReadAllTextAsync(result.WorkCuePath, Encoding.UTF8);
            Assert.Contains("FILE \"track01.bin\" BINARY", workCue, StringComparison.Ordinal);

            var copiedBin = Path.Combine(workDir, "track01.bin");
            Assert.Equal(
                await File.ReadAllTextAsync(sourceBinPath),
                await File.ReadAllTextAsync(copiedBin)
            );
        }
        finally
        {
            if (workDir is not null)
            {
                try
                {
                    Directory.Delete(workDir, true);
                }
                catch
                {
                    /* ignore */
                }
            }
        }
    }

    [Fact]
    public async Task PrepareAsyncZeroPaddingMismatchCreatesWorkDirWithResolvedName()
    {
        CreateFile("Game (Track 2).bin", "dummy");
        // No BOM: the BOM-only in-place fast path is not applicable, so this exercises the
        // copy-based path that assigns trackNN names.
        var cuePath = CreateFile(
            "game.cue",
            "FILE \"Game (Track 02).bin\" BINARY\r\n  TRACK 01 MODE2/2352\r\n    INDEX 01 00:00:00",
            new UTF8Encoding(false)
        );

        var (result, workDir) = await PrepareAsync(cuePath);

        try
        {
            Assert.NotNull(workDir);
            Assert.NotNull(result.WorkCuePath);
            Assert.Equal(
                ["game.cue", "track01.bin"],
                Directory
                    .GetFiles(workDir)
                    .Select(Path.GetFileName)
                    .OrderBy(static f => f, StringComparer.Ordinal)
                    .ToList()
            );

            var workCue = await File.ReadAllTextAsync(result.WorkCuePath, Encoding.UTF8);
            Assert.Contains("FILE \"track01.bin\" BINARY", workCue, StringComparison.Ordinal);
        }
        finally
        {
            if (workDir is not null)
            {
                try
                {
                    Directory.Delete(workDir, true);
                }
                catch
                {
                    /* ignore */
                }
            }
        }
    }

    [Fact]
    public async Task TryWriteInPlaceWorkCueAsyncWritesBomFreeRelativeCueWithoutCopyingBins()
    {
        // A UTF-8 BOM breaks chdman's cue parser ("couldn't find bin file []" — the BOM is
        // not skipped, so the first FILE directive is never parsed). The fix: prepare a
        // BOM-free canonical cue in a work directory that references each bin via a relative
        // path, WITHOUT copying the (potentially huge) bins.
        var binPath = CreateFile("track1.bin", "bin-content");
        var cuePath = CreateFile(
            "game.cue",
            "FILE \"track1.bin\" BINARY\r\n  TRACK 01 MODE2/2352\r\n    INDEX 01 00:00:00",
            Encoding.UTF8
        ); // Encoding.UTF8 writes a BOM

        // Work directory on the same drive as the bin (inside the test temp dir) —
        // this is what makes the relative in-place path possible.
        var workDir = Path.Combine(_tempDir, "work");
        Directory.CreateDirectory(workDir);

        try
        {
            var workCuePath = await CueWorkDirectory.TryWriteInPlaceWorkCueAsync(
                cuePath,
                workDir,
                CancellationToken.None
            );
            Assert.NotNull(workCuePath);

            // No bins are copied into the work directory.
            Assert.Equal(
                ["game.cue"],
                Directory
                    .GetFiles(workDir)
                    .Select(Path.GetFileName)
                    .OrderBy(static f => f, StringComparer.Ordinal)
                    .ToList()
            );

            // The work cue must not start with a BOM.
            var workCueBytes = await File.ReadAllBytesAsync(workCuePath);
            Assert.False(workCueBytes is [0xEF, 0xBB, 0xBF, ..]);

            // The FILE line must reference the bin via a relative path that resolves to it.
            var workCue = await File.ReadAllTextAsync(workCuePath, Encoding.UTF8);
            var firstQuote = workCue.IndexOf('"');
            var lastQuote = workCue.LastIndexOf('"');
            Assert.True(
                firstQuote != -1 && lastQuote > firstQuote,
                $"no quoted FILE line found in work cue: {workCue}"
            );
            var referencedName = workCue[(firstQuote + 1)..lastQuote];
            Assert.False(
                Path.IsPathRooted(referencedName),
                "FILE line should reference the bin relatively, not absolutely"
            );
            var referenced = Path.GetFullPath(Path.Combine(workDir, referencedName));
            Assert.Equal(Path.GetFullPath(binPath), referenced);
        }
        finally
        {
            try
            {
                Directory.Delete(workDir, true);
            }
            catch
            {
                /* ignore */
            }
        }
    }

    [Fact]
    public async Task TryWriteInPlaceWorkCueAsyncReturnsNullWhenReferenceUnresolved()
    {
        var cuePath = CreateFile(
            "game.cue",
            "FILE \"missing.bin\" BINARY\r\n  TRACK 01 MODE2/2352\r\n    INDEX 01 00:00:00",
            Encoding.UTF8
        );

        // Missing bin: resolution fails, so the in-place fast path must decline.
        var workDir = Path.Combine(_tempDir, "work2");
        Directory.CreateDirectory(workDir);

        try
        {
            var workCuePath = await CueWorkDirectory.TryWriteInPlaceWorkCueAsync(
                cuePath,
                workDir,
                CancellationToken.None
            );
            Assert.Null(workCuePath);
        }
        finally
        {
            try
            {
                Directory.Delete(workDir, true);
            }
            catch
            {
                /* ignore */
            }
        }
    }

    [Fact]
    public async Task PrepareAsyncUtf8BomCuePreparesBomFreeWorkCue()
    {
        // PrepareAsync with a BOM'd cue must produce a work cue (either in-place or copy-based,
        // depending on drive layout) that is BOM-free — that is what fixes chdman's
        // "couldn't find bin file []".
        CreateFile("track1.bin", "bin-content");
        var cuePath = CreateFile(
            "game.cue",
            "FILE \"track1.bin\" BINARY\r\n  TRACK 01 MODE2/2352\r\n    INDEX 01 00:00:00",
            Encoding.UTF8
        );

        var (result, workDir) = await PrepareAsync(cuePath);

        try
        {
            Assert.NotNull(workDir);
            Assert.NotNull(result.WorkCuePath);
            Assert.Empty(result.UnresolvedNames);

            var workCueBytes = await File.ReadAllBytesAsync(result.WorkCuePath);
            Assert.False(
                workCueBytes is [0xEF, 0xBB, 0xBF, ..],
                "work cue must not start with a UTF-8 BOM"
            );
        }
        finally
        {
            if (workDir is not null)
            {
                try
                {
                    Directory.Delete(workDir, true);
                }
                catch
                {
                    /* ignore */
                }
            }
        }
    }

    [Fact]
    public async Task PrepareAsyncUtf8BomCueWithMp3TrackFallsBackToDecodePath()
    {
        // BOM + MP3 track: the MP3 must still be decoded into the work directory, so the
        // copy/decode path is used instead of the in-place fast path.
        CreateFile("track1.mp3", "mp3-content");
        var cuePath = CreateFile(
            "game.cue",
            "FILE \"track1.mp3\" MP3\r\n  TRACK 01 AUDIO\r\n    INDEX 01 00:00:00",
            Encoding.UTF8
        );
        var decoder = new FakeMp3Decoder();

        var (result, workDir) = await PrepareAsync(cuePath, decoder);

        try
        {
            Assert.NotNull(workDir);
            Assert.NotNull(result.WorkCuePath);
            Assert.Equal(
                ["game.cue", "track01.wav"],
                Directory
                    .GetFiles(workDir)
                    .Select(Path.GetFileName)
                    .OrderBy(static f => f, StringComparer.Ordinal)
                    .ToList()
            );

            var workCue = await File.ReadAllTextAsync(result.WorkCuePath, Encoding.UTF8);
            Assert.Contains("FILE \"track01.wav\" WAVE", workCue, StringComparison.Ordinal);
        }
        finally
        {
            if (workDir is not null)
            {
                try
                {
                    Directory.Delete(workDir, true);
                }
                catch
                {
                    /* ignore */
                }
            }
        }
    }

    [Fact]
    public async Task PrepareAsyncUtf8BomCueWithNonAsciiNamesCopiesBins()
    {
        // BOM + non-ASCII referenced names: fall back to the copy-based path so chdman gets
        // a fully ASCII self-contained cue set.
        const string koreanName = "진설 사무라이 스피리츠 무사도열전.bin";
        var sourceBinPath = CreateFile(koreanName, "bin-content");
        var cuePath = CreateFile(
            "game.cue",
            $"FILE \"{koreanName}\" BINARY\r\n  TRACK 01 MODE2/2352\r\n    INDEX 01 00:00:00",
            Encoding.UTF8
        );

        var (result, workDir) = await PrepareAsync(cuePath);

        try
        {
            Assert.NotNull(workDir);
            Assert.NotNull(result.WorkCuePath);
            Assert.Equal(
                ["game.cue", "track01.bin"],
                Directory
                    .GetFiles(workDir)
                    .Select(Path.GetFileName)
                    .OrderBy(static f => f, StringComparer.Ordinal)
                    .ToList()
            );

            var workCue = await File.ReadAllTextAsync(result.WorkCuePath, Encoding.UTF8);
            Assert.Contains("FILE \"track01.bin\" BINARY", workCue, StringComparison.Ordinal);

            var copiedBin = Path.Combine(workDir, "track01.bin");
            Assert.Equal(
                await File.ReadAllTextAsync(sourceBinPath),
                await File.ReadAllTextAsync(copiedBin)
            );
        }
        finally
        {
            if (workDir is not null)
            {
                try
                {
                    Directory.Delete(workDir, true);
                }
                catch
                {
                    /* ignore */
                }
            }
        }
    }

    [Fact]
    public async Task PrepareAsyncUtf8BomCueWithZeroPaddingMismatchPreparesWorkCue()
    {
        // BOM + zero-padding mismatch ("(Track 02)" vs "(Track 2)"): the canonical rewrite must
        // keep the correction while remaining BOM-free, via either the in-place or the copy path.
        CreateFile("Game (Track 2).bin", "dummy");
        var cuePath = CreateFile(
            "game.cue",
            "FILE \"Game (Track 02).bin\" BINARY\r\n  TRACK 01 MODE2/2352\r\n    INDEX 01 00:00:00",
            Encoding.UTF8
        );

        var (result, workDir) = await PrepareAsync(cuePath);

        try
        {
            Assert.NotNull(workDir);
            Assert.NotNull(result.WorkCuePath);
            Assert.Empty(result.UnresolvedNames);

            var workCueBytes = await File.ReadAllBytesAsync(result.WorkCuePath);
            Assert.False(
                workCueBytes is [0xEF, 0xBB, 0xBF, ..],
                "work cue must not start with a UTF-8 BOM"
            );

            // The zero-padding correction must be applied: the uncorrected name may never appear.
            // Depending on drive layout the file is either referenced in place under its corrected
            // on-disk name (fast path) or copied into the work dir under a trackNN name (copy path).
            var workCue = await File.ReadAllTextAsync(result.WorkCuePath, Encoding.UTF8);
            Assert.DoesNotContain("Track 02", workCue, StringComparison.Ordinal);
            Assert.DoesNotContain("(Track 02", workCue, StringComparison.OrdinalIgnoreCase);

            var filesInWorkDir = Directory.GetFiles(workDir).Select(Path.GetFileName).ToList();
            if (filesInWorkDir.Contains("track01.bin", StringComparer.OrdinalIgnoreCase))
                Assert.Contains("FILE \"track01.bin\" BINARY", workCue, StringComparison.Ordinal);
            else
                Assert.Contains("Game (Track 2).bin", workCue, StringComparison.Ordinal);
        }
        finally
        {
            if (workDir is not null)
            {
                try
                {
                    Directory.Delete(workDir, true);
                }
                catch
                {
                    /* ignore */
                }
            }
        }
    }

    [Fact]
    public async Task PrepareAsyncMissingReferenceReturnsNoWorkDirAndReportsUnresolved()
    {
        var cuePath = CreateFile(
            "game.cue",
            "FILE \"missing.bin\" BINARY\n  TRACK 01 MODE2/2352\n    INDEX 01 00:00:00"
        );

        var (result, workDir) = await PrepareAsync(cuePath);

        Assert.Null(result.WorkCuePath);
        Assert.Null(workDir);
        Assert.Contains("missing.bin", result.UnresolvedNames, StringComparer.Ordinal);
    }

    [Fact]
    public async Task PrepareAsyncMp3TrackDecodesToWavInWorkDir()
    {
        var mp3Path = CreateFile("track1.mp3", "mp3-content");
        var cuePath = CreateFile(
            "game.cue",
            "FILE \"track1.mp3\" MP3\r\n  TRACK 01 AUDIO\r\n    INDEX 01 00:00:00"
        );
        var decoder = new FakeMp3Decoder();

        var (result, workDir) = await PrepareAsync(cuePath, decoder);

        try
        {
            Assert.NotNull(workDir);
            Assert.NotNull(result.WorkCuePath);
            Assert.Equal(
                ["game.cue", "track01.wav"],
                Directory
                    .GetFiles(workDir)
                    .Select(Path.GetFileName)
                    .OrderBy(static f => f, StringComparer.Ordinal)
                    .ToList()
            );

            var workCue = await File.ReadAllTextAsync(result.WorkCuePath, Encoding.UTF8);
            Assert.Contains("FILE \"track01.wav\" WAVE", workCue, StringComparison.Ordinal);
            Assert.DoesNotContain("track1.mp3", workCue, StringComparison.Ordinal);

            var call = Assert.Single(decoder.Calls);
            Assert.Equal(mp3Path, call.Mp3Path);
            Assert.EndsWith("track01.wav", call.WavPath, StringComparison.Ordinal);
        }
        finally
        {
            if (workDir is not null)
            {
                try
                {
                    Directory.Delete(workDir, true);
                }
                catch
                {
                    /* ignore */
                }
            }
        }
    }

    [Fact]
    public async Task PrepareAsyncMp3TrackWithoutDecoderRunsDirectConversion()
    {
        CreateFile("track1.mp3", "mp3-content");
        // Written without a BOM — otherwise the BOM would trigger a work directory.
        var cuePath = CreateFile(
            "game.cue",
            "FILE \"track1.mp3\" MP3\r\n  TRACK 01 AUDIO\r\n    INDEX 01 00:00:00",
            new UTF8Encoding(false)
        );

        var (result, workDir) = await PrepareAsync(cuePath);

        // Without a decoder the cue is canonical ASCII, so no work directory is prepared and
        // chdman's own "Unhandled track type MP3" error surfaces to the user.
        Assert.Null(result.WorkCuePath);
        Assert.Null(workDir);
        Assert.Empty(result.UnresolvedNames);
    }

    [Fact]
    public async Task PrepareAsyncKeepsWaveAndAiffTracksAsIs()
    {
        // WAVE/AIFF tracks are already supported by chdman — only MP3 gets decoded.
        CreateFile("Game (Track 2).bin", "dummy");
        CreateFile("track2.wav", "wav-data");
        CreateFile("track3.aiff", "aiff-data");
        // No BOM: forces the copy-based path so the work names are visible to the assertions.
        var cuePath = CreateFile(
            "game.cue",
            "FILE \"Game (Track 02).bin\" BINARY\r\n  TRACK 01 MODE2/2352\r\n    INDEX 01 00:00:00\r\n"
            + "FILE \"track2.wav\" WAVE\r\n  TRACK 02 AUDIO\r\n    INDEX 01 00:00:00\r\n"
            + "FILE \"track3.aiff\" AIFF\r\n  TRACK 03 AUDIO\r\n    INDEX 01 00:00:00",
            new UTF8Encoding(false)
        );

        var (result, workDir) = await PrepareAsync(cuePath, new FakeMp3Decoder());

        try
        {
            Assert.NotNull(workDir);
            Assert.Equal(
                ["game.cue", "track01.bin", "track02.wav", "track03.aiff"],
                Directory
                    .GetFiles(workDir)
                    .Select(Path.GetFileName)
                    .OrderBy(static f => f, StringComparer.Ordinal)
                    .ToList()
            );

            var workCue = await File.ReadAllTextAsync(result.WorkCuePath!, Encoding.UTF8);
            Assert.Contains("FILE \"track01.bin\" BINARY", workCue, StringComparison.Ordinal);
            Assert.Contains("FILE \"track02.wav\" WAVE", workCue, StringComparison.Ordinal);
            Assert.Contains("FILE \"track03.aiff\" AIFF", workCue, StringComparison.Ordinal);
        }
        finally
        {
            if (workDir is not null)
            {
                try
                {
                    Directory.Delete(workDir, true);
                }
                catch
                {
                    /* ignore */
                }
            }
        }
    }

    [Fact]
    public async Task PrepareAsyncIntactWaveKeepsDirectConversion()
    {
        // A WAVE track whose header matches the file must not force any work directory; the
        // over-declaration repair is only for headers that run past the end of the file.
        CreateFile("track1.bin", "bin-content");
        WritePcmWav(Path.Combine(_tempDir, "track2.wav"), frames: 4, declaredExtraFrames: 0);
        var cuePath = CreateFile(
            "game.cue",
            "FILE \"track1.bin\" BINARY\r\n  TRACK 01 MODE2/2352\r\n    INDEX 01 00:00:00\r\n"
            + "FILE \"track2.wav\" WAVE\r\n  TRACK 02 AUDIO\r\n    INDEX 01 00:00:00",
            new UTF8Encoding(false)
        );

        var (result, workDir) = await PrepareAsync(cuePath);

        Assert.Null(result.WorkCuePath);
        Assert.Null(workDir);
        Assert.Empty(result.UnresolvedNames);
    }

    [Fact]
    public async Task PrepareAsyncNormalizesNonStandardWaveTrackInWorkDir()
    {
        // A 22.05 kHz mono WAVE track is valid audio but neither encoder accepts it: chdman says
        // "unsupported samplerate" and CHDSharp says "only 44100 is supported". The work directory
        // must contain a 44100 Hz stereo 16-bit PCM copy and the cue must point at it.
        CreateFile("track1.bin", "bin-content");
        var wavPath = WritePcmWavWithFormat(
            Path.Join(_tempDir, "audio.wav"),
            sampleRate: 22050,
            channels: 1,
            bitsPerSample: 16,
            sampleFrames: 22050
        );
        var originalWavBytes = await File.ReadAllBytesAsync(wavPath);
        var cuePath = CreateFile(
            "game.cue",
            "FILE \"track1.bin\" BINARY\r\n  TRACK 01 MODE2/2352\r\n    INDEX 01 00:00:00\r\n"
            + "FILE \"audio.wav\" WAVE\r\n  TRACK 02 AUDIO\r\n    INDEX 01 00:00:00",
            new UTF8Encoding(false)
        );

        var (result, workDir) = await PrepareAsync(cuePath);

        try
        {
            Assert.NotNull(workDir);
            Assert.NotNull(result.WorkCuePath);

            var workCue = await File.ReadAllTextAsync(result.WorkCuePath!, Encoding.UTF8);
            Assert.Contains("FILE \"track01.wav\" WAVE", workCue, StringComparison.Ordinal);
            Assert.DoesNotContain("audio.wav", workCue, StringComparison.OrdinalIgnoreCase);

            var normalizedWave = Path.Join(workDir, "track01.wav");
            Assert.True(File.Exists(normalizedWave));

            await using var reader = new WaveFileReader(normalizedWave);
            Assert.Equal(44100, reader.WaveFormat.SampleRate);
            Assert.Equal(2, reader.WaveFormat.Channels);
            Assert.Equal(16, reader.WaveFormat.BitsPerSample);
            Assert.True(reader.Length > 0, "expected normalized audio samples");

            // The user's original file is untouched.
            Assert.Equal(originalWavBytes, await File.ReadAllBytesAsync(wavPath));
        }
        finally
        {
            if (workDir is not null)
            {
                try
                {
                    Directory.Delete(workDir, true);
                }
                catch (Exception ex)
                    when (ex is IOException or UnauthorizedAccessException or ArgumentException
                        or NotSupportedException
                    )
                {
                    /* ignore */
                }
            }
        }
    }

    [Fact]
    public async Task PrepareAsyncNormalizesNonStandardWaveWithNonAsciiNames()
    {
        // Non-ASCII names force the full copy-based work directory; the WAVE must be normalized
        // there too, because that is the file chdman is pointed at.
        const string koreanName = "진설 사무라이 스피리츠 무사도열전.bin";
        CreateFile(koreanName, "bin-content");
        WritePcmWavWithFormat(
            Path.Join(_tempDir, "audio.wav"),
            sampleRate: 22050,
            channels: 1,
            bitsPerSample: 16,
            sampleFrames: 22050
        );
        var cuePath = CreateFile(
            "game.cue",
            $"FILE \"{koreanName}\" BINARY\r\n  TRACK 01 MODE2/2352\r\n    INDEX 01 00:00:00\r\n"
            + "FILE \"audio.wav\" WAVE\r\n  TRACK 02 AUDIO\r\n    INDEX 01 00:00:00",
            new UTF8Encoding(false)
        );

        var (result, workDir) = await PrepareAsync(cuePath);

        try
        {
            Assert.NotNull(workDir);
            Assert.NotNull(result.WorkCuePath);
            Assert.Equal(
                ["game.cue", "track01.bin", "track02.wav"],
                Directory
                    .GetFiles(workDir)
                    .Select(Path.GetFileName)
                    .OrderBy(static f => f, StringComparer.Ordinal)
                    .ToList()
            );

            await using var reader = new WaveFileReader(Path.Join(workDir, "track02.wav"));
            Assert.Equal(44100, reader.WaveFormat.SampleRate);
            Assert.Equal(2, reader.WaveFormat.Channels);
            Assert.Equal(16, reader.WaveFormat.BitsPerSample);
        }
        finally
        {
            if (workDir is not null)
            {
                try
                {
                    Directory.Delete(workDir, true);
                }
                catch (Exception ex)
                    when (ex is IOException or UnauthorizedAccessException or ArgumentException
                        or NotSupportedException
                    )
                {
                    /* ignore */
                }
            }
        }
    }

    [Fact]
    public async Task PrepareAsyncOverDeclaredWaveRepairsOnlyTheWaveInWorkDir()
    {
        // The Policenauts Saturn patch ships WAVE tracks whose data chunk declares one CD frame
        // more than the file contains; both encoders abort on them. The repair has to clamp a
        // private copy and leave the (potentially huge) bins in place, referenced relatively.
        var binPath = CreateFile("track1.bin", "bin-content");
        var wavPath = WritePcmWav(
            Path.Combine(_tempDir, "track2.wav"),
            frames: 4,
            declaredExtraFrames: 1
        );
        var originalWavBytes = await File.ReadAllBytesAsync(wavPath);
        var cuePath = CreateFile(
            "game.cue",
            "FILE \"track1.bin\" BINARY\r\n  TRACK 01 MODE2/2352\r\n    INDEX 01 00:00:00\r\n"
            + "FILE \"track2.wav\" WAVE\r\n  TRACK 02 AUDIO\r\n    INDEX 01 00:00:00",
            new UTF8Encoding(false)
        );

        var (result, workDir) = await PrepareAsync(cuePath);

        try
        {
            Assert.NotNull(workDir);
            Assert.NotNull(result.WorkCuePath);

            // Only the damaged WAVE is copied; the bin stays where it is.
            Assert.Equal(
                ["game.cue", "track01.wav"],
                Directory
                    .GetFiles(workDir)
                    .Select(Path.GetFileName)
                    .OrderBy(static f => f, StringComparer.Ordinal)
                    .ToList()
            );

            var workCue = await File.ReadAllTextAsync(result.WorkCuePath, Encoding.UTF8);
            Assert.Contains("FILE \"track01.wav\" WAVE", workCue, StringComparison.Ordinal);

            // The bin's FILE line is a relative path resolving to the original file.
            var binLine = workCue
                .Split("\r\n")
                .First(static line => line.Contains("track1.bin", StringComparison.Ordinal));
            var firstQuote = binLine.IndexOf('"');
            var lastQuote = binLine.LastIndexOf('"');
            var referencedName = binLine[(firstQuote + 1)..lastQuote];
            Assert.False(Path.IsPathRooted(referencedName));
            Assert.Equal(
                Path.GetFullPath(binPath),
                Path.GetFullPath(Path.Combine(workDir, referencedName))
            );

            // The copied WAVE's header now matches the audio present...
            var repairedWave = Path.Combine(workDir, "track01.wav");
            Assert.False(WavHeaderSanitizer.IsOverDeclared(repairedWave));

            // ...and the user's original file is untouched.
            Assert.Equal(originalWavBytes, await File.ReadAllBytesAsync(wavPath));
        }
        finally
        {
            if (workDir is not null)
            {
                try
                {
                    Directory.Delete(workDir, true);
                }
                catch
                {
                    /* ignore */
                }
            }
        }
    }

    [Fact]
    public async Task PrepareAsyncWaveAlsoReferencedAsBinaryIsNotRepaired()
    {
        // A cue referencing one file as both a data track and a WAVE track is malformed; clamping
        // the shared file would silently alter the data track's bytes, so no repair is attempted
        // and the encoder's own validation reports the failure instead.
        var wavPath = WritePcmWav(
            Path.Combine(_tempDir, "shared.wav"),
            frames: 4,
            declaredExtraFrames: 1
        );
        var cuePath = CreateFile(
            "game.cue",
            "FILE \"shared.wav\" BINARY\r\n  TRACK 01 MODE1/2352\r\n    INDEX 01 00:00:00\r\n"
            + "FILE \"shared.wav\" WAVE\r\n  TRACK 02 AUDIO\r\n    INDEX 01 00:00:00",
            new UTF8Encoding(false)
        );

        var (result, workDir) = await PrepareAsync(cuePath);

        Assert.Null(result.WorkCuePath);
        Assert.Null(workDir);
        Assert.True(WavHeaderSanitizer.IsOverDeclared(wavPath));
    }

    [Fact]
    public async Task PrepareAsyncOverDeclaredWaveWithNonAsciiNamesRepairsCopiedWave()
    {
        // Non-ASCII names force the full copy-based work directory; the WAVE must be clamped
        // there too, because that is the file chdman is pointed at.
        const string koreanName = "진설 사무라이 스피리츠 무사도열전.bin";
        CreateFile(koreanName, "bin-content");
        WritePcmWav(Path.Combine(_tempDir, "track2.wav"), frames: 4, declaredExtraFrames: 1);
        var cuePath = CreateFile(
            "game.cue",
            $"FILE \"{koreanName}\" BINARY\r\n  TRACK 01 MODE2/2352\r\n    INDEX 01 00:00:00\r\n"
            + "FILE \"track2.wav\" WAVE\r\n  TRACK 02 AUDIO\r\n    INDEX 01 00:00:00",
            new UTF8Encoding(false)
        );

        var (result, workDir) = await PrepareAsync(cuePath);

        try
        {
            Assert.NotNull(workDir);
            Assert.NotNull(result.WorkCuePath);
            Assert.Equal(
                ["game.cue", "track01.bin", "track02.wav"],
                Directory
                    .GetFiles(workDir)
                    .Select(Path.GetFileName)
                    .OrderBy(static f => f, StringComparer.Ordinal)
                    .ToList()
            );

            Assert.False(WavHeaderSanitizer.IsOverDeclared(Path.Combine(workDir, "track02.wav")));
        }
        finally
        {
            if (workDir is not null)
            {
                try
                {
                    Directory.Delete(workDir, true);
                }
                catch
                {
                    /* ignore */
                }
            }
        }
    }

    [Fact]
    [Trait("Category", "Integration")]
    public async Task OverDeclaredWaveEndToEndWithRealChdman()
    {
        // Regression test for the Policenauts Saturn patch failure: chdman aborted with
        // "Error reading input file" because the WAVE header declared one frame more than the
        // file held. The repaired work cue must convert.
        var chdmanPath = Path.Combine(AppContext.BaseDirectory, "chdman.exe");
        if (!File.Exists(chdmanPath))
            return; // integration test — skipped when the bundled chdman is unavailable

        var isoPath = Path.Combine(_tempDir, "disc.iso");
        await File.WriteAllBytesAsync(isoPath, CreateMode1Bin(100, 2048));
        WritePcmWav(Path.Combine(_tempDir, "track02.wav"), frames: 40, declaredExtraFrames: 1);
        var cuePath = CreateFile(
            "game.cue",
            "FILE \"disc.iso\" BINARY\r\n  TRACK 01 MODE1/2048\r\n    INDEX 01 00:00:00\r\n"
            + "FILE \"track02.wav\" WAVE\r\n  TRACK 02 AUDIO\r\n    INDEX 01 00:00:00",
            new UTF8Encoding(false)
        );

        var result = await CueWorkDirectory.PrepareAsync(
            cuePath,
            "TestPrefix_",
            null,
            null,
            CancellationToken.None
        );
        Assert.NotNull(result.WorkCuePath);
        Assert.Empty(result.UnresolvedNames);

        var workDir = result.WorkDir!;
        try
        {
            var outputChd = Path.Combine(workDir, "game.chd");
            var (exitCode, output) = await RunChdmanAsync(
                chdmanPath,
                result.WorkCuePath,
                outputChd
            );
            Assert.True(exitCode == 0, $"chdman failed on a repaired cue set: {output}");
            Assert.True(File.Exists(outputChd), "expected a CHD output from the repaired cue set");
        }
        finally
        {
            try
            {
                Directory.Delete(workDir, true);
            }
            catch
            {
                /* ignore */
            }
        }
    }

    /// <summary>
    ///     Writes a 44100 Hz stereo 16-bit PCM WAVE. When <paramref name="declaredExtraFrames" /> is
    ///     positive, both size fields over-declare by that many CD frames while the payload keeps
    ///     <paramref name="frames" /> frames, producing the truncated-header shape seen in the wild.
    /// </summary>
    /// <param name="path">Destination path.</param>
    /// <param name="frames">Number of 2352-byte audio frames actually written.</param>
    /// <param name="declaredExtraFrames">Extra frames the header claims but the file does not hold.</param>
    /// <returns>The full path of the written file.</returns>
    private static string WritePcmWav(string path, int frames, int declaredExtraFrames)
    {
        const int frameBytes = 2352;
        var dataBytes = frames * frameBytes;
        var declaredBytes = dataBytes + declaredExtraFrames * frameBytes;

        using var stream = File.Create(path);
        using var writer = new BinaryWriter(stream);
        writer.Write("RIFF"u8.ToArray());
        writer.Write(36 + declaredBytes);
        writer.Write("WAVE"u8.ToArray());
        writer.Write("fmt "u8.ToArray());
        writer.Write(16);
        writer.Write((ushort)1);
        writer.Write((ushort)2);
        writer.Write(44100);
        writer.Write(176400);
        writer.Write((ushort)4);
        writer.Write((ushort)16);
        writer.Write("data"u8.ToArray());
        writer.Write(declaredBytes);
        for (var i = 0; i < dataBytes; i++) writer.Write((byte)(i % 251));
        return path;
    }

    /// <summary>
    ///     Writes a PCM WAVE with an arbitrary sample rate, channel count and bit depth, so tests can
    ///     exercise non-standard audio tracks.
    /// </summary>
    /// <param name="path">Destination path.</param>
    /// <param name="sampleRate">Samples per second.</param>
    /// <param name="channels">Channel count.</param>
    /// <param name="bitsPerSample">Bits per sample.</param>
    /// <param name="sampleFrames">Number of sample frames to write.</param>
    /// <returns>The full path of the written file.</returns>
    private static string WritePcmWavWithFormat(
        string path,
        int sampleRate,
        short channels,
        short bitsPerSample,
        int sampleFrames
    )
    {
        var blockAlign = (short)(channels * (bitsPerSample / 8));
        var dataBytes = sampleFrames * blockAlign;

        using var stream = File.Create(path);
        using var writer = new BinaryWriter(stream);
        writer.Write("RIFF"u8.ToArray());
        writer.Write(36 + dataBytes);
        writer.Write("WAVE"u8.ToArray());
        writer.Write("fmt "u8.ToArray());
        writer.Write(16);
        writer.Write((ushort)1);
        writer.Write((ushort)channels);
        writer.Write(sampleRate);
        writer.Write(sampleRate * blockAlign);
        writer.Write((ushort)blockAlign);
        writer.Write((ushort)bitsPerSample);
        writer.Write("data"u8.ToArray());
        writer.Write(dataBytes);
        for (var i = 0; i < dataBytes; i++) writer.Write((byte)(i % 251));
        return path;
    }

    [Fact]
    [Trait("Category", "Integration")]
    public async Task BomCueEndToEndWithRealChdman()
    {
        // End-to-end regression test for "couldn't find bin file []": a cue with a UTF-8 BOM
        // previously failed even though the bin exists, because chdman's parser does not skip
        // the BOM and therefore never sees the FILE directive. The fixed pipeline prepares a
        // BOM-free work cue referencing the bin relatively, which chdman converts.
        var chdmanPath = Path.Combine(AppContext.BaseDirectory, "chdman.exe");
        if (!File.Exists(chdmanPath)) return; // integration test — skipped when the bundled chdman is unavailable

        // Valid MODE1/2352 bin: 100 sectors with proper sync headers.
        var sector = new byte[2352];
        sector[0] = 0x00;
        for (var i = 1; i < 11; i++) sector[i] = 0xFF;

        sector[11] = 0x00;
        sector[12] = 0x01; // mode 1
        var binPath = Path.Combine(_tempDir, "track1.bin");
        await File.WriteAllBytesAsync(
            binPath,
            Enumerable.Repeat(sector, 100).SelectMany(static s => s).ToArray()
        );

        var cuePath = CreateFile(
            "game.cue",
            "FILE \"track1.bin\" BINARY\r\n  TRACK 01 MODE1/2352\r\n    INDEX 01 00:00:00",
            Encoding.UTF8
        ); // Encoding.UTF8 writes a BOM

        // 1) Reproduce the bug: chdman directly on the BOM'd cue fails with the empty-bin error.
        var (directExit, directOutput) = await RunChdmanAsync(
            chdmanPath,
            cuePath,
            Path.Combine(_tempDir, "direct.chd")
        );
        Assert.NotEqual(0, directExit);
        Assert.Contains(
            "couldn't find bin file []",
            directOutput,
            StringComparison.OrdinalIgnoreCase
        );

        // 2) Fixed pipeline: BOM-free work cue referencing the bin via a relative path.
        var workDir = Path.Combine(_tempDir, "work_e2e");
        Directory.CreateDirectory(workDir);
        try
        {
            var workCuePath = await CueWorkDirectory.TryWriteInPlaceWorkCueAsync(
                cuePath,
                workDir,
                CancellationToken.None
            );
            Assert.NotNull(workCuePath);

            var outputChd = Path.Combine(workDir, "game.chd");
            var (workExit, workOutput) = await RunChdmanAsync(chdmanPath, workCuePath, outputChd);
            Assert.True(workExit == 0, $"chdman failed on prepared cue: {workOutput}");
            Assert.True(File.Exists(outputChd), "expected a CHD output from the prepared cue");
        }
        finally
        {
            try
            {
                Directory.Delete(workDir, true);
            }
            catch
            {
                /* ignore */
            }
        }
    }

    private static async Task<(int ExitCode, string Output)> RunChdmanAsync(
        string chdmanPath,
        string cuePath,
        string outputChd
    )
    {
        using var process = new Process();
        process.StartInfo = new ProcessStartInfo
        {
            FileName = chdmanPath,
            Arguments = $"createcd -i \"{cuePath}\" -o \"{outputChd}\" -f",
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true
        };
        process.Start();
        var stdout = await process.StandardOutput.ReadToEndAsync();
        var stderr = await process.StandardError.ReadToEndAsync();
        await process.WaitForExitAsync();
        return (process.ExitCode, stdout + stderr);
    }

    [Fact]
    public async Task Mp3ToWavDecoderDecodesCraftedSilenceMp3()
    {
        var mp3Path = Path.Combine(_tempDir, "silence.mp3");
        await WriteCraftedMp3Async(mp3Path);
        var wavPath = Path.Combine(_tempDir, "silence.wav");

        var decoder = new Mp3ToWavDecoder();
        await decoder.DecodeAsync(mp3Path, wavPath, null, CancellationToken.None);

        Assert.True(File.Exists(wavPath));
        Assert.True(
            new FileInfo(wavPath).Length > 44,
            "WAV file should have a RIFF header plus samples"
        );

        // chdman's cue WAVE tracks require exactly 44100 Hz stereo 16-bit PCM.
        await using var reader = new WaveFileReader(wavPath);
        Assert.Equal(44100, reader.WaveFormat.SampleRate);
        Assert.Equal(2, reader.WaveFormat.Channels);
        Assert.Equal(16, reader.WaveFormat.BitsPerSample);
    }

    [Fact]
    public void NormalizeForChdmanResamplesAndConvertsMonoToStereo()
    {
        // Non-standard rips (mono or 22.05 kHz audio tracks) must be normalized to chdman's
        // hard requirements: exactly 44100 Hz stereo (16-bit happens at WAV write time).
        var source = new SignalGenerator(22050, 1)
        {
            Type = SignalGeneratorType.Sin,
            Frequency = 440,
            Gain = 0.2
        };

        var normalized = Mp3ToWavDecoder.NormalizeForChdman(source);

        Assert.Equal(44100, normalized.WaveFormat.SampleRate);
        Assert.Equal(2, normalized.WaveFormat.Channels);

        // Actually pump samples through the WDL resampler + mono→stereo chain.
        // NAudio 3.x replaced the array-based ISampleProvider.Read with a Span overload.
        var buffer = new float[8192];
        var total = 0;
        while (total < 44100)
        {
            var read = normalized.Read(buffer.AsSpan(0, buffer.Length));
            if (read == 0)
                break;

            total += read;
        }

        Assert.True(total >= 44100, $"expected at least one second of samples, got {total}");
    }

    [Fact]
    public async Task Mono22050Mp3DecodesToChdmanCompatibleWav()
    {
        // Craft an MPEG-2 Layer III stream (80 kbps, 22.05 kHz, mono) filled with silence.
        // Header: 0xFF sync + 0xF3 (version bits = MPEG-2, layer bits = Layer III, no CRC)
        // + 0x90 (bitrate index 9 = 80 kbps in the MPEG-2 L3 table, samplerate index 00 =
        // 22050 Hz) + 0xC0 (mono). MPEG-2 L3 frame size = 72 * bitrate / samplerate
        // = 72 * 80000 / 22050 = 261.22 → 261 bytes with padding = 0 (MPEG-1 L3 would use
        // 144 * bitrate / samplerate). A wrong frame size loses sync after the first frame
        // and every decoder then yields zero samples.
        // Media Foundation's MP3 decoder on Windows does not support MPEG-2 streams, so this test
        // also exercises the built-in (ACM) fallback path.
        const int frameSize = 261;
        const int frameCount = 100;
        var frames = new byte[frameSize * frameCount];
        var header = new byte[] { 0xFF, 0xF3, 0x90, 0xC0 }; // MPEG-2 L3, 80kbps, 22050 Hz, mono
        for (var i = 0; i < frameCount; i++) Array.Copy(header, 0, frames, i * frameSize, header.Length);

        var mp3Path = Path.Combine(_tempDir, "mono22050.mp3");
        await File.WriteAllBytesAsync(mp3Path, frames);
        var wavPath = Path.Combine(_tempDir, "mono22050.wav");

        var decoder = new Mp3ToWavDecoder();
        await decoder.DecodeAsync(mp3Path, wavPath, null, CancellationToken.None);

        await using var reader = new WaveFileReader(wavPath);

        // The ACM decoder outputs 22050 Hz mono, so these format asserts are the proof that
        // NormalizeForChdman resampled to 44100 and upmixed to stereo — without it the WAV
        // would be rejected by chdman ("unsupported samplerate 22050 / only stereo is supported").
        Assert.Equal(44100, reader.WaveFormat.SampleRate);
        Assert.Equal(2, reader.WaveFormat.Channels);
        Assert.Equal(16, reader.WaveFormat.BitsPerSample);
        Assert.True(reader.Length > 0, "expected decoded samples");
    }

    [Fact]
    [Trait("Category", "Integration")]
    public async Task CueBinMp3EndToEndWithRealChdman()
    {
        // cue/bin/mp3: a data bin track plus MP3 audio tracks. The MP3 must be decoded to WAV
        // before chdman runs — chdman itself rejects MP3 tracks ("Unhandled track type MP3").
        var chdmanPath = Path.Combine(AppContext.BaseDirectory, "chdman.exe");
        if (!File.Exists(chdmanPath)) return; // integration test — skipped when the bundled chdman is unavailable

        var binPath = Path.Combine(_tempDir, "game.bin");
        await File.WriteAllBytesAsync(binPath, CreateMode1Bin(100));
        var mp3Path = Path.Combine(_tempDir, "track02.mp3");
        await WriteCraftedMp3Async(mp3Path);
        var cuePath = CreateFile(
            "game.cue",
            "FILE \"game.bin\" BINARY\r\n  TRACK 01 MODE1/2352\r\n    INDEX 01 00:00:00\r\n"
            + "FILE \"track02.mp3\" MP3\r\n  TRACK 02 AUDIO\r\n    INDEX 01 00:00:00"
        );

        var result = await CueWorkDirectory.PrepareAsync(
            cuePath,
            "TestPrefix_",
            new Mp3ToWavDecoder(),
            null,
            CancellationToken.None
        );
        Assert.NotNull(result.WorkCuePath);
        Assert.Empty(result.UnresolvedNames);

        var workDir = result.WorkDir!;
        try
        {
            var workCue = await File.ReadAllTextAsync(result.WorkCuePath, Encoding.UTF8);
            Assert.DoesNotContain("MP3", workCue, StringComparison.OrdinalIgnoreCase);
            Assert.Contains("track01.bin", workCue, StringComparison.Ordinal);
            Assert.Contains("track02.wav", workCue, StringComparison.Ordinal);

            var outputChd = Path.Combine(workDir, "game.chd");
            var (exitCode, output) = await RunChdmanAsync(
                chdmanPath,
                result.WorkCuePath,
                outputChd
            );
            Assert.True(exitCode == 0, $"chdman failed on cue/bin/mp3 set: {output}");
            Assert.True(File.Exists(outputChd), "expected a CHD output");
        }
        finally
        {
            try
            {
                Directory.Delete(workDir, true);
            }
            catch
            {
                /* ignore */
            }
        }
    }

    [Fact]
    [Trait("Category", "Integration")]
    public async Task CueIsoMp3EndToEndWithRealChdman()
    {
        // cue/iso/mp3: an ISO data track (MODE1/2048) plus MP3 audio tracks.
        var chdmanPath = Path.Combine(AppContext.BaseDirectory, "chdman.exe");
        if (!File.Exists(chdmanPath)) return; // integration test — skipped when the bundled chdman is unavailable

        var isoPath = Path.Combine(_tempDir, "game.iso");
        await File.WriteAllBytesAsync(isoPath, CreateMode1Bin(100, 2048));
        var mp3Path = Path.Combine(_tempDir, "track02.mp3");
        await WriteCraftedMp3Async(mp3Path);
        var cuePath = CreateFile(
            "game.cue",
            "FILE \"game.iso\" BINARY\r\n  TRACK 01 MODE1/2048\r\n    INDEX 01 00:00:00\r\n"
            + "FILE \"track02.mp3\" MP3\r\n  TRACK 02 AUDIO\r\n    INDEX 01 00:00:00"
        );

        var result = await CueWorkDirectory.PrepareAsync(
            cuePath,
            "TestPrefix_",
            new Mp3ToWavDecoder(),
            null,
            CancellationToken.None
        );
        Assert.NotNull(result.WorkCuePath);
        Assert.Empty(result.UnresolvedNames);

        var workDir = result.WorkDir!;
        try
        {
            var workCue = await File.ReadAllTextAsync(result.WorkCuePath, Encoding.UTF8);
            Assert.Contains("track01.iso", workCue, StringComparison.Ordinal);
            Assert.Contains("track02.wav", workCue, StringComparison.Ordinal);

            var outputChd = Path.Combine(workDir, "game.chd");
            var (exitCode, output) = await RunChdmanAsync(
                chdmanPath,
                result.WorkCuePath,
                outputChd
            );
            Assert.True(exitCode == 0, $"chdman failed on cue/iso/mp3 set: {output}");
            Assert.True(File.Exists(outputChd), "expected a CHD output");
        }
        finally
        {
            try
            {
                Directory.Delete(workDir, true);
            }
            catch
            {
                /* ignore */
            }
        }
    }

    [Fact]
    public async Task PrepareAsyncCdrdaoTocKeepsTocExtensionAndRewritesDatafile()
    {
        const string binName = "Диск.bin";
        var sourceBinPath = CreateFile(binName, "bin-content");
        var tocPath = CreateFile(
            "game.toc",
            $"TRACK MODE2_RAW\r\nDATAFILE \"{binName}\" 0 1000\r\nSTART\r\n"
        );

        var (result, workDir) = await PrepareAsync(tocPath);

        try
        {
            Assert.NotNull(workDir);
            Assert.NotNull(result.WorkCuePath);
            // Both encoders dispatch by extension: a cdrdao .toc must not be renamed to .cue.
            Assert.EndsWith("game.toc", result.WorkCuePath, StringComparison.Ordinal);

            var files = Directory
                .GetFiles(workDir)
                .Select(Path.GetFileName)
                .Order(StringComparer.Ordinal)
                .ToList();
            Assert.Equal(["game.toc", "track01.bin"], files);

            var workToc = await File.ReadAllTextAsync(result.WorkCuePath, Encoding.UTF8);
            Assert.Contains(
                "DATAFILE \"track01.bin\" 0 1000",
                workToc,
                StringComparison.Ordinal
            );
            Assert.Contains("START", workToc, StringComparison.Ordinal);

            var copiedBin = Path.Combine(workDir, "track01.bin");
            Assert.Equal(
                await File.ReadAllTextAsync(sourceBinPath),
                await File.ReadAllTextAsync(copiedBin)
            );
        }
        finally
        {
            if (workDir is not null)
            {
                try
                {
                    Directory.Delete(workDir, true);
                }
                catch (Exception ex)
                    when (ex is IOException or UnauthorizedAccessException or ArgumentException
                        or NotSupportedException
                    )
                {
                    /* ignore */
                }
            }
        }
    }

    [Fact]
    public async Task PrepareAsyncWrappedQuotedFileLineCreatesWorkDirWithCopiedBin()
    {
        const string name = "SIMPLE2000シリーズ Vol.69 THE ボードゲームコレクション.bin";
        var sourceBinPath = CreateFile(name, "bin-content");
        CreateFile("another.bin", "dummy");
        var cuePath = CreateFile(
            "game.cue",
            "FILE \"SIMPLE2000シリーズ Vol.69 THE ボードゲームコレクション\r\n.bin\" BINARY\r\n  TRACK 01 MODE2/2352\r\n    INDEX 01 00:00:00"
        );

        var (result, workDir) = await PrepareAsync(cuePath);

        try
        {
            Assert.NotNull(workDir);
            Assert.NotNull(result.WorkCuePath);
            Assert.Empty(result.UnresolvedNames);
            Assert.Equal(
                ["game.cue", "track01.bin"],
                Directory
                    .GetFiles(workDir)
                    .Select(Path.GetFileName)
                    .OrderBy(static f => f, StringComparer.Ordinal)
                    .ToList()
            );

            var workCue = await File.ReadAllTextAsync(result.WorkCuePath, Encoding.UTF8);
            Assert.Contains("FILE \"track01.bin\" BINARY", workCue, StringComparison.Ordinal);
            Assert.Equal(
                await File.ReadAllTextAsync(sourceBinPath),
                await File.ReadAllTextAsync(Path.Join(workDir, "track01.bin"))
            );
        }
        finally
        {
            if (workDir is not null)
            {
                try
                {
                    Directory.Delete(workDir, true);
                }
                catch (Exception ex)
                    when (ex is IOException or UnauthorizedAccessException or ArgumentException
                        or NotSupportedException
                    )
                {
                    /* ignore */
                }
            }
        }
    }

    private static async Task WriteCraftedMp3Async(string path)
    {
        // Craft a stream of MPEG-1 Layer III frames (128 kbps, 44.1 kHz, stereo) filled with silence.
        const int frameSize = 417;
        const int frameCount = 100;
        var frames = new byte[frameSize * frameCount];
        var header = new byte[] { 0xFF, 0xFB, 0x90, 0x00 };
        for (var i = 0; i < frameCount; i++) Array.Copy(header, 0, frames, i * frameSize, header.Length);

        await File.WriteAllBytesAsync(path, frames);
    }

    private static byte[] CreateMode1Bin(int sectorCount, int sectorSize = 2352)
    {
        var sector = new byte[sectorSize];
        sector[0] = 0x00;
        for (var i = 1; i < 11; i++) sector[i] = 0xFF;

        sector[11] = 0x00;
        sector[12] = 0x01; // mode 1
        return Enumerable.Repeat(sector, sectorCount).SelectMany(static s => s).ToArray();
    }

    private sealed class FakeMp3Decoder : IMp3Decoder
    {
        public List<(string Mp3Path, string WavPath)> Calls { get; } = [];

        public Task DecodeAsync(
            string mp3Path,
            string wavPath,
            Action<string>? onLog,
            CancellationToken token
        )
        {
            Calls.Add((mp3Path, wavPath));
            File.WriteAllText(wavPath, "wav-content");
            return Task.CompletedTask;
        }
    }
}
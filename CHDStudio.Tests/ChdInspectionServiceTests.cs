using CHDStudio.Models;
using CHDStudio.Services;
using CHDStudio.Utilities;

namespace CHDStudio.Tests;

/// <summary>
///     Tests for the Explorer inspection session: sector/frame reads, track-addressed validation,
///     TOC export, hunk details, and cache/preload options.
/// </summary>
public class ChdInspectionServiceTests : IDisposable
{
    private readonly string _tempDir;

    public ChdInspectionServiceTests()
    {
        _tempDir = Path.Join(Path.GetTempPath(), $"ChdInspectionServiceTests_{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempDir);
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_tempDir))
                Directory.Delete(_tempDir, true);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            /* ignore */
        }

        GC.SuppressFinalize(this);
    }

    private string PathFor(string name)
    {
        return Path.Join(_tempDir, name);
    }

    private static byte[] PatternedBytes(int length)
    {
        var data = new byte[length];
        for (var i = 0; i < data.Length; i++)
            data[i] = (byte)((i * 7) % 251);
        return data;
    }

    private string CreateCdChd()
    {
        File.WriteAllBytes(PathFor("data.bin"), PatternedBytes(2352 * 8));
        File.WriteAllBytes(PathFor("audio.bin"), PatternedBytes(2352 * 12));
        var cuePath = PathFor("game.cue");
        File.WriteAllText(
            cuePath,
            "FILE \"data.bin\" BINARY\n"
                + "  TRACK 01 MODE1/2352\n"
                + "    INDEX 01 00:00:00\n"
                + "FILE \"audio.bin\" BINARY\n"
                + "  TRACK 02 AUDIO\n"
                + "    INDEX 00 00:00:00\n"
                + "    INDEX 01 00:00:02\n"
        );
        var chdPath = PathFor("game.chd");
        ChdSharpEncoderService.Encode(
            "createcd",
            cuePath,
            chdPath,
            false,
            2,
            CancellationToken.None
        );
        return chdPath;
    }

    private string CreateGdRomChd()
    {
        File.WriteAllBytes(PathFor("track01.bin"), new byte[2352 * 450]);
        File.WriteAllBytes(PathFor("track02.bin"), new byte[2352 * 676]);
        File.WriteAllBytes(PathFor("track03.bin"), PatternedBytes(2352 * 100));
        var cuePath = PathFor("dreamcast.cue");
        File.WriteAllText(
            cuePath,
            "REM SINGLE-DENSITY AREA\n"
                + "FILE \"track01.bin\" BINARY\n"
                + "  TRACK 01 MODE1/2352\n"
                + "    INDEX 01 00:00:00\n"
                + "FILE \"track02.bin\" BINARY\n"
                + "  TRACK 02 AUDIO\n"
                + "    INDEX 00 00:00:00\n"
                + "    INDEX 01 00:02:00\n"
                + "REM HIGH-DENSITY AREA\n"
                + "FILE \"track03.bin\" BINARY\n"
                + "  TRACK 04 MODE1/2352\n"
                + "    INDEX 01 00:00:00\n"
        );
        var chdPath = PathFor("dreamcast.chd");
        ChdSharpEncoderService.Encode(
            "createcd",
            cuePath,
            chdPath,
            false,
            2,
            CancellationToken.None
        );
        return chdPath;
    }

    private string CreateRawChd(int length = 4096 * 16)
    {
        var inputPath = PathFor("raw.bin");
        File.WriteAllBytes(inputPath, PatternedBytes(length));
        var chdPath = PathFor("raw.chd");
        ChdSharpEncoderService.Encode(
            "createraw",
            inputPath,
            chdPath,
            false,
            2,
            CancellationToken.None
        );
        return chdPath;
    }

    private static ChdInspectionService Open(string chdPath, ChdInspectionOptions? options = null)
    {
        var service = ChdInspectionService.TryOpen(chdPath, null, options, out var error);
        Assert.NotNull(service);
        Assert.Null(error);
        return service;
    }

    [Fact]
    public void ReadsSectorMsfAndRawFrameFromCdImage()
    {
        var chdPath = CreateCdChd();
        var source = File.ReadAllBytes(PathFor("data.bin"));
        using var service = Open(chdPath);

        Assert.True(service.TryReadSector(0, out var sector, out var error), error);
        Assert.Equal(2352, sector.Length);
        Assert.Equal(source.AsSpan(0, 2352).ToArray(), sector);

        Assert.True(
            service.TryReadSectorMsf(0x00, 0x02, 0x00, out var msfSector, out error),
            error
        );
        Assert.Equal(sector, msfSector);

        Assert.True(service.TryReadFrame(0, out var frame, out error), error);
        Assert.Equal(2448, frame.Length);
        Assert.Equal(sector, frame.AsSpan(0, 2352).ToArray());
    }

    [Fact]
    public void ValidatesLbaAgainstTrackTableAndImageBounds()
    {
        var chdPath = CreateCdChd();
        using var service = Open(chdPath);

        Assert.True(service.IsCd);
        Assert.NotNull(service.Tracks);
        Assert.Equal(2, service.Tracks!.Count);
        Assert.Equal(19, service.MaxLba);

        var first = service.Tracks[0];
        var second = service.Tracks[1];
        Assert.Equal(0, ChdTrackAddressing.GetTrackStartLba(first, first));
        Assert.Equal(10, ChdTrackAddressing.GetTrackStartLba(second, first));
        Assert.Equal("00:02:00", ChdTrackAddressing.FormatMsf(0));
        Assert.Equal("00:02:10", ChdTrackAddressing.FormatMsf(10));

        Assert.True(service.TryValidateLba(0, out var track0, out var error), error);
        Assert.Same(first, track0);
        Assert.True(service.TryValidateLba(10, out var track10, out error), error);
        Assert.Same(second, track10);
        Assert.True(service.TryValidateLba(19, out _, out error), error);

        Assert.False(service.TryValidateLba(20, out _, out error));
        Assert.Contains("outside the image", error, StringComparison.Ordinal);
        Assert.False(service.TryReadSector(20, out _, out error));
        Assert.Contains("outside the image", error, StringComparison.Ordinal);
        Assert.False(service.TryValidateLba(-1, out _, out error));

        Assert.True(ChdTrackAddressing.TryParseMsf("00:02:10", out var parsed, out error), error);
        Assert.Equal(10, parsed);
        Assert.False(ChdTrackAddressing.TryParseMsf("00:00:00", out _, out error));
        Assert.Contains("precedes", error, StringComparison.Ordinal);
        Assert.False(ChdTrackAddressing.TryParseMsf("bad", out _, out error));
    }

    [Fact]
    public void NonCdImageRejectsSectorReadsAndReportsNoToc()
    {
        var inputPath = PathFor("disc.iso");
        File.WriteAllBytes(inputPath, new byte[2048 * 20]);
        var chdPath = PathFor("disc.chd");
        ChdSharpEncoderService.Encode(
            "createdvd",
            inputPath,
            chdPath,
            false,
            2,
            CancellationToken.None
        );

        using var service = Open(chdPath);
        Assert.False(service.IsCd);
        Assert.False(service.TryReadSector(0, out _, out var error));
        Assert.Contains("not a CD or GD-ROM", error, StringComparison.Ordinal);
        Assert.Equal("No CD/GD-ROM track metadata found.", service.ExportToc());
    }

    [Fact]
    public void ExportsTocSummaryAndDescriptor()
    {
        var chdPath = CreateCdChd();
        using var service = Open(chdPath);

        var summary = service.ExportToc();
        Assert.Contains("CD-ROM", summary, StringComparison.Ordinal);
        Assert.Contains("Track", summary, StringComparison.Ordinal);

        var toc = service.GenerateTocFileContents("disc.bin");
        Assert.Contains("DATAFILE \"disc.bin\"", toc, StringComparison.Ordinal);
        Assert.Contains("TRACK MODE1_RAW", toc, StringComparison.Ordinal);
    }

    [Fact]
    public void GdRomTrackLayoutIsAddressableAndReported()
    {
        var chdPath = CreateGdRomChd();
        using var service = Open(chdPath);

        Assert.True(service.IsGdRom);
        Assert.NotNull(service.Tracks);
        Assert.Equal(3, service.Tracks!.Count);
        var first = service.Tracks[0];
        var starts = service
            .Tracks.Select(track => ChdTrackAddressing.GetTrackStartLba(track, first))
            .ToList();
        Assert.Equal(0, starts[0]);
        Assert.True(starts[1] > starts[0]);
        Assert.True(starts[2] > starts[1]);
        Assert.True(service.MaxLba >= starts[2]);

        var report = ChdInfoReport.Build(chdPath);
        Assert.Contains("Type:        GD-ROM", report, StringComparison.Ordinal);
        Assert.Contains("LBA 0 (00:02:00)", report, StringComparison.Ordinal);
        Assert.Contains(
            $"LBA {starts[2]} ({ChdTrackAddressing.FormatMsf(starts[2])})",
            report,
            StringComparison.Ordinal
        );
    }

    [Fact]
    public void CacheAndPreloadOptionsApplyWithLimitFallback()
    {
        var chdPath = CreateRawChd();
        using var precached = Open(
            chdPath,
            new ChdInspectionOptions
            {
                CacheHunks = 8,
                PreloadInMemory = true,
                MaxPreloadBytes = 1024 * 1024,
            }
        );
        Assert.Equal(8, precached.CacheHunks);
        Assert.Equal(8, precached.Options.CacheHunks);
        Assert.True(precached.IsPrecached);
        Assert.Contains("precached", precached.CacheStatus, StringComparison.Ordinal);
        Assert.Contains("cache 8 hunk(s)", precached.CacheStatus, StringComparison.Ordinal);

        using var fallback = Open(
            chdPath,
            new ChdInspectionOptions
            {
                CacheHunks = 2,
                PreloadInMemory = true,
                MaxPreloadBytes = 1,
            }
        );
        Assert.Equal(2, fallback.CacheHunks);
        Assert.False(fallback.IsPrecached);
        Assert.Contains("preload skipped", fallback.PreloadStatus, StringComparison.Ordinal);
        Assert.Contains("using normal reads", fallback.PreloadStatus, StringComparison.Ordinal);

        var status = fallback.ApplyOptions(
            new ChdInspectionOptions
            {
                CacheHunks = 4,
                PreloadInMemory = true,
                MaxPreloadBytes = 1024 * 1024,
            }
        );
        Assert.Equal(4, fallback.CacheHunks);
        Assert.True(fallback.IsPrecached);
        Assert.Contains("precached", status, StringComparison.Ordinal);

        status = fallback.ApplyOptions(
            new ChdInspectionOptions { CacheHunks = 1, PreloadInMemory = false }
        );
        Assert.Equal(1, fallback.CacheHunks);
        Assert.Contains("already loaded", status, StringComparison.Ordinal);
    }

    [Fact]
    public void ParsesInspectionOptionsWithValidation()
    {
        Assert.True(
            ChdInspectionOptions.TryParse("32", true, "128", out var options, out var error),
            error
        );
        Assert.Equal(32, options.CacheHunks);
        Assert.True(options.PreloadInMemory);
        Assert.Equal(128L * 1024 * 1024, options.MaxPreloadBytes);

        Assert.False(ChdInspectionOptions.TryParse("0", false, "256", out _, out error));
        Assert.Contains("Cache size", error, StringComparison.Ordinal);
        Assert.False(ChdInspectionOptions.TryParse("16", false, "0", out _, out error));
        Assert.Contains("Preload limit", error, StringComparison.Ordinal);
        Assert.False(ChdInspectionOptions.TryParse("abc", false, "256", out _, out error));
    }

    [Fact]
    public void ReportsHunkDetailsAndReadsRawHunkBytes()
    {
        var chdPath = CreateRawChd();
        using var service = Open(chdPath);

        Assert.True(service.HunkCount >= 16);
        var details = service.GetHunkDetails(0);
        Assert.Equal(0u, details.Index);
        Assert.Equal(4096u, details.RawLength);
        Assert.True(details.CompressedLength > 0);
        Assert.False(string.IsNullOrWhiteSpace(details.CodecName));
        Assert.Contains(details.MapType.ToString(), details.MapTypeName, StringComparison.Ordinal);

        var raw = service.ReadRawHunk(0);
        Assert.NotNull(raw);
        Assert.Equal(details.CompressedLength, (uint)raw.Length);

        Assert.Throws<ArgumentOutOfRangeException>(() => service.GetHunkDetails(service.HunkCount));
        Assert.Throws<ArgumentOutOfRangeException>(() => service.ReadRawHunk(service.HunkCount));
    }

    [Fact]
    public void MissingFileReturnsOpenError()
    {
        var service = ChdInspectionService.TryOpen(
            PathFor("missing.chd"),
            null,
            null,
            out var error
        );

        Assert.Null(service);
        Assert.Contains("does not exist", error, StringComparison.Ordinal);
    }
}

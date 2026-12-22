using CHDSharp;
using CHDSharp.Encoder;
using CHDSharp.Encoder.Models;
using CHDSharp.Models;
using CHDStudio.Models;
using CHDStudio.Services;

namespace CHDStudio.Tests;

/// <summary>Tests for CHD recompression, codec selection and child consolidation.</summary>
public class ChdRecompressServiceTests : IDisposable
{
    private readonly string _tempDir;

    public ChdRecompressServiceTests()
    {
        _tempDir = Path.Combine(
            Path.GetTempPath(),
            $"ChdRecompressServiceTests_{Guid.NewGuid():N}"
        );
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

    private string PathFor(string name)
    {
        return Path.Combine(_tempDir, name);
    }

    private static void AssertVerifies(string chdPath)
    {
        using var stream = File.OpenRead(chdPath);
        var result = Chd.CheckFile(stream, Path.GetFileName(chdPath), true);
        Assert.True(result.IsSuccess, $"CHD verification failed: {result.Error.GetMessage()}");
    }

    [Fact]
    public void IsSourceReadFailure_RecognizesHunkReadFailures()
    {
        var failure = new InvalidDataException(
            "Failed to read hunk 16105 from source CHD: Decompression failed (Chderrdecompressionerror)"
        );

        Assert.True(ChdRecompressService.IsSourceReadFailure(failure));
        Assert.True(
            ChdRecompressService.IsSourceReadFailure(
                new InvalidOperationException("outer", failure)
            )
        );
        Assert.False(
            ChdRecompressService.IsSourceReadFailure(
                new InvalidDataException("Failed to read hunk 7 from source CHD: invalid parameter")
            )
        );
        Assert.False(ChdRecompressService.IsSourceReadFailure(new IOException("disk full")));
        Assert.True(
            ChdRecompressService.IsSourceReadFailure(
                new InvalidDataException(
                    "Failed to read hunk 7 from source CHD (zlib): Read failed (Chderrreaderror) - I/O error reading compressed hunk data at offset 0x1F4"
                )
            )
        );
    }

    [Fact]
    public void DescribeSourceReadFailure_ExplainsStorageReadError()
    {
        var failure = new InvalidDataException(
            "Failed to read hunk 7 from source CHD (zlib): Read failed (Chderrreaderror) - I/O error reading compressed hunk data at offset 0x1F4"
        );

        var message = ChdRecompressService.DescribeSourceReadFailure(
            PathFor("Driv3r (USA).chd"),
            null,
            failure
        );

        Assert.Contains("could not be read from storage", message, StringComparison.Ordinal);
        Assert.Contains("disconnected drive", message, StringComparison.Ordinal);
        Assert.Contains("Verify tab", message, StringComparison.Ordinal);
    }

    [Fact]
    public void GetChdmanCodecArgument_DvdCompatiblePreset_ReturnsZlib()
    {
        File.WriteAllBytes(PathFor("codec.iso"), new byte[2048 * 32]);
        var sourcePath = PathFor("codec-source.chd");
        ChdSharpEncoderService.Encode(
            "createdvd",
            PathFor("codec.iso"),
            sourcePath,
            false,
            2,
            CancellationToken.None
        );

        Assert.Equal(
            "zlib",
            ChdRecompressService.GetChdmanCodecArgument(
                sourcePath,
                null,
                ChdCompressionPreset.Compatible,
                CancellationToken.None
            )
        );
        Assert.Null(
            ChdRecompressService.GetChdmanCodecArgument(
                sourcePath,
                null,
                ChdCompressionPreset.Default,
                CancellationToken.None
            )
        );
    }

    [Fact]
    public void DescribeSourceReadFailure_ExplainsCorruptSourceAndParent()
    {
        var failure = new InvalidDataException(
            "Failed to read hunk 16105 from source CHD: Decompression failed (Chderrdecompressionerror)"
        );

        var message = ChdRecompressService.DescribeSourceReadFailure(
            PathFor("Driv3r (USA).chd"),
            PathFor("parent.chd"),
            failure
        );

        Assert.Contains("Driv3r (USA).chd", message, StringComparison.Ordinal);
        Assert.Contains("Failed to read hunk 16105", message, StringComparison.Ordinal);
        Assert.Contains("parent.chd", message, StringComparison.Ordinal);
        Assert.Contains("Verify the file", message, StringComparison.Ordinal);
    }

    [Fact]
    public void Recompress_MissingSource_ReportsAStaleListEntry()
    {
        // The source was deleted or moved after the Recompress folder was scanned. The message has
        // to name the rescan remedy so the condition is not filed as an encoder bug report.
        var sourcePath = PathFor("Gone (Track 02).chd");

        var exception = Assert.Throws<InvalidDataException>(() =>
            ChdRecompressService.Recompress(
                sourcePath,
                PathFor("Gone-out.chd"),
                ChdCompressionPreset.Default,
                null,
                true,
                2,
                CancellationToken.None
            )
        );

        Assert.Contains("no longer exists", exception.Message, StringComparison.Ordinal);
        Assert.Contains("rescan the folder", exception.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("Gone (Track 02).chd", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Recompress_DvdWithCompatiblePreset_UsesZlibAndVerifies()
    {
        var isoPath = PathFor("disc.iso");
        File.WriteAllBytes(isoPath, new byte[2048 * 64]);
        var sourcePath = PathFor("source.chd");
        ChdSharpEncoderService.Encode(
            "createdvd",
            isoPath,
            sourcePath,
            false,
            2,
            CancellationToken.None
        );

        var outputPath = PathFor("output.chd");
        ChdRecompressService.Recompress(
            sourcePath,
            outputPath,
            ChdCompressionPreset.Compatible,
            null,
            true,
            2,
            CancellationToken.None
        );

        AssertVerifies(outputPath);
        Assert.Equal(
            ChdError.Chderrnone,
            Chd.ReadHeader(outputPath, out var header)
        );
        Assert.Contains(ChdCodec.Zlib, header!.Compression);
    }

    [Fact]
    public void Recompress_CdWithUncompressedPreset_WritesUncompressedChdAndVerifies()
    {
        File.WriteAllBytes(PathFor("cd.bin"), new byte[2352 * 5]);
        var cuePath = PathFor("cd.cue");
        File.WriteAllText(
            cuePath,
            "FILE \"cd.bin\" BINARY\n  TRACK 01 MODE1/2352\n    INDEX 01 00:00:00\n"
        );
        var sourcePath = PathFor("cd-source.chd");
        ChdSharpEncoderService.Encode(
            "createcd",
            cuePath,
            sourcePath,
            false,
            2,
            CancellationToken.None
        );

        var outputPath = PathFor("cd-uncompressed.chd");
        ChdRecompressService.Recompress(
            sourcePath,
            outputPath,
            ChdCompressionPreset.Uncompressed,
            null,
            true,
            2,
            CancellationToken.None
        );

        AssertVerifies(outputPath);
        Assert.Equal(ChdError.Chderrnone, Chd.ReadHeader(outputPath, out var header));
        Assert.Contains(ChdCodec.None, header!.Compression);
    }

    [Fact]
    public void Recompress_ChildSource_ProducesStandaloneChd()
    {
        var parentSource = PathFor("parent.bin");
        var parentBytes = new byte[4096 * 512];
        for (var i = 0; i < parentBytes.Length; i++)
            parentBytes[i] = (byte)(i * 31);

        File.WriteAllBytes(parentSource, parentBytes);
        var parentChd = PathFor("parent.chd");
        ChdEncoder.EncodeRaw(parentSource, parentChd);

        var childBytes = (byte[])parentBytes.Clone();
        for (var i = 0; i < 4096; i++)
            childBytes[i] = (byte)(255 - childBytes[i]);

        var childSource = PathFor("child.bin");
        File.WriteAllBytes(childSource, childBytes);
        var childChd = PathFor("child.chd");
        ChdEncoder.EncodeRaw(
            childSource,
            childChd,
            options: new ChdEncodeOptions { ParentPath = parentChd }
        );

        Assert.Equal(ChdError.Chderrnone, Chd.ReadHeader(childChd, out var childHeader));
        Assert.True(childHeader!.HasParent);

        var outputPath = PathFor("standalone.chd");
        ChdRecompressService.Recompress(
            childChd,
            outputPath,
            ChdCompressionPreset.Default,
            parentChd,
            true,
            2,
            CancellationToken.None
        );

        AssertVerifies(outputPath);
        Assert.Equal(ChdError.Chderrnone, ChdFile.Open(outputPath, out var standalone));
        using (standalone)
        {
            Assert.False(standalone!.RequiresParent);
        }
    }

    [Fact]
    public void Recompress_WithHunkOverride_WritesRequestedHunkSize()
    {
        var sourceInput = PathFor("hunk-source.bin");
        File.WriteAllBytes(sourceInput, new byte[4096 * 32]);
        var sourcePath = PathFor("hunk-source.chd");
        ChdEncoder.EncodeRaw(sourceInput, sourcePath);

        var outputPath = PathFor("hunk-8192.chd");
        ChdRecompressService.Recompress(
            sourcePath,
            outputPath,
            ChdCompressionPreset.Default,
            null,
            true,
            2,
            CancellationToken.None,
            hunkBytes: 8192
        );

        AssertVerifies(outputPath);
        Assert.Equal(ChdError.Chderrnone, Chd.ReadHeader(outputPath, out var header));
        Assert.Equal(8192u, header!.HunkBytes);
    }

    [Fact]
    public void Recompress_WithByteSlice_WritesSlicedImageAndVerifies()
    {
        var source = new byte[4096 * 16];
        for (var i = 0; i < source.Length; i++)
            source[i] = (byte)((i * 19) % 251);
        var sourceInput = PathFor("slice-source.bin");
        File.WriteAllBytes(sourceInput, source);
        var sourcePath = PathFor("slice-source.chd");
        ChdEncoder.EncodeRaw(sourceInput, sourcePath);

        var outputPath = PathFor("slice-output.chd");
        ChdRecompressService.Recompress(
            sourcePath,
            outputPath,
            ChdCompressionPreset.Default,
            null,
            true,
            2,
            CancellationToken.None,
            inputStartBytes: 4096,
            inputLengthBytes: 8192
        );

        AssertVerifies(outputPath);
        Assert.Equal(ChdError.Chderrnone, Chd.ReadHeader(outputPath, out var header));
        Assert.Equal(8192UL, header!.TotalBytes);
        Assert.Equal(ChdError.Chderrnone, ChdFile.Open(outputPath, out var sliced));
        Assert.NotNull(sliced);
        using (sliced)
        {
            var extracted = new byte[8192];
            Assert.Equal(
                ChdError.Chderrnone,
                sliced.Read(0, extracted, 0, extracted.Length, CancellationToken.None)
            );
            Assert.Equal(source.AsSpan(4096, 8192).ToArray(), extracted);
        }
    }

    [Fact]
    public void Recompress_WithOutputParent_CreatesDeltaChild()
    {
        var parentInput = PathFor("delta-parent.bin");
        var parentBytes = new byte[4096 * 16];
        for (var i = 0; i < parentBytes.Length; i++)
            parentBytes[i] = (byte)(i * 17);
        File.WriteAllBytes(parentInput, parentBytes);
        var parentPath = PathFor("delta-parent.chd");
        ChdEncoder.EncodeRaw(parentInput, parentPath);

        var sourceBytes = (byte[])parentBytes.Clone();
        for (var i = 0; i < 4096; i++)
            sourceBytes[i] = (byte)(255 - sourceBytes[i]);
        var sourceInput = PathFor("delta-source.bin");
        File.WriteAllBytes(sourceInput, sourceBytes);
        var sourcePath = PathFor("delta-source.chd");
        ChdEncoder.EncodeRaw(sourceInput, sourcePath);

        var outputPath = PathFor("delta-output.chd");
        ChdRecompressService.Recompress(
            sourcePath,
            outputPath,
            ChdCompressionPreset.Default,
            null,
            true,
            2,
            CancellationToken.None,
            outputParentPath: parentPath
        );

        Assert.Equal(ChdError.Chderrnone, Chd.ReadHeader(outputPath, out var header));
        Assert.True(header!.HasParent);
        Assert.Equal(
            ChdError.Chderrnone,
            Chd.ReadHeader(parentPath, out var parentHeader)
        );
        Assert.Equal(parentHeader!.Sha1, header.ParentSha1);
        var check = Chd.CheckFileWithParent(outputPath, parentPath);
        Assert.True(check.IsSuccess, $"Delta CHD verification failed: {check.Error.GetMessage()}");
    }
}

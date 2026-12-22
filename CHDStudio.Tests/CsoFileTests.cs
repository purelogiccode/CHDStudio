using CSOSharp;
using CSOSharp.Models;
using ICSharpCode.SharpZipLib.Zip.Compression;

namespace CHDStudio.Tests;

public class CsoFileTests : IDisposable
{
    private readonly string _tempDir;

    public CsoFileTests()
    {
        _tempDir = Path.Join(Path.GetTempPath(), $"CsoFileTests_{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempDir);
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_tempDir))
                Directory.Delete(_tempDir, true);
        }
        catch
        {
            /* ignore */
        }

        GC.SuppressFinalize(this);
    }

    [Fact]
    public void OpenNonExistentFileReturnsFileNotFound()
    {
        var path = Path.Join(_tempDir, "nonexistent.cso");
        var error = CsoFile.Open(path, out var cso);
        Assert.Equal(CsoError.FileNotFound, error);
        Assert.Null(cso);
    }

    [Fact]
    public void OpenEmptyFileReturnsInvalidHeader()
    {
        var path = Path.Join(_tempDir, "empty.cso");
        File.WriteAllBytes(path, []);
        var error = CsoFile.Open(path, out var cso);
        Assert.Equal(CsoError.InvalidHeader, error);
        Assert.Null(cso);
    }

    [Fact]
    public void OpenFileWithWrongMagicReturnsInvalidHeader()
    {
        var path = Path.Join(_tempDir, "wrongmagic.cso");
        var data = new byte[24 + 4]; // header + 1 index entry
        // Write wrong magic
        BitConverter.GetBytes(0x12345678u).CopyTo(data, 0);
        BitConverter.GetBytes(24u).CopyTo(data, 4); // header size
        BitConverter.GetBytes(2048UL).CopyTo(data, 8); // uncompressed size
        BitConverter.GetBytes(2048u).CopyTo(data, 16); // block size
        data[20] = 1; // version
        data[21] = 0; // index offset shift
        File.WriteAllBytes(path, data);
        var error = CsoFile.Open(path, out var cso);
        Assert.Equal(CsoError.InvalidHeader, error);
        Assert.Null(cso);
    }

    [Fact]
    public void OpenFileWithZeroBlockSizeReturnsInvalidBlockSize()
    {
        var path = Path.Join(_tempDir, "zeroblock.cso");
        var data = new byte[24 + 4];
        BitConverter.GetBytes(CsoHeader.MagicValue).CopyTo(data, 0);
        BitConverter.GetBytes(24u).CopyTo(data, 4);
        BitConverter.GetBytes(2048UL).CopyTo(data, 8);
        BitConverter.GetBytes(0u).CopyTo(data, 16); // zero block size
        data[20] = 1;
        data[21] = 0;
        File.WriteAllBytes(path, data);
        var error = CsoFile.Open(path, out var cso);
        Assert.Equal(CsoError.InvalidBlockSize, error);
        Assert.Null(cso);
    }

    [Fact]
    public void OpenFileWithUnsupportedVersionReturnsUnsupportedVersion()
    {
        var path = Path.Join(_tempDir, "badversion.cso");
        var data = new byte[24 + 4];
        BitConverter.GetBytes(CsoHeader.MagicValue).CopyTo(data, 0);
        BitConverter.GetBytes(24u).CopyTo(data, 4);
        BitConverter.GetBytes(2048UL).CopyTo(data, 8);
        BitConverter.GetBytes(2048u).CopyTo(data, 16);
        data[20] = 3; // unsupported version
        data[21] = 0;
        File.WriteAllBytes(path, data);
        var error = CsoFile.Open(path, out var cso);
        Assert.Equal(CsoError.UnsupportedVersion, error);
        Assert.Null(cso);
    }

    [Fact]
    public void OpenValidCsoV1HeaderReturnsSuccess()
    {
        var path = CreateMinimalCsoFile(1);
        var error = CsoFile.Open(path, out var cso);
        Assert.Equal(CsoError.None, error);
        Assert.NotNull(cso);
        Assert.True(cso.Header.IsValid);
        Assert.True(cso.IsDeflate);
        Assert.False(cso.IsLz4);
        cso.Dispose();
    }

    [Fact]
    public void OpenCsoVersionZeroIsTreatedAsV1AndDecodes()
    {
        var raw = new byte[2048];
        for (var i = 0; i < raw.Length; i++) raw[i] = (byte)(i % 13);

        var path = CreateSingleBlockCsoFile(0, (ulong)raw.Length, raw, compressed: true, lz4: false);
        Assert.Equal(CsoError.None, CsoFile.Open(path, out var cso));
        Assert.NotNull(cso);
        Assert.True(cso.Header.IsV1);
        Assert.True(cso.IsDeflate);
        Assert.False(cso.IsLz4);

        var buffer = new byte[2048];
        Assert.Equal(CsoError.None, cso.ReadBlock(0, buffer, out var bytesRead));
        Assert.Equal(2048, bytesRead);
        Assert.Equal(raw, buffer);
        cso.Dispose();
    }

    [Fact]
    public void ReadBlockDecodesZlibWrappedDeflateBlock()
    {
        var raw = new byte[2048];
        for (var i = 0; i < raw.Length; i++) raw[i] = (byte)(i % 11);

        byte[] compressed;
        using (var output = new MemoryStream())
        {
            using (
                var zlib = new System.IO.Compression.ZLibStream(
                    output,
                    System.IO.Compression.CompressionMode.Compress,
                    true
                )
            )
            {
                zlib.Write(raw, 0, raw.Length);
            }

            compressed = output.ToArray();
        }

        var path = WriteSingleBlockCso(1, (ulong)raw.Length, compressed, stored: false);
        Assert.Equal(CsoError.None, CsoFile.Open(path, out var cso));
        Assert.NotNull(cso);

        var buffer = new byte[2048];
        Assert.Equal(CsoError.None, cso.ReadBlock(0, buffer, out var bytesRead));
        Assert.Equal(2048, bytesRead);
        Assert.Equal(raw, buffer);
        cso.Dispose();
    }

    [Fact]
    public void ReadBlockAcceptsSyncFlushedFinalBlockWithIndexPadding()
    {
        // A valid writer can flush each block with Z_SYNC_FLUSH (no BFINAL) and pad the final
        // block to the index alignment. The block still contains every declared byte; inflation
        // must stop once the partial final block is complete instead of parsing the padding.
        var raw = new byte[100];
        for (var i = 0; i < raw.Length; i++) raw[i] = (byte)(i + 3);

        var compressed = SyncFlushedDeflate(raw);
        if (compressed.Length % 2 != 0)
            compressed = [.. compressed, 0x5A];

        var path = WriteSingleBlockCso(
            1,
            (ulong)raw.Length,
            compressed,
            stored: false,
            indexOffsetShift: 1
        );
        Assert.Equal(CsoError.None, CsoFile.Open(path, out var cso));
        Assert.NotNull(cso);

        var buffer = new byte[2048];
        Assert.Equal(CsoError.None, cso.ReadBlock(0, buffer, out var bytesRead));
        Assert.Equal(raw.Length, bytesRead);
        Assert.Equal(raw, buffer[..raw.Length]);

        var outputPath = Path.Join(_tempDir, $"sync-final_{Guid.NewGuid():N}.iso");
        Assert.Equal(CsoError.None, cso.ExtractToIso(outputPath));
        Assert.Equal(raw, File.ReadAllBytes(outputPath));
        cso.Dispose();
    }

    [Fact]
    public void OpenValidCsoV2HeaderReturnsSuccess()
    {
        var path = CreateMinimalCsoFile(2);
        var error = CsoFile.Open(path, out var cso);
        Assert.Equal(CsoError.None, error);
        Assert.NotNull(cso);
        Assert.True(cso.Header.IsValid);
        Assert.False(cso.IsDeflate);
        Assert.True(cso.IsLz4);
        cso.Dispose();
    }

    [Fact]
    public void ReadBlockAfterDisposeReturnsIoError()
    {
        var path = CreateMinimalCsoFile(1);
        CsoFile.Open(path, out var cso);
        Assert.NotNull(cso);
        cso.Dispose();

        var buffer = new byte[cso.Header.BlockSize];
        var error = cso.ReadBlock(0, buffer, out var bytesRead);
        Assert.Equal(CsoError.IoError, error);
        Assert.Equal(0, bytesRead);
    }

    [Fact]
    public void ReadBlockOutOfRangeReturnsBlockOutOfRange()
    {
        var path = CreateMinimalCsoFile(1);
        CsoFile.Open(path, out var cso);
        Assert.NotNull(cso);

        var buffer = new byte[cso.Header.BlockSize];
        var error = cso.ReadBlock(999, buffer, out var bytesRead);
        Assert.Equal(CsoError.BlockOutOfRange, error);
        Assert.Equal(0, bytesRead);
        cso.Dispose();
    }

    [Fact]
    public void OpenStreamAfterDisposeThrowsObjectDisposedException()
    {
        var path = CreateMinimalCsoFile(1);
        CsoFile.Open(path, out var cso);
        Assert.NotNull(cso);
        cso.Dispose();

        Assert.Throws<ObjectDisposedException>(() => cso.OpenStream());
    }

    [Fact]
    public void ExtractToIsoAfterDisposeThrowsObjectDisposedException()
    {
        var path = CreateMinimalCsoFile(1);
        CsoFile.Open(path, out var cso);
        Assert.NotNull(cso);
        cso.Dispose();

        var outputPath = Path.Join(_tempDir, "output.iso");
        Assert.Throws<ObjectDisposedException>(() => cso.ExtractToIso(outputPath));
    }

    [Fact]
    public void DisposeMultipleTimesDoesNotThrow()
    {
        var path = CreateMinimalCsoFile(1);
        CsoFile.Open(path, out var cso);
        Assert.NotNull(cso);

        cso.Dispose();
        var exception = Record.Exception(() => cso.Dispose());
        Assert.Null(exception);
    }

    [Fact]
    public void OpenStreamReturnsCsoStream()
    {
        var path = CreateMinimalCsoFile(1);
        CsoFile.Open(path, out var cso);
        Assert.NotNull(cso);

        using var stream = cso.OpenStream();
        Assert.NotNull(stream);
        Assert.True(stream.CanRead);
        Assert.True(stream.CanSeek);
        Assert.False(stream.CanWrite);
        cso.Dispose();
    }

    [Fact]
    public void ReadBlockV2StoredBlockReturnsData()
    {
        var raw = new byte[2048];
        for (var i = 0; i < raw.Length; i++) raw[i] = (byte)(i % 251);

        var path = CreateSingleBlockCsoFile(2, (ulong)raw.Length, raw, compressed: false, lz4: false);
        CsoFile.Open(path, out var cso);
        Assert.NotNull(cso);

        var buffer = new byte[2048];
        var error = cso.ReadBlock(0, buffer, out var bytesRead);

        Assert.Equal(CsoError.None, error);
        Assert.Equal(2048, bytesRead);
        Assert.Equal(raw, buffer);
        cso.Dispose();
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ReadBlockV2CompressedBlockDecodes(bool lz4)
    {
        var raw = new byte[2048];
        for (var i = 0; i < raw.Length; i++) raw[i] = (byte)(i % 7);

        var path = CreateSingleBlockCsoFile(2, (ulong)raw.Length, raw, compressed: true, lz4: lz4);
        CsoFile.Open(path, out var cso);
        Assert.NotNull(cso);

        var buffer = new byte[2048];
        var error = cso.ReadBlock(0, buffer, out var bytesRead);

        Assert.Equal(CsoError.None, error);
        Assert.Equal(2048, bytesRead);
        Assert.Equal(raw, buffer);
        cso.Dispose();
    }

    [Fact]
    public void ReadBlockV1ShortFinalStoredBlockZeroPads()
    {
        var raw = new byte[100];
        for (var i = 0; i < raw.Length; i++) raw[i] = (byte)(i + 1);

        var path = CreateSingleBlockCsoFile(1, (ulong)raw.Length, raw, compressed: false, lz4: false);
        CsoFile.Open(path, out var cso);
        Assert.NotNull(cso);

        var buffer = new byte[2048];
        var error = cso.ReadBlock(0, buffer, out var bytesRead);

        Assert.Equal(CsoError.None, error);
        Assert.Equal(2048, bytesRead);
        Assert.Equal(raw, buffer[..raw.Length]);
        Assert.All(buffer[raw.Length..], static b => Assert.Equal(0, b));

        var outputPath = Path.Join(_tempDir, "short.iso");
        Assert.Equal(CsoError.None, cso.ExtractToIso(outputPath));
        Assert.Equal(raw.Length, new FileInfo(outputPath).Length);
        cso.Dispose();
    }

    [Fact]
    public void ExtractToIsoZeroUncompressedSizeReturnsInvalidHeader()
    {
        // A header declaring no data must not "succeed" by writing an empty ISO.
        var raw = new byte[2048];
        var path = CreateSingleBlockCsoFile(1, 0, raw, compressed: false, lz4: false);
        CsoFile.Open(path, out var cso);
        Assert.NotNull(cso);

        var outputPath = Path.Join(_tempDir, "empty.iso");
        Assert.Equal(CsoError.InvalidHeader, cso.ExtractToIso(outputPath));
        cso.Dispose();
    }

    [Fact]
    public void OpenZsoDecodesCompressedLz4Blocks()
    {
        var raw = new byte[2048];
        for (var i = 0; i < raw.Length; i++) raw[i] = (byte)(i % 7);

        var path = CreateSingleBlockCsoFile(
            1,
            (ulong)raw.Length,
            raw,
            compressed: true,
            lz4: true,
            CsoHeader.ZisoMagicValue
        );
        Assert.Equal(CsoError.None, CsoFile.Open(path, out var cso));
        Assert.NotNull(cso);
        Assert.True(cso.Header.IsValid);
        Assert.True(cso.Header.IsZso);
        Assert.False(cso.Header.IsV1);
        Assert.False(cso.Header.IsV2);
        Assert.True(cso.IsLz4);
        Assert.False(cso.IsDeflate);

        var buffer = new byte[2048];
        Assert.Equal(CsoError.None, cso.ReadBlock(0, buffer, out var bytesRead));
        Assert.Equal(2048, bytesRead);
        Assert.Equal(raw, buffer);

        var outputPath = Path.Join(_tempDir, "zso.iso");
        Assert.Equal(CsoError.None, cso.ExtractToIso(outputPath));
        Assert.Equal(raw, File.ReadAllBytes(outputPath));
        cso.Dispose();
    }

    [Fact]
    public void OpenZsoDecodesStoredBlocks()
    {
        var raw = new byte[2048];
        for (var i = 0; i < raw.Length; i++) raw[i] = (byte)(i % 251);

        var path = CreateSingleBlockCsoFile(
            1,
            (ulong)raw.Length,
            raw,
            compressed: false,
            lz4: false,
            CsoHeader.ZisoMagicValue
        );
        Assert.Equal(CsoError.None, CsoFile.Open(path, out var cso));
        Assert.NotNull(cso);

        var buffer = new byte[2048];
        Assert.Equal(CsoError.None, cso.ReadBlock(0, buffer, out var bytesRead));
        Assert.Equal(2048, bytesRead);
        Assert.Equal(raw, buffer);
        cso.Dispose();
    }

    [Theory]
    [InlineData(1, false)]
    [InlineData(2, true)]
    public void ReadBlockRejectsShortDecompressedBlock(byte version, bool lz4)
    {
        var raw = new byte[100];
        var path = CreateSingleBlockCsoFile(version, 2048, raw, compressed: true, lz4: lz4);
        CsoFile.Open(path, out var cso);
        Assert.NotNull(cso);

        var buffer = new byte[2048];
        var error = cso.ReadBlock(0, buffer, out var bytesRead);

        Assert.Equal(CsoError.DecompressionError, error);
        Assert.Equal(0, bytesRead);

        var outputPath = Path.Join(_tempDir, $"shortblock_{Guid.NewGuid():N}.iso");
        Assert.Equal(CsoError.DecompressionError, cso.ExtractToIso(outputPath));
        Assert.False(File.Exists(outputPath));
        cso.Dispose();
    }

    [Fact]
    public void OpenRejectsUncompressedSizeOverflowingBlockCount()
    {
        var path = WriteHeaderOnlyFile(ulong.MaxValue, 2048, 1, 0);

        var error = CsoFile.Open(path, out var cso);

        Assert.Equal(CsoError.InvalidHeader, error);
        Assert.Null(cso);
    }

    [Fact]
    public void OpenRejectsHugeBlockSize()
    {
        var path = WriteHeaderOnlyFile(2048, 0x80000000u, 1, 0);

        var error = CsoFile.Open(path, out var cso);

        Assert.Equal(CsoError.InvalidBlockSize, error);
        Assert.Null(cso);
    }

    [Fact]
    public void OpenRejectsIndexShiftAbove31()
    {
        var path = WriteHeaderOnlyFile(2048, 2048, 1, 32);

        var error = CsoFile.Open(path, out var cso);

        Assert.Equal(CsoError.InvalidHeader, error);
        Assert.Null(cso);
    }

    [Fact]
    public void ReadBlockRejectsOversizedIndexSpan()
    {
        var path = Path.Join(_tempDir, $"oversized_span_{Guid.NewGuid():N}.cso");
        var data = new byte[24 + 2 * 4];
        BitConverter.GetBytes(CsoHeader.MagicValue).CopyTo(data, 0);
        BitConverter.GetBytes(24u).CopyTo(data, 4);
        BitConverter.GetBytes(2048UL).CopyTo(data, 8);
        BitConverter.GetBytes(2048u).CopyTo(data, 16);
        data[20] = 1;
        BitConverter.GetBytes(32u).CopyTo(data, 24);
        BitConverter.GetBytes(0x7FFFFFFFu).CopyTo(data, 28);
        File.WriteAllBytes(path, data);

        Assert.Equal(CsoError.None, CsoFile.Open(path, out var cso));
        Assert.NotNull(cso);

        var error = cso.ReadBlock(0, new byte[2048], out var bytesRead);

        Assert.Equal(CsoError.CorruptIndex, error);
        Assert.Equal(0, bytesRead);
        cso.Dispose();
    }

    [Fact]
    public void ReadBlockRejectsCompressedSpanPastEndOfStream()
    {
        var path = Path.Join(_tempDir, $"span_eof_{Guid.NewGuid():N}.cso");
        var data = new byte[24 + 2 * 4];
        BitConverter.GetBytes(CsoHeader.MagicValue).CopyTo(data, 0);
        BitConverter.GetBytes(24u).CopyTo(data, 4);
        BitConverter.GetBytes(2048UL).CopyTo(data, 8);
        BitConverter.GetBytes(2048u).CopyTo(data, 16);
        data[20] = 1;
        BitConverter.GetBytes(32u).CopyTo(data, 24);
        BitConverter.GetBytes(40u).CopyTo(data, 28);
        File.WriteAllBytes(path, data);

        Assert.Equal(CsoError.None, CsoFile.Open(path, out var cso));
        Assert.NotNull(cso);

        Assert.Equal(CsoError.CorruptIndex, cso.ReadBlock(0, new byte[2048], out _));
        cso.Dispose();
    }

    private string WriteHeaderOnlyFile(
        ulong uncompressedSize,
        uint blockSize,
        byte version,
        byte indexShift
    )
    {
        var path = Path.Join(_tempDir, $"header_{Guid.NewGuid():N}.cso");
        var data = new byte[24 + 4];
        BitConverter.GetBytes(CsoHeader.MagicValue).CopyTo(data, 0);
        BitConverter.GetBytes(24u).CopyTo(data, 4);
        BitConverter.GetBytes(uncompressedSize).CopyTo(data, 8);
        BitConverter.GetBytes(blockSize).CopyTo(data, 16);
        data[20] = version;
        data[21] = indexShift;
        File.WriteAllBytes(path, data);
        return path;
    }

    /// <summary>
    ///     Builds a one-block CSO. <paramref name="compressed" /> writes the block through LZ4 or
    ///     deflate; otherwise it is stored. v2 marks LZ4 blocks with the high index bit and uses the
    ///     block size to tell stored blocks apart, so the fixture follows that convention.
    /// </summary>
    /// <param name="version">CSO format version.</param>
    /// <param name="uncompressedSize">Declared uncompressed size.</param>
    /// <param name="raw">The block's uncompressed bytes.</param>
    /// <param name="compressed">Whether the block is compressed.</param>
    /// <param name="lz4">Whether a compressed block uses LZ4 (otherwise deflate).</param>
    /// <param name="magic">Container magic (CISO, or ZISO for a ZSO file).</param>
    /// <returns>Path of the written CSO file.</returns>
    private string CreateSingleBlockCsoFile(
        byte version,
        ulong uncompressedSize,
        byte[] raw,
        bool compressed,
        bool lz4,
        uint magic = CsoHeader.MagicValue
    )
    {
        const uint blockSize = 2048u;
        const uint dataOffset = 24 + 2 * 4;

        var data = raw;
        var firstEntry = dataOffset;
        if (compressed)
        {
            data = lz4 ? Lz4Compress(raw) : Deflate(raw);
            if (version == 2 && lz4 && magic != CsoHeader.ZisoMagicValue)
                firstEntry |= 0x80000000u;
        }
        else if (version == 1)
        {
            firstEntry |= 0x80000000u;
        }

        var path = Path.Join(_tempDir, $"single_{Guid.NewGuid():N}.cso");
        using var ms = new MemoryStream();
        ms.Write(BitConverter.GetBytes(magic));
        ms.Write(BitConverter.GetBytes(24u));
        ms.Write(BitConverter.GetBytes(uncompressedSize));
        ms.Write(BitConverter.GetBytes(blockSize));
        ms.WriteByte(version);
        ms.WriteByte(0);
        ms.Write(new byte[2]);
        ms.Write(BitConverter.GetBytes(firstEntry));
        ms.Write(BitConverter.GetBytes(dataOffset + (uint)data.Length));
        ms.Write(data);
        File.WriteAllBytes(path, ms.ToArray());
        return path;
    }

    [Theory]
    [InlineData(0u)]
    [InlineData(25u)]
    [InlineData(uint.MaxValue)]
    public void OpenAcceptsUnreliableV1HeaderSize(uint headerSize)
    {
        // CSO v1 header_size is informational and not always reliable: some real-world
        // writers store 0 or another value instead of 0x18. Reference readers ignore it
        // and use the fixed 24-byte header layout.
        var raw = new byte[2048];
        for (var i = 0; i < raw.Length; i++) raw[i] = (byte)(i % 17);

        var path = WriteSingleBlockCso(1, (ulong)raw.Length, raw, stored: true);
        var data = File.ReadAllBytes(path);
        BitConverter.GetBytes(headerSize).CopyTo(data, 4);
        File.WriteAllBytes(path, data);

        Assert.Equal(CsoError.None, CsoFile.Open(path, out var cso));
        Assert.NotNull(cso);
        Assert.Equal(headerSize, cso.Header.HeaderSize);

        var buffer = new byte[2048];
        Assert.Equal(CsoError.None, cso.ReadBlock(0, buffer, out var bytesRead));
        Assert.Equal(2048, bytesRead);
        Assert.Equal(raw, buffer);
        cso.Dispose();
    }

    [Fact]
    public void ReadBlockRejectsStoredBlockShorterThanDeclared()
    {
        var path = WriteSingleBlockCso(1, 2048, new byte[100], stored: true);
        Assert.Equal(CsoError.None, CsoFile.Open(path, out var cso));
        Assert.NotNull(cso);

        var buffer = new byte[2048];
        Assert.Equal(CsoError.CorruptIndex, cso.ReadBlock(0, buffer, out var bytesRead));
        Assert.Equal(0, bytesRead);
        cso.Dispose();
    }

    [Fact]
    public void ReadBlockAcceptsLz4BlockWithIndexAlignmentPadding()
    {
        var raw = new byte[2048];
        for (var i = 0; i < raw.Length; i++) raw[i] = (byte)(i * 7 + 1);
        var compressed = Lz4Compress(raw);
        if (compressed.Length % 2 != 0)
            compressed = [.. compressed, 0x00];

        const uint blockSize = 2048u;
        const int indexShift = 1;
        const uint dataOffset = 24 + 2 * 4;
        var path = Path.Join(_tempDir, $"lz4padded_{Guid.NewGuid():N}.zso");
        using (var ms = new MemoryStream())
        {
            ms.Write(BitConverter.GetBytes(CsoHeader.ZisoMagicValue));
            ms.Write(BitConverter.GetBytes(24u));
            ms.Write(BitConverter.GetBytes((ulong)raw.Length));
            ms.Write(BitConverter.GetBytes(blockSize));
            ms.WriteByte(1);
            ms.WriteByte(indexShift);
            ms.Write(new byte[2]);
            ms.Write(BitConverter.GetBytes(dataOffset >> indexShift));
            ms.Write(BitConverter.GetBytes((dataOffset + (uint)compressed.Length) >> indexShift));
            ms.Write(compressed);
            File.WriteAllBytes(path, ms.ToArray());
        }

        Assert.Equal(CsoError.None, CsoFile.Open(path, out var cso));
        Assert.NotNull(cso);

        var buffer = new byte[2048];
        Assert.Equal(CsoError.None, cso.ReadBlock(0, buffer, out var bytesRead));
        Assert.Equal(2048, bytesRead);
        Assert.Equal(raw, buffer);
        cso.Dispose();
    }

    [Fact]
    public void ExtractToIsoRejectsSourceAlias()
    {
        var path = CreateMinimalCsoFile(1);
        Assert.Equal(CsoError.None, CsoFile.Open(path, out var cso));
        Assert.NotNull(cso);
        var originalLength = new FileInfo(path).Length;

        var error = cso.ExtractToIso(path);

        Assert.Equal(CsoError.IoError, error);
        Assert.Equal(originalLength, new FileInfo(path).Length);
        cso.Dispose();
    }

    /// <summary>Writes a single-block CSO whose compressed payload has already been produced.</summary>
    /// <param name="version">CSO format version byte.</param>
    /// <param name="uncompressedSize">Declared uncompressed image size.</param>
    /// <param name="payload">The on-disk block payload (compressed or raw).</param>
    /// <param name="stored">Whether the block is flagged stored.</param>
    /// <param name="indexOffsetShift">Index offset alignment shift.</param>
    /// <returns>Path of the written CSO file.</returns>
    private string WriteSingleBlockCso(
        byte version,
        ulong uncompressedSize,
        byte[] payload,
        bool stored,
        byte indexOffsetShift = 0
    )
    {
        const uint blockSize = 2048u;
        const uint dataOffset = 24 + 2 * 4;

        var firstEntry = dataOffset >> indexOffsetShift;
        if (stored && version != 2)
            firstEntry |= 0x80000000u;

        var path = Path.Join(_tempDir, $"custom_{Guid.NewGuid():N}.cso");
        using var ms = new MemoryStream();
        ms.Write(BitConverter.GetBytes(CsoHeader.MagicValue));
        ms.Write(BitConverter.GetBytes(24u));
        ms.Write(BitConverter.GetBytes(uncompressedSize));
        ms.Write(BitConverter.GetBytes(blockSize));
        ms.WriteByte(version);
        ms.WriteByte(indexOffsetShift);
        ms.Write(new byte[2]);
        ms.Write(BitConverter.GetBytes(firstEntry));
        ms.Write(BitConverter.GetBytes((dataOffset + (uint)payload.Length) >> indexOffsetShift));
        ms.Write(payload);
        File.WriteAllBytes(path, ms.ToArray());
        return path;
    }

    /// <summary>Compresses bytes as a raw deflate stream flushed with Z_SYNC_FLUSH (no BFINAL).</summary>
    /// <param name="raw">Bytes to compress.</param>
    /// <returns>The raw deflate bytes.</returns>
    private static byte[] SyncFlushedDeflate(byte[] raw)
    {
        using var output = new MemoryStream();
        var deflater = new Deflater(9, true);
        deflater.SetInput(raw);
        var buffer = new byte[4096];
        while (!deflater.IsNeedingInput)
        {
            var count = deflater.Deflate(buffer);
            if (count == 0) break;
            output.Write(buffer, 0, count);
        }

        deflater.Flush();
        while (true)
        {
            var count = deflater.Deflate(buffer);
            if (count == 0) break;
            output.Write(buffer, 0, count);
        }

        return output.ToArray();
    }

    /// <summary>Compresses <paramref name="raw" /> as an LZ4 block.</summary>
    /// <param name="raw">Bytes to compress.</param>
    /// <returns>The compressed bytes.</returns>
    private static byte[] Lz4Compress(byte[] raw)
    {
        var target = new byte[K4os.Compression.LZ4.LZ4Codec.MaximumOutputSize(raw.Length)];
        var size = K4os.Compression.LZ4.LZ4Codec.Encode(
            raw,
            target.AsSpan()
        );
        return target[..size];
    }

    /// <summary>Compresses <paramref name="raw" /> as a raw deflate stream.</summary>
    /// <param name="raw">Bytes to compress.</param>
    /// <returns>The compressed bytes.</returns>
    private static byte[] Deflate(byte[] raw)
    {
        using var output = new MemoryStream();
        using (var deflate = new System.IO.Compression.DeflateStream(
            output,
            System.IO.Compression.CompressionMode.Compress,
            true
        ))
        {
            deflate.Write(raw, 0, raw.Length);
        }

        return output.ToArray();
    }

    private string CreateMinimalCsoFile(byte version, string extension = ".cso")
    {
        var path = Path.Join(_tempDir, $"test_{Guid.NewGuid():N}{extension}");
        const uint blockSize = 2048u;
        const uint totalBlocks = 1u;
        const ulong uncompressedSize = blockSize * totalBlocks;
        const uint indexEntries = totalBlocks + 1; // need N+1 entries

        using var ms = new MemoryStream();

        // Header (24 bytes)
        ms.Write(BitConverter.GetBytes(CsoHeader.MagicValue));
        ms.Write(BitConverter.GetBytes(24u)); // header size
        ms.Write(BitConverter.GetBytes(uncompressedSize));
        ms.Write(BitConverter.GetBytes(blockSize));
        ms.WriteByte(version);
        ms.WriteByte(0); // index offset shift
        ms.Write(new byte[2]); // padding

        // Index table: all blocks uncompressed, pointing to data right after index
        const uint dataOffset = 24 + indexEntries * 4;
        for (var i = 0; i < indexEntries; i++)
        {
            // v1 marks a stored block with the high bit; v2 stores a block when its size is a full
            // block, so no flag is used there.
            var entry = version == 1 ? dataOffset | 0x80000000u : dataOffset;
            ms.Write(BitConverter.GetBytes(entry));
        }

        // Data: one block of zeros
        ms.Write(new byte[blockSize]);

        File.WriteAllBytes(path, ms.ToArray());
        return path;
    }
}
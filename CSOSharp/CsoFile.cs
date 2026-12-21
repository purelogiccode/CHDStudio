using System.Buffers;
using System.Buffers.Binary;
using System.IO.Compression;
using CSOSharp.Models;
using ICSharpCode.SharpZipLib;
using ICSharpCode.SharpZipLib.Zip.Compression;
using K4os.Compression.LZ4;

namespace CSOSharp;

/// <summary>
///     Provides functionality to open and read CSO/CISO (Compressed ISO) files.
///     Supports CSO v1 (deflate/zlib) and CSO v2/ZSO (LZ4) formats.
/// </summary>
/// <remarks>
///     Missing files are reported through the returned <see cref="CsoError" />
///     (<see cref="CsoError.FileNotFound" />) rather than exceptions, following the same convention
///     as PBPSharp.
/// </remarks>
public sealed class CsoFile : IDisposable
{
    private readonly bool _ownsStream;
    private bool _disposed;
    private uint[] _indexTable;
    private Stream _stream;

    /// <summary>
    ///     Initializes a new instance of the <see cref="CsoFile" /> class from an already-parsed header and index table.
    /// </summary>
    /// <param name="stream">The stream containing the CSO data.</param>
    /// <param name="ownsStream">Whether this instance should dispose the stream when disposed.</param>
    /// <param name="header">The parsed CSO header.</param>
    /// <param name="indexTable">The parsed block index table.</param>
    private CsoFile(Stream stream, bool ownsStream, CsoHeader header, uint[] indexTable)
    {
        _stream = stream;
        _ownsStream = ownsStream;
        Header = header;
        _indexTable = indexTable;
    }

    /// <summary>
    ///     The parsed CSO header containing format metadata.
    /// </summary>
    public CsoHeader Header { get; }

    /// <summary>
    ///     Whether this CSO file uses LZ4 compression (CSO v2/ZSO).
    /// </summary>
    public bool IsLz4 => Header.IsV2 || Header.IsZso;

    /// <summary>
    ///     Whether this CSO file uses deflate/zlib compression (CSO v1).
    /// </summary>
    public bool IsDeflate => Header.IsV1;

    /// <summary>
    ///     Disposes of the CSO file and releases associated resources.
    /// </summary>
    public void Dispose()
    {
        if (_disposed)
            return;

        _disposed = true;

        if (_ownsStream) _stream.Dispose();

        _stream = null!;
        _indexTable = [];
    }

    /// <summary>
    ///     Opens a CSO/CISO file from the specified file path.
    /// </summary>
    /// <param name="path">The full path to the CSO or CISO file.</param>
    /// <param name="cso">
    ///     When this method returns, contains the opened <see cref="CsoFile" /> instance if successful;
    ///     otherwise, null.
    /// </param>
    /// <returns>A <see cref="CsoError" /> indicating the result of the operation.</returns>
    public static CsoError Open(string path, out CsoFile? cso)
    {
        cso = null;

        if (!File.Exists(path))
            return CsoError.FileNotFound;

        FileStream? stream = null;
        try
        {
            stream = File.OpenRead(path);
            var error = Open(stream, true, out cso);
            if (error == CsoError.None) stream = null;

            return error;
        }
        catch (Exception ex)
            when (ex is IOException or UnauthorizedAccessException or ArgumentException
                or NotSupportedException
            )
        {
            return CsoError.IoError;
        }
        finally
        {
            stream?.Dispose();
        }
    }

    /// <summary>
    ///     Opens a CSO/CISO from an existing stream.
    /// </summary>
    /// <param name="stream">The stream containing CSO data. The stream must be seekable and readable.</param>
    /// <param name="ownsStream">Whether this instance should dispose the stream when disposed.</param>
    /// <param name="cso">
    ///     When this method returns, contains the opened <see cref="CsoFile" /> instance if successful;
    ///     otherwise, null.
    /// </param>
    /// <returns>A <see cref="CsoError" /> indicating the result of the operation.</returns>
    public static CsoError Open(Stream stream, bool ownsStream, out CsoFile? cso)
    {
        cso = null;

        if (stream is not { CanRead: true } || !stream.CanSeek)
            return CsoError.IoError;

        try
        {
            stream.Seek(0, SeekOrigin.Begin);

            var headerError = ReadHeader(stream, out var header);
            if (headerError != CsoError.None)
                return headerError;

            var indexError = ReadIndexTable(stream, header, out var indexTable);
            if (indexError != CsoError.None)
                return indexError;

            cso = new CsoFile(stream, ownsStream, header, indexTable);
            return CsoError.None;
        }
        catch (IOException)
        {
            return CsoError.IoError;
        }
    }

    /// <summary>
    ///     Reads and validates the 24-byte CSO header from the stream.
    /// </summary>
    /// <param name="stream">The stream positioned at the start of the CSO data.</param>
    /// <param name="header">When this method returns, contains the parsed header.</param>
    /// <returns>A <see cref="CsoError" /> indicating the result of the operation.</returns>
    private static CsoError ReadHeader(Stream stream, out CsoHeader header)
    {
        header = default;

        Span<byte> headerBytes = stackalloc byte[CsoHeader.ExpectedHeaderSize];
        try
        {
            stream.ReadExactly(headerBytes);
        }
        catch (EndOfStreamException)
        {
            return CsoError.InvalidHeader;
        }

        var magic = BinaryPrimitives.ReadUInt32LittleEndian(headerBytes[..4]);
        if (magic != CsoHeader.MagicValue && magic != CsoHeader.ZisoMagicValue)
            return CsoError.InvalidHeader;

        var headerSize = BinaryPrimitives.ReadUInt32LittleEndian(headerBytes[4..8]);
        if (headerSize != CsoHeader.ExpectedHeaderSize)
            return CsoError.InvalidHeader;

        var uncompressedSize = BinaryPrimitives.ReadUInt64LittleEndian(headerBytes[8..16]);
        var blockSize = BinaryPrimitives.ReadUInt32LittleEndian(headerBytes[16..20]);
        var version = headerBytes[20];
        var indexOffsetShift = headerBytes[21];

        if (blockSize == 0 || blockSize > 0x40000 || blockSize % 16 != 0)
            return CsoError.InvalidBlockSize;

        if (magic == CsoHeader.ZisoMagicValue)
        {
            if (version != 1) return CsoError.UnsupportedVersion;
        }
        else if (version > 2)
        {
            // CSO v1 writers use version 0 or 1; version 2 is the LZ4/deflate variant.
            return CsoError.UnsupportedVersion;
        }

        if (
            uncompressedSize > long.MaxValue
            || indexOffsetShift > 31
            || (
                uncompressedSize > 0
                && uncompressedSize / blockSize + (uncompressedSize % blockSize != 0 ? 1UL : 0UL)
                    > uint.MaxValue
            )
        )
            return CsoError.InvalidHeader;

        header = new CsoHeader(
            magic,
            headerSize,
            uncompressedSize,
            blockSize,
            version,
            indexOffsetShift
        );
        return CsoError.None;
    }

    /// <summary>
    ///     Reads the block index table (<see cref="CsoHeader.TotalBlocks" /> + 1 entries) from the stream.
    /// </summary>
    /// <param name="stream">The stream positioned at the start of the index table.</param>
    /// <param name="header">The parsed CSO header.</param>
    /// <param name="indexTable">When this method returns, contains the parsed index table.</param>
    /// <returns>A <see cref="CsoError" /> indicating the result of the operation.</returns>
    private static CsoError ReadIndexTable(Stream stream, CsoHeader header, out uint[] indexTable)
    {
        indexTable = [];

        var totalEntries = (long)header.TotalBlocks + 1;

        // The index has to fit in the file; a header claiming a huge block count must not drive a
        // multi-gigabyte allocation (or overflow) before the first read fails.
        if (totalEntries > (stream.Length - CsoHeader.ExpectedHeaderSize) / sizeof(uint))
            return CsoError.CorruptIndex;

        indexTable = new uint[totalEntries];

        Span<byte> indexBytes = stackalloc byte[4];
        for (uint i = 0; i < totalEntries; i++)
        {
            try
            {
                stream.ReadExactly(indexBytes);
            }
            catch (EndOfStreamException)
            {
                return CsoError.CorruptIndex;
            }

            indexTable[i] = BinaryPrimitives.ReadUInt32LittleEndian(indexBytes);
        }

        return CsoError.None;
    }

    /// <summary>
    ///     Reads and decompresses a single block from the CSO file.
    /// </summary>
    /// <param name="blockIndex">The zero-based index of the block to read.</param>
    /// <param name="buffer">
    ///     The buffer to receive the decompressed block data. Must be at least
    ///     <see cref="CsoHeader.BlockSize" /> bytes.
    /// </param>
    /// <param name="bytesRead">When this method returns, contains the number of bytes actually read into the buffer.</param>
    /// <returns>A <see cref="CsoError" /> indicating the result of the operation.</returns>
    public CsoError ReadBlock(uint blockIndex, byte[] buffer, out int bytesRead)
    {
        return ReadBlock(blockIndex, buffer, 0, out bytesRead);
    }

    /// <summary>
    ///     Reads and decompresses a single block from the CSO file into the specified buffer at the given offset.
    /// </summary>
    /// <param name="blockIndex">The zero-based index of the block to read.</param>
    /// <param name="buffer">The buffer to receive the decompressed block data.</param>
    /// <param name="offset">The byte offset in the buffer at which to begin writing.</param>
    /// <param name="bytesRead">When this method returns, contains the number of bytes actually read into the buffer.</param>
    /// <returns>A <see cref="CsoError" /> indicating the result of the operation.</returns>
    public CsoError ReadBlock(uint blockIndex, byte[] buffer, int offset, out int bytesRead)
    {
        ArgumentNullException.ThrowIfNull(buffer);
        if (offset < 0 || offset > buffer.Length)
            throw new ArgumentOutOfRangeException(nameof(offset));

        bytesRead = 0;

        if (_disposed)
            return CsoError.IoError;

        if (blockIndex >= Header.TotalBlocks)
            return CsoError.BlockOutOfRange;

        if (buffer.Length - offset < Header.BlockSize)
            return CsoError.DecompressionError;

        try
        {
            var currentEntry = _indexTable[blockIndex];
            var nextEntry = _indexTable[blockIndex + 1];

            var rawOffset = (long)((ulong)(currentEntry & 0x7FFFFFFF) << Header.IndexOffsetShift);
            var nextRawOffset = (long)((ulong)(nextEntry & 0x7FFFFFFF) << Header.IndexOffsetShift);
            if (nextRawOffset < rawOffset) return CsoError.CorruptIndex;

            var compressedSpan = nextRawOffset - rawOffset;
            var blockSize = (int)Header.BlockSize;

            // Index offsets are aligned to 1 << IndexOffsetShift, so the span between two
            // entries may include up to that alignment's padding bytes on top of the block data.
            var alignmentPadding = Math.Min((1UL << Header.IndexOffsetShift) - 1, (ulong)blockSize);
            var maxSpan = (ulong)blockSize + alignmentPadding;
            if ((ulong)compressedSpan > maxSpan) return CsoError.CorruptIndex;
            var lz4TrailingPadding = (int)Math.Min(alignmentPadding, (ulong)compressedSpan);

            var compressedSize = (int)compressedSpan;
            if (compressedSize > 0 && rawOffset + compressedSize > _stream.Length)
                return CsoError.CorruptIndex;

            if (compressedSize == 0)
            {
                Array.Clear(buffer, offset, blockSize);
                bytesRead = blockSize;
                return CsoError.None;
            }

            var expectedSize = (int)Math.Min(
                Header.BlockSize,
                Header.UncompressedSize - (ulong)blockIndex * Header.BlockSize
            );

            _stream.Seek(rawOffset, SeekOrigin.Begin);

            // CSO v1 and ZSO mark a stored block with the high index bit. CSO v2 marks a block
            // compressed only when it is smaller than a full block, and the high bit selects LZ4
            // over deflate. ZSO uses the v1 stored flag but all compressed blocks are LZ4.
            var isStored = Header.IsV2
                ? compressedSize >= blockSize
                : (currentEntry & 0x80000000) != 0;

            if (isStored)
            {
                if (compressedSize < expectedSize) return CsoError.CorruptIndex;

                _stream.ReadExactly(buffer, offset, expectedSize);
                if (expectedSize < blockSize)
                    Array.Clear(buffer, offset + expectedSize, blockSize - expectedSize);

                bytesRead = blockSize;
                return CsoError.None;
            }

            return Header.IsZso || (Header.IsV2 && (currentEntry & 0x80000000) != 0)
                ? DecompressLz4Block(
                    compressedSize,
                    buffer,
                    offset,
                    expectedSize,
                    lz4TrailingPadding,
                    out bytesRead
                )
                : DecompressDeflateBlock(
                    compressedSize,
                    buffer,
                    offset,
                    expectedSize,
                    out bytesRead
                );
        }
        catch (IOException)
        {
            return CsoError.IoError;
        }
        catch (Exception)
        {
            return CsoError.DecompressionError;
        }
    }

    /// <summary>
    ///     Decompresses a deflate/zlib-compressed block (CSO v1) into the specified buffer.
    /// </summary>
    /// <param name="compressedSize">The compressed block size in bytes.</param>
    /// <param name="buffer">The buffer to receive the decompressed block data.</param>
    /// <param name="offset">The byte offset in the buffer at which to begin writing.</param>
    /// <param name="expectedSize">The expected decompressed size in bytes.</param>
    /// <param name="bytesRead">When this method returns, contains the number of bytes actually written.</param>
    /// <returns>A <see cref="CsoError" /> indicating the result of the operation.</returns>
    private CsoError DecompressDeflateBlock(
        int compressedSize,
        byte[] buffer,
        int offset,
        int expectedSize,
        out int bytesRead
    )
    {
        bytesRead = 0;

        var compressedBuffer = ArrayPool<byte>.Shared.Rent(compressedSize);
        try
        {
            var actuallyRead = _stream.ReadAtLeast(
                compressedBuffer.AsSpan(0, compressedSize),
                compressedSize,
                throwOnEndOfStream: false
            );
            if (actuallyRead != compressedSize)
                return CsoError.IoError;

            return TryInflateBlock(
                compressedBuffer,
                actuallyRead,
                buffer,
                offset,
                expectedSize,
                out bytesRead
            )
                ? CsoError.None
                : CsoError.DecompressionError;
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(compressedBuffer);
        }
    }

    /// <summary>
    ///     Inflates a deflate block as raw deflate or as a zlib-wrapped stream. Trailing alignment
    ///     padding, streams flushed without BFINAL, and blocks padded to a full block size are
    ///     accepted because inflation stops as soon as the expected block size has been produced.
    /// </summary>
    /// <param name="compressed">The buffer holding the compressed block.</param>
    /// <param name="compressedLength">The number of valid bytes in <paramref name="compressed" />.</param>
    /// <param name="output">The buffer that receives the decompressed data.</param>
    /// <param name="offset">The byte offset in <paramref name="output" /> at which to begin writing.</param>
    /// <param name="expectedLength">The number of bytes this block must produce.</param>
    /// <param name="size">The number of bytes written when inflation succeeds.</param>
    /// <returns><see langword="true" /> when the block inflated to the expected length.</returns>
    private static bool TryInflateBlock(
        byte[] compressed,
        int compressedLength,
        byte[] output,
        int offset,
        int expectedLength,
        out int size
    )
    {
        var hasZlibHeader =
            compressedLength >= 2
            && (compressed[0] & 0x0F) == 8
            && compressed[0] >> 4 <= 7
            && ((compressed[0] << 8) + compressed[1]) % 31 == 0;

        if (hasZlibHeader)
        {
            if (
                TrySharpZipInflater(
                    compressed,
                    compressedLength,
                    output,
                    offset,
                    expectedLength,
                    noHeader: false,
                    out size
                )
            )
                return true;

            if (
                TrySystemInflater(
                    compressed,
                    compressedLength,
                    output,
                    offset,
                    expectedLength,
                    noHeader: false,
                    out size
                )
            )
                return true;
        }

        if (
            TrySharpZipInflater(
                compressed,
                compressedLength,
                output,
                offset,
                expectedLength,
                noHeader: true,
                out size
            )
        )
            return true;

        if (
            TrySystemInflater(
                compressed,
                compressedLength,
                output,
                offset,
                expectedLength,
                noHeader: true,
                out size
            )
        )
            return true;

        if (
            !hasZlibHeader
            && TrySharpZipInflater(
                compressed,
                compressedLength,
                output,
                offset,
                expectedLength,
                noHeader: false,
                out size
            )
        )
            return true;

        if (
            !hasZlibHeader
            && TrySystemInflater(
                compressed,
                compressedLength,
                output,
                offset,
                expectedLength,
                noHeader: false,
                out size
            )
        )
            return true;

        size = 0;
        return false;
    }

    /// <summary>
    ///     Runs SharpZipLib's inflater over a block, converting malformed-data failures into a
    ///     failed attempt so the other wrappers can be tried.
    /// </summary>
    /// <param name="compressed">The buffer holding the compressed block.</param>
    /// <param name="compressedLength">The number of valid bytes in <paramref name="compressed" />.</param>
    /// <param name="output">The buffer that receives the decompressed data.</param>
    /// <param name="offset">The byte offset in <paramref name="output" /> at which to begin writing.</param>
    /// <param name="expectedLength">The number of bytes this block must produce.</param>
    /// <param name="noHeader">True for raw deflate, false for a zlib-wrapped stream.</param>
    /// <param name="size">The number of bytes written when inflation succeeds.</param>
    /// <returns><see langword="true" /> when the block inflated to the expected length.</returns>
    private static bool TrySharpZipInflater(
        byte[] compressed,
        int compressedLength,
        byte[] output,
        int offset,
        int expectedLength,
        bool noHeader,
        out int size
    )
    {
        try
        {
            size = InflateWithSharpZip(
                compressed,
                compressedLength,
                output,
                offset,
                expectedLength,
                noHeader
            );
            return true;
        }
        catch (Exception ex) when (ex is SharpZipBaseException or InvalidDataException)
        {
            size = 0;
            return false;
        }
    }

    /// <summary>
    ///     Inflates a block with SharpZipLib's raw inflater, bounded to the expected output length.
    ///     The stream wrapper is deliberately not used: it rejects a stream whose final block never
    ///     sets BFINAL, while the raw inflater stops cleanly once the block is complete.
    /// </summary>
    /// <param name="compressed">The buffer holding the compressed block.</param>
    /// <param name="compressedLength">The number of valid bytes in <paramref name="compressed" />.</param>
    /// <param name="output">The buffer that receives the decompressed data.</param>
    /// <param name="offset">The byte offset in <paramref name="output" /> at which to begin writing.</param>
    /// <param name="expectedLength">The number of bytes this block must produce.</param>
    /// <param name="noHeader">True for raw deflate, false for a zlib-wrapped stream.</param>
    /// <returns>The number of bytes written to <paramref name="output" />.</returns>
    private static int InflateWithSharpZip(
        byte[] compressed,
        int compressedLength,
        byte[] output,
        int offset,
        int expectedLength,
        bool noHeader
    )
    {
        var inflater = new Inflater(noHeader);
        inflater.SetInput(compressed, 0, compressedLength);

        var written = 0;
        try
        {
            while (written < expectedLength)
            {
                var read = inflater.Inflate(output, offset + written, expectedLength - written);
                if (read == 0)
                    break;

                written += read;
            }

            if (written == expectedLength)
                return written;

            if (inflater.IsNeedingDictionary)
                throw new InvalidDataException("the deflate stream needs a preset dictionary.");

            throw new InvalidDataException(
                $"the deflate stream produced only {written:N0} of {expectedLength:N0} bytes."
            );
        }
        catch (IndexOutOfRangeException ex)
        {
            throw new InvalidDataException($"the deflate stream is malformed ({ex.Message}).", ex);
        }
    }

    /// <summary>
    ///     Inflates a block with the .NET zlib implementation as a fallback for streams that
    ///     SharpZipLib rejects. Inflation stops once the expected block size has been produced,
    ///     so trailing padding or a missing BFINAL marker does not fail a complete block.
    /// </summary>
    /// <param name="compressed">The buffer holding the compressed block.</param>
    /// <param name="compressedLength">The number of valid bytes in <paramref name="compressed" />.</param>
    /// <param name="output">The buffer that receives the decompressed data.</param>
    /// <param name="offset">The byte offset in <paramref name="output" /> at which to begin writing.</param>
    /// <param name="expectedLength">The number of bytes this block must produce.</param>
    /// <param name="noHeader">True for raw deflate, false for a zlib-wrapped stream.</param>
    /// <param name="size">The number of bytes written when inflation succeeds.</param>
    /// <returns><see langword="true" /> when the block inflated to the expected length.</returns>
    private static bool TrySystemInflater(
        byte[] compressed,
        int compressedLength,
        byte[] output,
        int offset,
        int expectedLength,
        bool noHeader,
        out int size
    )
    {
        size = 0;
        var written = 0;
        try
        {
            using var input = new MemoryStream(compressed, 0, compressedLength, writable: false);
            using Stream inflater = noHeader
                ? new DeflateStream(input, CompressionMode.Decompress)
                : new ZLibStream(input, CompressionMode.Decompress);

            while (written < expectedLength)
            {
                var read = inflater.Read(output, offset + written, expectedLength - written);
                if (read == 0)
                    break;

                written += read;
            }
        }
        catch (Exception ex) when (ex is InvalidDataException or IOException)
        {
            // The runtime's zlib-backed stream needs a clean end-of-stream marker and throws when
            // the writer never finished the stream (Z_SYNC_FLUSH). Everything produced up to the
            // throw is valid, so a block that already reached its expected size is still good.
            if (written < expectedLength)
                return false;
        }

        if (written != expectedLength)
            return false;

        size = written;
        return true;
    }

    /// <summary>
    ///     Decompresses an LZ4-compressed block (CSO v2/ZSO) into the specified buffer.
    /// </summary>
    /// <param name="compressedSize">The compressed block size in bytes.</param>
    /// <param name="buffer">The buffer to receive the decompressed block data.</param>
    /// <param name="offset">The byte offset in the buffer at which to begin writing.</param>
    /// <param name="expectedSize">The expected decompressed size in bytes.</param>
    /// <param name="maxTrailingPadding">Maximum alignment padding that may trail the LZ4 stream.</param>
    /// <param name="bytesRead">When this method returns, contains the number of bytes actually written.</param>
    /// <returns>A <see cref="CsoError" /> indicating the result of the operation.</returns>
    private CsoError DecompressLz4Block(
        int compressedSize,
        byte[] buffer,
        int offset,
        int expectedSize,
        int maxTrailingPadding,
        out int bytesRead
    )
    {
        bytesRead = 0;

        var compressedBuffer = ArrayPool<byte>.Shared.Rent(compressedSize);
        try
        {
            var actuallyRead = _stream.ReadAtLeast(
                compressedBuffer.AsSpan(0, compressedSize),
                compressedSize,
                throwOnEndOfStream: false
            );
            if (actuallyRead != compressedSize)
                return CsoError.IoError;

            // Index offsets are shifted left, so alignment can append up to IndexOffsetShift bits of
            // padding bytes to a compressed block's index span. K4os refuses input with trailing
            // bytes, so probe the aligned span lengths from longest to shortest and accept the
            // first complete decode.
            var maxProbe = maxTrailingPadding;
            var minLength = Math.Max(1, actuallyRead - maxProbe);
            for (var length = actuallyRead; length >= minLength; length--)
            {
                var decoded = LZ4Codec.Decode(
                    compressedBuffer,
                    0,
                    length,
                    buffer,
                    offset,
                    (int)Header.BlockSize
                );

                if (decoded < expectedSize) continue;

                bytesRead = decoded;
                return CsoError.None;
            }

            return CsoError.DecompressionError;
        }
        catch (Exception)
        {
            return CsoError.DecompressionError;
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(compressedBuffer);
        }
    }

    /// <summary>
    ///     Creates a <see cref="Stream" /> that provides sequential read access to the decompressed ISO data.
    /// </summary>
    /// <returns>A <see cref="CsoStream" /> wrapping this CSO file.</returns>
    public CsoStream OpenStream()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        return new CsoStream(this);
    }

    /// <summary>
    ///     Decompresses the entire CSO file and writes the ISO to the specified output path.
    /// </summary>
    /// <param name="outputPath">The path where the decompressed ISO file will be written.</param>
    /// <param name="progress">Optional callback invoked with the number of blocks processed and total blocks.</param>
    /// <param name="cancellationToken">Cancellation token to abort the operation.</param>
    /// <returns>A <see cref="CsoError" /> indicating the result of the operation.</returns>
    public CsoError ExtractToIso(
        string outputPath,
        Action<uint, uint>? progress = null,
        CancellationToken cancellationToken = default
    )
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        // A header declaring no data has no blocks to write; without this guard the loop below
        // would write nothing and still report success, leaving an empty ISO behind.
        if (Header.UncompressedSize == 0)
            return CsoError.InvalidHeader;

        try
        {
            if (_stream is FileStream sourceFile && IsSamePath(sourceFile.Name, outputPath))
                return CsoError.IoError;
        }
        catch (Exception ex)
            when (ex is ArgumentException or NotSupportedException or PathTooLongException
                or IOException or System.Security.SecurityException
            )
        {
            return CsoError.IoError;
        }

        var buffer = ArrayPool<byte>.Shared.Rent((int)Header.BlockSize);
        var succeeded = false;
        var outputOpened = false;
        try
        {
            try
            {
                using var outputStream = File.Create(outputPath);
                outputOpened = true;
                var totalSize = Header.UncompressedSize;
                ulong written = 0;
                for (uint i = 0; i < Header.TotalBlocks; i++)
                {
                    cancellationToken.ThrowIfCancellationRequested();

                    var error = ReadBlock(i, buffer, out var bytesRead);
                    if (error != CsoError.None)
                        return error;

                    var toWrite = (ulong)bytesRead;
                    if (written + toWrite > totalSize)
                        toWrite = totalSize - written;

                    outputStream.Write(buffer, 0, (int)toWrite);
                    written += toWrite;
                    progress?.Invoke(i + 1, Header.TotalBlocks);
                }

                if (written != totalSize)
                    return CsoError.DecompressionError;

                succeeded = true;
                return CsoError.None;
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                return CsoError.IoError;
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                return CsoError.DecompressionError;
            }
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
            if (!succeeded && outputOpened) TryDeleteFile(outputPath);
        }
    }

    /// <summary>Returns true when two paths resolve to the same file location.</summary>
    /// <param name="first">The first path.</param>
    /// <param name="second">The second path.</param>
    /// <returns>True when both paths are the same file location.</returns>
    private static bool IsSamePath(string first, string second)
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

    /// <summary>Deletes a partial output file, ignoring a failure to do so.</summary>
    /// <param name="path">Path of the file to delete.</param>
    private static void TryDeleteFile(string path)
    {
        try
        {
            if (File.Exists(path)) File.Delete(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Best-effort cleanup; the caller's temp folder removes it later.
        }
    }
}
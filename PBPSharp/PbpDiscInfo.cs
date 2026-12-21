using System.Buffers;
using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;
using ICSharpCode.SharpZipLib;
using ICSharpCode.SharpZipLib.Zip.Compression;
using PBPSharp.Models;

namespace PBPSharp;

/// <summary>
///     Represents a single disc entry within a PBP file. Provides access to
///     the disc's TOC, ISO index, and methods to read/extract ISO data.
/// </summary>
public sealed class PbpDiscInfo
{
    private const int MaxIndexes = 0x7E00;
    private const uint PsarGameIdOffset = 0x400;
    private const uint PsarTocOffset = 0x800;
    private const uint PsarIndexOffset = 0x4000;
    private const uint PsarIsoOffset = 0x100000;

    /// <summary>
    ///     The size of one ISO block in bytes (2352 bytes per sector).
    /// </summary>
    public const int IsoBlockSize = 0x930;

    /// <summary>
    ///     Upper bound for a single block entry. Incompressible 16-sector blocks stored as a
    ///     deflate stream are a few bytes LARGER than the raw block (stored-block headers plus
    ///     framing), so the cap allows that slack instead of rejecting a perfectly good block.
    ///     This matches the reference implementation, which imposes no cap at all.
    /// </summary>
    private const int MaxBlockEntrySize = 16 * IsoBlockSize + 4096;

    private readonly List<IsoIndexEntry> _isoIndex;
    private readonly long _psarOffset;

    private readonly Stream _stream;

    /// <summary>Cached ISO size; null until <see cref="IsoSize" /> is first read.</summary>
    private uint? _isoSize;

    /// <summary>Whether the ISO size has already been resolved (guards against re-entrancy).</summary>
    private bool _isoSizeResolved;

    /// <summary>
    ///     Initializes a new instance of the <see cref="PbpDiscInfo" /> class by parsing the disc's
    ///     game ID, TOC and ISO index from the PSAR area of the supplied stream.
    /// </summary>
    /// <param name="stream">The seekable stream containing the PBP data.</param>
    /// <param name="psarOffset">The absolute file offset of the disc's PSAR image header.</param>
    /// <param name="index">The 1-based disc index within the PBP.</param>
    /// <exception cref="NoIsoIndexException">
    ///     Thrown when the PSAR header parsed correctly but contains no ISO index entries, which
    ///     typically means the file is truncated or incomplete.
    /// </exception>
    /// <exception cref="InvalidDataException">
    ///     Thrown when the ISO index contains more entries than the format permits.
    /// </exception>
    internal PbpDiscInfo(Stream stream, long psarOffset, int index)
    {
        _stream = stream;
        _psarOffset = psarOffset;
        Index = index;

        DiscId = ReadDiscId();
        Toc = ReadToc();
        _isoIndex = ReadIsoIndexes();

        // A disc with no ISO index entries is not a usable PlayStation disc image. The container
        // header parsed correctly, so this almost always means the file ends before its data area
        // (truncated download). The dedicated exception lets callers report that cause instead of
        // a generic corrupt-file error.
        if (_isoIndex.Count == 0)
            throw new NoIsoIndexException();

        // IsoSize is derived from the decompressed contents of block 1, so computing it here
        // would make opening a PBP depend on being able to decompress its first data block.
        // A file whose container structure is perfectly readable but whose block 1 trips the
        // codec (an unusual authoring layout, an index entry the decoder rejects) would then
        // fail as an opaque "corrupt file" before a single byte of the disc was read. The size
        // is only needed to reserve temp space and to stop extracting at the declared end, so
        // it is resolved on first use instead and simply reports 0 when it cannot be derived.
    }

    /// <summary>
    ///     The 1-based disc index within the PBP (1 for single-disc).
    /// </summary>
    public int Index { get; }

    /// <summary>
    ///     The disc ID (e.g., "SCUS94163").
    /// </summary>
    public string DiscId { get; }

    /// <summary>
    ///     The Table of Contents entries for this disc.
    /// </summary>
    public IReadOnlyList<TocEntry> Toc { get; }

    /// <summary>
    ///     The total uncompressed ISO size in bytes, derived from the sector count stored in the
    ///     ISO9660 volume descriptor inside block 1. Resolved on first use: opening a PBP never
    ///     decompresses disc data. Returns 0 when the size cannot be derived (fewer than two
    ///     indexed blocks, or block 1 cannot be decoded), which callers treat as "unknown size".
    /// </summary>
    public uint IsoSize
    {
        get
        {
            // The flag is set before the work starts so a re-entrant call (ReadIsoSize reads
            // block 1, whose failure diagnostics describe the image) cannot recurse forever.
            if (!_isoSizeResolved)
            {
                _isoSizeResolved = true;
                _isoSize = ReadIsoSize();
            }

            return _isoSize ?? 0;
        }
    }

    /// <summary>
    ///     The number of ISO data blocks.
    /// </summary>
    public int BlockCount => _isoIndex.Count;

    /// <summary>
    ///     Reads the 9-character disc ID (for example "SCUS94163") from the PSAR image header. The
    ///     ID is stored as a null byte, four characters, a null separator, then five characters.
    /// </summary>
    /// <returns>The disc ID decoded from the image header.</returns>
    private string ReadDiscId()
    {
        var buffer = new byte[16];
        _stream.Seek(_psarOffset + PsarGameIdOffset, SeekOrigin.Begin);
        _stream.ReadByte();
        _stream.ReadExactly(buffer, 0, 4);
        _stream.ReadByte();
        _stream.ReadExactly(buffer, 4, 5);
        return Encoding.ASCII.GetString(buffer, 0, 9);
    }

    /// <summary>
    ///     Reads the disc's Table of Contents from the PSAR TOC area, which begins with the A0, A1
    ///     and A2 control points and is followed by one entry per track. Parsing is best effort: a
    ///     malformed TOC returns the entries read so far instead of aborting the whole disc.
    /// </summary>
    /// <returns>The list of parsed TOC entries, or an empty list when the TOC is missing.</returns>
    private List<TocEntry> ReadToc()
    {
        var entries = new List<TocEntry>();
        var buffer = new byte[0xA];

        try
        {
            _stream.Seek(_psarOffset + PsarTocOffset, SeekOrigin.Begin);

            _stream.ReadExactly(buffer, 0, 0xA);
            if (buffer[2] != 0xA0)
                return entries;

            var startTrack = FromBinaryDecimal(buffer[7]);

            _stream.ReadExactly(buffer, 0, 0xA);
            if (buffer[2] != 0xA1)
                return entries;

            var endTrack = FromBinaryDecimal(buffer[7]);

            _stream.ReadExactly(buffer, 0, 0xA);
            if (buffer[2] != 0xA2)
                return entries;

            for (var c = startTrack; c <= endTrack; c++)
            {
                _stream.ReadExactly(buffer, 0, 0xA);
                var trackNo = FromBinaryDecimal(buffer[2]);
                if (trackNo != c)
                    return entries;

                entries.Add(
                    new TocEntry
                    {
                        TrackType = (TrackType)buffer[0],
                        TrackNo = trackNo,
                        Minutes = FromBinaryDecimal(buffer[3]),
                        Seconds = FromBinaryDecimal(buffer[4]),
                        Frames = FromBinaryDecimal(buffer[5])
                    }
                );
            }
        }
        catch
        {
            // Return whatever we managed to read
        }

        return entries;
    }

    /// <summary>
    ///     Reads the ISO block index starting at PSAR+0x4000 and ending at the ISO data area
    ///     (PSAR+0x100000). Each 32-byte entry stores the block offset, its stored length, and an
    ///     optional stored/uncompressed flag; both the 16-bit official layout and the 32-bit layout
    ///     used by older authoring tools are accepted.
    /// </summary>
    /// <returns>The parsed index entries, in block order.</returns>
    /// <exception cref="InvalidDataException">
    ///     Thrown when the number of index entries exceeds the format maximum.
    /// </exception>
    private List<IsoIndexEntry> ReadIsoIndexes()
    {
        var isoIndex = new List<IsoIndexEntry>();

        _stream.Seek(_psarOffset + PsarIndexOffset, SeekOrigin.Begin);

        var thisOffset = _stream.Position;
        var psarIsoEnd = _psarOffset + PsarIsoOffset;
        var indexBytes = new byte[32]; // 4 offset + 2 size + 2 flags + 16 hash + 8 dummy

        while (thisOffset < psarIsoEnd)
        {
            _stream.ReadExactly(indexBytes, 0, indexBytes.Length);

            var offset = BinaryPrimitives.ReadUInt32LittleEndian(indexBytes.AsSpan(0, 4));

            // The official index entry stores the block size as a 16-bit value (bytes 4-5)
            // followed by a flag byte (bit 0 marks a stored/uncompressed block, e.g. pop-fe
            // with compression disabled) and a SHA-1. Tools that instead write the size as a
            // full 32-bit int (popstation, PSX2PSP, iPoPS) still leave bytes 6-7 zero for
            // every legal block size, so the 16-bit read covers both layouts.
            var size = BinaryPrimitives.ReadUInt16LittleEndian(indexBytes.AsSpan(4, 2));
            var flags = indexBytes[6];

            thisOffset = _stream.Position;

            if (offset != 0 || size != 0)
            {
                isoIndex.Add(
                    new IsoIndexEntry
                    {
                        Offset = offset,
                        Length = size,
                        Uncompressed = (flags & 1) != 0
                    }
                );

                // The index area holds at most MaxIndexes entries, so a count of exactly
                // MaxIndexes is a fully populated (legal) table, not an overrun. Rejecting it
                // made a disc that fills the index area fail to open as a corrupt file.
                if (isoIndex.Count > MaxIndexes)
                {
                    PbpDiagnostics.SetDetailIfEmpty(
                        $"the ISO index lists more than {MaxIndexes} blocks (disc {Index}, id {DiscId})"
                    );
                    throw new InvalidDataException("Number of indexes exceeds maximum allowed.");
                }
            }
        }

        return isoIndex;
    }

    /// <summary>
    ///     Derives the total uncompressed ISO size from the sector count stored at bytes 104-107 of
    ///     the second ISO block (the ISO9660 volume descriptor), matching the reference
    ///     implementation. The sector count is multiplied by <see cref="IsoBlockSize" />.
    /// </summary>
    /// <returns>
    ///     The ISO size in bytes, or 0 when it cannot be derived. A PBP whose block 1 cannot be
    ///     decoded is still openable and extractable: the size only bounds the output, and
    ///     extraction reports the block failure itself with full diagnostics.
    /// </returns>
    private uint ReadIsoSize()
    {
        var outBuffer = ArrayPool<byte>.Shared.Rent(16 * IsoBlockSize);
        try
        {
            ReadBlockCore(1, outBuffer, out var bytesRead, allowShortFinalBlock: true);
            if (bytesRead < 108)
            {
                PbpDiagnostics.SetDetailIfEmpty(
                    $"block 1 of {_isoIndex.Count} (disc {Index}, id {DiscId}) produced only {bytesRead} byte(s); at least 108 are required to read the ISO sector count"
                );
                return 0;
            }

            var sectorCount =
                (ulong)(
                    outBuffer[104]
                    | (outBuffer[105] << 8)
                    | (outBuffer[106] << 16)
                    | (outBuffer[107] << 24)
                );
            var size = sectorCount * IsoBlockSize;
            if (size > uint.MaxValue)
            {
                PbpDiagnostics.SetDetailIfEmpty(
                    $"block 1 of {_isoIndex.Count} (disc {Index}, id {DiscId}) declares {sectorCount:N0} ISO sectors, which overflows the supported image size"
                );
                return 0;
            }

            return (uint)size;
        }
        catch (ArgumentOutOfRangeException)
        {
            // Fewer than two indexed blocks: the format has no place to store the sector count.
            PbpDiagnostics.SetDetailIfEmpty(
                $"the ISO index lists {_isoIndex.Count} block(s); block 1 is required to derive the ISO size"
            );
            return 0;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // ReadBlock already recorded the block-level detail (index, offset, stored length and
            // a preview of the bytes), which is more useful than anything this method could add.
            return 0;
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(outBuffer);
        }
    }

    /// <summary>
    ///     Reads and decompresses a single ISO block.
    /// </summary>
    /// <param name="blockIndex">The zero-based block index.</param>
    /// <param name="buffer">Buffer to receive the decompressed data (must be at least 16 * IsoBlockSize bytes).</param>
    /// <param name="bytesRead">The number of bytes actually written to the buffer.</param>
    public void ReadBlock(int blockIndex, byte[] buffer, out int bytesRead)
    {
        ReadBlockCore(blockIndex, buffer, out bytesRead, allowShortFinalBlock: false);
    }

    /// <summary>
    ///     Reads and decompresses one block, optionally permitting a short final block while probing
    ///     the ISO size from block 1.
    /// </summary>
    /// <param name="blockIndex">Zero-based block index.</param>
    /// <param name="buffer">Destination buffer.</param>
    /// <param name="bytesRead">Bytes written to the buffer.</param>
    /// <param name="allowShortFinalBlock">True to accept a short decompressed block during size probing.</param>
    private void ReadBlockCore(
        int blockIndex,
        byte[] buffer,
        out int bytesRead,
        bool allowShortFinalBlock
    )
    {
        if (blockIndex < 0 || blockIndex >= _isoIndex.Count)
            throw new ArgumentOutOfRangeException(nameof(blockIndex));

        var entry = _isoIndex[blockIndex];

        // The size field is 16 bits, so a value beyond the sane cap can only mean a corrupt
        // index. The cap only rejects entries far beyond any legitimate block: a deflate
        // stream for a 16-sector block never exceeds the raw block size by more than a few
        // dozen bytes of framing. A zero-length compressed entry is also corrupt: reading up
        // to the next entry would decode that block's stream as this one.
        if (entry.Length is < 0 or > MaxBlockEntrySize)
        {
            PbpDiagnostics.SetDetail(
                $"block {blockIndex} of {_isoIndex.Count} (disc {Index}, id {DiscId}) has an invalid stored length {entry.Length}; the maximum for a 16-sector block is {MaxBlockEntrySize}"
            );
            throw new InvalidDataException("Invalid ISO block length in PSAR index.");
        }

        if (!entry.Uncompressed && entry.Length < 4)
        {
            PbpDiagnostics.SetDetail(
                $"block {blockIndex} of {_isoIndex.Count} (disc {Index}, id {DiscId}) is flagged as compressed but stores only {entry.Length} byte(s), which cannot be a deflate stream"
            );
            throw new InvalidDataException("Invalid ISO block length in PSAR index.");
        }

        // 64-bit math: the PSAR offset plus a large block offset can overflow int32 on
        // multi-gigabyte files.
        var thisOffset = _psarOffset + PsarIsoOffset + entry.Offset;

        // The block that contains the end of the image may represent fewer than 16 sectors: an
        // ISO whose sector count is not a multiple of 16 is written by several authoring tools as
        // a short final block, and the public API documents that the last block may be shorter.
        // Use the ISO9660 sector count and the block's position to know exactly how many bytes it
        // should produce (trailing non-zero index entries do not affect it); when the size is
        // unknown, keep the historical full-block requirement. Resolve it before seeking: the
        // lazy size probe reads block 1 and moves the stream.
        var expectedLength = GetExpectedBlockLength(blockIndex);

        _stream.Seek(thisOffset, SeekOrigin.Begin);

        // A block explicitly flagged as stored/uncompressed is copied verbatim. Some writers
        // store a full raw block without setting the bit; those are tried as compressed first
        // and fall back to raw only when decompression fails.
        if (entry.Uncompressed)
        {
            // A stored block is exactly one raw 16-sector block (writers pad the last block),
            // so a zero or oversized length can only be a corrupt index. A non-final stored
            // block must also carry its whole expected length instead of fabricating zeros.
            if (entry.Length is 0 or > 16 * IsoBlockSize)
            {
                PbpDiagnostics.SetDetail(
                    $"stored block {blockIndex} of {_isoIndex.Count} (disc {Index}, id {DiscId}) declares {entry.Length} bytes; a stored block is 1 to {16 * IsoBlockSize} bytes"
                );
                throw new InvalidDataException("Invalid ISO block length in PSAR index.");
            }

            if (!allowShortFinalBlock && entry.Length < expectedLength)
            {
                PbpDiagnostics.SetDetail(
                    $"stored block {blockIndex} of {_isoIndex.Count} (disc {Index}, id {DiscId}) declares {entry.Length} bytes but must contain {expectedLength}"
                );
                throw new InvalidDataException("Invalid ISO block length in PSAR index.");
            }

            _stream.ReadExactly(buffer, 0, entry.Length);
            bytesRead = entry.Length;
        }
        else
        {
            // The index length is not always exactly the stored stream length: writers pad a
            // block, leave a few bytes of the next stream in the range, or record a length that
            // lags the next entry. The next entry's offset is where this block's data really
            // ends, so read up to it. The inflater stops as soon as the expected output length
            // has been produced, so trailing bytes inside that range are never parsed as deflate
            // data; they only make a cut-short stream whole.
            var readLength = GetStoredBlockLength(blockIndex, entry);

            var inBuffer = ArrayPool<byte>.Shared.Rent(readLength);
            try
            {
                try
                {
                    _stream.ReadExactly(inBuffer, 0, readLength);
                }
                catch (EndOfStreamException ex)
                {
                    var detail =
                        $"block {blockIndex} of {_isoIndex.Count} (disc {Index}, id {DiscId}) needs {readLength} bytes at file offset 0x{thisOffset:X}, but the stream ended at 0x{_stream.Position:X} (length 0x{_stream.Length:X}).";
                    PbpDiagnostics.SetDetail(detail);
                    throw new EndOfStreamException(detail, ex);
                }
                try
                {
                    bytesRead = DecompressBlock(
                        inBuffer,
                        readLength,
                        buffer,
                        expectedLength,
                        allowShortFinalBlock
                    );
                }
                catch (Exception)
                    when (
                        entry.Length == 16 * IsoBlockSize
                        && _stream.Length - thisOffset >= entry.Length
                    )
                {
                    // A writer stored a full raw block without setting the stored flag. Try the
                    // raw bytes before reporting the block as corrupt.
                    _stream.Seek(thisOffset, SeekOrigin.Begin);
                    _stream.ReadExactly(buffer, 0, entry.Length);
                    bytesRead = entry.Length;
                }
                catch (Exception ex)
                {
                    // The bare error code loses the failing block's identity; record it so callers
                    // can attach it to logs and bug reports.
                    PbpDiagnostics.SetDetail(
                        DescribeBlockFailure(blockIndex, entry, readLength, inBuffer, ex)
                    );
                    throw;
                }
            }
            finally
            {
                ArrayPool<byte>.Shared.Return(inBuffer);
            }
        }
    }

    /// <summary>
    ///     Returns how many bytes to read for a compressed block. The index entry's own length is
    ///     the baseline; when the following entry starts further away, that distance is the real
    ///     extent of this block's stored data, because a writer may pad the block or under-state
    ///     its length while the next offset still points past the padding. The value is capped at
    ///     <see cref="MaxBlockEntrySize" /> so a corrupt neighbour cannot drive a huge read.
    /// </summary>
    /// <param name="blockIndex">Zero-based index of the block being read.</param>
    /// <param name="entry">The block's index entry.</param>
    /// <returns>The number of bytes to read for this block.</returns>
    private int GetStoredBlockLength(int blockIndex, IsoIndexEntry entry)
    {
        if (blockIndex + 1 >= _isoIndex.Count)
            return entry.Length;

        var distance = (long)_isoIndex[blockIndex + 1].Offset - entry.Offset;
        if (distance <= entry.Length)
            return entry.Length;

        return (int)Math.Min(distance, MaxBlockEntrySize);
    }

    /// <summary>
    ///     Returns the number of decompressed bytes the indexed block should produce. Every block
    ///     holds 16 sectors except the one that contains the declared end of the image: the last
    ///     data block is shorter when the disc's ISO9660 sector count is not a multiple of 16, as
    ///     several authoring tools write it. The check is based on the block's own position rather
    ///     than on it being the final index entry, because authoring tools can leave extra non-zero
    ///     entries after the image data (pop-fe writes a subchannel blob there). When the size
    ///     cannot be derived, the historical full-block requirement is kept.
    /// </summary>
    /// <param name="blockIndex">Zero-based block index.</param>
    /// <returns>The expected number of decompressed bytes for the block.</returns>
    private int GetExpectedBlockLength(int blockIndex)
    {
        const int fullBlockSize = 16 * IsoBlockSize;
        var isoSize = IsoSize;
        if (isoSize == 0)
            return fullBlockSize;

        var blockStart = (long)blockIndex * fullBlockSize;
        var remaining = isoSize - blockStart;
        return remaining is > 0 and < fullBlockSize ? (int)remaining : fullBlockSize;
    }

    /// <summary>
    ///     Builds the diagnostic text for a failed block: where the block lives in the file, its
    ///     index entry, the image geometry and a preview of the stored bytes.
    /// </summary>
    /// <param name="blockIndex">Zero-based index of the failing block.</param>
    /// <param name="entry">The failing block's index entry.</param>
    /// <param name="readLength">The number of bytes read for the block.</param>
    /// <param name="inBuffer">The stored bytes, for the preview.</param>
    /// <param name="exception">The decompression failure.</param>
    private string DescribeBlockFailure(
        int blockIndex,
        IsoIndexEntry entry,
        int readLength,
        byte[] inBuffer,
        Exception exception
    )
    {
        var absoluteOffset = _psarOffset + PsarIsoOffset + entry.Offset;
        var previewLength = Math.Min(16, readLength);
        var preview = Convert.ToHexString(inBuffer.AsSpan(0, previewLength));

        return $"block {blockIndex} of {_isoIndex.Count} (disc {Index}, id {DiscId}): "
               + $"fileOffset=0x{absoluteOffset:X}, length={entry.Length}, read={readLength}, "
               + $"uncompressed={entry.Uncompressed}, "
               + $"isoSize={IsoSize}, first bytes {preview}; {exception.Message}";
    }

    /// <summary>
    ///     Extracts the entire disc ISO to the specified output stream.
    /// </summary>
    /// <param name="outputStream">The stream to write the ISO data to.</param>
    /// <param name="progress">Optional callback with bytes written so far.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    public void ExtractTo(
        Stream outputStream,
        Action<uint>? progress = null,
        CancellationToken cancellationToken = default
    )
    {
        var outBuffer = ArrayPool<byte>.Shared.Rent(16 * IsoBlockSize);
        try
        {
            uint totalWritten = 0;

            for (var i = 0; i < _isoIndex.Count; i++)
            {
                cancellationToken.ThrowIfCancellationRequested();

                // Every byte the disc declares has been written. Any index entries after this point
                // are not part of the image (padding or data an authoring tool appended to the
                // index area) and reading them would fail the extraction of a complete image.
                // When the size is unknown (0) every entry is still validated, as before.
                if (IsoSize > 0 && totalWritten >= IsoSize)
                    break;

                ReadBlock(i, outBuffer, out var bufferSize);

                // IsoSize 0 means the size is unknown, so every entry is written in full; capping
                // against it would write nothing at all and silently produce an empty BIN.
                if (IsoSize > 0 && totalWritten + bufferSize > IsoSize)
                    bufferSize = (int)(IsoSize - totalWritten);

                outputStream.Write(outBuffer, 0, bufferSize);
                totalWritten += (uint)bufferSize;

                progress?.Invoke(totalWritten);
            }

            if (IsoSize > 0 && totalWritten != IsoSize)
            {
                throw new InvalidDataException(
                    $"the indexed blocks produced {totalWritten:N0} bytes, but the ISO header declares {IsoSize:N0} bytes; the PBP is truncated or its index is corrupt."
                );
            }
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(outBuffer);
        }
    }

    /// <summary>
    ///     Extracts the disc as a BIN file and generates a companion CUE file.
    /// </summary>
    /// <param name="binPath">The path for the output BIN file.</param>
    /// <param name="cuePath">The path for the output CUE file. If null, uses binPath with .cue extension.</param>
    /// <param name="progress">Optional callback with bytes written so far.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>A <see cref="PbpError" /> indicating the result.</returns>
    public PbpError ExtractToBinCue(
        string binPath,
        string? cuePath = null,
        Action<uint>? progress = null,
        CancellationToken cancellationToken = default
    )
    {
        cuePath ??= Path.ChangeExtension(binPath, ".cue");

        try
        {
            if (
                IsSamePath(binPath, cuePath)
                || (
                    _stream is FileStream sourceFile
                    && (IsSamePath(binPath, sourceFile.Name) || IsSamePath(cuePath, sourceFile.Name))
                )
            )
            {
                PbpDiagnostics.SetDetail(
                    $"the output paths '{binPath}' and '{cuePath}' must be different from each other and from the input PBP file"
                );
                return PbpError.IoError;
            }
        }
        catch (Exception ex)
            when (ex is ArgumentException or NotSupportedException or PathTooLongException
                or IOException or System.Security.SecurityException
            )
        {
            PbpDiagnostics.SetDetail($"invalid output path: {ex.Message}");
            return PbpError.IoError;
        }

        var extractError = PbpError.None;
        try
        {
            using var binStream = File.Create(binPath);
            ExtractTo(binStream, progress, cancellationToken);
        }
        catch (EndOfStreamException)
        {
            // The index points past the end of the file: the download is truncated or incomplete.
            extractError = PbpError.TruncatedPsar;
        }
        catch (ArgumentOutOfRangeException)
        {
            // Corrupt index entry (block or length out of range).
            extractError = PbpError.CorruptFile;
        }
        catch (NotSupportedException)
        {
            // A corrupt block inflated beyond the fixed output buffer capacity.
            extractError = PbpError.CorruptFile;
        }
        catch (Exception ex)
            when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            PbpDiagnostics.SetDetail(
                $"I/O error while extracting disc {Index} to '{binPath}': {ex.Message}"
            );
            extractError = PbpError.IoError;
        }
        catch (InvalidDataException)
        {
            extractError = PbpError.DecompressionError;
        }
        catch (SharpZipBaseException)
        {
            // A block failed to inflate in the reference-compatible SharpZipLib inflater.
            extractError = PbpError.DecompressionError;
        }
        catch (IndexOutOfRangeException)
        {
            // Corrupt deflate stream surfaced as a raw array error by the Inflater.
            extractError = PbpError.DecompressionError;
        }
        catch (OperationCanceledException)
        {
            TryDeletePartial(binPath);
            throw;
        }

        if (extractError != PbpError.None)
        {
            TryDeletePartial(binPath);
            return extractError;
        }

        var cueContent = CueSheetWriter.GenerateCueSheet(Path.GetFileName(binPath), Toc);
        try
        {
            File.WriteAllText(cuePath, cueContent);
        }
        catch (Exception ex)
            when (ex is IOException or UnauthorizedAccessException or ArgumentException
                or NotSupportedException
            )
        {
            PbpDiagnostics.SetDetail($"Failed to write the cue sheet '{cuePath}': {ex.Message}");
            return PbpError.IoError;
        }

        return PbpError.None;
    }

    /// <summary>Returns true when two paths resolve to the same file location.</summary>
    /// <param name="first">First path.</param>
    /// <param name="second">Second path.</param>
    /// <returns>True when both paths resolve to the same location.</returns>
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

    /// <summary>
    ///     Deletes a partially extracted BIN file, ignoring any failure.
    /// </summary>
    /// <param name="binPath">Path of the partial BIN file.</param>
    private static void TryDeletePartial(string binPath)
    {
        try
        {
            if (File.Exists(binPath)) File.Delete(binPath);
        }
        catch
        {
            // Best-effort cleanup.
        }
    }

    /// <summary>
    ///     Decompresses one PSAR ISO block into the caller's buffer. Raw deflate (the layout used by
    ///     popstation, PSX2PSP and iPoPS) is attempted first; a stream that fails raw inflation is
    ///     retried as a zlib-wrapped stream (2-byte header plus Adler-32 trailer), as written by
    ///     authoring tools that use zlib rather than raw deflate.
    /// </summary>
    /// <remarks>
    ///     A block is complete once it has produced one full 16-sector block. Parsing stops exactly
    ///     there: a writer that flushed with <c>Z_SYNC_FLUSH</c> leaves a stream whose final deflate
    ///     block never sets BFINAL, and a writer that padded the block leaves bytes after the stream.
    ///     In both cases the bytes after the block are not part of it, and continuing to parse them
    ///     only turns harmless padding into a bogus "unknown block type"/"invalid codelength" error.
    ///     This matches the reference tools, which take the block as soon as the output is full.
    /// </remarks>
    /// <param name="compressed">The buffer holding the compressed block.</param>
    /// <param name="compressedLength">The number of valid bytes in <paramref name="compressed" />.</param>
    /// <param name="output">The buffer that receives the decompressed data.</param>
    /// <param name="expectedLength">The number of bytes this block must produce (a full 16-sector
    /// block, or the shorter length of the final block).</param>
    /// <param name="allowShortFinalBlock">True when probing the ISO size and a short block is allowed.</param>
    /// <returns>The number of bytes written to <paramref name="output" />.</returns>
    /// <exception cref="InvalidDataException">
    ///     Thrown when the block cannot be inflated as either raw deflate or a zlib stream.
    /// </exception>
    private static int DecompressBlock(
        byte[] compressed,
        int compressedLength,
        byte[] output,
        int expectedLength,
        bool allowShortFinalBlock = false
    )
    {
        if (
            TryInflate(
                compressed,
                compressedLength,
                output,
                expectedLength,
                noHeader: true,
                allowShortFinalBlock,
                out var size,
                out var rawFailure
            )
        )
            return size;

        var zlibFailure = "not attempted (stream too short)";
        if (
            compressedLength > 2
            && TryInflate(
                compressed,
                compressedLength,
                output,
                expectedLength,
                noHeader: false,
                allowShortFinalBlock,
                out size,
                out zlibFailure
            )
        )
            return size;

        // Some valid streams trip SharpZipLib's inflater (its state machine is stricter than
        // zlib's) even though the data is complete. Retry with the .NET zlib implementation:
        // it accepts a few stream shapes SharpZipLib rejects, and a block is only
        // accepted when it produces the expected output length.
        if (
            TrySystemInflate(
                compressed,
                compressedLength,
                output,
                expectedLength,
                noHeader: true,
                out size
            )
        )
            return size;

        if (
            compressedLength > 2
            && TrySystemInflate(
                compressed,
                compressedLength,
                output,
                expectedLength,
                noHeader: false,
                out size
            )
        )
            return size;

        throw new InvalidDataException(
            $"the PSAR block did not inflate as raw deflate ({rawFailure}) or as a zlib stream ({zlibFailure})."
        );
    }

    /// <summary>
    ///     Inflates one block with the .NET zlib implementation as a fallback for streams that
    ///     SharpZipLib's inflater rejects. Inflation stops as soon as one full 16-sector block has
    ///     been produced, matching <see cref="Inflate" />: bytes after the block are not parsed.
    /// </summary>
    /// <param name="compressed">The buffer holding the compressed block.</param>
    /// <param name="compressedLength">The number of valid bytes in <paramref name="compressed" />.</param>
    /// <param name="output">The buffer that receives the decompressed data.</param>
    /// <param name="expectedLength">The number of bytes this block must produce.</param>
    /// <param name="noHeader">True for raw deflate, false for a zlib-wrapped stream.</param>
    /// <param name="size">The number of bytes written when inflation succeeds.</param>
    /// <returns><see langword="true" /> when the block inflated to the expected length.</returns>
    private static bool TrySystemInflate(
        byte[] compressed,
        int compressedLength,
        byte[] output,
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
                var read = inflater.Read(output, written, expectedLength - written);
                if (read == 0) break;
                written += read;
            }
        }
        catch (Exception ex) when (ex is InvalidDataException or IOException)
        {
            // The runtime's zlib-backed stream needs a clean end-of-stream marker and throws when
            // the writer never finished the stream (Z_SYNC_FLUSH). Everything up to the throw is
            // valid output, so a block that already reached its expected size is still good.
            if (written < expectedLength) return false;
        }

        if (written != expectedLength) return false;

        size = written;
        return true;
    }

    /// <summary>
    ///     Runs one inflater over a block, converting malformed-data failures into a result so the
    ///     caller can try the other layout.
    /// </summary>
    /// <param name="compressed">The buffer holding the compressed block.</param>
    /// <param name="compressedLength">The number of valid bytes in <paramref name="compressed" />.</param>
    /// <param name="output">The buffer that receives the decompressed data.</param>
    /// <param name="expectedLength">The number of bytes this block must produce.</param>
    /// <param name="noHeader">True for raw deflate, false for a zlib-wrapped stream.</param>
    /// <param name="allowShortFinalBlock">True when a short decompressed block is acceptable during probing.</param>
    /// <param name="size">The number of bytes written when inflation succeeds.</param>
    /// <param name="error">The failure message when inflation fails.</param>
    /// <returns><see langword="true" /> when the block inflated.</returns>
    private static bool TryInflate(
        byte[] compressed,
        int compressedLength,
        byte[] output,
        int expectedLength,
        bool noHeader,
        bool allowShortFinalBlock,
        out int size,
        out string error
    )
    {
        try
        {
            size = Inflate(
                compressed,
                compressedLength,
                output,
                expectedLength,
                noHeader,
                allowShortFinalBlock
            );
            error = string.Empty;
            return true;
        }
        catch (Exception ex) when (ex is SharpZipBaseException or InvalidDataException)
        {
            size = 0;
            error = ex.Message;
            return false;
        }
    }

    /// <summary>
    ///     Inflates one block with SharpZipLib's raw inflater, bounded to the expected output length.
    ///     The stream wrapper is deliberately not used: it reports a stream whose final block never
    ///     sets BFINAL as "Unexpected EOF" even though every byte has been decoded. Inflation stops
    ///     the moment the expected block is full; a stream that ends before then is rejected so a
    ///     short block can never shift every later block in the extracted image.
    /// </summary>
    /// <param name="compressed">The buffer holding the compressed block.</param>
    /// <param name="compressedLength">The number of valid bytes in <paramref name="compressed" />.</param>
    /// <param name="output">The buffer that receives the decompressed data.</param>
    /// <param name="expectedLength">The number of bytes this block must produce.</param>
    /// <param name="noHeader">True for raw deflate, false for a zlib-wrapped stream.</param>
    /// <param name="allowShortFinalBlock">True when a short decompressed block is acceptable during probing.</param>
    /// <returns>The number of bytes written to <paramref name="output" />.</returns>
    private static int Inflate(
        byte[] compressed,
        int compressedLength,
        byte[] output,
        int expectedLength,
        bool noHeader,
        bool allowShortFinalBlock = false
    )
    {
        var inflater = new Inflater(noHeader);
        inflater.SetInput(compressed, 0, compressedLength);

        var written = 0;

        try
        {
            while (written < expectedLength)
            {
                var read = inflater.Inflate(output, written, expectedLength - written);
                if (read == 0)
                    break;

                written += read;
            }

            // The expected block is complete regardless of what follows in the input: trailing
            // padding, the next entry's stream, or a final deflate block that never set BFINAL
            // because the writer flushed with Z_SYNC_FLUSH. Parsing past this point would reject
            // valid blocks.
            if (written == expectedLength)
                return written;

            if (inflater.IsNeedingDictionary)
                throw new InvalidDataException("the deflate stream needs a preset dictionary.");

            if (allowShortFinalBlock && written > 0 && inflater.IsFinished)
                return written;

            throw new InvalidDataException(
                $"the deflate stream produced only {written:N0} of {expectedLength:N0} bytes."
            );
        }
        catch (IndexOutOfRangeException ex)
        {
            // A malformed deflate stream can drive SharpZipLib's Inflater into a raw
            // IndexOutOfRangeException instead of its own exception type. Normalize it so
            // callers classify the failure as decompression data rather than an app bug.
            throw new InvalidDataException(
                $"the deflate stream is malformed ({ex.Message}).",
                ex
            );
        }
    }

    /// <summary>
    ///     Converts a binary-coded decimal byte (two nibbles, each 0-9) to its decimal value. The
    ///     PSAR TOC stores track numbers and MSF addresses in BCD.
    /// </summary>
    /// <param name="value">The BCD-encoded byte.</param>
    /// <returns>The decoded decimal value.</returns>
    private static int FromBinaryDecimal(byte value)
    {
        var ones = value % 16;
        var tens = value / 16;
        return tens * 10 + ones;
    }

    /// <summary>
    ///     One parsed entry of the ISO block index: where the block's data lives inside the ISO data
    ///     area, how many bytes it occupies, and whether it is stored uncompressed.
    /// </summary>
    private sealed class IsoIndexEntry
    {
        /// <summary>
        ///     The block data offset relative to the start of the PSAR ISO data area
        ///     (PSAR+0x100000).
        /// </summary>
        public uint Offset { get; init; }

        /// <summary>
        ///     The stored length of the block in bytes: either the compressed stream length or, for
        ///     stored blocks, the raw 16-sector block size.
        /// </summary>
        public int Length { get; init; }

        /// <summary>
        ///     Flag bit 0 from the index entry: the block is stored uncompressed.
        /// </summary>
        public bool Uncompressed { get; init; }
    }
}
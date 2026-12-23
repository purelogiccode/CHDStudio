using System.Globalization;
using CHDSharp;
using CHDSharp.Models;
using CHDSharp.Utils;
using CHDStudio.Models;
using CHDStudio.Utilities;

namespace CHDStudio.Services;

/// <summary>
///     Random-access inspection session over one opened CHD: CD/GD-ROM sector and frame reads,
///     track-addressed validation, TOC export, hunk details and cache/preload configuration.
///     Not thread-safe: callers must serialize access.
/// </summary>
internal sealed class ChdInspectionService : IDisposable
{
    /// <summary>Number of hunks pre-decompressed in the background by the inspection reader.</summary>
    private const int ReadAheadHunks = 4;

    /// <summary>Path of the opened CHD file.</summary>
    private readonly string _path;

    /// <summary>Opened CHDSharp reader.</summary>
    private readonly ChdFile _chd;

    /// <summary>Compressed file length in bytes.</summary>
    private readonly long _fileLength;

    /// <summary>True after <see cref="Dispose" /> has run.</summary>
    private bool _disposed;

    /// <summary>True once the compressed CHD has been loaded into memory.</summary>
    private bool _isPrecached;

    /// <summary>
    ///     Initializes a new instance of the <see cref="ChdInspectionService" /> class.
    /// </summary>
    /// <param name="path">Path of the opened CHD file.</param>
    /// <param name="chd">Opened CHDSharp reader.</param>
    /// <param name="fileLength">Compressed file length in bytes.</param>
    private ChdInspectionService(string path, ChdFile chd, long fileLength)
    {
        _path = path;
        _chd = chd;
        _fileLength = fileLength;
        PreloadStatus = "disabled";
        CacheStatus = string.Empty;
    }

    /// <summary>Gets the path of the opened CHD.</summary>
    internal string Path => _path;

    /// <summary>Gets the CHD format version.</summary>
    internal uint Version => _chd.Version;

    /// <summary>Gets the decompressed image size in bytes.</summary>
    internal ulong TotalBytes => _chd.TotalBytes;

    /// <summary>Gets the hunk size in bytes.</summary>
    internal uint HunkBytes => _chd.HunkBytes;

    /// <summary>Gets the number of hunks in the image.</summary>
    internal uint HunkCount => _chd.HunkCount;

    /// <summary>Gets the unit size in bytes.</summary>
    internal uint UnitBytes => _chd.UnitBytes;

    /// <summary>Gets a value indicating whether this is a CD-ROM image.</summary>
    internal bool IsCd => _chd.IsCd;

    /// <summary>Gets a value indicating whether this is a GD-ROM image.</summary>
    internal bool IsGdRom => _chd.IsGdRom;

    /// <summary>Gets the CD/GD-ROM track table, or null for non-disc images.</summary>
    internal IReadOnlyList<ChdTrackInfo>? Tracks => _chd.Tracks;

    /// <summary>Gets the largest valid LBA, or -1 for non-disc images.</summary>
    internal long MaxLba => ChdTrackAddressing.GetMaxLba(_chd);

    /// <summary>Gets the number of decompressed hunks retained by the LRU cache.</summary>
    internal int CacheHunks => _chd.CacheSize;

    /// <summary>Gets the memory budget of the decompressed-hunk cache in bytes.</summary>
    internal long CacheBudgetBytes => _chd.MemoryBudget;

    /// <summary>Gets a value indicating whether the compressed CHD is loaded into memory.</summary>
    internal bool IsPrecached => _isPrecached;

    /// <summary>Gets the human-readable preload status, including fallback reasons.</summary>
    internal string PreloadStatus { get; private set; }

    /// <summary>Gets the combined cache and preload status text.</summary>
    internal string CacheStatus { get; private set; }

    /// <summary>Gets the options last applied to this session.</summary>
    internal ChdInspectionOptions Options { get; private set; } = new();

    /// <summary>
    ///     Opens a CHD for inspection and applies the supplied cache and preload options.
    /// </summary>
    /// <param name="chdPath">Path of the CHD file.</param>
    /// <param name="parentPath">Optional parent CHD for a differential child image.</param>
    /// <param name="options">Cache and preload options, or null for defaults.</param>
    /// <param name="error">Receives the failure reason when the image cannot be opened.</param>
    /// <returns>The opened inspection service, or null on failure.</returns>
    internal static ChdInspectionService? TryOpen(
        string chdPath,
        string? parentPath,
        ChdInspectionOptions? options,
        out string? error
    )
    {
        error = null;
        if (string.IsNullOrWhiteSpace(chdPath))
        {
            error = "No CHD path was supplied.";
            return null;
        }

        var openError = ChdFile.Open(chdPath, parentPath, out var chd);
        if (openError != ChdError.Chderrnone || chd is null)
        {
            error =
                openError == ChdError.Chderrfilenotfound
                    ? $"The CHD file does not exist: '{chdPath}'."
                    : $"Cannot open CHD '{System.IO.Path.GetFileName(chdPath)}' ({openError.GetMessage()}).";
            chd?.Dispose();
            return null;
        }

        long fileLength;
        try
        {
            fileLength = new FileInfo(chdPath).Length;
        }
        catch (Exception ex)
            when (ex
                    is IOException
                        or UnauthorizedAccessException
                        or ArgumentException
                        or NotSupportedException
            )
        {
            fileLength = 0;
        }

        var service = new ChdInspectionService(chdPath, chd, fileLength);
        try
        {
            service.ApplyOptions(options ?? new ChdInspectionOptions());
            return service;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            chd.Dispose();
            error = ex.Message;
            return null;
        }
    }

    /// <summary>
    ///     Applies cache and preload settings to the open reader, falling back to normal file
    ///     reads when the compressed image exceeds the configured preload limit.
    /// </summary>
    /// <param name="options">New cache and preload options.</param>
    /// <returns>The resulting combined status text.</returns>
    internal string ApplyOptions(ChdInspectionOptions options)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentNullException.ThrowIfNull(options);

        Options = options;
        _chd.ConfigureCache(options.CacheHunks);
        _chd.ConfigureReadAhead(ReadAheadHunks);

        if (options.PreloadInMemory)
        {
            if (_isPrecached)
            {
                PreloadStatus = $"precached ({FormatBytes((ulong)_fileLength)})";
            }
            else
            {
                var error = _chd.Precache(options.MaxPreloadBytes);
                if (error == ChdError.Chderrnone)
                {
                    _isPrecached = true;
                    PreloadStatus = $"precached ({FormatBytes((ulong)_fileLength)})";
                }
                else if (error == ChdError.Chderroutofmemory)
                {
                    PreloadStatus =
                        $"preload skipped: file is {FormatBytes((ulong)_fileLength)}, above the {FormatBytes((ulong)options.MaxPreloadBytes)} limit; using normal reads";
                }
                else
                {
                    PreloadStatus = $"preload failed ({error.GetMessage()}); using normal reads";
                }
            }
        }
        else if (_isPrecached)
        {
            PreloadStatus = "precached (already loaded; reopen the image to release)";
        }
        else
        {
            PreloadStatus = "disabled";
        }

        CacheStatus =
            $"cache {_chd.CacheSize.ToString(CultureInfo.InvariantCulture)} hunk(s) ({FormatBytes((ulong)_chd.MemoryBudget)}); {PreloadStatus}";
        return CacheStatus;
    }

    /// <summary>
    ///     Validates an LBA against the CD/GD-ROM image bounds and track table.
    /// </summary>
    /// <param name="lba">Logical block address to validate.</param>
    /// <param name="track">Receives the containing track on success.</param>
    /// <param name="error">Receives a user-facing error, or null on success.</param>
    /// <returns>True when the LBA is valid.</returns>
    internal bool TryValidateLba(long lba, out ChdTrackInfo? track, out string? error)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        return ChdTrackAddressing.ValidateLba(_chd, lba, out track, out error);
    }

    /// <summary>Reads the 2352-byte sector at an LBA.</summary>
    /// <param name="lba">Logical block address.</param>
    /// <param name="data">Receives the 2352-byte sector on success.</param>
    /// <param name="error">Receives a user-facing error, or null on success.</param>
    /// <returns>True when the sector was read.</returns>
    internal bool TryReadSector(uint lba, out byte[] data, out string? error)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        data = [];
        if (!TryValidateLba(lba, out _, out error))
            return false;

        var buffer = new byte[2352];
        _chd.FlushReadAhead();
        var readError = _chd.ReadSector(lba, buffer);
        if (readError != ChdError.Chderrnone)
        {
            error = $"Sector read failed at LBA {lba}: {readError.GetMessage()} ({readError}).";
            return false;
        }

        data = buffer;
        error = null;
        return true;
    }

    /// <summary>Reads the 2352-byte sector at a BCD MSF address.</summary>
    /// <param name="m">Minutes, BCD-encoded.</param>
    /// <param name="s">Seconds, BCD-encoded.</param>
    /// <param name="f">Frames, BCD-encoded.</param>
    /// <param name="data">Receives the 2352-byte sector on success.</param>
    /// <param name="error">Receives a user-facing error, or null on success.</param>
    /// <returns>True when the sector was read.</returns>
    internal bool TryReadSectorMsf(byte m, byte s, byte f, out byte[] data, out string? error)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        data = [];
        int lba;
        try
        {
            lba = CdRomAddress.MsfToLba(m, s, f);
        }
        catch (ArgumentOutOfRangeException ex)
        {
            error = $"The MSF address is not valid BCD: {ex.Message}";
            return false;
        }

        if (lba < 0)
        {
            error = "The MSF address precedes 00:02:00 (LBA 0).";
            return false;
        }

        if (!TryValidateLba(lba, out _, out error))
            return false;

        var buffer = new byte[2352];
        _chd.FlushReadAhead();
        var readError = _chd.ReadSectorMsf(m, s, f, buffer);
        if (readError != ChdError.Chderrnone)
        {
            error =
                $"Sector read failed at MSF {m:X2}:{s:X2}:{f:X2}: {readError.GetMessage()} ({readError}).";
            return false;
        }

        data = buffer;
        error = null;
        return true;
    }

    /// <summary>Reads the full 2448-byte frame (sector data plus subcode) at an LBA.</summary>
    /// <param name="lba">Logical block address.</param>
    /// <param name="data">Receives the full frame on success.</param>
    /// <param name="error">Receives a user-facing error, or null on success.</param>
    /// <returns>True when the frame was read.</returns>
    internal bool TryReadFrame(uint lba, out byte[] data, out string? error)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        data = [];
        if (!TryValidateLba(lba, out _, out error))
            return false;

        var frameSize = checked((int)UnitBytes);
        var buffer = new byte[frameSize];
        _chd.FlushReadAhead();
        var readError = _chd.ReadFrame(lba, buffer);
        if (readError != ChdError.Chderrnone)
        {
            error = $"Frame read failed at LBA {lba}: {readError.GetMessage()} ({readError}).";
            return false;
        }

        data = buffer;
        error = null;
        return true;
    }

    /// <summary>Reads either the 2352-byte sector or the full 2448-byte frame at an LBA.</summary>
    /// <param name="lba">Logical block address.</param>
    /// <param name="rawFrame">True to read the full raw frame including subcode.</param>
    /// <param name="data">Receives the read bytes on success.</param>
    /// <param name="error">Receives a user-facing error, or null on success.</param>
    /// <returns>True when the data was read.</returns>
    internal bool TryReadDisc(uint lba, bool rawFrame, out byte[] data, out string? error)
    {
        return rawFrame
            ? TryReadFrame(lba, out data, out error)
            : TryReadSector(lba, out data, out error);
    }

    /// <summary>Exports the human-readable TOC summary.</summary>
    /// <returns>The TOC summary text.</returns>
    internal string ExportToc()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        return _chd.ExportToc();
    }

    /// <summary>Generates cdrdao TOC file contents referencing a binary file name.</summary>
    /// <param name="binFileName">Binary data file name quoted in DATAFILE lines.</param>
    /// <returns>The TOC descriptor text.</returns>
    internal string GenerateTocFileContents(string binFileName)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        return _chd.GenerateTocFileContents(binFileName);
    }

    /// <summary>Returns block-map details for one hunk.</summary>
    /// <param name="hunkIndex">Zero-based hunk index.</param>
    /// <returns>The hunk details.</returns>
    /// <exception cref="ArgumentOutOfRangeException">The hunk index is outside the image.</exception>
    internal ChdHunkDetails GetHunkDetails(uint hunkIndex)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (hunkIndex >= HunkCount)
            throw new ArgumentOutOfRangeException(nameof(hunkIndex));

        var mapType = _chd.GetHunkCompressionType(hunkIndex);
        var compressedLength = _chd.GetHunkCompressedLength(hunkIndex);
        var codecName = _chd.GetHunkCodecName(hunkIndex);
        var offset = (ulong)hunkIndex * HunkBytes;
        var remaining = offset >= TotalBytes ? 0UL : TotalBytes - offset;
        var rawLength = (uint)Math.Min(HunkBytes, remaining);
        return new ChdHunkDetails(hunkIndex, mapType, codecName, rawLength, compressedLength);
    }

    /// <summary>Reads the raw on-disk bytes of one hunk without decompression.</summary>
    /// <param name="hunkIndex">Zero-based hunk index.</param>
    /// <returns>The stored bytes, or null when the hunk has no on-disk data.</returns>
    /// <exception cref="ArgumentOutOfRangeException">The hunk index is outside the image.</exception>
    internal byte[]? ReadRawHunk(uint hunkIndex)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (hunkIndex >= HunkCount)
            throw new ArgumentOutOfRangeException(nameof(hunkIndex));

        _chd.FlushReadAhead();
        return _chd.ReadRawHunk(hunkIndex);
    }

    /// <inheritdoc />
    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;
        _chd.Dispose();
    }

    /// <summary>Formats a byte count with the Explorer size formatter.</summary>
    /// <param name="bytes">The byte count.</param>
    /// <returns>The formatted size.</returns>
    private static string FormatBytes(ulong bytes)
    {
        return ChdExplorerItem.FormatSize(bytes);
    }
}

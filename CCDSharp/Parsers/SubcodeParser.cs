namespace CCDSharp.Parsers;

/// <summary>
///     Provides access to subchannel data from CloneCD .sub files.
///     Each sector has 96 bytes of subchannel data (P, Q, R, S, T, U, V, W channels).
/// </summary>
public sealed class SubcodeParser : IDisposable
{
    /// <summary>
    ///     Size of subchannel data per sector (96 bytes).
    /// </summary>
    public const int SubchannelSize = 96;

    private readonly bool _ownsStream;

    /// <summary>
    ///     Initializes a new SubcodeParser from a file path.
    /// </summary>
    /// <param name="subFilePath">Path to the .sub file.</param>
    public SubcodeParser(string subFilePath)
    {
        if (!File.Exists(subFilePath))
            throw new FileNotFoundException("SUB file not found.", subFilePath);

        BaseStream = new FileStream(subFilePath, FileMode.Open, FileAccess.Read, FileShare.Read);
        _ownsStream = true;
    }

    /// <summary>
    ///     Initializes a new SubcodeParser from an existing stream.
    /// </summary>
    /// <param name="stream">The stream containing subchannel data.</param>
    /// <param name="ownsStream">Whether the parser owns the stream (disposes it when done).</param>
    public SubcodeParser(Stream stream, bool ownsStream = false)
    {
        BaseStream = stream ?? throw new ArgumentNullException(nameof(stream));
        _ownsStream = ownsStream;
    }

    /// <summary>
    ///     Gets the total number of sectors in the subchannel file.
    /// </summary>
    public long SectorCount => BaseStream.Length / SubchannelSize;

    /// <summary>
    ///     Gets the raw stream for sequential reading.
    /// </summary>
    private Stream BaseStream { get; }

    /// <summary>
    ///     Disposes the underlying stream when this parser owns it.
    /// </summary>
    public void Dispose()
    {
        if (_ownsStream)
            BaseStream.Dispose();
    }

    /// <summary>
    ///     Reads subchannel data for a specific sector.
    /// </summary>
    /// <param name="sectorIndex">The zero-based sector index.</param>
    /// <returns>A 96-byte array of subchannel data, or null if the sector is out of range.</returns>
    public byte[]? ReadSubchannel(long sectorIndex)
    {
        if (sectorIndex < 0) return null;

        var length = BaseStream.Length;
        if (length < SubchannelSize || sectorIndex >= length / SubchannelSize) return null;

        var offset = sectorIndex * SubchannelSize;
        var data = new byte[SubchannelSize];
        BaseStream.Seek(offset, SeekOrigin.Begin);
        return ReadFully(data) ? data : null;
    }

    /// <summary>
    ///     Reads subchannel data for a range of sectors.
    /// </summary>
    /// <param name="startSector">The zero-based start sector index.</param>
    /// <param name="count">Number of sectors to read.</param>
    /// <returns>A list of 96-byte arrays. May be shorter than count if end of file is reached.</returns>
    public IList<byte[]> ReadSubchannels(long startSector, int count)
    {
        if (startSector < 0 || count <= 0) return [];

        var length = BaseStream.Length;
        if (length < SubchannelSize || startSector >= length / SubchannelSize) return [];

        var available = length / SubchannelSize - startSector;
        var capacity = (int)Math.Min(count, available);
        var result = new List<byte[]>(capacity);
        var offset = startSector * SubchannelSize;

        BaseStream.Seek(offset, SeekOrigin.Begin);

        for (var i = 0; i < count; i++)
        {
            var data = new byte[SubchannelSize];
            if (!ReadFully(data)) break;

            result.Add(data);
        }

        return result;
    }

    /// <summary>
    ///     Fills <paramref name="buffer" /> from the underlying stream, returning false when the
    ///     stream ends before the buffer is full.
    /// </summary>
    /// <param name="buffer">Buffer to fill.</param>
    private bool ReadFully(byte[] buffer)
    {
        var totalRead = 0;
        while (totalRead < buffer.Length)
        {
            var read = BaseStream.Read(buffer, totalRead, buffer.Length - totalRead);
            if (read == 0) return false;

            totalRead += read;
        }

        return true;
    }
}
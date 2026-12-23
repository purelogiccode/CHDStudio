using CHDStudio.Models;
using CHDStudio.Utilities;
using VideoGameFileSystemParser.Models;
using VideoGameFileSystemParser.Parsers;

namespace CHDStudio.Services;

/// <summary>
///     UI-agnostic explorer over one CHD image. The image is opened with CHDSharp through
///     VideoGameFileSystemParser and parsed once with the selected console file system parser;
///     directory listings and file reads are then served from that parsed tree. Not thread-safe:
///     callers must serialize access (the Explorer tab leases the service for every operation).
/// </summary>
internal sealed class ChdExplorerService : IDisposable
{
    private const int CopyBufferSize = 256 * 1024;

    private readonly ChdContainer _container;
    private readonly ChdInspectionService? _inspection;
    private bool _disposed;

    /// <summary>
    ///     Initializes a new instance of the <see cref="ChdExplorerService" /> class.
    /// </summary>
    /// <param name="container">The parsed container backing this explorer.</param>
    /// <param name="infoReport">The pre-built Image Info report for the CHD.</param>
    /// <param name="inspection">The random-access inspection session, or null when unavailable.</param>
    /// <param name="inspectionError">The reason inspection could not be opened, or null.</param>
    private ChdExplorerService(
        ChdContainer container,
        string infoReport,
        ChdInspectionService? inspection,
        string? inspectionError
    )
    {
        _container = container;
        InfoReport = infoReport;
        _inspection = inspection;
        InspectionError = inspectionError;
    }

    /// <summary>
    ///     Gets the Image Info report (header, metadata, tracks, hunk codecs) for the open image.
    /// </summary>
    internal string InfoReport { get; }

    /// <summary>
    ///     Gets the random-access inspection session for the open image, or null when unavailable.
    /// </summary>
    internal ChdInspectionService? Inspection => _inspection;

    /// <summary>
    ///     Gets the reason the inspection session could not be opened, or null.
    /// </summary>
    internal string? InspectionError { get; }

    /// <summary>
    ///     Gets the cache and preload status text for the open image.
    /// </summary>
    internal string CacheStatus => _inspection?.CacheStatus ?? "inspection unavailable";

    /// <summary>
    ///     Gets the volume label reported by the parsed file system.
    /// </summary>
    internal string VolumeName => _container.VolumeName;

    /// <summary>
    ///     Gets the size of the parsed volume in bytes.
    /// </summary>
    internal ulong VolumeSize => _container.VolumeSize;

    /// <summary>
    ///     Gets the console type the image was parsed as.
    /// </summary>
    internal ConsoleType ConsoleType => _container.ConsoleType;

    /// <summary>
    ///     Opens a CHD image and parses it with the given console parser.
    /// </summary>
    /// <param name="chdPath">Path of the CHD image to open.</param>
    /// <param name="consoleType">The file system parser to use.</param>
    /// <param name="error">Receives the failure reason when the image cannot be parsed.</param>
    /// <returns>The opened explorer, or <see langword="null" /> when parsing fails.</returns>
    internal static ChdExplorerService? TryOpen(
        string chdPath,
        ConsoleType consoleType,
        out string? error
    )
    {
        return TryOpen(chdPath, consoleType, null, out error);
    }

    /// <summary>
    ///     Opens a CHD image with the given parser and inspection cache/preload options.
    /// </summary>
    /// <param name="chdPath">Path of the CHD image to open.</param>
    /// <param name="consoleType">The file system parser to use.</param>
    /// <param name="inspectionOptions">Cache and preload options, or null for defaults.</param>
    /// <param name="error">Receives the failure reason when the image cannot be parsed.</param>
    /// <returns>The opened explorer, or <see langword="null" /> when parsing fails.</returns>
    internal static ChdExplorerService? TryOpen(
        string chdPath,
        ConsoleType consoleType,
        ChdInspectionOptions? inspectionOptions,
        out string? error
    )
    {
        ChdContainer? container = null;
        try
        {
            container = new ChdContainer(chdPath);
            if (!container.MountAndParse(consoleType))
            {
                container.Dispose();
                error = "the file system could not be parsed";
                return null;
            }

            error = null;

            // The info report is best-effort: an unreadable header must not stop the explorer.
            string infoReport;
            try
            {
                infoReport = ChdInfoReport.Build(chdPath);
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                infoReport = $"Image info unavailable: {ex.Message}";
            }

            ChdInspectionService? inspection = null;
            string? inspectionError;
            try
            {
                inspection = ChdInspectionService.TryOpen(
                    chdPath,
                    null,
                    inspectionOptions,
                    out inspectionError
                );
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                inspectionError = ex.Message;
            }

            return new ChdExplorerService(container, infoReport, inspection, inspectionError);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            if (container is not null) container.Dispose();
            error = ex.Message;
            return null;
        }
    }

    /// <summary>
    ///     Lists the direct children of a directory inside the image.
    /// </summary>
    /// <param name="internalPath">Directory path inside the image (<c>"\"</c> or <c>"/"</c> for the root).</param>
    /// <returns>The entries directly inside the directory.</returns>
    internal IReadOnlyList<FileEntry> ListDirectory(string internalPath)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        return _container.ListDirectory(internalPath).ToList();
    }

    /// <summary>
    ///     Extracts a file or directory (recursively) from the image to a local directory.
    /// </summary>
    /// <param name="entry">The entry to extract.</param>
    /// <param name="destinationDirectory">Local directory that receives the extracted entry.</param>
    /// <param name="progress">Receives the extraction progress as a 0-1 fraction, when supplied.</param>
    /// <param name="token">Cancellation token checked between read operations.</param>
    /// <returns>The local path the entry was extracted to.</returns>
    internal string ExtractEntry(
        FileEntry entry,
        string destinationDirectory,
        IProgress<double>? progress,
        CancellationToken token
    )
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        var destinationPath = Path.Combine(destinationDirectory, SanitizeName(entry.Name));
        var stagingPath = destinationPath + "." + Guid.NewGuid().ToString("N") + ".part";

        try
        {
            if (entry.IsDirectory)
            {
                var total = GetDirectorySize(entry, token);
                var copied = 0UL;
                ExtractDirectory(entry, stagingPath, total, ref copied, progress, token);

                // When nothing occupies the destination, the whole staged directory is renamed
                // into place in one step. Merging file by file into an existing directory can
                // leave it half-modified when a later file fails, which the staging was meant to
                // prevent.
                if (Directory.Exists(destinationPath))
                {
                    MoveDirectoryContents(stagingPath, destinationPath);
                    TryDeletePath(stagingPath);
                }
                else
                {
                    Directory.Move(stagingPath, destinationPath);
                }
            }
            else
            {
                var copied = 0UL;
                ExtractFile(entry, stagingPath, entry.Size, ref copied, progress, token);
                File.Move(stagingPath, destinationPath, true);
            }
        }
        catch
        {
            TryDeletePath(stagingPath);
            throw;
        }

        return destinationPath;
    }

    /// <inheritdoc />
    public void Dispose()
    {
        if (_disposed) return;

        _disposed = true;
        _inspection?.Dispose();
        _container.Dispose();
    }

    /// <summary>
    ///     Validates an entry name from the image before it is used as a local file name.
    /// </summary>
    /// <param name="name">The raw entry name.</param>
    /// <returns>The trimmed, safe name.</returns>
    /// <exception cref="InvalidDataException">Thrown when the name could escape the destination directory.</exception>
    private static string SanitizeName(string name)
    {
        var trimmed = name.Trim();
        if (
            trimmed.Length == 0
            || trimmed is "." or ".."
            || trimmed.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0
            || trimmed.Contains('/')
            || trimmed.Contains('\\')
        )
        {
            throw new InvalidDataException($"The image contains an unsafe entry name: '{name}'.");
        }

        return trimmed;
    }

    /// <summary>
    ///     Recursively sums the sizes of all files inside a directory entry.
    /// </summary>
    /// <param name="entry">The directory entry to measure.</param>
    /// <param name="token">Cancellation token checked between listing operations.</param>
    /// <returns>The total size in bytes.</returns>
    private ulong GetDirectorySize(FileEntry entry, CancellationToken token)
    {
        var size = 0UL;
        foreach (var child in _container.ListDirectory(entry.FullPath))
        {
            token.ThrowIfCancellationRequested();
            size += child.IsDirectory ? GetDirectorySize(child, token) : child.Size;
        }

        return size;
    }

    /// <summary>
    ///     Extracts a directory entry recursively.
    /// </summary>
    /// <param name="entry">The directory entry to extract.</param>
    /// <param name="destinationPath">Local directory to create.</param>
    /// <param name="total">Total bytes of the whole extraction, for progress reporting.</param>
    /// <param name="copied">Running byte count shared across the recursion.</param>
    /// <param name="progress">Receives the extraction progress as a 0-1 fraction, when supplied.</param>
    /// <param name="token">Cancellation token checked between operations.</param>
    private void ExtractDirectory(
        FileEntry entry,
        string destinationPath,
        ulong total,
        ref ulong copied,
        IProgress<double>? progress,
        CancellationToken token
    )
    {
        token.ThrowIfCancellationRequested();
        Directory.CreateDirectory(destinationPath);

        foreach (var child in _container.ListDirectory(entry.FullPath))
        {
            var childPath = Path.Combine(destinationPath, SanitizeName(child.Name));
            if (child.IsDirectory)
            {
                ExtractDirectory(child, childPath, total, ref copied, progress, token);
            }
            else
            {
                ExtractFile(child, childPath, total, ref copied, progress, token);
            }
        }
    }

    /// <summary>
    ///     Extracts a single file entry in chunks.
    /// </summary>
    /// <param name="entry">The file entry to extract.</param>
    /// <param name="destinationPath">Local file path to create.</param>
    /// <param name="total">Total bytes of the whole extraction, for progress reporting.</param>
    /// <param name="copied">Running byte count shared across the recursion.</param>
    /// <param name="progress">Receives the extraction progress as a 0-1 fraction, when supplied.</param>
    /// <param name="token">Cancellation token checked between read operations.</param>
    private void ExtractFile(
        FileEntry entry,
        string destinationPath,
        ulong total,
        ref ulong copied,
        IProgress<double>? progress,
        CancellationToken token
    )
    {
        token.ThrowIfCancellationRequested();
        var buffer = new byte[CopyBufferSize];
        using var output = File.Create(destinationPath);

        var offset = 0UL;
        while (offset < entry.Size)
        {
            token.ThrowIfCancellationRequested();
            var remaining = entry.Size - offset;
            var toRead = (int)Math.Min((ulong)buffer.Length, remaining);
            var read = _container.ReadFile(entry, offset, buffer, 0, toRead);
            if (read <= 0) break;

            output.Write(buffer, 0, read);
            offset += (ulong)read;
            copied += (ulong)read;

            if (progress is not null && total > 0)
            {
                progress.Report(Math.Min(1.0, (double)copied / total));
            }
        }

        if (offset < entry.Size)
        {
            throw new InvalidDataException(
                DescribeShortRead(entry, offset, _container.VolumeSize)
            );
        }
    }

    /// <summary>
    ///     Builds the error for an entry whose data ended before its declared size. A zero-byte read
    ///     usually means the entry table points at a sector the image cannot provide (a truncated
    ///     or damaged CHD, or a file system parser that does not match the disc), so the message
    ///     names the entry's location instead of only the byte counts.
    /// </summary>
    /// <param name="entry">The entry that could not be read completely.</param>
    /// <param name="readBytes">The number of bytes that were read before the data ended.</param>
    /// <param name="volumeBytes">Total size of the CHD's decompressed image, for context.</param>
    /// <returns>A user-facing description of the failure.</returns>
    internal static string DescribeShortRead(FileEntry entry, ulong readBytes, ulong volumeBytes)
    {
        var location =
            $"entry LBA {entry.Lba}, size {entry.Size} bytes, image size {volumeBytes} bytes";

        return readBytes == 0
            ? $"The image returned no data for '{entry.Name}' ({location}). The file system entry points outside the data the CHD can provide, which usually means the image is truncated or damaged, or the selected console type does not match the disc. Try another file system parser, or verify the CHD."
            : $"Unexpected end of data while extracting '{entry.Name}': expected {entry.Size} bytes, got {readBytes} ({location}). The CHD is truncated or damaged.";
    }

    /// <summary>
    ///     Moves every file from a staged directory into the destination, replacing same-named files
    ///     and merging subdirectories.
    /// </summary>
    /// <param name="sourceDirectory">The staged directory to move from.</param>
    /// <param name="destinationDirectory">The destination directory to move into.</param>
    private static void MoveDirectoryContents(string sourceDirectory, string destinationDirectory)
    {
        Directory.CreateDirectory(destinationDirectory);

        foreach (var file in Directory.GetFiles(sourceDirectory))
        {
            var targetPath = Path.Combine(destinationDirectory, Path.GetFileName(file));
            File.Move(file, targetPath, true);
        }

        foreach (var directory in Directory.GetDirectories(sourceDirectory))
        {
            MoveDirectoryContents(
                directory,
                Path.Combine(destinationDirectory, Path.GetFileName(directory))
            );
        }
    }

    /// <summary>
    ///     Deletes a staged file or directory, ignoring any failure.
    /// </summary>
    /// <param name="path">Path to delete.</param>
    private static void TryDeletePath(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
            else if (Directory.Exists(path))
            {
                Directory.Delete(path, true);
            }
        }
        catch
        {
            // Best-effort cleanup.
        }
    }
}
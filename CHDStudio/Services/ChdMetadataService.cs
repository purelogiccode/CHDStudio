using System.Globalization;
using System.Text;
using CHDSharp;
using CHDSharp.Models;
using CHDStudio.Models;

namespace CHDStudio.Services;

/// <summary>
///     Reads and edits CHD metadata through CHDSharp. Every edit uses the library's atomic
///     metadata rewrite, which updates only the metadata chain and recomputes the combined SHA-1
///     for V4/V5 while leaving the compression map and image data untouched.
/// </summary>
internal static class ChdMetadataService
{
    /// <summary>
    ///     Maximum metadata payload size accepted by CHDSharp's metadata reader (64 KiB).
    /// </summary>
    internal const int MaxEntryBytes = 64 * 1024;

    /// <summary>
    ///     Loads a metadata snapshot for <paramref name="chdPath" />.
    /// </summary>
    /// <param name="chdPath">Path of the CHD file.</param>
    /// <returns>The metadata snapshot.</returns>
    /// <exception cref="InvalidDataException">The CHD cannot be opened.</exception>
    internal static ChdMetadataSnapshot Load(string chdPath)
    {
        ArgumentException.ThrowIfNullOrEmpty(chdPath);

        var error = ChdFile.Open(chdPath, out var chd);
        if (error != ChdError.Chderrnone || chd is null)
            throw new InvalidDataException(DescribeOpenError(error));

        using (chd)
        {
            var entries = new List<ChdMetadataEntryItem>();
            var occurrences = new Dictionary<string, uint>(StringComparer.Ordinal);
            foreach (var metadata in chd.Metadata)
            {
                occurrences.TryGetValue(metadata.Tag, out var index);
                entries.Add(ChdMetadataEntryItem.FromEntry(metadata, index));
                occurrences[metadata.Tag] = index + 1;
            }

            return new ChdMetadataSnapshot(chd.Version, chd.Version >= 3, entries);
        }
    }

    /// <summary>
    ///     Adds or replaces a metadata entry at occurrence <paramref name="index" />. Passing the
    ///     number of existing entries with the tag appends a new entry.
    /// </summary>
    /// <param name="chdPath">Path of the CHD file.</param>
    /// <param name="tag">Four-character printable ASCII tag.</param>
    /// <param name="data">Raw metadata payload (up to 64 KiB).</param>
    /// <param name="index">Zero-based occurrence index of the tag.</param>
    /// <param name="checksummed">True to include the entry in the combined SHA-1.</param>
    /// <exception cref="ArgumentException">The tag or payload is invalid.</exception>
    /// <exception cref="InvalidDataException">The entry could not be written.</exception>
    internal static void SetEntry(
        string chdPath,
        string tag,
        byte[] data,
        uint index,
        bool checksummed
    )
    {
        ArgumentException.ThrowIfNullOrEmpty(chdPath);
        ArgumentNullException.ThrowIfNull(data);
        if (!TryValidateTag(tag, out var tagError))
            throw new ArgumentException(tagError, nameof(tag));
        if (!TryValidateData(data, out var dataError))
            throw new ArgumentException(dataError, nameof(data));

        var error = ChdFile.Open(chdPath, out var chd);
        if (error != ChdError.Chderrnone || chd is null)
            throw new InvalidDataException(DescribeOpenError(error));

        using (chd)
        {
            EnsureEditable(chd);
            var flags = checksummed ? ChdFile.MetadataChecksumFlag : (byte)0;
            var result = chd.SetMetadata(tag, data, index, flags);
            if (result != ChdError.Chderrnone)
                throw new InvalidDataException(DescribeEditError(result, "add or replace"));
        }
    }

    /// <summary>
    ///     Deletes occurrence <paramref name="index" /> of <paramref name="tag" />.
    /// </summary>
    /// <param name="chdPath">Path of the CHD file.</param>
    /// <param name="tag">Four-character printable ASCII tag.</param>
    /// <param name="index">Zero-based occurrence index of the tag.</param>
    /// <exception cref="ArgumentException">The tag is invalid.</exception>
    /// <exception cref="InvalidDataException">The entry could not be deleted.</exception>
    internal static void DeleteEntry(string chdPath, string tag, uint index = 0)
    {
        ArgumentException.ThrowIfNullOrEmpty(chdPath);
        if (!TryValidateTag(tag, out var tagError))
            throw new ArgumentException(tagError, nameof(tag));

        var error = ChdFile.Open(chdPath, out var chd);
        if (error != ChdError.Chderrnone || chd is null)
            throw new InvalidDataException(DescribeOpenError(error));

        using (chd)
        {
            EnsureEditable(chd);
            var result = chd.DeleteMetadata(tag, index);
            if (result != ChdError.Chderrnone)
                throw new InvalidDataException(DescribeDeleteError(result));
        }
    }

    /// <summary>
    ///     Reads the raw payload of one metadata entry.
    /// </summary>
    /// <param name="chdPath">Path of the CHD file.</param>
    /// <param name="tag">Four-character printable ASCII tag.</param>
    /// <param name="index">Zero-based occurrence index of the tag.</param>
    /// <returns>The raw metadata bytes.</returns>
    /// <exception cref="ArgumentException">The tag is invalid.</exception>
    /// <exception cref="InvalidDataException">The entry could not be read.</exception>
    internal static byte[] ReadEntry(string chdPath, string tag, uint index)
    {
        ArgumentException.ThrowIfNullOrEmpty(chdPath);
        if (!TryValidateTag(tag, out var tagError))
            throw new ArgumentException(tagError, nameof(tag));

        var error = ChdFile.Open(chdPath, out var chd);
        if (error != ChdError.Chderrnone || chd is null)
            throw new InvalidDataException(DescribeOpenError(error));

        using (chd)
        {
            var result = chd.GetMetadata(tag, index, out var entry);
            if (result != ChdError.Chderrnone || entry is null)
                throw new InvalidDataException(
                    result == ChdError.Chderrmetadatanotfound
                        ? $"The metadata entry {tag} (index {index}) was not found."
                        : $"The metadata entry could not be read: {result.GetMessage()} ({result})."
                );

            return entry.Data;
        }
    }

    /// <summary>
    ///     Validates a four-character metadata tag.
    /// </summary>
    /// <param name="tag">Tag to validate.</param>
    /// <param name="error">Receives the validation error, or null when valid.</param>
    /// <returns>True when the tag is valid.</returns>
    internal static bool TryValidateTag(string? tag, out string? error)
    {
        if (tag is null || tag.Length != 4)
        {
            error = "A metadata tag must be exactly 4 characters (for example GAME).";
            return false;
        }

        foreach (var ch in tag)
        {
            if (ch is < ' ' or > '~')
            {
                error = "A metadata tag must contain printable ASCII characters only.";
                return false;
            }
        }

        error = null;
        return true;
    }

    /// <summary>
    ///     Encodes a text value the way chdman's <c>addmeta --valuetext</c> does: printable ASCII
    ///     plus a trailing NUL byte.
    /// </summary>
    /// <param name="text">Text to encode.</param>
    /// <param name="data">Receives the encoded payload when valid.</param>
    /// <param name="error">Receives the validation error, or null when valid.</param>
    /// <returns>True when the text can be encoded.</returns>
    internal static bool TryEncodeText(string? text, out byte[] data, out string? error)
    {
        text ??= string.Empty;
        foreach (var ch in text)
        {
            if (ch is < ' ' or > '~')
            {
                data = [];
                error =
                    "Text metadata must contain printable ASCII characters only. Use a binary file value for other data.";
                return false;
            }
        }

        if (text.Length >= MaxEntryBytes)
        {
            data = [];
            var payloadLength = text.Length + 1;
            error =
                $"Text metadata is too large ({payloadLength.ToString("N0", CultureInfo.InvariantCulture)} bytes; the maximum is {MaxEntryBytes.ToString("N0", CultureInfo.InvariantCulture)} bytes).";
            return false;
        }

        data = new byte[text.Length + 1];
        Encoding.ASCII.GetBytes(text, 0, text.Length, data, 0);
        data[^1] = 0;
        error = null;
        return true;
    }

    /// <summary>
    ///     Validates a raw metadata payload against CHDSharp's 64 KiB metadata entry limit.
    /// </summary>
    /// <param name="data">Payload to validate.</param>
    /// <param name="error">Receives the validation error, or null when valid.</param>
    /// <returns>True when the payload size is supported.</returns>
    internal static bool TryValidateData(byte[]? data, out string? error)
    {
        if (data is null)
        {
            error = "No metadata value was provided.";
            return false;
        }

        if (data.Length > MaxEntryBytes)
        {
            error =
                $"The metadata value is too large ({data.Length.ToString("N0", CultureInfo.InvariantCulture)} bytes; the maximum is {MaxEntryBytes.ToString("N0", CultureInfo.InvariantCulture)} bytes).";
            return false;
        }

        error = null;
        return true;
    }

    /// <summary>Rejects V1/V2 images, which have no metadata section.</summary>
    /// <param name="chd">The opened CHD.</param>
    private static void EnsureEditable(ChdFile chd)
    {
        if (chd.Version < 3)
            throw new InvalidDataException(
                "CHD v1/v2 files have no metadata section, so their metadata cannot be edited."
            );
    }

    /// <summary>Builds a user-facing message for a CHD open failure.</summary>
    /// <param name="error">Error returned by <c>ChdFile.Open</c>.</param>
    /// <returns>The user-facing message.</returns>
    private static string DescribeOpenError(ChdError error)
    {
        return error switch
        {
            ChdError.Chderrfilenotfound => "The CHD file was not found.",
            ChdError.Chderrrequiresparent or ChdError.Chderrinvalidparent =>
                "This is a child (differential) CHD. Use the Recompress tab to consolidate it with its parent first, then edit its metadata.",
            ChdError.Chderrcannotopenfile =>
                "The CHD file could not be opened. Check its permissions and that no other program is using it.",
            ChdError.Chderrinvalidfile => "The file is not a valid CHD image.",
            ChdError.Chderrunsupportedversion => "This CHD version is not supported.",
            _ => $"The CHD could not be opened: {error.GetMessage()} ({error})."
        };
    }

    /// <summary>Builds a user-facing message for a metadata write failure.</summary>
    /// <param name="error">Error returned by CHDSharp's metadata writer.</param>
    /// <param name="action">The attempted action (for example <c>add or replace</c>).</param>
    /// <returns>The user-facing message.</returns>
    private static string DescribeEditError(ChdError error, string action)
    {
        return error switch
        {
            ChdError.Chderrinvalidparameter =>
                "The metadata entry could not be written because the tag index is out of range or the file does not support metadata editing.",
            ChdError.Chderrinvalidmetadatasize =>
                $"The metadata value is too large (the maximum is {MaxEntryBytes.ToString("N0", CultureInfo.InvariantCulture)} bytes).",
            ChdError.Chderrmetadatanotfound =>
                "The CHD's metadata chain could not be read.",
            ChdError.Chderrwriteerror or ChdError.Chderrcannotopenfile =>
                "The CHD file could not be rewritten. Check that it is writable, not read-only and not in use by another program.",
            _ => $"Could not {action} the metadata entry: {error.GetMessage()} ({error})."
        };
    }

    /// <summary>Builds a user-facing message for a metadata delete failure.</summary>
    /// <param name="error">Error returned by CHDSharp's metadata deleter.</param>
    /// <returns>The user-facing message.</returns>
    private static string DescribeDeleteError(ChdError error)
    {
        return error switch
        {
            ChdError.Chderrmetadatanotfound =>
                "The metadata entry was not found (or the metadata chain could not be read).",
            ChdError.Chderrinvalidparameter =>
                "The metadata entry could not be deleted because the index is out of range or the file does not support metadata editing.",
            ChdError.Chderrwriteerror or ChdError.Chderrcannotopenfile =>
                "The CHD file could not be rewritten. Check that it is writable, not read-only and not in use by another program.",
            _ => $"Could not delete the metadata entry: {error.GetMessage()} ({error})."
        };
    }
}

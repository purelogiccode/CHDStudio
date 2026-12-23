using System.Globalization;
using System.Text;
using CHDStudio.Models;
using CHDSharp;
using CHDSharp.Models;

namespace CHDStudio.Utilities;

/// <summary>
///     Builds the Explorer's "Image Info" report for a CHD: header fields, image type, codecs,
///     metadata tags, CD/GD-ROM track table, and the per-codec hunk distribution (bounded so a
///     multi-terabyte image cannot stall the report).
/// </summary>
internal static class ChdInfoReport
{
    /// <summary>Hunks scanned for the codec distribution before the scan is truncated.</summary>
    private const int MaxHunksToScan = 1_000_000;

    /// <summary>Longest metadata text preview written into the report.</summary>
    private const int MaxMetadataTextPreview = 100;

    /// <summary>
    ///     Builds the report for <paramref name="chdPath" />. Never throws: unreadable headers or
    ///     failed opens are reported in the text.
    /// </summary>
    /// <param name="chdPath">Path of the CHD image.</param>
    /// <param name="parentPath">Optional parent CHD for a differential child image.</param>
    /// <returns>The multi-line report text.</returns>
    internal static string Build(string chdPath, string? parentPath = null)
    {
        var builder = new StringBuilder();
        builder.Append("File:        ").AppendLine(Path.GetFileName(chdPath));
        long fileLength = 0;
        try
        {
            fileLength = new FileInfo(chdPath).Length;
        }
        catch (Exception ex)
            when (ex is IOException or UnauthorizedAccessException or ArgumentException
                or NotSupportedException
            )
        {
            // The header probe below reports unreadable/missing files in the report text.
        }

        builder.Append("Size:        ").AppendLine(FormatBytes((ulong)Math.Max(fileLength, 0)));

        if (Chd.ReadHeader(chdPath, out var header) != ChdError.Chderrnone || header is null)
        {
            builder.AppendLine();
            builder.AppendLine("The CHD header could not be read.");
            return builder.ToString();
        }

        builder
            .Append("Version:     V")
            .AppendLine(header.Version.ToString(CultureInfo.InvariantCulture));
        builder.Append("Hunk size:   ").AppendLine(FormatBytes(header.HunkBytes));
        builder
            .Append("Total hunks: ")
            .AppendLine(header.TotalHunks.ToString("N0", CultureInfo.InvariantCulture));
        builder.Append("Logical:     ").AppendLine(FormatBytes(header.TotalBytes));
        builder.Append("Unit size:   ").AppendLine(FormatBytes(header.UnitBytes));
        builder
            .Append("Unit count:  ")
            .AppendLine(header.UnitCount.ToString("N0", CultureInfo.InvariantCulture));
        builder.Append("Header:      ").AppendLine(FormatBytes(header.Length));
        builder
            .Append("Flags:       ")
            .Append("0x")
            .AppendLine($"{header.Flags:X8} ({DescribeHeaderFlags(header)})");
        builder.Append("SHA-1:       ").AppendLine(HexOrUnavailable(header.Sha1));
        builder.Append("Raw SHA-1:   ").AppendLine(HexOrUnavailable(header.RawSha1));
        builder.Append("MD5:         ").AppendLine(HexOrUnavailable(header.Md5));
        if (header.HasParent)
        {
            builder.Append("Parent SHA-1:").Append(' ').AppendLine(HexOrUnavailable(header.ParentSha1));
            builder.Append("Parent MD5:  ").AppendLine(HexOrUnavailable(header.ParentMd5));
        }

        builder
            .Append("Map offset:  ")
            .AppendLine(header.MapOffset.ToString("N0", CultureInfo.InvariantCulture));
        builder
            .Append("Meta offset: ")
            .AppendLine(header.MetaOffset.ToString("N0", CultureInfo.InvariantCulture));

        var err = ChdFile.Open(chdPath, parentPath, out var chd);
        if (err != ChdError.Chderrnone || chd is null)
        {
            builder.AppendLine();
            builder.Append("Open error:  ").AppendLine(err.GetMessage());
            return builder.ToString();
        }

        using (chd)
        {
            builder.Append("Type:        ").AppendLine(DescribeType(chd));
            builder.Append("Image flags: ").AppendLine(DescribeImageFlags(chd));
            builder.Append("Codecs:      ").AppendLine(DescribeCodecs(chd));

            var detection = ChdPlatformMapping.TryDetect(chdPath, parentPath);
            if (detection is not null && detection.Platform != DiscPlatform.Unknown)
            {
                builder.AppendLine();
                builder.Append("Detected platform:").AppendLine();
                builder.Append(ChdPlatformMapping.Describe(detection));
            }

            AppendMetadata(builder, chd);
            AppendSpecialMetadata(builder, chd);
            AppendLaserdiscMetadata(builder, chd);
            AppendTracks(builder, chd);
            AppendHunkDistribution(builder, chd);
        }

        return builder.ToString();
    }

    /// <summary>Describes the raw header flag bits for the report.</summary>
    /// <param name="header">Parsed CHD header.</param>
    /// <returns>A short human-readable flag description.</returns>
    private static string DescribeHeaderFlags(ChdHeaderInfo header)
    {
        if (header.Version >= 5)
            return "V5 has no on-disk header flags";

        var flags = new List<string>();
        if ((header.Flags & 0x1) != 0)
            flags.Add("has parent");
        if ((header.Flags & 0x2) != 0)
            flags.Add("writable");
        return flags.Count == 0 ? "none" : string.Join(", ", flags);
    }

    /// <summary>Describes the image property flags exposed by CHDSharp's opened CHD.</summary>
    /// <param name="chd">The opened CHD.</param>
    /// <returns>The flag list.</returns>
    private static string DescribeImageFlags(ChdFile chd)
    {
        var flags = new List<string>();
        if (chd.IsGdRom)
            flags.Add("GD-ROM");
        else if (chd.IsCd)
            flags.Add("CD");
        if (chd.IsDvd)
            flags.Add("DVD");
        if (chd.IsHdd)
            flags.Add("hard disk");
        if (!chd.IsCd && !chd.IsGdRom && !chd.IsDvd && !chd.IsHdd)
            flags.Add(HasAvMetadata(chd) ? "A/V (laserdisc)" : "raw");
        if (chd.RequiresParent)
            flags.Add("differential child");
        if (chd.IsLittleEndianAudio)
            flags.Add("legacy little-endian CDDA");

        return flags.Count == 0 ? "none" : string.Join(", ", flags);
    }

    /// <summary>Appends decoded ATA IDENTIFY, KEY and PCMCIA CIS metadata when present.</summary>
    /// <param name="builder">Report builder.</param>
    /// <param name="chd">The opened CHD.</param>
    private static void AppendSpecialMetadata(StringBuilder builder, ChdFile chd)
    {
        if (chd.IdentData is { } ident)
            AppendIdent(builder, ident);
        if (chd.KeyData is { } key)
            AppendHexMetadata(builder, "KEY (encryption key)", key);
        if (chd.PcmciaCisData is { } cis)
            AppendHexMetadata(builder, "PCMCIA CIS", cis);
    }

    /// <summary>Appends decoded fields from an ATA IDENTIFY DEVICE payload.</summary>
    /// <param name="builder">Report builder.</param>
    /// <param name="ident">ATA IDENTIFY DEVICE bytes.</param>
    private static void AppendIdent(StringBuilder builder, byte[] ident)
    {
        builder.AppendLine();
        builder.AppendLine("ATA IDENTIFY (IDNT):");
        if (ident.Length < 512)
        {
            builder
                .Append("  Payload:     ")
                .Append(ident.Length.ToString("N0", CultureInfo.InvariantCulture))
                .AppendLine(" bytes (expected 512)");
            return;
        }

        var model = DecodeAtaString(ident, 27, 20);
        var serial = DecodeAtaString(ident, 10, 10);
        var firmware = DecodeAtaString(ident, 23, 4);
        var cylinders = ReadUInt16LittleEndian(ident, 1 * 2);
        var heads = ReadUInt16LittleEndian(ident, 3 * 2);
        var sectors = ReadUInt16LittleEndian(ident, 6 * 2);
        var capabilities = ReadUInt16LittleEndian(ident, 49 * 2);
        var lba28 = ReadUInt32LittleEndian(ident, 60 * 2);
        var lba48 = ReadUInt64LittleEndian(ident, 100 * 2);

        builder
            .Append("  Model:       ")
            .AppendLine(model.Length == 0 ? "(unavailable)" : model);
        builder
            .Append("  Serial:      ")
            .AppendLine(serial.Length == 0 ? "(unavailable)" : serial);
        builder
            .Append("  Firmware:    ")
            .AppendLine(firmware.Length == 0 ? "(unavailable)" : firmware);
        builder
            .Append("  Geometry:    ")
            .Append(cylinders.ToString(CultureInfo.InvariantCulture))
            .Append(" cylinders, ")
            .Append(heads.ToString(CultureInfo.InvariantCulture))
            .Append(" heads, ")
            .Append(sectors.ToString(CultureInfo.InvariantCulture))
            .AppendLine(" sectors/track");

        if (lba48 > 0)
        {
            builder
                .Append("  LBA48 sectors: ")
                .AppendLine(lba48.ToString("N0", CultureInfo.InvariantCulture));
        }
        else if (lba28 > 0 || (capabilities & 0x0200) != 0)
        {
            builder
                .Append("  LBA28 sectors: ")
                .AppendLine(lba28.ToString("N0", CultureInfo.InvariantCulture));
        }
    }

    /// <summary>Decodes a byte-swapped ASCII string field from an ATA IDENTIFY payload.</summary>
    /// <param name="data">ATA IDENTIFY payload.</param>
    /// <param name="startWord">Zero-based starting word index.</param>
    /// <param name="wordCount">Number of words to decode.</param>
    /// <returns>The trimmed ASCII string.</returns>
    private static string DecodeAtaString(byte[] data, int startWord, int wordCount)
    {
        var chars = new char[wordCount * 2];
        var offset = startWord * 2;
        for (var index = 0; index < chars.Length; index += 2)
        {
            var high = data[offset + index + 1];
            var low = data[offset + index];
            chars[index] = high is >= 32 and <= 126 ? (char)high : high == 0 ? ' ' : '?';
            chars[index + 1] = low is >= 32 and <= 126 ? (char)low : low == 0 ? ' ' : '?';
        }

        return new string(chars).Trim(' ');
    }

    /// <summary>Reads a little-endian 16-bit word from a byte array.</summary>
    /// <param name="data">Source bytes.</param>
    /// <param name="offset">Byte offset.</param>
    /// <returns>The word value.</returns>
    private static ushort ReadUInt16LittleEndian(byte[] data, int offset)
    {
        return (ushort)(data[offset] | (data[offset + 1] << 8));
    }

    /// <summary>Reads a little-endian 32-bit value from two ATA words.</summary>
    /// <param name="data">Source bytes.</param>
    /// <param name="offset">Byte offset of the first word.</param>
    /// <returns>The 32-bit value.</returns>
    private static uint ReadUInt32LittleEndian(byte[] data, int offset)
    {
        return ReadUInt16LittleEndian(data, offset)
               | ((uint)ReadUInt16LittleEndian(data, offset + 2) << 16);
    }

    /// <summary>Reads a little-endian 64-bit value from four ATA words.</summary>
    /// <param name="data">Source bytes.</param>
    /// <param name="offset">Byte offset of the first word.</param>
    /// <returns>The 64-bit value.</returns>
    private static ulong ReadUInt64LittleEndian(byte[] data, int offset)
    {
        return ReadUInt32LittleEndian(data, offset)
               | ((ulong)ReadUInt32LittleEndian(data, offset + 4) << 32);
    }

    /// <summary>Appends a binary metadata payload as a bounded hex preview.</summary>
    /// <param name="builder">Report builder.</param>
    /// <param name="label">Section label.</param>
    /// <param name="data">Binary metadata payload.</param>
    private static void AppendHexMetadata(StringBuilder builder, string label, byte[] data)
    {
        const int previewBytes = 256;
        builder.AppendLine();
        builder.Append(label).AppendLine(":");
        builder
            .Append("  Length:      ")
            .Append(data.Length.ToString("N0", CultureInfo.InvariantCulture))
            .AppendLine(" bytes");
        builder
            .Append("  Data:        ")
            .AppendLine(Convert.ToHexString(data.AsSpan(0, Math.Min(data.Length, previewBytes))));
        if (data.Length > previewBytes)
        {
            builder
                .Append("               ... (")
                .Append((data.Length - previewBytes).ToString("N0", CultureInfo.InvariantCulture))
                .AppendLine(" more bytes)");
        }
    }

    /// <summary>Appends decoded AVAV A/V parameters and AVLD VBI records when present.</summary>
    /// <param name="builder">Report builder.</param>
    /// <param name="chd">The opened CHD.</param>
    private static void AppendLaserdiscMetadata(StringBuilder builder, ChdFile chd)
    {
        ChdMetadataEntry? avav = null;
        ChdMetadataEntry? avld = null;
        foreach (var entry in chd.Metadata)
        {
            if (string.Equals(entry.Tag, "AVAV", StringComparison.Ordinal))
                avav ??= entry;
            else if (string.Equals(entry.Tag, "AVLD", StringComparison.Ordinal))
                avld ??= entry;
        }

        if (avav is null && avld is null)
            return;

        builder.AppendLine();
        builder.AppendLine("Laserdisc metadata:");
        if (avav is not null)
            AppendAvavMetadata(builder, avav);
        if (avld is not null)
            AppendAvldMetadata(builder, avld);
    }

    /// <summary>Appends decoded AVAV laserdisc A/V parameters.</summary>
    /// <param name="builder">Report builder.</param>
    /// <param name="entry">AVAV metadata entry.</param>
    private static void AppendAvavMetadata(StringBuilder builder, ChdMetadataEntry entry)
    {
        var text = entry.GetText().TrimEnd('\0');
        var fields = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (
            var token in text.Split(
                [' ', '\t', '\r', '\n'],
                StringSplitOptions.RemoveEmptyEntries
            )
        )
        {
            var separator = token.IndexOf(':');
            if (separator <= 0 || separator >= token.Length - 1)
                continue;

            fields[token[..separator].ToUpperInvariant()] = token[(separator + 1)..];
        }

        builder.AppendLine("  AVAV (A/V parameters):");
        builder
            .Append("    FPS:         ")
            .AppendLine(fields.GetValueOrDefault("FPS", "(missing)"));
        var width = fields.GetValueOrDefault("WIDTH");
        var height = fields.GetValueOrDefault("HEIGHT");
        builder
            .Append("    Resolution:  ")
            .AppendLine(
                width is not null && height is not null
                    ? $"{width}x{height}"
                    : "(missing)"
            );
        var interlaced = fields.GetValueOrDefault("INTERLACED");
        builder
            .Append("    Interlaced:  ")
            .AppendLine(interlaced switch
            {
                "1" => "yes",
                "0" => "no",
                null => "(missing)",
                _ => interlaced
            });
        builder
            .Append("    Channels:    ")
            .AppendLine(fields.GetValueOrDefault("CHANNELS", "(missing)"));
        builder
            .Append("    Sample rate: ")
            .Append(fields.GetValueOrDefault("SAMPLERATE", "(missing)"))
            .AppendLine(" Hz");
        builder.Append("    Raw:         ").AppendLine(text);
    }

    /// <summary>Appends decoded AVLD per-frame VBI records.</summary>
    /// <param name="builder">Report builder.</param>
    /// <param name="entry">AVLD metadata entry.</param>
    private static void AppendAvldMetadata(StringBuilder builder, ChdMetadataEntry entry)
    {
        const int recordSize = 16;
        var data = entry.Data;
        var recordCount = data.Length / recordSize;
        builder.AppendLine("  AVLD (laserdisc VBI):");
        builder
            .Append("    Records:     ")
            .Append(recordCount.ToString("N0", CultureInfo.InvariantCulture))
            .Append(" frame(s) (")
            .Append(data.Length.ToString("N0", CultureInfo.InvariantCulture))
            .AppendLine(" bytes)");
        if (data.Length % recordSize != 0)
        {
            builder
                .Append("    Trailing:    ")
                .Append((data.Length % recordSize).ToString(CultureInfo.InvariantCulture))
                .AppendLine(" byte(s) ignored");
        }

        if (recordCount == 0)
        {
            builder.AppendLine("    (no VBI records)");
            return;
        }

        uint firstFrame = uint.MaxValue;
        uint lastFrame = 0;
        var whiteFrames = 0;
        var nonZeroLine16 = 0;
        var nonZeroLine17 = 0;
        var nonZeroLine18 = 0;
        var nonZeroLine1718 = 0;
        var samples = new List<string>();
        for (var record = 0; record < recordCount; record++)
        {
            var offset = record * recordSize;
            var frame = ReadU24BigEndian(data, offset);
            var white = data[offset + 3];
            var line16 = ReadU24BigEndian(data, offset + 4);
            var line17 = ReadU24BigEndian(data, offset + 7);
            var line18 = ReadU24BigEndian(data, offset + 10);
            var line1718 = ReadU24BigEndian(data, offset + 13);

            firstFrame = Math.Min(firstFrame, frame);
            lastFrame = Math.Max(lastFrame, frame);
            if (white != 0) whiteFrames++;
            if (line16 != 0) nonZeroLine16++;
            if (line17 != 0) nonZeroLine17++;
            if (line18 != 0) nonZeroLine18++;
            if (line1718 != 0) nonZeroLine1718++;

            if (samples.Count < 4)
            {
                samples.Add(
                    string.Create(
                        CultureInfo.InvariantCulture,
                        $"frame {frame}: white={white} line16=0x{line16:X6} line17=0x{line17:X6} line18=0x{line18:X6} line17/18=0x{line1718:X6}"
                    )
                );
            }
        }

        builder
            .Append("    Frame range: ")
            .Append(firstFrame.ToString(CultureInfo.InvariantCulture))
            .Append("..")
            .AppendLine(lastFrame.ToString(CultureInfo.InvariantCulture));
        builder
            .Append("    White flag:  ")
            .Append(whiteFrames.ToString("N0", CultureInfo.InvariantCulture))
            .Append(" of ")
            .Append(recordCount.ToString("N0", CultureInfo.InvariantCulture))
            .AppendLine(" frames");
        builder
            .Append("    Line 16:     ")
            .Append(nonZeroLine16.ToString("N0", CultureInfo.InvariantCulture))
            .AppendLine(" non-zero");
        builder
            .Append("    Line 17:     ")
            .Append(nonZeroLine17.ToString("N0", CultureInfo.InvariantCulture))
            .AppendLine(" non-zero");
        builder
            .Append("    Line 18:     ")
            .Append(nonZeroLine18.ToString("N0", CultureInfo.InvariantCulture))
            .AppendLine(" non-zero");
        builder
            .Append("    Line 17/18:  ")
            .Append(nonZeroLine1718.ToString("N0", CultureInfo.InvariantCulture))
            .AppendLine(" non-zero");
        if (samples.Count > 0)
        {
            builder.AppendLine("    Sample:");
            foreach (var sample in samples)
                builder.Append("      ").AppendLine(sample);
        }
    }

    /// <summary>Reads a 24-bit big-endian unsigned integer from a byte array.</summary>
    /// <param name="data">Source bytes.</param>
    /// <param name="offset">Byte offset.</param>
    /// <returns>The 24-bit value.</returns>
    private static uint ReadU24BigEndian(byte[] data, int offset)
    {
        return ((uint)data[offset] << 16)
               | ((uint)data[offset + 1] << 8)
               | data[offset + 2];
    }

    /// <summary>Describes the image type from the CHD's own flags and metadata.</summary>
    /// <param name="chd">The opened CHD.</param>
    /// <returns>The type name.</returns>
    private static string DescribeType(ChdFile chd)
    {
        if (chd.IsGdRom) return "GD-ROM";
        if (chd.IsCd) return "CD";
        if (chd.IsDvd) return "DVD";
        if (chd.IsHdd) return "Hard disk";
        return HasAvMetadata(chd) ? "A/V (laserdisc)" : "Raw";
    }

    /// <summary>Returns whether the CHD carries laserdisc A/V metadata.</summary>
    /// <param name="chd">The opened CHD.</param>
    /// <returns>True when AVAV or AVLD metadata is present.</returns>
    private static bool HasAvMetadata(ChdFile chd)
    {
        foreach (var entry in chd.Metadata)
        {
            if (
                string.Equals(entry.Tag, "AVAV", StringComparison.Ordinal)
                || string.Equals(entry.Tag, "AVLD", StringComparison.Ordinal)
            )
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>Lists the configured codecs with their display names.</summary>
    /// <param name="chd">The opened CHD.</param>
    /// <returns>The codec list, plus the secondary codec when present.</returns>
    private static string DescribeCodecs(ChdFile chd)
    {
        var names = chd.Compression.Select(ChdFile.GetHunkCodecNameForCodec).ToList();
        if (chd.SecondaryCodec != ChdCodec.None)
            names.Add($"{ChdFile.GetHunkCodecNameForCodec(chd.SecondaryCodec)} (secondary)");

        return names.Count == 0 ? "(none)" : string.Join(", ", names);
    }

    /// <summary>Appends the metadata tag list, with a short text preview for text entries.</summary>
    /// <param name="builder">Report builder.</param>
    /// <param name="chd">The opened CHD.</param>
    private static void AppendMetadata(StringBuilder builder, ChdFile chd)
    {
        builder.AppendLine();
        builder.AppendLine("Metadata:");
        if (chd.Metadata.Count == 0)
        {
            builder.AppendLine("  (none)");
            return;
        }

        foreach (var meta in chd.Metadata)
        {
            builder
                .Append("  ")
                .Append(meta.Tag)
                .Append(" (")
                .Append(meta.Data.Length.ToString("N0", CultureInfo.InvariantCulture))
                .Append(" bytes");

            if (meta.IsText)
            {
                var text = ExtractTextPreview(meta.Data);
                if (text.Length > 0) builder.Append(": ").Append(text);
            }

            builder.AppendLine(")");
        }
    }

    /// <summary>Appends the CD/GD-ROM track table when the image has one.</summary>
    /// <param name="builder">Report builder.</param>
    /// <param name="chd">The opened CHD.</param>
    private static void AppendTracks(StringBuilder builder, ChdFile chd)
    {
        if (chd.Tracks is not { Count: > 0 }) return;

        builder.AppendLine();
        builder.AppendLine("Tracks:");
        var firstTrack = chd.Tracks[0];
        foreach (var track in chd.Tracks)
        {
            builder
                .Append("  ")
                .Append(track.TrackNumber.ToString("D2", CultureInfo.InvariantCulture))
                .Append(": ")
                .Append(track.GetTypeString())
                .Append(", ")
                .Append(track.Frames.ToString("N0", CultureInfo.InvariantCulture))
                .Append(" frames, ")
                .Append(FormatBytes((ulong)((long)track.Frames * track.DataSize)))
                .Append(", start ")
                .Append(track.StartFrame.ToString("N0", CultureInfo.InvariantCulture));
            var startLba = ChdTrackAddressing.GetTrackStartLba(track, firstTrack);
            builder
                .Append(", LBA ")
                .Append(startLba.ToString(CultureInfo.InvariantCulture))
                .Append(" (")
                .Append(ChdTrackAddressing.FormatMsf(startLba))
                .Append(')');

            if (track.SubType != ChdSubType.None)
                builder.Append(", subcode ").Append(track.GetSubTypeString());
            if (track.PreGap > 0)
                builder.Append(", pregap ").Append(track.PreGap.ToString("N0", CultureInfo.InvariantCulture));
            if (track.PostGap > 0)
                builder.Append(", postgap ").Append(track.PostGap.ToString("N0", CultureInfo.InvariantCulture));
            if (track.ExtraFrames > 0)
                builder
                    .Append(", padding ")
                    .Append(track.ExtraFrames.ToString("N0", CultureInfo.InvariantCulture));
            if (track.PadFrames > 0)
                builder.Append(", pad ").Append(track.PadFrames.ToString("N0", CultureInfo.InvariantCulture));

            builder.AppendLine();
        }
    }

    /// <summary>Appends the per-codec hunk distribution, capped at <see cref="MaxHunksToScan" /> hunks.</summary>
    /// <param name="builder">Report builder.</param>
    /// <param name="chd">The opened CHD.</param>
    private static void AppendHunkDistribution(StringBuilder builder, ChdFile chd)
    {
        if (chd.HunkCount == 0) return;

        var scanCount = Math.Min(chd.HunkCount, MaxHunksToScan);
        var stats = new Dictionary<string, (long Hunks, long StoredBytes)>(StringComparer.Ordinal);
        for (uint i = 0; i < scanCount; i++)
        {
            var error = chd.GetHunkInfo(i, out var codec, out var compressedBytes);
            if (error != ChdError.Chderrnone) continue;

            var name = ChdFile.GetHunkCodecNameForCodec(codec);
            var current = stats.GetValueOrDefault(name);
            stats[name] = (current.Hunks + 1, current.StoredBytes + compressedBytes);
        }

        builder.AppendLine();
        builder.Append("Hunks:       ");
        if (scanCount < chd.HunkCount)
        {
            builder
                .Append("(first ")
                .Append(scanCount.ToString("N0", CultureInfo.InvariantCulture))
                .Append(" of ")
                .Append(chd.HunkCount.ToString("N0", CultureInfo.InvariantCulture))
                .Append(")");
        }

        builder.AppendLine();
        foreach (
            var entry in stats
                .OrderByDescending(static kv => kv.Value.Hunks)
                .ThenBy(static kv => kv.Key, StringComparer.Ordinal)
        )
        {
            builder
                .Append("  ")
                .Append(entry.Key)
                .Append(": ")
                .Append(entry.Value.Hunks.ToString("N0", CultureInfo.InvariantCulture))
                .Append(" hunks, ")
                .Append(FormatBytes((ulong)entry.Value.StoredBytes))
                .AppendLine();
        }
    }

    /// <summary>Extracts a single-line printable preview from a text metadata payload.</summary>
    /// <param name="data">The metadata payload.</param>
    /// <returns>The preview, or an empty string.</returns>
    private static string ExtractTextPreview(byte[] data)
    {
        var text = Encoding.UTF8.GetString(data);
        var cleaned = new StringBuilder(text.Length);
        foreach (var ch in text)
        {
            if (ch == '\0') continue;
            cleaned.Append(ch is '\r' or '\n' or '\t' ? ' ' : ch);
        }

        var result = cleaned.ToString().Trim();
        return result.Length <= MaxMetadataTextPreview
            ? result
            : string.Concat(result.AsSpan(0, MaxMetadataTextPreview), "...");
    }

    /// <summary>Formats a byte count with the shared size formatter.</summary>
    /// <param name="bytes">The byte count.</param>
    /// <returns>The formatted size.</returns>
    private static string FormatBytes(ulong bytes)
    {
        return ChdExplorerItem.FormatSize(bytes);
    }

    /// <summary>Formats a hash as lowercase hex, or a placeholder when absent.</summary>
    /// <param name="hash">The hash bytes, or null/empty.</param>
    /// <returns>The hex string or <c>"(not available)"</c>.</returns>
    private static string HexOrUnavailable(byte[]? hash)
    {
        return hash is { Length: > 0 }
            ? Convert.ToHexString(hash).ToLowerInvariant()
            : "(not available)";
    }
}

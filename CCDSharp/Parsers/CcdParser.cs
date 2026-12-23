using System.Globalization;
using System.Text.RegularExpressions;
using CCDSharp.Models;

namespace CCDSharp.Parsers;

/// <summary>
///     Parses CloneCD .ccd descriptor files into a DiscImage model.
/// </summary>
/// <remarks>
///     Missing files throw <see cref="FileNotFoundException" />; malformed lines are otherwise
///     ignored, so a partially corrupt descriptor still yields the tracks it did declare.
/// </remarks>
public static class CcdParser
{
    /// <summary>
    ///     The maximum track number accepted when the disc does not declare its TOC entry count.
    /// </summary>
    private const int MaxTrackNumber = 99;

    /// <summary>
    ///     Control-flag bit of a TOC entry that marks its track as a data track.
    /// </summary>
    private const int DataTrackControl = 0x04;

    /// <summary>Matches the [CloneCD] section header.</summary>
    private static readonly Regex CloneCdIdentifier = CreateRegex(@"^\s*\[CloneCD\]");

    /// <summary>Matches the [Disc] section header.</summary>
    private static readonly Regex DiscIdentifier = CreateRegex(@"^\s*\[Disc\]");

    /// <summary>Matches a [Session N] section header.</summary>
    private static readonly Regex SessionIdentifier = CreateRegex(@"^\s*\[Session\s*(\d+)\]");

    /// <summary>Matches an [Entry N] section header.</summary>
    private static readonly Regex EntryIdentifier = CreateRegex(@"^\s*\[Entry\s*(\d+)\]");

    /// <summary>Matches a [TRACK N] section header.</summary>
    private static readonly Regex TrackIdentifier = CreateRegex(@"^\s*\[TRACK\s*(\d+)\]");

    /// <summary>Matches the [CDText] section header.</summary>
    private static readonly Regex CdTextIdentifier = CreateRegex(@"^\s*\[CDText\]");

    /// <summary>Matches a CD-TEXT Entry line: Entry N = hex bytes.</summary>
    private static readonly Regex CdTextEntryRegex = CreateRegex(@"^\s*Entry\s*\d+\s*=\s*(.+)");

    /// <summary>Matches the MODE field of a track.</summary>
    private static readonly Regex TrackModeRegex = CreateRegex(@"^\s*MODE\s*=\s*(\d+)");

    /// <summary>Matches an INDEX field of a track.</summary>
    private static readonly Regex TrackIndexRegex = CreateRegex(
        @"^\s*INDEX\s*(\d+)\s*=\s*(\d+)"
    );

    /// <summary>Matches the FLAGS field of a track.</summary>
    private static readonly Regex TrackFlagsRegex = CreateRegex(@"^\s*FLAGS\s*=\s*(.+)");

    /// <summary>Matches the ISRC field of a track.</summary>
    private static readonly Regex TrackIsrcRegex = CreateRegex(@"^\s*ISRC\s*=\s*(\S+)");

    /// <summary>Matches the Point field of a TOC entry.</summary>
    private static readonly Regex EntryPointRegex = CreateRegex(@"^\s*Point\s*=\s*(\S+)");

    /// <summary>Matches the Control field of a TOC entry.</summary>
    private static readonly Regex EntryControlRegex = CreateRegex(@"^\s*Control\s*=\s*(\S+)");

    /// <summary>Matches the Session field of a TOC entry.</summary>
    private static readonly Regex EntrySessionRegex = CreateRegex(@"^\s*Session\s*=\s*(\d+)");

    /// <summary>Matches the PLBA field of a TOC entry.</summary>
    private static readonly Regex EntryPlbaRegex = CreateRegex(@"^\s*PLBA\s*=\s*([-+]?\d+)");

    /// <summary>Matches the Version field of the [CloneCD] section.</summary>
    private static readonly Regex VersionRegex = CreateRegex(@"^\s*Version\s*=\s*(\d+)");

    /// <summary>Matches the TocEntries field of the [Disc] section.</summary>
    private static readonly Regex TocEntriesRegex = CreateRegex(@"^\s*TocEntries\s*=\s*(\d+)");

    /// <summary>Matches the Sessions field of the [Disc] section.</summary>
    private static readonly Regex SessionsRegex = CreateRegex(@"^\s*Sessions\s*=\s*(\d+)");

    /// <summary>Matches the DataTracksScrambled field of the [Disc] section.</summary>
    private static readonly Regex DataTracksScrambledRegex = CreateRegex(
        @"^\s*DataTracksScrambled\s*=\s*(\d+)"
    );

    /// <summary>Matches the CDTextLength field of the [Disc] section.</summary>
    private static readonly Regex CdTextLengthRegex = CreateRegex(
        @"^\s*CDTextLength\s*=\s*(\d+)"
    );

    /// <summary>Matches the CATALOG field of the [Disc] section.</summary>
    private static readonly Regex CatalogRegex = CreateRegex(@"^\s*CATALOG\s*=\s*(\S+)");

    /// <summary>Compiles one descriptor-line regular expression with a timeout.</summary>
    /// <param name="pattern">Regular expression pattern.</param>
    /// <returns>A compiled, culture-invariant regular expression.</returns>
    private static Regex CreateRegex(string pattern)
    {
        return new Regex(
            pattern,
            RegexOptions.Compiled | RegexOptions.CultureInvariant,
            TimeSpan.FromSeconds(1)
        );
    }

    /// <summary>
    ///     Parses a .ccd file and returns a DiscImage model.
    /// </summary>
    /// <param name="ccdFilePath">Path to the .ccd file.</param>
    /// <returns>The parsed disc image.</returns>
    /// <exception cref="FileNotFoundException">If the .ccd file does not exist.</exception>
    public static DiscImage Parse(string ccdFilePath)
    {
        if (!File.Exists(ccdFilePath))
            throw new FileNotFoundException("CCD file not found.", ccdFilePath);

        var lines = File.ReadAllLines(ccdFilePath);
        return ParseLines(lines, ccdFilePath);
    }

    /// <summary>
    ///     Parses CCD content from a TextReader.
    /// </summary>
    /// <param name="reader">The TextReader to read CCD content from.</param>
    /// <param name="ccdFilePath">Optional path to the .ccd file for resolving associated files.</param>
    /// <returns>The parsed disc image.</returns>
    public static DiscImage Parse(TextReader reader, string? ccdFilePath = null)
    {
        var lines = new List<string>();
        while (reader.ReadLine() is { } line)
            lines.Add(line);

        return ParseLines(lines.ToArray(), ccdFilePath);
    }

    /// <summary>
    ///     Parses CCD content from an array of lines into a DiscImage.
    /// </summary>
    /// <param name="lines">The lines of the .ccd file.</param>
    /// <param name="ccdFilePath">Optional path to the .ccd file for resolving associated files.</param>
    /// <returns>The parsed disc image.</returns>
    private static DiscImage ParseLines(string[] lines, string? ccdFilePath)
    {
        var disc = new DiscImage { FilePath = ccdFilePath };

        // Resolve associated .img and .sub file paths
        if (ccdFilePath != null)
        {
            disc.ImgFilePath = ResolveCompanionFile(ccdFilePath, ".img");
            disc.SubFilePath = ResolveCompanionFile(ccdFilePath, ".sub");
        }

        var inCcd = false;
        var inDisc = false;
        var inCdText = false;
        var currentTrack = -1;
        var currentSession = 0;
        var trackSessions = new Dictionary<int, int>();
        var tocEntries = new List<TocEntry>();
        var cdTextData = new List<byte>();
        TocEntry? currentEntry = null;

        foreach (var rawLine in lines)
        {
            var line = rawLine.Trim();
            if (string.IsNullOrEmpty(line))
                continue;

            // Section headers
            if (CloneCdIdentifier.IsMatch(line))
            {
                inCcd = true;
                inDisc = false;
                inCdText = false;
                currentTrack = -1;
                currentEntry = null;
                continue;
            }

            if (DiscIdentifier.IsMatch(line))
            {
                inCcd = false;
                inDisc = true;
                inCdText = false;
                currentTrack = -1;
                currentEntry = null;
                continue;
            }

            if (CdTextIdentifier.IsMatch(line))
            {
                inCcd = false;
                inDisc = false;
                inCdText = true;
                currentTrack = -1;
                currentEntry = null;
                continue;
            }

            var sessionMatch = SessionIdentifier.Match(line);
            if (sessionMatch.Success)
            {
                inCcd = false;
                inDisc = false;
                inCdText = false;
                currentTrack = -1;
                currentEntry = null;
                currentSession = int.TryParse(
                    sessionMatch.Groups[1].Value,
                    CultureInfo.InvariantCulture,
                    out var sessionNumber
                )
                    ? sessionNumber
                    : 0;
                continue;
            }

            var entryMatch = EntryIdentifier.Match(line);
            if (entryMatch.Success)
            {
                inCcd = false;
                inDisc = false;
                inCdText = false;
                currentTrack = -1;
                currentEntry = new TocEntry();
                tocEntries.Add(currentEntry);
                continue;
            }

            var trackMatch = TrackIdentifier.Match(line);
            if (trackMatch.Success)
            {
                inCcd = false;
                inDisc = false;
                inCdText = false;
                currentEntry = null;
                if (
                    !int.TryParse(
                        trackMatch.Groups[1].Value,
                        CultureInfo.InvariantCulture,
                        out var trackNumber
                    )
                )
                {
                    currentTrack = -1;
                    continue;
                }

                // The declared TOC entry count is untrusted; a corrupt descriptor claiming billions
                // of entries must not make the parser allocate a Track for every number up to it.
                var maxTrack = Math.Min(
                    disc.TocEntries > 0 ? disc.TocEntries : MaxTrackNumber,
                    MaxTrackNumber
                );
                if (trackNumber < 1 || trackNumber > maxTrack)
                {
                    currentTrack = -1;
                    continue;
                }

                currentTrack = trackNumber;
                if (currentSession > 0) trackSessions[trackNumber] = currentSession;

                // Ensure track exists in the list
                while (disc.Tracks.Count < currentTrack)
                    disc.Tracks.Add(new Track { Number = disc.Tracks.Count + 1 });

                disc.Tracks[currentTrack - 1].Number = currentTrack;
                continue;
            }

            // Parse fields based on current section
            if (inCcd)
                ParseCcdSection(line, disc);
            else if (inDisc)
                ParseDiscSection(line, disc);
            else if (inCdText)
                ParseCdTextSection(line, cdTextData);
            else if (currentTrack > 0)
                ParseTrackSection(line, disc.Tracks[currentTrack - 1]);
            else if (currentEntry is not null) ParseEntrySection(line, currentEntry);
        }

        if (cdTextData.Count > 0) disc.CdTextData = [.. cdTextData];

        // trurip and some CloneCD-derived tools describe the disc only through [Entry N] TOC rows
        // and omit every [TRACK N] section. Without this fallback such a descriptor yields no
        // tracks at all, and the cue generated from it makes chdman loop forever on an empty disc.
        if (disc.Tracks.Count == 0 && tocEntries.Count > 0)
            PopulateTracksFromToc(disc, tocEntries);

        ApplySessionOffsets(disc, tocEntries, trackSessions);
        RefineTrackModesFromSectorHeaders(disc);

        return disc;
    }

    /// <summary>
    ///     Reads the hex bytes of one CD-TEXT entry line into the accumulated CD-TEXT data.
    /// </summary>
    /// <param name="line">The trimmed line to parse.</param>
    /// <param name="target">Accumulated CD-TEXT bytes.</param>
    private static void ParseCdTextSection(string line, List<byte> target)
    {
        var match = CdTextEntryRegex.Match(line);
        if (!match.Success) return;

        foreach (
            var token in match
                .Groups[1]
                .Value.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)
                .Where(static token =>
                    byte.TryParse(
                        token,
                        NumberStyles.HexNumber,
                        CultureInfo.InvariantCulture,
                        out _
                    )
                )
        )
        {
            target.Add(byte.Parse(token, NumberStyles.HexNumber, CultureInfo.InvariantCulture));
        }
    }

    /// <summary>
    ///     Corrects data-track modes from the actual sector headers, matching libMirage and Aaru:
    ///     CloneCD descriptors have been observed with a wrong MODE value. Scrambled images are left
    ///     alone because their headers are not readable without descrambling.
    /// </summary>
    /// <param name="disc">The parsed disc image.</param>
    private static void RefineTrackModesFromSectorHeaders(DiscImage disc)
    {
        if (disc.DataTracksScrambled || disc.ImgFilePath is null) return;

        foreach (
            var track in disc.Tracks.Where(static track =>
                !track.IsAudio && track.Index01Lba >= 0
            )
        )
        {
            var detected = DetectDataTrackMode(disc.ImgFilePath, track.Index01Lba);
            if (detected is not null) track.Mode = detected.Value;
        }
    }

    /// <summary>
    ///     Resolves a companion .img/.sub file beside the descriptor, falling back to a
    ///     case-insensitive match when the exact lowercase name is absent on a case-sensitive
    ///     file system.
    /// </summary>
    /// <param name="ccdFilePath">Path of the .ccd descriptor.</param>
    /// <param name="extension">Companion extension, including the leading dot.</param>
    private static string? ResolveCompanionFile(string ccdFilePath, string extension)
    {
        var fullPath = Path.GetFullPath(ccdFilePath);
        var basePath = Path.ChangeExtension(fullPath, null);
        var candidate = basePath + extension;
        if (File.Exists(candidate)) return candidate;

        var directory = Path.GetDirectoryName(fullPath);
        if (string.IsNullOrEmpty(directory) || !Directory.Exists(directory)) return null;

        var expectedName = Path.GetFileName(candidate);
        try
        {
            return Directory
                .GetFiles(directory)
                .FirstOrDefault(file =>
                    string.Equals(
                        Path.GetFileName(file),
                        expectedName,
                        StringComparison.OrdinalIgnoreCase
                    )
                );
        }
        catch (Exception ex)
            when (ex is IOException or UnauthorizedAccessException or ArgumentException
                or NotSupportedException
            )
        {
            return null;
        }
    }

    /// <summary>
    ///     CloneCD [TRACK] INDEX values are relative to the start of their session, while CUE
    ///     index times are relative to the start of the disc image. Anchor each session on its
    ///     [Entry] PLBA and shift that session's indexes onto the disc timeline.
    /// </summary>
    /// <param name="disc">The disc image being finalized.</param>
    /// <param name="entries">Parsed TOC entries.</param>
    /// <param name="trackSessions">Session numbers captured from [Session] sections.</param>
    private static void ApplySessionOffsets(
        DiscImage disc,
        List<TocEntry> entries,
        Dictionary<int, int> trackSessions
    )
    {
        if (disc.Tracks.Count == 0 || entries.Count == 0) return;

        var entriesByTrack = new Dictionary<int, TocEntry>();
        foreach (
            var entry in entries.Where(entry =>
                entry.Point is >= 1 and <= MaxTrackNumber
                && entry.Plba is not null
                && !entriesByTrack.ContainsKey(entry.Point)
            )
        )
        {
            entriesByTrack[entry.Point] = entry;
        }

        if (entriesByTrack.Count == 0) return;

        var sessionByTrack = new Dictionary<int, int>();
        foreach (var track in disc.Tracks)
        {
            if (
                entriesByTrack.TryGetValue(track.Number, out var entry)
                && entry.Session > 0
            )
            {
                sessionByTrack[track.Number] = entry.Session;
            }
            else if (
                trackSessions.TryGetValue(track.Number, out var sectionSession)
                && sectionSession > 0
            )
            {
                sessionByTrack[track.Number] = sectionSession;
            }
            else
            {
                sessionByTrack[track.Number] = 1;
            }
        }

        foreach (var sessionGroup in disc.Tracks.GroupBy(track => sessionByTrack[track.Number]))
        {
            long offset = 0;
            var anchored = false;
            foreach (var track in sessionGroup.OrderBy(static track => track.Number))
            {
                if (
                    entriesByTrack.TryGetValue(track.Number, out var entry)
                    && entry.Plba is { } absoluteStart
                    && track.Indexes.TryGetValue(1, out var relativeStart)
                    && relativeStart >= 0
                )
                {
                    offset = absoluteStart - (long)relativeStart;
                    anchored = true;
                    break;
                }
            }

            if (!anchored || offset <= 0) continue;

            foreach (var track in sessionGroup)
            {
                foreach (var index in track.Indexes.Keys.ToArray())
                {
                    var adjusted = track.Indexes[index] + offset;
                    if (adjusted < 0 || adjusted > int.MaxValue)
                    {
                        throw new InvalidDataException(
                            $"Track {track.Number} INDEX {index:00} overflows after applying the session offset."
                        );
                    }

                    track.Indexes[index] = (int)adjusted;
                }
            }
        }
    }

    /// <summary>
    ///     Parses a field line inside the [CloneCD] section.
    /// </summary>
    /// <param name="line">The trimmed line to parse.</param>
    /// <param name="disc">The disc image being populated.</param>
    private static void ParseCcdSection(string line, DiscImage disc)
    {
        var versionMatch = VersionRegex.Match(line);
        if (
            versionMatch.Success
            && int.TryParse(
                versionMatch.Groups[1].Value,
                CultureInfo.InvariantCulture,
                out var version
            )
        )
        {
            disc.Version = version;
        }
    }

    /// <summary>
    ///     Parses a field line inside the [Disc] section.
    /// </summary>
    /// <param name="line">The trimmed line to parse.</param>
    /// <param name="disc">The disc image being populated.</param>
    private static void ParseDiscSection(string line, DiscImage disc)
    {
        var match = TocEntriesRegex.Match(line);
        if (match.Success)
        {
            if (TryParseInt(match, out var tocEntries)) disc.TocEntries = tocEntries;

            return;
        }

        match = SessionsRegex.Match(line);
        if (match.Success)
        {
            if (TryParseInt(match, out var sessions)) disc.Sessions = sessions;

            return;
        }

        match = DataTracksScrambledRegex.Match(line);
        if (match.Success)
        {
            if (TryParseInt(match, out var scrambled)) disc.DataTracksScrambled = scrambled != 0;

            return;
        }

        match = CdTextLengthRegex.Match(line);
        if (match.Success)
        {
            if (TryParseInt(match, out var cdTextLength)) disc.CdTextLength = cdTextLength;

            return;
        }

        match = CatalogRegex.Match(line);
        if (match.Success) disc.Catalog = match.Groups[1].Value;
    }

    /// <summary>
    ///     Parses a field line inside a [TRACK N] section.
    /// </summary>
    /// <param name="line">The trimmed line to parse.</param>
    /// <param name="track">The track being populated.</param>
    private static void ParseTrackSection(string line, Track track)
    {
        var modeMatch = TrackModeRegex.Match(line);
        if (modeMatch.Success)
        {
            if (!TryParseInt(modeMatch, out var mode)) return;

            track.Mode = mode switch
            {
                0 => TrackMode.Audio,
                1 => TrackMode.Mode1,
                2 => TrackMode.Mode2,
                _ => TrackMode.Mode1
            };
            return;
        }

        var indexMatch = TrackIndexRegex.Match(line);
        if (indexMatch.Success)
        {
            if (!TryParseInt(indexMatch, out var indexNum)) return;
            if (
                !int.TryParse(
                    indexMatch.Groups[2].Value,
                    CultureInfo.InvariantCulture,
                    out var lbaValue
                )
            )
                return;

            track.Indexes[indexNum] = lbaValue;
            return;
        }

        var flagsMatch = TrackFlagsRegex.Match(line);
        if (flagsMatch.Success)
        {
            track.Flags = flagsMatch.Groups[1].Value.Trim();
            return;
        }

        var isrcMatch = TrackIsrcRegex.Match(line);
        if (isrcMatch.Success) track.Isrc = isrcMatch.Groups[1].Value.Trim();
    }

    /// <summary>
    ///     Parses a field line inside an [Entry N] TOC row.
    /// </summary>
    /// <param name="line">The trimmed line to parse.</param>
    /// <param name="entry">The TOC entry being populated.</param>
    private static void ParseEntrySection(string line, TocEntry entry)
    {
        var sessionMatch = EntrySessionRegex.Match(line);
        if (sessionMatch.Success)
        {
            if (TryParseInt(sessionMatch, out var session)) entry.Session = session;

            return;
        }

        var pointMatch = EntryPointRegex.Match(line);
        if (pointMatch.Success)
        {
            if (TryParseCcdNumber(pointMatch.Groups[1].Value, out var point)) entry.Point = point;

            return;
        }

        var controlMatch = EntryControlRegex.Match(line);
        if (controlMatch.Success)
        {
            if (TryParseCcdNumber(controlMatch.Groups[1].Value, out var control))
                entry.Control = control;

            return;
        }

        var plbaMatch = EntryPlbaRegex.Match(line);
        if (plbaMatch.Success && TryParseInt(plbaMatch, out var plba)) entry.Plba = plba;
    }

    /// <summary>
    ///     Builds the track list from the TOC rows of a descriptor that has no [TRACK N] sections.
    ///     Track starts come from the P-LBA of each POINT 1-99 row; the control flags separate data
    ///     from audio.
    /// </summary>
    /// <param name="disc">The disc image being populated.</param>
    /// <param name="entries">The TOC rows in file order.</param>
    private static void PopulateTracksFromToc(DiscImage disc, List<TocEntry> entries)
    {
        var byTrackNumber = new Dictionary<int, TocEntry>();
        foreach (
            var entry in entries.Where(static entry =>
                entry.Point is >= 1 and <= MaxTrackNumber && entry.Plba is not null
            )
        )
        {
            byTrackNumber[entry.Point] = entry;
        }

        foreach (var trackNumber in byTrackNumber.Keys.Order())
        {
            // A TOC that skips a track number still needs a track in the list for the cue track
            // numbers to stay aligned with the descriptor.
            while (disc.Tracks.Count < trackNumber)
                disc.Tracks.Add(new Track { Number = disc.Tracks.Count + 1 });

            var track = disc.Tracks[trackNumber - 1];
            var entry = byTrackNumber[trackNumber];
            track.Number = trackNumber;
            track.Mode = ResolveEntryMode(disc.ImgFilePath, entry);
            track.Indexes[1] = entry.Plba!.Value;
        }
    }

    /// <summary>
    ///     Resolves the mode of a TOC-derived track: audio when the control flags lack the data
    ///     bit, otherwise the mode encoded in the track's first sector header.
    /// </summary>
    /// <param name="imgFilePath">Path of the .img data file, or null when unknown.</param>
    /// <param name="entry">The TOC row describing the track.</param>
    /// <returns>The resolved track mode.</returns>
    private static TrackMode ResolveEntryMode(string? imgFilePath, TocEntry entry)
    {
        if ((entry.Control & DataTrackControl) == 0) return TrackMode.Audio;

        return DetectDataTrackMode(imgFilePath, entry.Plba!.Value) ?? TrackMode.Mode1;
    }

    /// <summary>
    ///     Reads the mode byte of the raw sector at <paramref name="lba" />. The TOC does not say
    ///     whether a data track is Mode 1 or Mode 2, but the sector header does.
    /// </summary>
    /// <param name="imgFilePath">Path of the .img data file, or null when unknown.</param>
    /// <param name="lba">Absolute LBA of the track start.</param>
    /// <returns>The detected mode, or null when the sector cannot be inspected.</returns>
    private static TrackMode? DetectDataTrackMode(string? imgFilePath, int lba)
    {
        if (imgFilePath is null || lba < 0 || !File.Exists(imgFilePath)) return null;

        try
        {
            using var stream = new FileStream(
                imgFilePath,
                FileMode.Open,
                FileAccess.Read,
                FileShare.ReadWrite
            );
            var offset = (long)lba * SectorConstants.RawSectorSize;
            if (offset + SectorConstants.RawSectorSize > stream.Length) return null;

            stream.Seek(offset, SeekOrigin.Begin);
            var sector = new byte[SectorConstants.RawSectorSize];
            stream.ReadExactly(sector);

            if (
                !sector
                    .AsSpan(0, SectorConstants.SyncMark.Length)
                    .SequenceEqual(SectorConstants.SyncMark)
            )
                return null;

            return sector[SectorConstants.ModeOffset] == 2 ? TrackMode.Mode2 : TrackMode.Mode1;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>
    ///     Parses a CCD numeric field written either in hexadecimal ("0x04") or in plain decimal.
    /// </summary>
    /// <param name="text">The field text.</param>
    /// <param name="value">When this method returns, contains the parsed value.</param>
    /// <returns>True when the value parsed.</returns>
    private static bool TryParseCcdNumber(string text, out int value)
    {
        if (text.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
            return int.TryParse(
                text.AsSpan(2),
                NumberStyles.HexNumber,
                CultureInfo.InvariantCulture,
                out value
            );

        return int.TryParse(text, CultureInfo.InvariantCulture, out value);
    }

    /// <summary>One [Entry N] row of the descriptor's table of contents.</summary>
    private sealed class TocEntry
    {
        /// <summary>Session number the TOC entry belongs to, or 0 when omitted.</summary>
        public int Session { get; set; }

        /// <summary>POINT value: 1-99 for a track, 0xA0-0xA2 for lead-in/lead-out rows.</summary>
        public int Point { get; set; }

        /// <summary>CONTROL flags; <see cref="DataTrackControl" /> marks a data track.</summary>
        public int Control { get; set; }

        /// <summary>Absolute track start LBA, or null when the row has no PLBA field.</summary>
        public int? Plba { get; set; }
    }

    /// <summary>
    ///     Parses the first capture group of <paramref name="match" /> as an int. Returns false when
    ///     the value overflows, so a malformed descriptor cannot throw out of the parser.
    /// </summary>
    /// <param name="match">The regex match whose first group holds the value.</param>
    /// <param name="value">When this method returns, contains the parsed value.</param>
    /// <returns>True when the value parsed.</returns>
    private static bool TryParseInt(Match match, out int value)
    {
        return int.TryParse(match.Groups[1].Value, CultureInfo.InvariantCulture, out value);
    }

    /// <summary>
    ///     Converts an LBA (Logical Block Address) frame count to MSF (Minutes:Seconds:Frames) format.
    /// </summary>
    /// <param name="lba">The LBA frame count.</param>
    /// <returns>A tuple of (minutes, seconds, frames).</returns>
    public static (int Minutes, int Seconds, int Frames) LbaToMsf(int lba)
    {
        var minutes = lba / SectorConstants.FramesPerMinute;
        var remainder = lba % SectorConstants.FramesPerMinute;
        var seconds = remainder / SectorConstants.FramesPerSecond;
        var frames = remainder % SectorConstants.FramesPerSecond;
        return (minutes, seconds, frames);
    }

    /// <summary>
    ///     Formats an MSF tuple as a CUE-compatible string (MM:SS:FF).
    /// </summary>
    /// <param name="minutes">The minutes component.</param>
    /// <param name="seconds">The seconds component.</param>
    /// <param name="frames">The frames component.</param>
    public static string FormatMsf(int minutes, int seconds, int frames)
    {
        return $"{minutes:00}:{seconds:00}:{frames:00}";
    }
}
using System.Globalization;
using System.Text;

namespace MDSSharp;

/// <summary>
///     Turns an Alcohol .mds/.mdf pair into something chdman can actually convert.
///     The medium type and track table decide the shape:
///     - DVD media: the data file is a cooked image, converted directly with no cue.
///     - CD media with 2048-byte sectors: a cooked CD, described by a MODE1/2048 cue.
///     - CD media with 2352-byte sectors: a cue is all that is missing, and the data file is referenced where it lies.
///     - CD media with 2448/2368-byte sectors (raw data plus subchannel): chdman will not read these,
///       so the subchannel tail is stripped into a new image and a cue is written for that.
///     When the descriptor records pregaps that the data file does not contain, the pregap sectors are
///     rebuilt as zeros so a cue can express INDEX 00 without shifting the tracks that follow.
///     Descriptors that name several data files have those files joined first.
/// </summary>
public static class MdsInputPreparer
{
    /// <summary>Sectors repacked per read. A write per sector is far too slow at disc scale.</summary>
    private const int StripChunkSectors = 2048;

    private const string BinExtension = ".bin";
    private const string CueExtension = ".cue";
    private const string PregapBinExtension = ".pregap.bin";

    /// <summary>
    ///     Prepares <paramref name="disc" /> for conversion, writing any generated files into
    ///     <paramref name="workDir" />.
    /// </summary>
    /// <param name="disc">The parsed Alcohol image.</param>
    /// <param name="workDir">Existing directory for generated files.</param>
    /// <param name="onLog">Optional logging callback.</param>
    /// <param name="token">Cancellation token.</param>
    /// <param name="password">
    ///     Password for MDS v2 images whose track data is encrypted, or null. Images encrypted
    ///     without a user password (TAGES-style) are decoded automatically.
    /// </param>
    public static async Task<Result> PrepareAsync(
        MdsDisc disc,
        string workDir,
        Action<string>? onLog,
        CancellationToken token,
        string? password = null
    )
    {
        if (disc.Tracks.Count == 0)
            return Result.Failed("the descriptor contains no readable tracks.");

        var dataFiles = disc.DataFilePaths.Count > 0
            ? disc.DataFilePaths
            : disc.MdfPath is not null
                ? [disc.MdfPath]
                : [];

        if (dataFiles.Count == 0 || dataFiles.Any(static f => !File.Exists(f)))
        {
            var expected = dataFiles.Count > 0
                ? string.Join(", ", dataFiles.Select(Path.GetFileName))
                : "an .mdf file with the descriptor's base name";
            return Result.Failed(
                $"the .mdf data file was not found next to the .mds descriptor (expected {expected} in {Path.GetDirectoryName(disc.MdsPath)})"
            );
        }

        string dataFilePath;
        var decodedTrackData = false;
        if (disc.HasEncryptedTrackData || disc.HasCompressedTrackData || disc.IsMdxContainer)
        {
            var (decodedPath, failureReason) = await MdsV2DataDecoder
                .DecodeAsync(disc, workDir, password, onLog, token)
                .ConfigureAwait(false);
            if (decodedPath is null)
                return Result.Failed(failureReason ?? "the image's track data could not be decoded");

            dataFilePath = decodedPath;
            decodedTrackData = true;
        }
        else
        {
            try
            {
                dataFilePath = await JoinDataFilesAsync(disc, workDir, dataFiles, onLog, token)
                    .ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                return Result.Failed($"the data files could not be joined: {ex.Message}");
            }
        }

        if (disc.IsDvdImage)
        {
            onLog?.Invoke(
                $" {Path.GetFileName(disc.MdsPath)} declares DVD media; converting the data file directly."
            );
            return Result.Dvd(dataFilePath);
        }

        if (!disc.AllTracksDescribable)
        {
            var unknown = disc
                .Tracks.Where(static t => t.CueTrackType is null)
                .Select(static t => t.Description);
            return Result.Failed(
                $"the descriptor uses track modes this build cannot express in a cue ({string.Join(", ", unknown)})"
            );
        }

        // A descriptor with cooked 2048-byte sectors still goes through pregap classification
        // below: skipping straight to a cue would ignore any pregap the descriptor records.

        var unsupportedTrack = disc.Tracks.FirstOrDefault(static t =>
            !IsSupportedSectorSize(t.SectorSize)
        );
        if (unsupportedTrack is not null)
        {
            return Result.Failed(
                $"track {unsupportedTrack.Number} reports {unsupportedTrack.SectorSize} bytes per sector, which is neither a raw CD ({MdsDisc.RawSectorSize}), a subchannel-bearing CD ({MdsDisc.RawPlusSubchannelSize}), a Mode 2 cooked CD ({MdsDisc.Mode2XaSectorSize}), a Mode 2 Form 2 CD ({MdsDisc.Mode2Form2SectorSize}), a cooked CD ({MdsDisc.CookedSectorSize}) nor a DVD image"
            );
        }

        // MDS v2 records how much of every track is actually stored, so the pregap layout is
        // classified per track: a v2 image may keep the pregap of one track and omit another's.
        // MDS v1 has no per-track stored length, so the whole-file classification is used.
        var perTrackPregaps = ClassifyPerTrackPregaps(disc);
        var pregapPlan = perTrackPregaps is null
            ? ClassifyPregapPlan(disc, dataFilePath)
            : PregapPlan.None;

        var missingPregaps = perTrackPregaps is null
            ? pregapPlan == PregapPlan.Padding
                ? disc.Tracks.Where(IsRepresentablePregap).Sum(static t => t.PregapSectors)
                : 0
            : perTrackPregaps
                .Values.Where(static p => p.Representable && !p.PregapInFile)
                .Sum(static p => p.Track.PregapSectors);
        var index00Tracks = perTrackPregaps is null
            ? pregapPlan is PregapPlan.PregapsInFile or PregapPlan.Padding
                ? disc.Tracks.Where(IsRepresentablePregap).Select(static t => t.Number).ToHashSet()
                : null
            : GetIndex00Tracks(perTrackPregaps);
        Func<MdsTrack, (bool Pad, bool InFile)> trackLayout = perTrackPregaps is null
            ? track => pregapPlan switch
            {
                PregapPlan.Padding => (IsRepresentablePregap(track), false),
                PregapPlan.PregapsInFile => (false, IsRepresentablePregap(track)),
                _ => (false, false)
            }
            : track =>
            {
                var pregap = perTrackPregaps[track.Number];
                return (pregap.Representable && !pregap.PregapInFile, pregap.PregapInFile);
            };
        var offsetLayoutKnown =
            disc.SessionCount <= 1
            && disc.Tracks.All(static t => t.LengthSectors > 0)
            && (!disc.HasPregapInfo || perTrackPregaps is not null || pregapPlan != PregapPlan.None);
        var useTrackOffsets = dataFiles.Count == 1 && !decodedTrackData && offsetLayoutKnown;

        if (missingPregaps > 0)
        {
            var paddedPath = Path.Combine(
                workDir,
                Path.GetFileNameWithoutExtension(disc.MdsPath) + PregapBinExtension
            );
            var strip = disc.NeedsSubchannelStrip;
            onLog?.Invoke(
                $" {Path.GetFileName(disc.MdsPath)} records {missingPregaps:N0} pregap sectors the data file does not contain; rebuilding the image with zero-filled pregaps{(strip ? " and stripped subchannel data" : string.Empty)}."
            );

            var padded = await WritePregapPaddedImageAsync(
                    dataFilePath,
                    paddedPath,
                    disc,
                    strip,
                    trackLayout,
                    useTrackOffsets,
                    token
                )
                .ConfigureAwait(false);
            if (padded is not null) return Result.Failed(padded);

            var paddedCue = await WriteCueAsync(
                    disc,
                    workDir,
                    Path.GetFileName(paddedPath),
                    token,
                    pregapsInFile: true,
                    index00Tracks
                )
                .ConfigureAwait(false);
            return Result.Cue(paddedCue);
        }

        var pregapsInFile = pregapPlan == PregapPlan.PregapsInFile;
        if (pregapsInFile || index00Tracks is { Count: > 0 })
        {
            onLog?.Invoke(
                $" {Path.GetFileName(disc.MdsPath)} records pregap sectors that are present in the data file; writing INDEX 00 for them."
            );
        }

        if (RequiresTrackOffsetRebuild(disc, trackLayout, useTrackOffsets))
        {
            var rebuiltPath = Path.Join(
                workDir,
                Path.GetFileNameWithoutExtension(dataFilePath) + ".rebuilt" + BinExtension
            );
            var strip = disc.NeedsSubchannelStrip;
            onLog?.Invoke(
                $" {Path.GetFileName(disc.MdsPath)} records track data at non-contiguous offsets; rebuilding the image in track order{(strip ? " and stripping subchannel data" : string.Empty)}."
            );

            var rebuilt = await WritePregapPaddedImageAsync(
                    dataFilePath,
                    rebuiltPath,
                    disc,
                    strip,
                    trackLayout,
                    true,
                    token
                )
                .ConfigureAwait(false);
            if (rebuilt is not null) return Result.Failed(rebuilt);

            var rebuiltCue = await WriteCueAsync(
                    disc,
                    workDir,
                    Path.GetFileName(rebuiltPath),
                    token,
                    pregapsInFile,
                    index00Tracks
                )
                .ConfigureAwait(false);
            return Result.Cue(rebuiltCue);
        }

        if (disc.NeedsSubchannelStrip)
        {
            var strippedPath = Path.Combine(
                workDir,
                Path.GetFileNameWithoutExtension(dataFilePath) + ".stripped" + BinExtension
            );
            var sectorSizes = string.Join(
                "/",
                disc.Tracks.Select(static t => t.SectorSize).Distinct().Order()
            );
            onLog?.Invoke(
                $" {Path.GetFileName(dataFilePath)} stores {sectorSizes}-byte sectors; stripping subchannel data down to {MdsDisc.RawSectorSize} bytes so chdman can read it."
            );

            var stripLayout = BuildStripLayout(disc, dataFilePath, perTrackPregaps);
            if (stripLayout is not null)
            {
                var rewritten = await WritePregapPaddedImageAsync(
                        dataFilePath,
                        strippedPath,
                        disc,
                        true,
                        stripLayout.Layout,
                        useTrackOffsets,
                        token
                    )
                    .ConfigureAwait(false);
                if (rewritten is not null) return Result.Failed(rewritten);

                var strippedCue = await WriteCueAsync(
                        disc,
                        workDir,
                        Path.GetFileName(strippedPath),
                        token,
                        pregapsInFile,
                        index00Tracks
                    )
                    .ConfigureAwait(false);
                return Result.Cue(strippedCue);
            }

            // Without per-track lengths the file can only be stripped when every track uses the
            // same sector size, which the original whole-file strip validated.
            if (disc.Tracks.Select(static t => t.SectorSize).Distinct().Count() > 1)
            {
                return Result.Failed(
                    $"the descriptor stores different sector sizes per track ({sectorSizes}) but records no track lengths, so the data file cannot be split into tracks"
                );
            }

            var stripped = await StripSubchannelAsync(
                    dataFilePath,
                    strippedPath,
                    disc.SectorSize,
                    token
                )
                .ConfigureAwait(false);
            if (stripped is not null) return Result.Failed(stripped);

            var cuePath = await WriteCueAsync(
                    disc,
                    workDir,
                    Path.GetFileName(strippedPath),
                    token,
                    pregapsInFile,
                    index00Tracks
                )
                .ConfigureAwait(false);
            return Result.Cue(cuePath);
        }

        var reference = await ReferenceOrCopyAsync(dataFilePath, workDir, onLog, token)
            .ConfigureAwait(false);
        var plainCuePath = await WriteCueAsync(
                disc,
                workDir,
                reference,
                token,
                pregapsInFile,
                index00Tracks
            )
            .ConfigureAwait(false);
        return Result.Cue(plainCuePath);
    }

    /// <summary>
    ///     Classifies the pregap layout per track from the stored sector counts an MDS v2
    ///     descriptor records (a stored pregap is included in the footer's <c>track_data_length</c>,
    ///     as libMirage validates). Returns null when the descriptor does not record stored lengths
    ///     (MDS v1) or a track's stored count matches neither layout, in which case the whole-file
    ///     classification is used instead.
    /// </summary>
    /// <param name="disc">The parsed Alcohol image.</param>
    private static Dictionary<int, TrackPregapLayout>? ClassifyPerTrackPregaps(MdsDisc disc)
    {
        if (disc.SessionCount > 1 || disc.Tracks.Count == 0) return null;
        if (disc.Tracks.All(static t => t.StoredDataSectors <= 0)) return null;

        var layouts = new Dictionary<int, TrackPregapLayout>(disc.Tracks.Count);
        foreach (var track in disc.Tracks)
        {
            if (track.LengthSectors <= 0) return null;

            var stored = track.StoredDataSectors;
            bool pregapInFile;
            if (track.PregapSectors <= 0)
            {
                pregapInFile = false;
            }
            else if (stored == track.LengthSectors + track.PregapSectors)
            {
                pregapInFile = true;
            }
            else if (stored == track.LengthSectors)
            {
                pregapInFile = false;
            }
            else
            {
                return null;
            }

            layouts[track.Number] = new TrackPregapLayout(
                track,
                pregapInFile,
                track.PregapSectors > 0 && track.StartLba >= track.PregapSectors
            );
        }

        return layouts;
    }

    /// <summary>
    ///     Track numbers whose pregap a cue can express (its start LBA leaves room for the pregap;
    ///     the first track's pregap before LBA 0 cannot), or null for the whole-file classification.
    /// </summary>
    /// <param name="perTrackPregaps">Per-track layouts, or null.</param>
    private static IReadOnlySet<int>? GetIndex00Tracks(
        Dictionary<int, TrackPregapLayout>? perTrackPregaps
    )
    {
        return perTrackPregaps
            ?.Values.Where(static p => p.Representable)
            .Select(static p => p.Track.Number)
            .ToHashSet();
    }

    /// <summary>
    ///     Joins the descriptor's data files when there is more than one, or the first volume of a
    ///     ".i00"/".001" split set; otherwise returns the single file it was given.
    /// </summary>
    /// <param name="disc">The parsed Alcohol image.</param>
    /// <param name="workDir">Directory for the joined file.</param>
    /// <param name="dataFiles">Resolved data files, in track order.</param>
    /// <param name="onLog">Optional logging callback.</param>
    /// <param name="token">Cancellation token.</param>
    private static async Task<string> JoinDataFilesAsync(
        MdsDisc disc,
        string workDir,
        IReadOnlyList<string> dataFiles,
        Action<string>? onLog,
        CancellationToken token
    )
    {
        if (dataFiles.Count > 1)
        {
            onLog?.Invoke(
                $" {Path.GetFileName(disc.MdsPath)} names {dataFiles.Count.ToString(CultureInfo.InvariantCulture)} data files; joining them in order."
            );
            var joinedPath = Path.Combine(
                workDir,
                Path.GetFileNameWithoutExtension(disc.MdsPath) + BinExtension
            );
            await SplitImageJoiner
                .JoinAsync(dataFiles, joinedPath, token)
                .ConfigureAwait(false);
            return joinedPath;
        }

        var volumeSet = SplitImageJoiner.TryGetVolumeSet(dataFiles[0]);
        if (volumeSet is null) return dataFiles[0];

        onLog?.Invoke(
            $" {Path.GetFileName(dataFiles[0])} is part 1 of a {volumeSet.Count}-part split image; joining the parts."
        );
        var volumePath = Path.Combine(
            workDir,
            Path.GetFileNameWithoutExtension(disc.MdsPath) + BinExtension
        );
        await SplitImageJoiner.JoinAsync(volumeSet, volumePath, token).ConfigureAwait(false);
        return volumePath;
    }

    /// <summary>
    ///     Works out whether the data file already carries the descriptor's pregaps. Only a
    ///     single-session CD whose track lengths add up to the file size, and whose start LBAs line
    ///     up with the sequential layout, is classified; anything else keeps the old behaviour of
    ///     ignoring the pregap fields. Each track contributes its own sector size, because an image
    ///     can mix a subchannel-bearing data track with plain audio tracks.
    /// </summary>
    /// <param name="disc">The parsed Alcohol image.</param>
    /// <param name="dataFilePath">Resolved data file.</param>
    private static PregapPlan ClassifyPregapPlan(MdsDisc disc, string dataFilePath)
    {
        if (!disc.HasPregapInfo || disc.SessionCount > 1) return PregapPlan.None;

        long totalBytes;
        try
        {
            totalBytes = new FileInfo(dataFilePath).Length;
        }
        catch (Exception ex)
            when (ex
                  is IOException
                  or UnauthorizedAccessException
                  or ArgumentException
                  or NotSupportedException
            )
        {
            return PregapPlan.None;
        }

        if (totalBytes <= 0) return PregapPlan.None;

        // The descriptor's start LBAs must line up with the sequential layout, or a cue's INDEX
        // values would point somewhere other than where the data actually sits. A pregap before
        // LBA 0 (the usual 150-sector first-track lead-in) cannot be expressed in a cue, so it is
        // excluded from the layout just like the v2 per-track classification does.
        long running = 0;
        long dataBytes = 0;
        long pregapBytes = 0;
        foreach (var track in disc.Tracks)
        {
            if (track.SectorSize <= 0) return PregapPlan.None;

            var representablePregap = IsRepresentablePregap(track) ? track.PregapSectors : 0;
            running += representablePregap;
            if (running != track.StartLba) return PregapPlan.None;

            running += track.LengthSectors;
            dataBytes += track.LengthSectors * track.SectorSize;
            pregapBytes += representablePregap * track.SectorSize;
        }

        if (totalBytes == dataBytes + pregapBytes) return PregapPlan.PregapsInFile;

        return totalBytes == dataBytes ? PregapPlan.Padding : PregapPlan.None;
    }

    /// <summary>
    ///     Rebuilds the image, materializing the pregap sectors the data file does not contain and
    ///     keeping the stored ones, so every track's data sits at the LBA the cue names. The first
    ///     <see cref="MdsDisc.RawSectorSize" /> bytes of every sector are kept when the source
    ///     carries subchannel data. Returns null on success or a user-facing reason on failure.
    /// </summary>
    /// <param name="sourcePath">The .mdf (or decoded image) holding the track data.</param>
    /// <param name="destinationPath">Where the rebuilt image is written.</param>
    /// <param name="disc">The parsed Alcohol image.</param>
    /// <param name="stripSubchannel">True to drop the subchannel tail of every sector.</param>
    /// <param name="layout">
    ///     Per-track pregap layout: whether the track's pregap is missing and must be materialized,
    ///     and whether the pregap is stored at the start of the track's data.
    /// </param>
    /// <param name="useTrackOffsets">
    ///     True to honor each track's recorded <see cref="MdsTrack.StartOffset" /> in a single data
    ///     file instead of assuming the tracks are packed back to back.
    /// </param>
    /// <param name="token">Cancellation token.</param>
    private static async Task<string?> WritePregapPaddedImageAsync(
        string sourcePath,
        string destinationPath,
        MdsDisc disc,
        bool stripSubchannel,
        Func<MdsTrack, (bool Pad, bool InFile)> layout,
        bool useTrackOffsets,
        CancellationToken token
    )
    {
        var useOffsets = useTrackOffsets && disc.Tracks.Any(static t => t.StartOffset > 0);
        var planned = new List<(MdsTrack Track, long StoredSectors, long Offset)>(disc.Tracks.Count);
        long expectedSourceBytes = 0;
        long runningOffset = 0;
        var maxSourceSector = 0;
        var maxOutputSector = 0;
        foreach (var track in disc.Tracks)
        {
            if (track.SectorSize <= 0)
            {
                return $"track {track.Number} reports no sector size, so the data file cannot be laid out";
            }

            var storedSectors = StoredSectors(track, layout(track).InFile);
            var storedBytes = storedSectors * track.SectorSize;
            var trackOffset = useOffsets && track.StartOffset > 0 ? track.StartOffset : runningOffset;
            planned.Add((track, storedSectors, trackOffset));
            expectedSourceBytes = useOffsets
                ? Math.Max(expectedSourceBytes, trackOffset + storedBytes)
                : expectedSourceBytes + storedBytes;
            runningOffset += storedBytes;
            maxSourceSector = Math.Max(maxSourceSector, track.SectorSize);
            maxOutputSector = Math.Max(
                maxOutputSector,
                OutputSectorSize(track.SectorSize, stripSubchannel)
            );
        }

        long sourceLength;
        try
        {
            sourceLength = new FileInfo(sourcePath).Length;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            return $"{Path.GetFileName(sourcePath)} could not be read: {ex.Message}";
        }

        if (useOffsets ? sourceLength < expectedSourceBytes : sourceLength != expectedSourceBytes)
        {
            return
                $"{Path.GetFileName(sourcePath)} is {sourceLength:N0} bytes but the descriptor's track layout describes {expectedSourceBytes:N0}, so the file is truncated or the descriptor is wrong";
        }

        var readBuffer = new byte[maxSourceSector * StripChunkSectors];
        var writeBuffer = new byte[maxOutputSector * StripChunkSectors];
        var pregapBuffer = new byte[maxOutputSector * StripChunkSectors];
        var outputOpened = false;
        var succeeded = false;
        try
        {
            await using var input = new FileStream(
                sourcePath,
                FileMode.Open,
                FileAccess.Read,
                FileShare.ReadWrite,
                readBuffer.Length,
                true
            );
            await using var output = new FileStream(
                destinationPath,
                FileMode.Create,
                FileAccess.Write,
                FileShare.None,
                writeBuffer.Length,
                true
            );
            outputOpened = true;

            foreach (var plannedTrack in planned)
            {
                var track = plannedTrack.Track;
                token.ThrowIfCancellationRequested();

                var (padPregap, pregapInFile) = layout(track);
                var outputSectorSize = OutputSectorSize(track.SectorSize, stripSubchannel);
                if (padPregap)
                {
                    var pregapBytes = track.PregapSectors * outputSectorSize;
                    while (pregapBytes > 0)
                    {
                        var step = (int)Math.Min(pregapBytes, pregapBuffer.Length);
                        await output
                            .WriteAsync(pregapBuffer.AsMemory(0, step), token)
                            .ConfigureAwait(false);
                        pregapBytes -= step;
                    }
                }

                if (useOffsets)
                    input.Seek(plannedTrack.Offset, SeekOrigin.Begin);

                var remaining = StoredSectors(track, pregapInFile);
            while (remaining > 0)
            {
                token.ThrowIfCancellationRequested();

                var sectors = (int)Math.Min(remaining, StripChunkSectors);
                var wantBytes = sectors * track.SectorSize;
                var read = await input
                    .ReadAtLeastAsync(readBuffer.AsMemory(0, wantBytes), wantBytes, false, token)
                    .ConfigureAwait(false);
                if (read < wantBytes)
                {
                    return
                        $"{Path.GetFileName(sourcePath)} is shorter than the descriptor's track lengths say, so it is truncated";
                }

                if (outputSectorSize != track.SectorSize)
                {
                    for (var sector = 0; sector < sectors; sector++)
                    {
                        readBuffer
                            .AsSpan(sector * track.SectorSize, outputSectorSize)
                            .CopyTo(writeBuffer.AsSpan(sector * outputSectorSize));
                    }

                    await output
                        .WriteAsync(writeBuffer.AsMemory(0, sectors * outputSectorSize), token)
                        .ConfigureAwait(false);
                }
                else
                {
                    await output.WriteAsync(readBuffer.AsMemory(0, read), token).ConfigureAwait(false);
                }

                remaining -= sectors;
            }
        }

            await output.FlushAsync(token).ConfigureAwait(false);
            succeeded = true;
            return null;
        }
        finally
        {
            if (!succeeded && outputOpened) TryDeleteFile(destinationPath);
        }
    }

    /// <summary>
    ///     True when the descriptor records track start offsets that do not match the packed,
    ///     back-to-back layout the plain path assumes, so the image must be rebuilt in track order.
    /// </summary>
    /// <param name="disc">The parsed Alcohol image.</param>
    /// <param name="layout">Per-track pregap layout.</param>
    /// <param name="useTrackOffsets">Whether offsets are usable for this data file.</param>
    /// <returns>True when the image needs an offset-aware rebuild.</returns>
    private static bool RequiresTrackOffsetRebuild(
        MdsDisc disc,
        Func<MdsTrack, (bool Pad, bool InFile)> layout,
        bool useTrackOffsets
    )
    {
        if (
            !useTrackOffsets
            || disc.SessionCount > 1
            || disc.Tracks.Any(static t => t.LengthSectors <= 0)
        )
        {
            return false;
        }

        long position = 0;
        foreach (var track in disc.Tracks)
        {
            if (track.StartOffset > 0 && track.StartOffset != position) return true;

            position += StoredSectors(track, layout(track).InFile) * track.SectorSize;
        }

        return false;
    }

    /// <summary>
    ///     Builds the per-track layout used to strip subchannel data while preserving every stored
    ///     byte. Returns null when the descriptor records no usable track lengths, in which case the
    ///     caller falls back to the original whole-file strip (only valid for a uniform sector size).
    /// </summary>
    /// <param name="disc">The parsed Alcohol image.</param>
    /// <param name="dataFilePath">The data file being stripped.</param>
    /// <param name="perTrackPregaps">Per-track v2 pregap layouts, or null.</param>
    private static StripLayout? BuildStripLayout(
        MdsDisc disc,
        string dataFilePath,
        Dictionary<int, TrackPregapLayout>? perTrackPregaps
    )
    {
        if (perTrackPregaps is not null)
        {
            bool Layout(MdsTrack track) => perTrackPregaps[track.Number].PregapInFile;

            return new StripLayout(track => (false, Layout(track)));
        }

        if (!disc.Tracks.All(static t => t.LengthSectors > 0)) return null;

        long withoutPregaps = 0;
        long withPregaps = 0;
        var hasPregaps = false;
        foreach (var track in disc.Tracks)
        {
            var representablePregap = IsRepresentablePregap(track) ? track.PregapSectors : 0;
            withoutPregaps += track.LengthSectors * track.SectorSize;
            withPregaps += (track.LengthSectors + representablePregap) * track.SectorSize;
            hasPregaps |= representablePregap > 0;
        }

        long fileLength;
        try
        {
            fileLength = new FileInfo(dataFilePath).Length;
        }
        catch (Exception ex)
            when (ex
                  is IOException
                  or UnauthorizedAccessException
                  or ArgumentException
                  or NotSupportedException
            )
        {
            return null;
        }

        if (fileLength == withPregaps && hasPregaps)
            return new StripLayout(track => (false, IsRepresentablePregap(track)));

        if (fileLength == withoutPregaps)
            return new StripLayout(static _ => (false, false));

        return null;
    }

    /// <summary>Number of sectors the data file stores for one track.</summary>
    /// <param name="track">The track.</param>
    /// <param name="pregapInFile">True when the track's pregap sectors are stored.</param>
    private static long StoredSectors(MdsTrack track, bool pregapInFile)
    {
        return pregapInFile ? track.LengthSectors + track.PregapSectors : track.LengthSectors;
    }

    /// <summary>Bytes per sector written for a track after the optional subchannel strip.</summary>
    /// <param name="sectorSize">Sector size stored in the source.</param>
    /// <param name="stripSubchannel">True to drop the subchannel tail of oversized sectors.</param>
    private static int OutputSectorSize(int sectorSize, bool stripSubchannel)
    {
        return stripSubchannel
               && sectorSize is MdsDisc.RawPlusSubchannelSize or MdsDisc.RawPlusShortSubchannelSize
            ? MdsDisc.RawSectorSize
            : sectorSize;
    }

    /// <summary>True when a track's pregap can be expressed by a cue INDEX 00.</summary>
    /// <param name="track">Track to inspect.</param>
    private static bool IsRepresentablePregap(MdsTrack track)
    {
        return track.PregapSectors > 0 && track.StartLba >= track.PregapSectors;
    }

    /// <summary>True when a track's stored sector size is one the preparer understands.</summary>
    /// <param name="sectorSize">Bytes per sector.</param>
    private static bool IsSupportedSectorSize(int sectorSize)
    {
        return sectorSize
               is MdsDisc.RawSectorSize
               or MdsDisc.RawPlusSubchannelSize
               or MdsDisc.RawPlusShortSubchannelSize
               or MdsDisc.Mode2XaSectorSize
               or MdsDisc.Mode2Form2SectorSize
               or MdsDisc.CookedSectorSize;
    }

    /// <summary>
    ///     Copies <paramref name="sourcePath" /> to <paramref name="destinationPath" /> keeping only the
    ///     first <see cref="MdsDisc.RawSectorSize" /> bytes of every sector. Returns null on success or a
    ///     user-facing reason on failure.
    /// </summary>
    /// <param name="sourcePath">The .mdf holding oversized sectors.</param>
    /// <param name="destinationPath">Where the 2352-byte image is written.</param>
    /// <param name="sectorSize">Bytes per sector in the source.</param>
    /// <param name="token">Cancellation token.</param>
    public static async Task<string?> StripSubchannelAsync(
        string sourcePath,
        string destinationPath,
        int sectorSize,
        CancellationToken token
    )
    {
        if (sectorSize <= MdsDisc.RawSectorSize)
            return $"sector size {sectorSize} carries no subchannel data to strip";
        if (
            sectorSize
            is not (MdsDisc.RawPlusSubchannelSize or MdsDisc.RawPlusShortSubchannelSize)
        )
        {
            return
                $"sector size {sectorSize} is not a supported subchannel-bearing CD layout ({MdsDisc.RawPlusSubchannelSize} or {MdsDisc.RawPlusShortSubchannelSize} bytes)";
        }

        try
        {
            var comparison =
                OperatingSystem.IsWindows() || OperatingSystem.IsMacOS()
                    ? StringComparison.OrdinalIgnoreCase
                    : StringComparison.Ordinal;
            if (
                string.Equals(
                    Path.GetFullPath(sourcePath),
                    Path.GetFullPath(destinationPath),
                    comparison
                )
            )
            {
                return "the output path must be different from the source image path";
            }
        }
        catch (Exception ex)
            when (ex is ArgumentException
                or NotSupportedException
                or PathTooLongException
                or IOException
                or UnauthorizedAccessException
                or System.Security.SecurityException
            )
        {
            return $"{Path.GetFileName(sourcePath)} could not be read: {ex.Message}";
        }

        long length;
        try
        {
            length = new FileInfo(sourcePath).Length;
        }
        catch (Exception ex)
            when (ex is ArgumentException
                or NotSupportedException
                or PathTooLongException
                or IOException
                or UnauthorizedAccessException
                or System.Security.SecurityException
            )
        {
            return $"{Path.GetFileName(sourcePath)} could not be read: {ex.Message}";
        }

        if (length == 0 || length % sectorSize != 0)
        {
            return
                $"{Path.GetFileName(sourcePath)} is {length:N0} bytes, which is not a whole number of {sectorSize}-byte sectors, so it is truncated, still being copied, or not the image its descriptor describes. Re-copy or re-download the .mds/.mdf pair and try again";
        }

        var readBuffer = new byte[sectorSize * StripChunkSectors];
        var writeBuffer = new byte[MdsDisc.RawSectorSize * StripChunkSectors];
        var succeeded = false;
        var outputOpened = false;

        try
        {
            await using var input = new FileStream(
                sourcePath,
                FileMode.Open,
                FileAccess.Read,
                FileShare.ReadWrite,
                readBuffer.Length,
                true
            );
            await using var output = new FileStream(
                destinationPath,
                FileMode.Create,
                FileAccess.Write,
                FileShare.None,
                writeBuffer.Length,
                true
            );
            outputOpened = true;

            while (true)
            {
                token.ThrowIfCancellationRequested();

                var read = await input
                    .ReadAtLeastAsync(readBuffer, readBuffer.Length, false, token)
                    .ConfigureAwait(false);
                if (read == 0) break;

                var sectors = read / sectorSize;
                for (var sector = 0; sector < sectors; sector++)
                {
                    readBuffer
                        .AsSpan(sector * sectorSize, MdsDisc.RawSectorSize)
                        .CopyTo(writeBuffer.AsSpan(sector * MdsDisc.RawSectorSize));
                }

                await output
                    .WriteAsync(writeBuffer.AsMemory(0, sectors * MdsDisc.RawSectorSize), token)
                    .ConfigureAwait(false);

                if (read < readBuffer.Length) break;
            }

            await output.FlushAsync(token).ConfigureAwait(false);
            succeeded = true;
            return null;
        }
        finally
        {
            if (!succeeded && outputOpened) TryDeleteFile(destinationPath);
        }
    }

    /// <summary>Deletes a partial output file, ignoring expected cleanup failures.</summary>
    /// <param name="path">File path to remove.</param>
    private static void TryDeleteFile(string path)
    {
        try
        {
            if (File.Exists(path)) File.Delete(path);
        }
        catch (Exception ex)
            when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            // Best-effort cleanup; the caller's temp folder removes leftovers later.
        }
    }

    /// <summary>
    ///     Writes a single-FILE cue describing every track, and returns its path.
    /// </summary>
    /// <param name="disc">The parsed Alcohol image.</param>
    /// <param name="workDir">Directory the cue is written into.</param>
    /// <param name="dataFileReference">FILE entry to record, relative to <paramref name="workDir" />.</param>
    /// <param name="token">Cancellation token.</param>
    /// <param name="pregapsInFile">
    ///     True when the referenced data file contains the descriptor's pregap sectors, so INDEX 00
    ///     can be written for them. Ignored for a track when <paramref name="index00Tracks" /> is
    ///     provided.
    /// </param>
    /// <param name="index00Tracks">
    ///     Track numbers that get an INDEX 00 entry, or null to derive it from
    ///     <paramref name="pregapsInFile" />. Used when the pregap layout differs per track.
    /// </param>
    public static async Task<string> WriteCueAsync(
        MdsDisc disc,
        string workDir,
        string dataFileReference,
        CancellationToken token,
        bool pregapsInFile = false,
        IReadOnlySet<int>? index00Tracks = null
    )
    {
        var builder = new StringBuilder();
        builder.Append("FILE \"").Append(dataFileReference).Append("\" BINARY\r\n");

        foreach (var track in disc.Tracks)
        {
            builder
                .Append("  TRACK ")
                .Append(track.Number.ToString("00", CultureInfo.InvariantCulture))
                .Append(' ')
                .Append(track.CueTrackType)
                .Append("\r\n");

            var writeIndex00 =
                track.PregapSectors > 0
                && (index00Tracks?.Contains(track.Number) ?? pregapsInFile);
            if (writeIndex00)
            {
                var pregapLba = track.StartLba - track.PregapSectors;
                if (pregapLba < 0) pregapLba = 0;

                builder.Append("    INDEX 00 ").Append(FormatMsf(pregapLba)).Append("\r\n");
            }

            // INDEX 01 at the recorded LBA. Pregaps are only written when the data file actually
            // carries them; otherwise an INDEX 00 would read the wrong sectors.
            builder.Append("    INDEX 01 ").Append(FormatMsf(track.StartLba)).Append("\r\n");
        }

        var cuePath = Path.Combine(
            workDir,
            Path.GetFileNameWithoutExtension(disc.MdsPath) + CueExtension
        );

        // No BOM: chdman's cue parser does not skip one.
        await File.WriteAllTextAsync(cuePath, builder.ToString(), new UTF8Encoding(false), token)
            .ConfigureAwait(false);

        return cuePath;
    }

    /// <summary>Formats an absolute sector count as the MM:SS:FF a cue INDEX expects.</summary>
    /// <param name="lba">Absolute sector number.</param>
    public static string FormatMsf(long lba)
    {
        const int framesPerSecond = 75;
        const int framesPerMinute = framesPerSecond * 60;

        if (lba < 0) lba = 0;

        var minutes = lba / framesPerMinute;
        var remainder = lba % framesPerMinute;
        var seconds = remainder / framesPerSecond;
        var frames = remainder % framesPerSecond;

        return string.Create(
            CultureInfo.InvariantCulture,
            $"{minutes:00}:{seconds:00}:{frames:00}"
        );
    }

    /// <summary>
    ///     Returns the file name to record in the cue: the file itself when it can be referenced
    ///     relatively from the work directory, otherwise a copy placed in the work directory.
    /// </summary>
    /// <param name="dataFilePath">The data file.</param>
    /// <param name="workDir">Directory for generated files.</param>
    /// <param name="onLog">Optional logging callback.</param>
    /// <param name="token">Cancellation token.</param>
    private static async Task<string> ReferenceOrCopyAsync(
        string dataFilePath,
        string workDir,
        Action<string>? onLog,
        CancellationToken token
    )
    {
        var reference = GetReferencePath(workDir, dataFilePath);
        if (reference is not null) return reference;

        reference = Path.GetFileName(dataFilePath);
        onLog?.Invoke(
            $" {Path.GetFileName(dataFilePath)} cannot be referenced relatively from the work directory; copying it."
        );
        await CopyAsync(dataFilePath, Path.Combine(workDir, reference), token)
            .ConfigureAwait(false);
        return reference;
    }

    private static string? GetReferencePath(string workDir, string dataFilePath)
    {
        try
        {
            var relative = Path.GetRelativePath(workDir, dataFilePath);
            return Path.IsPathRooted(relative) ? null : relative;
        }
        catch (ArgumentException)
        {
            return null;
        }
    }

    private static async Task CopyAsync(
        string sourcePath,
        string destinationPath,
        CancellationToken token
    )
    {
        await using var input = new FileStream(
            sourcePath,
            FileMode.Open,
            FileAccess.Read,
            FileShare.ReadWrite,
            1024 * 1024,
            true
        );
        await using var output = new FileStream(
            destinationPath,
            FileMode.Create,
            FileAccess.Write,
            FileShare.None,
            1024 * 1024,
            true
        );
        await input.CopyToAsync(output, token).ConfigureAwait(false);
    }

    /// <summary>How the descriptor's pregap fields line up with the data file.</summary>
    private enum PregapPlan
    {
        /// <summary>No usable pregap information; keep the descriptor's fields out of the cue.</summary>
        None,

        /// <summary>The data file already contains the pregap sectors, so INDEX 00 can point at them.</summary>
        PregapsInFile,

        /// <summary>The data file lacks the pregap sectors; they have to be rebuilt as zeros.</summary>
        Padding
    }

    /// <summary>One track's pregap layout, derived from the stored sector count an MDS v2 footer records.</summary>
    /// <param name="Track">The track.</param>
    /// <param name="PregapInFile">True when the data file already contains the pregap sectors.</param>
    /// <param name="Representable">
    ///     True when a cue can express the pregap: it has one and its start LBA leaves room for it
    ///     (the first track's pregap before LBA 0 cannot be represented).
    /// </param>
    private sealed record TrackPregapLayout(
        MdsTrack Track,
        bool PregapInFile,
        bool Representable
    );

    /// <summary>Per-track stored layout for a subchannel strip.</summary>
    /// <param name="Layout">Whether each track's pregap is stored in the data file.</param>
    private sealed record StripLayout(Func<MdsTrack, (bool Pad, bool InFile)> Layout);

    /// <summary>What chdman should be handed for an Alcohol image.</summary>
    /// <param name="CuePath">Cue to convert as a CD, or null.</param>
    /// <param name="DvdImagePath">Image to convert as a DVD, or null.</param>
    /// <param name="FailureReason">Why nothing could be prepared, or null on success.</param>
    public sealed record Result(string? CuePath, string? DvdImagePath, string? FailureReason)
    {
        /// <summary>True when nothing failed and one of the paths is set.</summary>
        public bool Success => FailureReason is null;

        /// <summary>A result carrying a cue to convert as a CD.</summary>
        /// <param name="cuePath">Path of the generated cue.</param>
        public static Result Cue(string cuePath)
        {
            return new Result(cuePath, null, null);
        }

        /// <summary>A result carrying a cooked image to convert as a DVD.</summary>
        /// <param name="imagePath">Path of the data file.</param>
        public static Result Dvd(string imagePath)
        {
            return new Result(null, imagePath, null);
        }

        /// <summary>A result carrying why nothing could be prepared.</summary>
        /// <param name="reason">User-facing failure reason.</param>
        public static Result Failed(string reason)
        {
            return new Result(null, null, reason);
        }
    }
}
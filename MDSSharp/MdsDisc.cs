using System.Globalization;

namespace MDSSharp;

/// <summary>
///     An Alcohol 120% image described by a .mds descriptor and backed by a .mdf data file.
/// </summary>
/// <param name="SessionCount">Sessions recorded in the descriptor.</param>
/// <param name="Tracks">Tracks in descriptor order, lead-in and lead-out entries removed.</param>
/// <param name="MdsPath">Path of the .mds descriptor.</param>
/// <param name="MdfPath">
///     Path of the first data file (or the .i00 first volume of a split set), or null when none could be found.
/// </param>
public sealed record MdsDisc(
    int SessionCount,
    IReadOnlyList<MdsTrack> Tracks,
    string MdsPath,
    string? MdfPath
)
{
    /// <summary>Raw CD sector size.</summary>
    public const int RawSectorSize = 2352;

    /// <summary>Raw CD sector plus 96 bytes of subchannel data, as Alcohol commonly rips.</summary>
    public const int RawPlusSubchannelSize = 2448;

    /// <summary>Raw CD sector plus 16 bytes of subchannel data.</summary>
    public const int RawPlusShortSubchannelSize = 2368;

    /// <summary>Cooked 2048-byte sectors, as stored for a DVD or a cooked CD data track.</summary>
    public const int CookedSectorSize = 2048;

    /// <summary>Cooked Mode 2 sector without its sync, header and EDC fields.</summary>
    public const int Mode2XaSectorSize = 2336;

    /// <summary>Cooked Mode 2 Form 2 user-data sector (2324 bytes).</summary>
    public const int Mode2Form2SectorSize = 2324;

    /// <summary>The medium type the descriptor declares, or <see cref="MdsMedium.Unknown" />.</summary>
    public MdsMedium MediumType { get; init; } = MdsMedium.Unknown;

    /// <summary>
    ///     Data files the descriptor references, in track order. Usually one file; a descriptor may
    ///     split the data across several files, which concatenate in this order to form the image.
    /// </summary>
    public IReadOnlyList<string> DataFilePaths { get; init; } = [];

    /// <summary>
    ///     True when the descriptor marks the track data as encrypted (a password-protected or TAGES
    ///     MDS v2 image). The descriptor itself is always decrypted during parsing; only the track
    ///     data can require a password.
    /// </summary>
    public bool HasEncryptedTrackData { get; init; }

    /// <summary>
    ///     True when the descriptor marks the track data as compressed (an MDS v2 image whose data
    ///     blocks are stored deflated with a per-track compression table).
    /// </summary>
    public bool HasCompressedTrackData { get; init; }

    /// <summary>
    ///     True when the image is a single-file MDX container: the descriptor and the track data
    ///     both live in the one file, which is then also the data file.
    /// </summary>
    public bool IsMdxContainer { get; init; }

    /// <summary>True when the descriptor declares DVD media.</summary>
    public bool IsDvdMedia => MediumType is MdsMedium.Dvd or MdsMedium.DvdMinusR;

    /// <summary>True when the descriptor declares CD media.</summary>
    public bool IsCdMedia => MediumType is MdsMedium.Cd or MdsMedium.CdR or MdsMedium.CdRw;

    /// <summary>
    ///     Sector size of the first track. Alcohol records the size per track, and a disc can mix
    ///     them (a data track with subchannel data beside audio tracks without), so per-track
    ///     processing uses <see cref="MdsTrack.SectorSize" /> instead of this summary value.
    /// </summary>
    public int SectorSize => Tracks.Count > 0 ? Tracks[0].SectorSize : 0;

    /// <summary>
    ///     True when the data file is a DVD image: the descriptor says so, or it is an older descriptor
    ///     with no medium type whose sectors are all the cooked 2048 bytes a DVD uses.
    /// </summary>
    public bool IsDvdImage =>
        IsDvdMedia
        || (
            MediumType == MdsMedium.Unknown
            && Tracks.Count > 0
            && Tracks.All(static t => t.SectorSize == CookedSectorSize)
        );

    /// <summary>
    ///     True when every track of a CD image stores cooked 2048-byte sectors; the cue type
    ///     follows each track's mode (MODE1/2048 or MODE2/2048).
    /// </summary>
    public bool IsCookedCd =>
        IsCdMedia
        && Tracks.Count > 0
        && Tracks.All(static t => t.SectorSize == CookedSectorSize);

    /// <summary>
    ///     True when any track stores trailing subchannel bytes that chdman will not read. Alcohol can
    ///     put those on the data tracks only, so stripping is decided per track.
    /// </summary>
    public bool NeedsSubchannelStrip =>
        Tracks.Any(static t =>
            t.SectorSize is RawPlusSubchannelSize or RawPlusShortSubchannelSize
        );

    /// <summary>True when every track already stores the plain 2352 bytes a cue can describe.</summary>
    public bool IsPlainRawCd =>
        Tracks.Count > 0 && Tracks.All(static t => t.SectorSize == RawSectorSize);

    /// <summary>True when every track's mode maps to something a cue can express.</summary>
    public bool AllTracksDescribable =>
        Tracks.Count > 0 && Tracks.All(static t => t.CueTrackType is not null);

    /// <summary>
    ///     True when the descriptor records a length for every track and at least one track has a
    ///     pregap, which is what the pregap handling needs to place INDEX 00.
    /// </summary>
    public bool HasPregapInfo =>
        Tracks.Count > 0
        && Tracks.All(static t => t.LengthSectors > 0)
        && Tracks.Any(static t => t.PregapSectors > 0);

    /// <summary>A one-line summary for the log.</summary>
    public string Summary
    {
        get
        {
            var sectorSizes = Tracks
                .Select(static t => t.SectorSize)
                .Distinct()
                .Order()
                .Select(static size => size.ToString(CultureInfo.InvariantCulture));
            return $"{Tracks.Count} track(s), {string.Join('/', sectorSizes)} bytes/sector: {string.Join(" ", Tracks.Select(static t => t.Description))}";
        }
    }
}

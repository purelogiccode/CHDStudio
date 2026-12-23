using System.Globalization;
using CHDSharp;
using CHDSharp.Models;
using CHDSharp.Utils;

namespace CHDStudio.Utilities;

/// <summary>
///     Converts between CHD track frames, logical block addresses and BCD MSF addresses, and
///     validates sector addresses against the image bounds and track table.
/// </summary>
internal static class ChdTrackAddressing
{
    /// <summary>
    ///     Returns the CHD frame offset of LBA 0. When the first track stores its pregap physically,
    ///     LBA 0 is the first track's INDEX 01 frame; otherwise it is image frame 0.
    /// </summary>
    /// <param name="firstTrack">First track in the CHD track table.</param>
    /// <returns>The base frame offset for LBA addressing.</returns>
    internal static ulong GetBaseFrame(ChdTrackInfo firstTrack)
    {
        ArgumentNullException.ThrowIfNull(firstTrack);
        return firstTrack.PreGapDataSize > 0 ? (ulong)firstTrack.PreGap : 0UL;
    }

    /// <summary>Returns the number of CD frames in the decompressed image.</summary>
    /// <param name="chd">Opened CHD image.</param>
    /// <returns>The frame count, or zero when the unit size is unknown.</returns>
    internal static ulong GetTotalFrames(ChdFile chd)
    {
        ArgumentNullException.ThrowIfNull(chd);
        return chd.UnitBytes == 0 ? 0UL : chd.TotalBytes / chd.UnitBytes;
    }

    /// <summary>Returns the largest valid LBA for the image, or -1 when it has no addressable frames.</summary>
    /// <param name="chd">Opened CHD image.</param>
    /// <returns>The largest valid LBA, or -1.</returns>
    internal static long GetMaxLba(ChdFile chd)
    {
        ArgumentNullException.ThrowIfNull(chd);
        if (chd.Tracks is not { Count: > 0 } tracks)
            return -1;

        var baseFrame = GetBaseFrame(tracks[0]);
        var totalFrames = GetTotalFrames(chd);
        return totalFrames > baseFrame ? (long)(totalFrames - baseFrame) - 1 : -1;
    }

    /// <summary>Returns the CHD frame offset of a track's INDEX 01 position.</summary>
    /// <param name="track">Track from the CHD track table.</param>
    /// <returns>The INDEX 01 frame offset.</returns>
    internal static ulong GetTrackIndex01Frame(ChdTrackInfo track)
    {
        ArgumentNullException.ThrowIfNull(track);
        return track.StartFrame + (track.PreGapDataSize > 0 ? (ulong)track.PreGap : 0UL);
    }

    /// <summary>Returns the LBA of a track's INDEX 01 position relative to LBA 0.</summary>
    /// <param name="track">Track from the CHD track table.</param>
    /// <param name="firstTrack">First track in the CHD track table.</param>
    /// <returns>The track's starting LBA.</returns>
    internal static long GetTrackStartLba(ChdTrackInfo track, ChdTrackInfo firstTrack)
    {
        ArgumentNullException.ThrowIfNull(track);
        ArgumentNullException.ThrowIfNull(firstTrack);
        return (long)GetTrackIndex01Frame(track) - (long)GetBaseFrame(firstTrack);
    }

    /// <summary>Formats an LBA as a human-readable BCD MSF address (MM:SS:FF).</summary>
    /// <param name="lba">The logical block address.</param>
    /// <returns>The formatted MSF address, or "(out of range)" when it cannot be represented.</returns>
    internal static string FormatMsf(long lba)
    {
        return TryFormatMsf(lba, out var msf) ? msf : "(out of range)";
    }

    /// <summary>Attempts to format an LBA as a BCD MSF address (MM:SS:FF).</summary>
    /// <param name="lba">The logical block address.</param>
    /// <param name="msf">Receives the formatted address on success.</param>
    /// <returns>True when the address is representable in BCD.</returns>
    internal static bool TryFormatMsf(long lba, out string msf)
    {
        msf = string.Empty;
        if (lba is < int.MinValue or > int.MaxValue)
            return false;

        try
        {
            var (m, s, f) = CdRomAddress.LbaToMsf((int)lba);
            msf = string.Create(CultureInfo.InvariantCulture, $"{m:X2}:{s:X2}:{f:X2}");
            return true;
        }
        catch (ArgumentOutOfRangeException)
        {
            return false;
        }
    }

    /// <summary>
    ///     Parses a decimal MM:SS:FF address into an LBA using CHDSharp's BCD MSF conversion.
    /// </summary>
    /// <param name="text">The address text to parse.</param>
    /// <param name="lba">Receives the converted LBA on success.</param>
    /// <param name="error">Receives a user-facing error, or null on success.</param>
    /// <returns>True when the address is valid.</returns>
    internal static bool TryParseMsf(string? text, out int lba, out string? error)
    {
        lba = 0;
        error = null;
        var trimmed = text?.Trim() ?? string.Empty;
        var parts = trimmed.Split(':');
        if (
            parts.Length != 3
            || !int.TryParse(
                parts[0],
                NumberStyles.None,
                CultureInfo.InvariantCulture,
                out var minutes
            )
            || !int.TryParse(
                parts[1],
                NumberStyles.None,
                CultureInfo.InvariantCulture,
                out var seconds
            )
            || !int.TryParse(
                parts[2],
                NumberStyles.None,
                CultureInfo.InvariantCulture,
                out var frames
            )
        )
        {
            error = "Enter an MSF address as MM:SS:FF (for example 00:02:00).";
            return false;
        }

        if (minutes is < 0 or > 99 || seconds is < 0 or > 59 || frames is < 0 or > 74)
        {
            error = "MSF values must be minutes 00-99, seconds 00-59 and frames 00-74.";
            return false;
        }

        try
        {
            lba = CdRomAddress.MsfToLba(PackBcd(minutes), PackBcd(seconds), PackBcd(frames));
        }
        catch (ArgumentOutOfRangeException ex)
        {
            error = $"The MSF address is not valid: {ex.Message}";
            return false;
        }

        if (lba < 0)
        {
            error = "The MSF address precedes 00:02:00 (LBA 0).";
            return false;
        }

        return true;
    }

    /// <summary>Finds the track that physically contains the frame for an LBA.</summary>
    /// <param name="tracks">CHD track table.</param>
    /// <param name="baseFrame">Frame offset of LBA 0.</param>
    /// <param name="lba">Logical block address.</param>
    /// <returns>The containing track, or null when no track covers the frame.</returns>
    internal static ChdTrackInfo? FindTrackForLba(
        IReadOnlyList<ChdTrackInfo> tracks,
        ulong baseFrame,
        long lba
    )
    {
        ArgumentNullException.ThrowIfNull(tracks);
        if (lba < 0)
            return null;

        var frame = (ulong)lba + baseFrame;
        foreach (var track in tracks)
        {
            var trackFrames =
                (ulong)Math.Max(track.Frames, 0) + (ulong)Math.Max(track.ExtraFrames, 0);
            if (frame >= track.StartFrame && frame < track.StartFrame + trackFrames)
                return track;
        }

        return null;
    }

    /// <summary>
    ///     Validates an LBA against the CD/GD-ROM image bounds and track table.
    /// </summary>
    /// <param name="chd">Opened CHD image.</param>
    /// <param name="lba">Logical block address to validate.</param>
    /// <param name="track">Receives the containing track on success.</param>
    /// <param name="error">Receives a user-facing error, or null on success.</param>
    /// <returns>True when the LBA is valid.</returns>
    internal static bool ValidateLba(
        ChdFile chd,
        long lba,
        out ChdTrackInfo? track,
        out string? error
    )
    {
        ArgumentNullException.ThrowIfNull(chd);
        track = null;
        error = null;

        if (!chd.IsCd && !chd.IsGdRom)
        {
            error = "The CHD is not a CD or GD-ROM image.";
            return false;
        }

        if (chd.Tracks is not { Count: > 0 } tracks)
        {
            error = "The CHD has no CD/GD-ROM track table.";
            return false;
        }

        if (lba < 0)
        {
            error = "LBA must be zero or greater.";
            return false;
        }

        var maxLba = GetMaxLba(chd);
        if (maxLba < 0 || lba > maxLba)
        {
            error =
                maxLba < 0
                    ? "The image contains no addressable CD frames."
                    : $"LBA {lba} is outside the image (valid LBA range is 0..{maxLba}).";
            return false;
        }

        var baseFrame = GetBaseFrame(tracks[0]);
        track = FindTrackForLba(tracks, baseFrame, lba);
        if (track is null)
        {
            error = $"LBA {lba} is not covered by the CHD track table.";
            return false;
        }

        return true;
    }

    /// <summary>Packs a decimal 0-99 value into BCD.</summary>
    /// <param name="value">Value to pack.</param>
    /// <returns>The BCD byte.</returns>
    private static byte PackBcd(int value)
    {
        return (byte)(((value / 10) << 4) | (value % 10));
    }
}

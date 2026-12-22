using CCDSharp;
using CCDSharp.Models;
using CCDSharp.Parsers;
using CCDSharp.Writers;

namespace CHDStudio.Tests;

public class CcdParserTests : IDisposable
{
    private const string FullCcd = """
                                   [CloneCD]
                                   Version=3

                                   [Disc]
                                   TocEntries=3
                                   Sessions=1
                                   DataTracksScrambled=0
                                   CDTextLength=0
                                   CATALOG=1234567890123

                                   [Session 1]
                                   [TRACK 1]
                                   MODE=1
                                   INDEX 1=0

                                   [TRACK 2]
                                   MODE=0
                                   INDEX 0=100
                                   INDEX 1=150
                                   FLAGS=DCP
                                   ISRC=ABC123456789
                                   """;

    private const string TruripCcd = """
                                       [CloneCD]
                                       Version=3

                                       [Disc]
                                       TocEntries=4
                                       Sessions=1
                                       DataTracksScrambled=0
                                       CDTextLength=0

                                       [Session 1]
                                       PreGapMode=2
                                       PreGapSubC=0

                                       [Entry 0]
                                       Session=1
                                       Point=0xa0
                                       ADR=0x01
                                       Control=0x04
                                       TrackNo=0
                                       AMin=0
                                       ASec=0
                                       AFrame=0
                                       ALBA=-150
                                       Zero=0
                                       PMin=1
                                       PSec=0
                                       PFrame=0
                                       PLBA=4350

                                       [Entry 1]
                                       Session=1
                                       Point=0xa1
                                       ADR=0x01
                                       Control=0x04
                                       TrackNo=0
                                       AMin=0
                                       ASec=0
                                       AFrame=0
                                       ALBA=-150
                                       Zero=0
                                       PMin=1
                                       PSec=0
                                       PFrame=0
                                       PLBA=4350

                                       [Entry 2]
                                       Session=1
                                       Point=0xa2
                                       ADR=0x01
                                       Control=0x04
                                       TrackNo=0
                                       AMin=0
                                       ASec=0
                                       AFrame=0
                                       ALBA=-150
                                       Zero=0
                                       PMin=0
                                       PSec=26
                                       PFrame=36
                                       PLBA=1836

                                       [Entry 3]
                                       Session=1
                                       Point=0x01
                                       ADR=0x01
                                       Control=0x04
                                       TrackNo=0
                                       AMin=0
                                       ASec=0
                                       AFrame=0
                                       ALBA=-150
                                       Zero=0
                                       PMin=0
                                       PSec=2
                                       PFrame=0
                                       PLBA=0
                                       """;

    private readonly string _tempDir = Path.Combine(
        Path.GetTempPath(),
        $"CcdParserTests_{Guid.NewGuid():N}"
    );

    public CcdParserTests()
    {
        Directory.CreateDirectory(_tempDir);
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_tempDir)) Directory.Delete(_tempDir, true);
        }
        catch
        {
            /* ignore */
        }

        GC.SuppressFinalize(this);
    }

    private static DiscImage Parse(string content)
    {
        using var reader = new StringReader(content);
        return CcdParser.Parse(reader);
    }

    private string WriteCcd(string name, string content)
    {
        var path = Path.Combine(_tempDir, name);
        File.WriteAllText(path, content);
        return path;
    }

    /// <summary>
    ///     Writes a raw .img whose first sector carries a valid sync mark and the given mode byte.
    /// </summary>
    private static void WriteImageWithModeByte(string path, byte modeByte, int sectors = 1)
    {
        var image = new byte[SectorConstants.RawSectorSize * sectors];
        SectorConstants.SyncMark.CopyTo(image, 0);
        image[SectorConstants.ModeOffset] = modeByte;
        File.WriteAllBytes(path, image);
    }

    [Fact]
    public void ParseReadsCloneCdVersion()
    {
        var disc = Parse(FullCcd);

        Assert.Equal(3, disc.Version);
    }

    [Fact]
    public void ParseReadsDiscFields()
    {
        var disc = Parse(FullCcd);

        Assert.Equal(3, disc.TocEntries);
        Assert.Equal(1, disc.Sessions);
        Assert.False(disc.DataTracksScrambled);
        Assert.Equal(0, disc.CdTextLength);
        Assert.Equal("1234567890123", disc.Catalog);
    }

    [Fact]
    public void ParseReadsAllTracks()
    {
        var disc = Parse(FullCcd);

        Assert.Equal(2, disc.Tracks.Count);
        Assert.Equal(1, disc.Tracks[0].Number);
        Assert.Equal(2, disc.Tracks[1].Number);
    }

    [Fact]
    public void ParseMapsModeOneToMode1()
    {
        var disc = Parse(FullCcd);

        Assert.Equal(TrackMode.Mode1, disc.Tracks[0].Mode);
        Assert.Equal("MODE1/2352", disc.Tracks[0].CueTrackType);
    }

    [Fact]
    public void ParseMapsModeZeroToAudio()
    {
        var disc = Parse(FullCcd);

        Assert.Equal(TrackMode.Audio, disc.Tracks[1].Mode);
        Assert.True(disc.Tracks[1].IsAudio);
    }

    [Fact]
    public void ParseReadsTrackIndexes()
    {
        var disc = Parse(FullCcd);

        Assert.Equal(0, disc.Tracks[0].Index01Lba);
        Assert.Equal(100, disc.Tracks[1].Indexes[0]);
        Assert.Equal(150, disc.Tracks[1].Index01Lba);
    }

    [Fact]
    public void ParseReadsFlagsAndIsrc()
    {
        var disc = Parse(FullCcd);

        Assert.Equal("DCP", disc.Tracks[1].Flags);
        Assert.Equal("ABC123456789", disc.Tracks[1].Isrc);
    }

    [Fact]
    public void ParseMapsModeTwoToMode2()
    {
        var disc = Parse(
            """
            [TRACK 1]
            MODE=2
            INDEX 1=0
            """
        );

        Assert.Equal(TrackMode.Mode2, disc.Tracks[0].Mode);
        Assert.Equal("MODE2/2352", disc.Tracks[0].CueTrackType);
    }

    [Fact]
    public void ParseUnknownModeFallsBackToMode1()
    {
        var disc = Parse(
            """
            [TRACK 1]
            MODE=9
            INDEX 1=0
            """
        );

        Assert.Equal(TrackMode.Mode1, disc.Tracks[0].Mode);
    }

    [Fact]
    public void ParseTrackNumberGapCreatesPlaceholderTracks()
    {
        var disc = Parse(
            """
            [TRACK 3]
            MODE=1
            INDEX 1=0
            """
        );

        Assert.Equal(3, disc.Tracks.Count);
        Assert.Equal(1, disc.Tracks[0].Number);
        Assert.Equal(2, disc.Tracks[1].Number);
        Assert.Equal(3, disc.Tracks[2].Number);
        Assert.Equal(TrackMode.Mode1, disc.Tracks[2].Mode);
    }

    [Fact]
    public void ParseSessionSectionResetsTrackContext()
    {
        var disc = Parse(
            """
            [TRACK 1]
            MODE=1
            INDEX 1=0
            [Session 2]
            INDEX 1=999
            """
        );

        Assert.Equal(0, disc.Tracks[0].Index01Lba);
    }

    [Fact]
    public void ParseEntrySectionResetsTrackContext()
    {
        var disc = Parse(
            """
            [TRACK 1]
            MODE=1
            INDEX 1=0
            [Entry 0]
            INDEX 1=999
            """
        );

        Assert.Equal(0, disc.Tracks[0].Index01Lba);
    }

    [Fact]
    public void ParseDerivesTrackFromTocEntriesWhenNoTrackSectionsExist()
    {
        // trurip descriptors carry the whole layout as [Entry N] TOC rows and omit the [TRACK N]
        // sections. The 3DO TOSEC-ISO sets look like this, and the missing fallback produced a cue
        // with zero tracks, which made chdman loop forever instead of failing.
        var disc = Parse(TruripCcd);

        var track = Assert.Single(disc.Tracks);
        Assert.Equal(1, track.Number);
        Assert.Equal(TrackMode.Mode1, track.Mode);
        Assert.Equal(0, track.Index01Lba);
    }

    [Fact]
    public void ParseDerivesAudioTrackFromTocControlFlags()
    {
        var disc = Parse(
            """
            [Entry 1]
            Point=0x01
            Control=0x00
            PLBA=0
            """
        );

        Assert.Equal(TrackMode.Audio, Assert.Single(disc.Tracks).Mode);
    }

    [Fact]
    public void ParseDerivesEveryTrackFromTocEntries()
    {
        var disc = Parse(
            """
            [Entry 0]
            Point=0x01
            Control=0x04
            PLBA=0

            [Entry 1]
            Point=0x02
            Control=0x04
            PLBA=1000

            [Entry 2]
            Point=0x03
            Control=0x00
            PLBA=2000
            """
        );

        Assert.Equal(3, disc.Tracks.Count);
        Assert.Equal(new[] { 0, 1000, 2000 }, disc.Tracks.Select(static t => t.Index01Lba));
        Assert.Equal(
            new[] { TrackMode.Mode1, TrackMode.Mode1, TrackMode.Audio },
            disc.Tracks.Select(static t => t.Mode)
        );
    }

    [Fact]
    public void ParseIgnoresTocEntriesOutsideTheTrackNumberRange()
    {
        var disc = Parse(
            """
            [Entry 0]
            Point=0xa0
            Control=0x04
            PLBA=4350

            [Entry 1]
            Point=0xa1
            Control=0x04
            PLBA=4350

            [Entry 2]
            Point=0xa2
            Control=0x04
            PLBA=1836
            """
        );

        Assert.Empty(disc.Tracks);
    }

    [Fact]
    public void ParseTrackSectionsWinOverTocEntries()
    {
        var disc = Parse(
            """
            [TRACK 1]
            MODE=2
            INDEX 1=42

            [Entry 1]
            Point=0x01
            Control=0x04
            PLBA=0
            """
        );

        var track = Assert.Single(disc.Tracks);
        Assert.Equal(TrackMode.Mode2, track.Mode);
        Assert.Equal(42, track.Index01Lba);
    }

    [Fact]
    public void ParseTocEntryAcceptsDecimalPointAndControl()
    {
        var disc = Parse(
            """
            [Entry 1]
            Point=1
            Control=4
            PLBA=0
            """
        );

        Assert.Equal(TrackMode.Mode1, Assert.Single(disc.Tracks).Mode);
    }

    [Fact]
    public void ParseDetectsModeTwoFromTheFirstSectorHeader()
    {
        var path = WriteCcd(
            "mode2.ccd",
            """
            [Entry 1]
            Point=0x01
            Control=0x04
            PLBA=0
            """
        );
        WriteImageWithModeByte(Path.Combine(_tempDir, "mode2.img"), 2);

        var disc = CcdParser.Parse(path);

        Assert.Equal(TrackMode.Mode2, Assert.Single(disc.Tracks).Mode);
    }

    [Fact]
    public void ParseRefinesTrackModeFromSectorHeaderEvenWhenTrackSectionIsWrong()
    {
        var path = WriteCcd(
            "wrongmode.ccd",
            """
            [CloneCD]
            Version=3

            [Disc]
            TocEntries=1
            Sessions=1

            [Entry 0]
            Session=1
            Point=0x01
            Control=0x04
            PLBA=0

            [TRACK 1]
            MODE=1
            INDEX 1=0
            """
        );
        WriteImageWithModeByte(Path.Combine(_tempDir, "wrongmode.img"), 2);

        var disc = CcdParser.Parse(path);

        Assert.Equal(TrackMode.Mode2, Assert.Single(disc.Tracks).Mode);
    }

    [Fact]
    public void ParseLeavesScrambledTrackModesAlone()
    {
        var path = WriteCcd(
            "scrambledmode.ccd",
            """
            [CloneCD]
            Version=3

            [Disc]
            TocEntries=1
            Sessions=1
            DataTracksScrambled=1

            [Entry 0]
            Session=1
            Point=0x01
            Control=0x04
            PLBA=0

            [TRACK 1]
            MODE=1
            INDEX 1=0
            """
        );
        WriteImageWithModeByte(Path.Combine(_tempDir, "scrambledmode.img"), 2);

        var disc = CcdParser.Parse(path);

        Assert.Equal(TrackMode.Mode1, Assert.Single(disc.Tracks).Mode);
    }

    [Fact]
    public void ParseReadsCdTextEntryBytes()
    {
        var disc = Parse(
            """
            [CDText]
            Entries=2
            Entry 0 = 80 00 00 00 41 42 43 44 45 46 47 48 49 4A 4B 4C 4D 4E
            Entry 1 = 81 01 00 00 01 02
            """
        );

        Assert.Equal(
            new byte[]
            {
                0x80, 0x00, 0x00, 0x00, 0x41, 0x42, 0x43, 0x44,
                0x45, 0x46, 0x47, 0x48, 0x49, 0x4A, 0x4B, 0x4C,
                0x4D, 0x4E, 0x81, 0x01, 0x00, 0x00, 0x01, 0x02
            },
            disc.CdTextData
        );
    }

    [Fact]
    public void ParseFallsBackToModeOneWhenTheTrackStartIsPastTheImageEnd()
    {
        var path = WriteCcd(
            "short.ccd",
            """
            [Entry 1]
            Point=0x01
            Control=0x04
            PLBA=500
            """
        );
        WriteImageWithModeByte(Path.Combine(_tempDir, "short.img"), 2);

        var disc = CcdParser.Parse(path);

        Assert.Equal(TrackMode.Mode1, Assert.Single(disc.Tracks).Mode);
    }

    [Fact]
    public void ConvertToCueBinWritesTrackForTocOnlyDescriptor()
    {
        var path = WriteCcd("toconly.ccd", TruripCcd);
        WriteImageWithModeByte(Path.Combine(_tempDir, "toconly.img"), 1, 32);

        var cuePath = CcdConverter.ConvertToCueBin(path, Path.Combine(_tempDir, "toconly.cue"));
        var cue = File.ReadAllText(cuePath);

        Assert.Contains("TRACK 01 MODE1/2352", cue, StringComparison.Ordinal);
        Assert.Contains("INDEX 01 00:00:00", cue, StringComparison.Ordinal);
    }

    [Fact]
    public void ConvertToCueBinRejectsDescriptorWithoutTracks()
    {
        // A FILE-only cue makes chdman report zero tracks and then spin forever, so the writer has
        // to reject the descriptor instead of emitting that cue.
        var path = WriteCcd("notracks.ccd", "[CloneCD]\r\nVersion=3\r\n");
        File.WriteAllBytes(
            Path.Combine(_tempDir, "notracks.img"),
            new byte[SectorConstants.RawSectorSize]
        );

        var ex = Assert.Throws<InvalidOperationException>(() =>
            CcdConverter.ConvertToCueBin(path, Path.Combine(_tempDir, "notracks.cue"))
        );

        Assert.Contains("no tracks", ex.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void ConvertToCueBinRejectsTrackWithoutIndexOne()
    {
        var path = WriteCcd(
            "noindex.ccd",
            """
            [TRACK 1]
            MODE=1
            """
        );
        File.WriteAllBytes(
            Path.Combine(_tempDir, "noindex.img"),
            new byte[SectorConstants.RawSectorSize]
        );

        var ex = Assert.Throws<InvalidOperationException>(() =>
            CcdConverter.ConvertToCueBin(path, Path.Combine(_tempDir, "noindex.cue"))
        );

        Assert.Contains("INDEX 01", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void ParseEmptyContentReturnsEmptyDisc()
    {
        var disc = Parse(string.Empty);

        Assert.Empty(disc.Tracks);
        Assert.Equal(0, disc.Version);
        Assert.Null(disc.Catalog);
    }

    [Fact]
    public void ParseIgnoresBlankLinesAndUnknownFields()
    {
        var disc = Parse(
            """

            [CloneCD]
            Version=3

            UnknownField=1

            [TRACK 1]
            MODE=1
            SOMETHING=else
            INDEX 1=42
            """
        );

        Assert.Equal(3, disc.Version);
        Assert.Equal(42, disc.Tracks[0].Index01Lba);
    }

    [Fact]
    public void ParseDuplicateIndexKeepsLastValue()
    {
        var disc = Parse(
            """
            [TRACK 1]
            MODE=1
            INDEX 1=10
            INDEX 1=20
            """
        );

        Assert.Equal(20, disc.Tracks[0].Index01Lba);
    }

    [Fact]
    public void ParseDataTracksScrambledOneIsTrue()
    {
        var disc = Parse(
            """
            [Disc]
            DataTracksScrambled=1
            """
        );

        Assert.True(disc.DataTracksScrambled);
    }

    [Fact]
    public void ParseFlagsAreTrimmed()
    {
        var disc = Parse(
            """
            [TRACK 1]
            MODE=1
            INDEX 1=0
            FLAGS=  DCP 4CH
            """
        );

        Assert.Equal("DCP 4CH", disc.Tracks[0].Flags);
    }

    [Fact]
    public void ParseIsrcIsTrimmed()
    {
        var disc = Parse(
            """
            [TRACK 1]
            MODE=1
            INDEX 1=0
            ISRC=  ABC123456789
            """
        );

        Assert.Equal("ABC123456789", disc.Tracks[0].Isrc);
    }

    [Fact]
    public void ParseWithHugeTocEntriesDoesNotAllocateUnboundedTracks()
    {
        // Regression: the declared TOC entry count was trusted as the track-number bound, so a
        // descriptor claiming billions of entries made the parser allocate a Track for every
        // number up to the track it saw (OOM). The bound is now clamped to 99.
        var disc = Parse(
            """
            [Disc]
            TocEntries=2000000000

            [TRACK 2000000000]
            MODE=1
            INDEX 1=0
            """
        );

        Assert.Empty(disc.Tracks);
    }

    [Fact]
    public void ParseWithOverflowingFieldValuesDoesNotThrow()
    {
        var disc = Parse(
            """
            [CloneCD]
            Version=99999999999

            [Disc]
            TocEntries=99999999999
            Sessions=99999999999

            [TRACK 99999999999]
            MODE=1
            """
        );

        Assert.Equal(0, disc.Version);
        Assert.Empty(disc.Tracks);
    }

    [Fact]
    public void ParseFileThrowsFileNotFoundExceptionWhenMissing()
    {
        var missing = Path.Combine(_tempDir, "missing.ccd");

        Assert.Throws<FileNotFoundException>(() => CcdParser.Parse(missing));
    }

    [Fact]
    public void ParseFileReadsContentFromDisk()
    {
        var path = WriteCcd("game.ccd", FullCcd);

        var disc = CcdParser.Parse(path);

        Assert.Equal(2, disc.Tracks.Count);
        Assert.Equal(path, disc.FilePath);
    }

    [Fact]
    public void ParseFileResolvesImgAndSubPaths()
    {
        var path = WriteCcd("game.ccd", FullCcd);
        var imgPath = Path.Combine(_tempDir, "game.img");
        var subPath = Path.Combine(_tempDir, "game.sub");
        File.WriteAllBytes(imgPath, [1, 2, 3]);
        File.WriteAllBytes(subPath, [4, 5, 6]);

        var disc = CcdParser.Parse(path);

        Assert.Equal(imgPath, disc.ImgFilePath);
        Assert.Equal(subPath, disc.SubFilePath);
    }

    [Fact]
    public void ParseFileWithoutCompanionFilesLeavesPathsNull()
    {
        var path = WriteCcd("lonely.ccd", FullCcd);

        var disc = CcdParser.Parse(path);

        Assert.Null(disc.ImgFilePath);
        Assert.Null(disc.SubFilePath);
    }

    [Fact]
    public void ParseReaderWithoutPathLeavesFilePathsNull()
    {
        var disc = Parse(FullCcd);

        Assert.Null(disc.FilePath);
        Assert.Null(disc.ImgFilePath);
        Assert.Null(disc.SubFilePath);
    }

    [Fact]
    public void ParseReaderWithPathResolvesCompanions()
    {
        var path = WriteCcd("reader.ccd", FullCcd);
        File.WriteAllBytes(Path.Combine(_tempDir, "reader.img"), [1]);

        using var reader = new StringReader(FullCcd);
        var disc = CcdParser.Parse(reader, path);

        Assert.Equal(path, disc.FilePath);
        Assert.Equal(Path.Combine(_tempDir, "reader.img"), disc.ImgFilePath);
        Assert.Null(disc.SubFilePath);
    }

    [Theory]
    [InlineData(0, 0, 0, 0)]
    [InlineData(74, 0, 0, 74)]
    [InlineData(75, 0, 1, 0)]
    [InlineData(4499, 0, 59, 74)]
    [InlineData(4500, 1, 0, 0)]
    [InlineData(4501, 1, 0, 1)]
    [InlineData(12345, 2, 44, 45)]
    [InlineData(450000, 100, 0, 0)]
    public void LbaToMsfConvertsCorrectly(int lba, int minutes, int seconds, int frames)
    {
        var result = CcdParser.LbaToMsf(lba);

        Assert.Equal((minutes, seconds, frames), result);
    }

    [Theory]
    [InlineData(0, 0, 0, "00:00:00")]
    [InlineData(0, 0, 5, "00:00:05")]
    [InlineData(1, 2, 3, "01:02:03")]
    [InlineData(12, 34, 56, "12:34:56")]
    [InlineData(99, 59, 74, "99:59:74")]
    public void FormatMsfPadsAllComponents(int minutes, int seconds, int frames, string expected)
    {
        Assert.Equal(expected, CcdParser.FormatMsf(minutes, seconds, frames));
    }

    [Fact]
    public void MultiSessionTrackIndexesAreShiftedOntoTheDiscTimeline()
    {
        var disc = Parse(
            """
            [CloneCD]
            Version=3

            [Disc]
            TocEntries=8
            Sessions=2

            [Session 1]
            [Entry 0]
            Session=1
            Point=0xa0
            Control=0x04
            PLBA=4350

            [Entry 1]
            Session=1
            Point=0x01
            Control=0x04
            PLBA=0

            [Entry 2]
            Session=1
            Point=0x02
            Control=0x00
            PLBA=1000

            [TRACK 1]
            MODE=1
            INDEX 1=0

            [TRACK 2]
            MODE=0
            INDEX 0=950
            INDEX 1=1000

            [Session 2]
            [Entry 3]
            Session=2
            Point=0xa0
            Control=0x04
            PLBA=9800

            [Entry 4]
            Session=2
            Point=0x03
            Control=0x00
            PLBA=5000

            [Entry 5]
            Session=2
            Point=0x04
            Control=0x00
            PLBA=5150

            [TRACK 3]
            MODE=0
            INDEX 1=0

            [TRACK 4]
            MODE=0
            INDEX 0=100
            INDEX 1=150
            """
        );

        Assert.Equal(5000, disc.Tracks[2].Index01Lba);
        Assert.Equal(5100, disc.Tracks[3].Indexes[0]);
        Assert.Equal(5150, disc.Tracks[3].Index01Lba);

        var cue = CcdConverter.GenerateCueSheet(disc, "game.bin");
        Assert.Contains("INDEX 01 01:06:50", cue, StringComparison.Ordinal);
        Assert.Contains("INDEX 00 01:08:00", cue, StringComparison.Ordinal);
        Assert.Contains("INDEX 01 01:08:50", cue, StringComparison.Ordinal);
    }

    [Fact]
    public void CueSheetWritesIndex00ForDataTracks()
    {
        var disc = Parse(
            """
            [TRACK 1]
            MODE=1
            INDEX 1=0

            [TRACK 2]
            MODE=1
            INDEX 0=100
            INDEX 1=150
            """
        );

        var cue = CcdConverter.GenerateCueSheet(disc, "game.bin");
        var trackTwo = cue[cue.IndexOf("TRACK 02", StringComparison.Ordinal)..];

        Assert.Contains("INDEX 00 00:01:25", trackTwo, StringComparison.Ordinal);
        Assert.Contains("INDEX 01 00:02:00", trackTwo, StringComparison.Ordinal);
    }

    [Fact]
    public void ConvertToCueBinAcceptsRelativeCuePathWithoutADirectory()
    {
        var ccdPath = WriteCcd("relative.ccd", FullCcd);
        var imgPath = Path.Join(_tempDir, "relative.img");
        WriteImageWithModeByte(imgPath, 1);
        var originalDirectory = Environment.CurrentDirectory;
        var cueName = $"relative_{Guid.NewGuid():N}.cue";

        try
        {
            Environment.CurrentDirectory = _tempDir;
            var cuePath = CcdConverter.ConvertToCueBin(ccdPath, cueName);
            Assert.True(File.Exists(cuePath));

            var cue = File.ReadAllText(cuePath);
            Assert.Contains("FILE \"relative.img\" BINARY", cue, StringComparison.Ordinal);
        }
        finally
        {
            Environment.CurrentDirectory = originalDirectory;
        }
    }

    [Fact]
    public void ParseFileResolvesCompanionsCaseInsensitively()
    {
        var path = WriteCcd("UPPER.CCD", FullCcd);
        var imgPath = Path.Join(_tempDir, "UPPER.IMG");
        var subPath = Path.Join(_tempDir, "UPPER.SUB");
        File.WriteAllBytes(imgPath, [1, 2, 3]);
        File.WriteAllBytes(subPath, [4, 5, 6]);

        var disc = CcdParser.Parse(path);

        Assert.NotNull(disc.ImgFilePath);
        Assert.NotNull(disc.SubFilePath);
        var comparison = OperatingSystem.IsWindows()
            ? StringComparison.OrdinalIgnoreCase
            : StringComparison.Ordinal;
        Assert.True(string.Equals(imgPath, disc.ImgFilePath, comparison));
        Assert.True(string.Equals(subPath, disc.SubFilePath, comparison));
    }

    [Fact]
    public void SubcodeParserRejectsNegativeAndOverflowingIndexes()
    {
        var subPath = Path.Join(_tempDir, "subcode.sub");
        var bytes = new byte[SubcodeParser.SubchannelSize * 2];
        bytes[0] = 0x11;
        bytes[SubcodeParser.SubchannelSize] = 0x22;
        File.WriteAllBytes(subPath, bytes);
        using var parser = new SubcodeParser(subPath);

        Assert.Null(parser.ReadSubchannel(-1));
        Assert.Null(parser.ReadSubchannel(2));
        Assert.Null(parser.ReadSubchannel(long.MaxValue));
        Assert.Empty(parser.ReadSubchannels(-1, 1));
        Assert.Empty(parser.ReadSubchannels(0, -1));
        Assert.Empty(parser.ReadSubchannels(long.MaxValue, 1));
        Assert.Equal(2, parser.ReadSubchannels(0, int.MaxValue).Count);
        Assert.Equal(0x11, parser.ReadSubchannel(0)![0]);
        Assert.Equal(0x22, parser.ReadSubchannel(1)![0]);
    }

    [Fact]
    public void IsoWriterStopsDataTrackBeforeNextTrackPregap()
    {
        var imgPath = Path.Join(_tempDir, "pregap-data.img");
        var img = new byte[SectorConstants.RawSectorSize * 6];
        for (var sector = 0; sector < 6; sector++)
        {
            var start = sector * SectorConstants.RawSectorSize;
            SectorConstants.SyncMark.CopyTo(img, start);
            img[start + SectorConstants.ModeOffset] = 1;
            img[start + SectorConstants.Mode1DataOffset] = (byte)(sector + 1);
        }

        File.WriteAllBytes(imgPath, img);
        var disc = new DiscImage { ImgFilePath = imgPath };
        var dataTrack = new Track { Number = 1, Mode = TrackMode.Mode1 };
        dataTrack.Indexes[1] = 0;
        var nextTrack = new Track { Number = 2, Mode = TrackMode.Audio };
        nextTrack.Indexes[0] = 3;
        nextTrack.Indexes[1] = 5;
        disc.Tracks.Add(dataTrack);
        disc.Tracks.Add(nextTrack);

        var isoPath = Path.Join(_tempDir, "pregap-data.iso");
        IsoWriter.Write(disc, isoPath);

        var iso = File.ReadAllBytes(isoPath);
        Assert.Equal(3 * SectorConstants.UserDataSize, iso.Length);
        Assert.Equal(3, iso[^SectorConstants.UserDataSize]);
    }

    [Fact]
    public void IsoWriterRejectsMode2Form2Sectors()
    {
        var imgPath = Path.Join(_tempDir, "form2-data.img");
        var img = new byte[SectorConstants.RawSectorSize];
        SectorConstants.SyncMark.CopyTo(img, 0);
        img[SectorConstants.ModeOffset] = 2;
        img[18] = 0x20;
        File.WriteAllBytes(imgPath, img);

        var ex = Assert.Throws<InvalidOperationException>(() =>
            IsoWriter.Write(imgPath, Path.Join(_tempDir, "form2-data.iso"))
        );
        Assert.Contains("Mode 1 or Mode 2 Form 1", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void IsoWriterRejectsPartialTrailingSector()
    {
        // A .img whose length is not a whole number of 2352-byte sectors is truncated; silently
        // dropping the tail would convert a damaged image as if it were complete.
        var imgPath = Path.Combine(_tempDir, "partial.img");
        File.WriteAllBytes(imgPath, new byte[SectorConstants.RawSectorSize + 10]);

        Assert.Throws<InvalidOperationException>(() =>
            IsoWriter.Write(imgPath, Path.Combine(_tempDir, "partial.iso"))
        );
    }

    [Fact]
    public void IsoWriterWritesWholeSectors()
    {
        var imgPath = Path.Combine(_tempDir, "whole.img");
        var img = new byte[SectorConstants.RawSectorSize * 2];
        for (var i = 0; i < SectorConstants.SyncMark.Length; i++)
        {
            img[i] = SectorConstants.SyncMark[i];
            img[SectorConstants.RawSectorSize + i] = SectorConstants.SyncMark[i];
        }

        img[SectorConstants.ModeOffset] = 1;
        img[SectorConstants.RawSectorSize + SectorConstants.ModeOffset] = 1;

        File.WriteAllBytes(imgPath, img);
        var isoPath = IsoWriter.Write(imgPath, Path.Combine(_tempDir, "whole.iso"));

        Assert.Equal(SectorConstants.UserDataSize * 2, new FileInfo(isoPath).Length);
    }
}
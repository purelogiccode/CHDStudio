using System.Text;
using CHDStudio.Utilities;

namespace CHDStudio.Tests;

public class CueNormalizerTests : IDisposable
{
    private readonly string _tempDir;

    static CueNormalizerTests()
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
    }

    public CueNormalizerTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), $"CueNormalizerTests_{Guid.NewGuid():N}");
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

    private string CreateFile(string name, string content, Encoding? encoding = null)
    {
        var path = Path.Combine(_tempDir, name);
        File.WriteAllText(path, content, encoding ?? Encoding.UTF8);
        return path;
    }

    // ---- Encoding detection (GameFileParser) ----

    [Fact]
    public async Task GetReferencedFilesFromCueAsyncKoreanCp949CueResolvesKoreanBin()
    {
        const string koreanName = "진설 사무라이 스피리츠 무사도열전.bin";
        CreateFile(koreanName, "dummy");
        var cuePath = CreateFile(
            "game.cue",
            $"FILE \"{koreanName}\" BINARY\r\n  TRACK 01 MODE2/2352\r\n    INDEX 01 00:00:00",
            Encoding.GetEncoding(949)
        );

        var result = await GameFileParser.GetReferencedFilesFromCueAsync(
            cuePath,
            static _ => { },
            CancellationToken.None
        );

        Assert.Single(result);
        Assert.Equal(Path.Combine(_tempDir, koreanName), result[0]);
    }

    [Fact]
    public async Task GetReferencedFilesFromCueAsyncRussianCp1251CueResolvesCyrillicBin()
    {
        const string russianName = "Буря в пустыне-Vermilion Desert.bin";
        CreateFile(russianName, "dummy");
        var cuePath = CreateFile(
            "game.cue",
            $"FILE \"{russianName}\" BINARY\r\n  TRACK 01 MODE2/2352\r\n    INDEX 01 00:00:00",
            Encoding.GetEncoding(1251)
        );

        var result = await GameFileParser.GetReferencedFilesFromCueAsync(
            cuePath,
            static _ => { },
            CancellationToken.None
        );

        Assert.Single(result);
        Assert.Equal(Path.Combine(_tempDir, russianName), result[0]);
    }

    [Fact]
    public async Task GetReferencedFilesFromCueAsyncJapaneseCp932CueResolvesJapaneseBin()
    {
        const string japaneseName = "バトルアスリーテス.bin";
        CreateFile(japaneseName, "dummy");
        var cuePath = CreateFile(
            "game.cue",
            $"FILE \"{japaneseName}\" BINARY\r\n  TRACK 01 MODE2/2352\r\n    INDEX 01 00:00:00",
            Encoding.GetEncoding(932)
        );

        var result = await GameFileParser.GetReferencedFilesFromCueAsync(
            cuePath,
            static _ => { },
            CancellationToken.None
        );

        Assert.Single(result);
        Assert.Equal(Path.Combine(_tempDir, japaneseName), result[0]);
    }

    [Fact]
    public async Task GetReferencedFilesFromCueAsyncUtf8NoBomJapaneseCueResolves()
    {
        const string japaneseName = "バトルアスリーテス.bin";
        CreateFile(japaneseName, "dummy");
        var cuePath = CreateFile(
            "game.cue",
            $"FILE \"{japaneseName}\" BINARY\r\n  TRACK 01 MODE2/2352\r\n    INDEX 01 00:00:00",
            new UTF8Encoding(false)
        );

        var result = await GameFileParser.GetReferencedFilesFromCueAsync(
            cuePath,
            static _ => { },
            CancellationToken.None
        );

        Assert.Single(result);
        Assert.Equal(Path.Combine(_tempDir, japaneseName), result[0]);
    }

    [Fact]
    public async Task GetReferencedFilesFromCueAsyncLatin1CueWithSjsValidBytesResolvesViaFilesystem()
    {
        // The 'é' (0xE9) followed by 'm' (0x6D) forms a *valid* Shift-JIS pair, so both CP1252
        // and CP932 decode this cue with zero replacement characters. The filesystem-resolution
        // scoring must pick CP1252 because only that decoding matches the file on disk.
        const string latinName = "Pokémon - Red.bin";
        CreateFile(latinName, "dummy");
        var cuePath = CreateFile(
            "game.cue",
            $"FILE \"{latinName}\" BINARY\r\n  TRACK 01 MODE2/2352\r\n    INDEX 01 00:00:00",
            Encoding.GetEncoding(1252)
        );

        var result = await GameFileParser.GetReferencedFilesFromCueAsync(
            cuePath,
            static _ => { },
            CancellationToken.None
        );

        Assert.Single(result);
        Assert.Equal(Path.Combine(_tempDir, latinName), result[0]);
    }

    [Fact]
    public async Task GetReferencedFilesFromCueAsyncUtf32LeBomCueResolves()
    {
        const string name = "game.bin";
        CreateFile(name, "dummy");
        var cuePath = Path.Combine(_tempDir, "utf32.cue");
        const string content =
            $"FILE \"{name}\" BINARY\r\n  TRACK 01 MODE2/2352\r\n    INDEX 01 00:00:00";
        var bytes = new UTF32Encoding(false, true)
            .GetPreamble()
            .Concat(new UTF32Encoding(false, false).GetBytes(content))
            .ToArray();
        await File.WriteAllBytesAsync(cuePath, bytes);

        var result = await GameFileParser.GetReferencedFilesFromCueAsync(
            cuePath,
            static _ => { },
            CancellationToken.None
        );

        Assert.Single(result);
        Assert.Equal(Path.Combine(_tempDir, name), result[0]);
    }

    // ---- CueNormalizer: resolution ----

    [Fact]
    public async Task NormalizeAsyncCanonicalCueNeedsNoRewrite()
    {
        CreateFile("track1.bin", "dummy");
        var cuePath = CreateFile(
            "game.cue",
            "FILE \"track1.bin\" BINARY\r\n  TRACK 01 MODE2/2352\r\n    INDEX 01 00:00:00"
        );

        var result = await CueNormalizer.NormalizeAsync(cuePath, CancellationToken.None);

        Assert.False(result.NeedsRewrite);
        Assert.Empty(result.UnresolvedNames);
        Assert.Single(result.References);
        Assert.True(result.References[0].IsResolved);
        Assert.Equal("track1.bin", result.References[0].ResolvedName);
    }

    [Fact]
    public async Task NormalizeAsyncUnquotedFileLineIsRewrittenQuoted()
    {
        CreateFile("track1.bin", "dummy");
        var cuePath = CreateFile(
            "game.cue",
            "FILE track1.bin BINARY\n  TRACK 01 MODE2/2352\n    INDEX 01 00:00:00"
        );

        var result = await CueNormalizer.NormalizeAsync(cuePath, CancellationToken.None);

        Assert.True(result.NeedsRewrite);
        Assert.Contains(
            "FILE \"track1.bin\" BINARY",
            result.CanonicalCueText,
            StringComparison.Ordinal
        );
        Assert.Contains("    INDEX 01 00:00:00", result.CanonicalCueText, StringComparison.Ordinal);
    }

    [Fact]
    public async Task NormalizeAsyncCaseMismatchResolvesToOnDiskName()
    {
        CreateFile("track1.bin", "dummy");
        var cuePath = CreateFile(
            "game.cue",
            "FILE \"TRACK1.BIN\" BINARY\n  TRACK 01 MODE2/2352\n    INDEX 01 00:00:00"
        );

        var result = await CueNormalizer.NormalizeAsync(cuePath, CancellationToken.None);

        Assert.True(result.NeedsRewrite);
        Assert.True(result.References[0].IsResolved);
        Assert.Equal("track1.bin", result.References[0].ResolvedName);
        Assert.Contains(
            "FILE \"track1.bin\" BINARY",
            result.CanonicalCueText,
            StringComparison.Ordinal
        );
    }

    [Fact]
    public async Task NormalizeAsyncZeroPaddingMismatchResolvesToOnDiskName()
    {
        CreateFile("Game (Track 2).bin", "dummy");
        CreateFile("Game (Track 1).bin", "dummy");
        var cuePath = CreateFile(
            "game.cue",
            "FILE \"Game (Track 02).bin\" BINARY\r\n  TRACK 01 MODE2/2352\r\n    INDEX 01 00:00:00\r\nFILE \"Game (Track 01).bin\" BINARY\r\n  TRACK 02 AUDIO\r\n    INDEX 01 00:00:00"
        );

        var result = await CueNormalizer.NormalizeAsync(cuePath, CancellationToken.None);

        Assert.Equal(2, result.References.Count);
        Assert.Equal("Game (Track 2).bin", result.References[0].ResolvedName);
        Assert.Equal("Game (Track 1).bin", result.References[1].ResolvedName);
        Assert.Contains(
            "FILE \"Game (Track 2).bin\" BINARY",
            result.CanonicalCueText,
            StringComparison.Ordinal
        );
        Assert.Contains(
            "FILE \"Game (Track 1).bin\" BINARY",
            result.CanonicalCueText,
            StringComparison.Ordinal
        );
    }

    [Fact]
    public async Task NormalizeAsyncMissingReferenceIsReportedUnresolved()
    {
        var cuePath = CreateFile(
            "game.cue",
            "FILE \"missing.bin\" BINARY\n  TRACK 01 MODE2/2352\n    INDEX 01 00:00:00"
        );

        var result = await CueNormalizer.NormalizeAsync(cuePath, CancellationToken.None);

        Assert.Single(result.UnresolvedNames);
        Assert.Equal("missing.bin", result.UnresolvedNames[0]);
        Assert.False(result.References[0].IsResolved);
    }

    [Fact]
    public async Task NormalizeAsyncKoreanCp949CueResolvesAndRewrites()
    {
        const string koreanName = "진설 사무라이 스피리츠 무사도열전.bin";
        CreateFile(koreanName, "dummy");
        var cuePath = CreateFile(
            "game.cue",
            $"FILE \"{koreanName}\" BINARY\r\n  TRACK 01 MODE2/2352\r\n    INDEX 01 00:00:00",
            Encoding.GetEncoding(949)
        );

        var result = await CueNormalizer.NormalizeAsync(cuePath, CancellationToken.None);

        Assert.Equal(Encoding.GetEncoding(949).CodePage, result.SourceEncoding.CodePage);
        Assert.True(result.References[0].IsResolved);
        Assert.Equal(koreanName, result.References[0].ResolvedName);
        Assert.Contains(
            $"FILE \"{koreanName}\" BINARY",
            result.CanonicalCueText,
            StringComparison.Ordinal
        );
    }

    // ---- CueNormalizer: transform hook (MP3 phase) ----

    [Fact]
    public async Task NormalizeAsyncTransformRewritesFileLineAndType()
    {
        CreateFile("track1.mp3", "dummy");
        var cuePath = CreateFile(
            "game.cue",
            "FILE \"track1.mp3\" MP3\r\n  TRACK 01 AUDIO\r\n    INDEX 01 00:00:00"
        );

        var result = await CueNormalizer.NormalizeAsync(
            cuePath,
            CancellationToken.None,
            static r =>
                string.Equals(r.TrackType, "MP3", StringComparison.Ordinal)
                    ? ("track01.wav", "WAVE")
                    : null
        );

        Assert.True(result.NeedsRewrite);
        Assert.Contains(
            "FILE \"track01.wav\" WAVE",
            result.CanonicalCueText,
            StringComparison.Ordinal
        );
        Assert.DoesNotContain("track1.mp3", result.CanonicalCueText, StringComparison.Ordinal);
    }

    [Fact]
    public async Task NormalizeAsyncTransformNullKeepsOriginalReference()
    {
        CreateFile("track1.bin", "dummy");
        var cuePath = CreateFile(
            "game.cue",
            "FILE \"track1.bin\" BINARY\n  TRACK 01 MODE2/2352\n    INDEX 01 00:00:00"
        );

        var result = await CueNormalizer.NormalizeAsync(
            cuePath,
            CancellationToken.None,
            static r =>
                string.Equals(r.TrackType, "MP3", StringComparison.Ordinal)
                    ? ("track01.wav", "WAVE")
                    : null
        );

        Assert.False(result.NeedsRewrite);
        Assert.Equal("track1.bin", result.References[0].ResolvedName);
    }

    // ---- CueNormalizer: TRACK type repair ----

    [Fact]
    public async Task NormalizeAsyncUnknownTrackTypeInfersRawCdMode()
    {
        var binPath = Path.Join(_tempDir, "game.bin");
        var sector = new byte[2352];
        byte[] sync =
        [
            0x00,
            0xFF,
            0xFF,
            0xFF,
            0xFF,
            0xFF,
            0xFF,
            0xFF,
            0xFF,
            0xFF,
            0xFF,
            0x00
        ];
        sync.CopyTo(sector, 0);
        sector[15] = 2;
        await File.WriteAllBytesAsync(binPath, sector);

        var cuePath = CreateFile(
            "unknown-raw.cue",
            "FILE \"game.bin\" BINARY\r\n  TRACK 01 UNKNOWN\r\n    INDEX 01 00:00:00"
        );

        var result = await CueNormalizer.NormalizeAsync(cuePath, CancellationToken.None);

        Assert.True(result.NeedsRewrite);
        Assert.Contains("TRACK 01 MODE2/2352", result.CanonicalCueText, StringComparison.Ordinal);
        Assert.DoesNotContain("UNKNOWN", result.CanonicalCueText, StringComparison.Ordinal);
    }

    [Fact]
    public async Task NormalizeAsyncUnknownTrackTypeInfersCookedIsoMode()
    {
        var isoPath = Path.Join(_tempDir, "game.iso");
        await File.WriteAllBytesAsync(isoPath, new byte[2048 * 4]);

        var cuePath = CreateFile(
            "unknown-iso.cue",
            "FILE \"game.iso\" BINARY\r\n  TRACK 01 UNKNOWN\r\n    INDEX 01 00:00:00"
        );

        var result = await CueNormalizer.NormalizeAsync(cuePath, CancellationToken.None);

        Assert.True(result.NeedsRewrite);
        Assert.Contains("TRACK 01 MODE1/2048", result.CanonicalCueText, StringComparison.Ordinal);
        Assert.DoesNotContain("UNKNOWN", result.CanonicalCueText, StringComparison.Ordinal);
    }

    [Fact]
    public async Task NormalizeAsyncAcceptedTrackTypeIsLeftAlone()
    {
        CreateFile("game.bin", "dummy");
        var cuePath = CreateFile(
            "known-type.cue",
            "FILE \"game.bin\" BINARY\r\n  TRACK 01 MODE2/2352\r\n    INDEX 01 00:00:00"
        );

        var result = await CueNormalizer.NormalizeAsync(cuePath, CancellationToken.None);

        Assert.False(result.NeedsRewrite);
        Assert.Contains("TRACK 01 MODE2/2352", result.CanonicalCueText, StringComparison.Ordinal);
    }

    [Fact]
    public async Task NormalizeAsyncLowercaseAcceptedTrackTypeIsUppercased()
    {
        CreateFile("game.bin", "dummy");
        var cuePath = CreateFile(
            "lowercase-type.cue",
            "FILE \"game.bin\" BINARY\r\n  TRACK 01 mode2/2352\r\n    INDEX 01 00:00:00"
        );

        var result = await CueNormalizer.NormalizeAsync(cuePath, CancellationToken.None);

        Assert.True(result.NeedsRewrite);
        Assert.Contains("TRACK 01 MODE2/2352", result.CanonicalCueText, StringComparison.Ordinal);
        Assert.DoesNotContain("mode2/2352", result.CanonicalCueText, StringComparison.Ordinal);
    }

    // ---- CueNormalizer: writing ----

    [Fact]
    public async Task WriteCanonicalCueAsyncWritesUtf8CrLfContent()
    {
        CreateFile("track1.bin", "dummy");
        var cuePath = CreateFile(
            "game.cue",
            "FILE track1.bin BINARY\n  TRACK 01 MODE2/2352\n    INDEX 01 00:00:00"
        );
        var result = await CueNormalizer.NormalizeAsync(cuePath, CancellationToken.None);
        var outputPath = Path.Combine(_tempDir, "normalized.cue");

        await CueNormalizer.WriteCanonicalCueAsync(outputPath, result, CancellationToken.None);

        var written = await File.ReadAllTextAsync(outputPath, Encoding.UTF8);
        Assert.Contains(
            "FILE \"track1.bin\" BINARY\r\n  TRACK 01 MODE2/2352\r\n    INDEX 01 00:00:00\r\n",
            written,
            StringComparison.Ordinal
        );
        Assert.DoesNotContain(
            "\n",
            written.Replace("\r\n", string.Empty),
            StringComparison.Ordinal
        );
    }

    // ---- CueNormalizer: cdrdao TOC descriptors ----

    [Fact]
    public async Task NormalizeAsyncTocDatafileKeepsOffsetArguments()
    {
        CreateFile("game.bin", "dummy");
        var tocPath = CreateFile(
            "game.toc",
            "TRACK MODE2_RAW\r\nDATAFILE \"game.bin\" 0 1000\r\nSTART"
        );

        var result = await CueNormalizer.NormalizeAsync(tocPath, CancellationToken.None);

        Assert.Empty(result.UnresolvedNames);
        var reference = Assert.Single(result.References);
        Assert.Equal("game.bin", reference.ResolvedName);
        Assert.False(result.NeedsRewrite);
        Assert.Equal(
            "TRACK MODE2_RAW\r\nDATAFILE \"game.bin\" 0 1000\r\nSTART\r\n",
            result.CanonicalCueText
        );
    }

    [Fact]
    public async Task NormalizeAsyncTocUnquotedDatafileGetsQuotedAndKeepsArguments()
    {
        CreateFile("game.bin", "dummy");
        var tocPath = CreateFile("game.toc", "TRACK MODE2_RAW\r\nDATAFILE game.bin 0 1000\r\n");

        var result = await CueNormalizer.NormalizeAsync(tocPath, CancellationToken.None);

        Assert.Empty(result.UnresolvedNames);
        Assert.True(result.NeedsRewrite);
        Assert.Contains(
            "DATAFILE \"game.bin\" 0 1000",
            result.CanonicalCueText,
            StringComparison.Ordinal
        );
    }

    [Fact]
    public async Task NormalizeAsyncTocPadCorrectedNameIsRewritten()
    {
        CreateFile("Game (Track 2).bin", "dummy");
        var tocPath = CreateFile(
            "game.toc",
            "TRACK AUDIO\r\nAUDIOFILE \"Game (Track 02).bin\" 0 00:01:00\r\n"
        );

        var result = await CueNormalizer.NormalizeAsync(tocPath, CancellationToken.None);

        Assert.Empty(result.UnresolvedNames);
        Assert.True(result.ReferencesChanged);
        Assert.Contains(
            "AUDIOFILE \"Game (Track 2).bin\" 0 00:01:00",
            result.CanonicalCueText,
            StringComparison.Ordinal
        );
    }

    // ---- CueNormalizer: type-less and escaped-quote FILE lines ----

    [Fact]
    public async Task NormalizeAsyncCueFileWithoutTypeInfersBinary()
    {
        CreateFile("track1.bin", "dummy");
        var cuePath = CreateFile(
            "game.cue",
            "FILE \"track1.bin\"\n  TRACK 01 MODE2/2352\n    INDEX 01 00:00:00"
        );

        var result = await CueNormalizer.NormalizeAsync(cuePath, CancellationToken.None);

        Assert.True(result.NeedsRewrite);
        Assert.Equal("BINARY", result.References[0].TrackType);
        Assert.Contains(
            "FILE \"track1.bin\" BINARY",
            result.CanonicalCueText,
            StringComparison.Ordinal
        );
    }

    [Fact]
    public async Task NormalizeAsyncCueBackslashEscapedQuotesResolveAndCanonicalize()
    {
        CreateFile("track01.bin", "dummy");
        var cuePath = CreateFile(
            "game.cue",
            "FILE \\\"track01.bin\\\"\n  TRACK 01 MODE2/2352\n    INDEX 01 00:00:00"
        );

        var result = await CueNormalizer.NormalizeAsync(cuePath, CancellationToken.None);

        Assert.Empty(result.UnresolvedNames);
        var reference = Assert.Single(result.References);
        Assert.Equal("track01.bin", reference.ResolvedName);
        Assert.True(result.NeedsRewrite);
        Assert.Contains(
            "FILE \"track01.bin\" BINARY",
            result.CanonicalCueText,
            StringComparison.Ordinal
        );
    }

    [Fact]
    public async Task NormalizeAsyncWrappedQuotedFileLineResolvesAndCanonicalizes()
    {
        const string name = "SIMPLE2000シリーズ Vol.69 THE ボードゲームコレクション.bin";
        CreateFile(name, "dummy");
        CreateFile("another.bin", "dummy");
        var cuePath = CreateFile(
            "game.cue",
            "FILE \"SIMPLE2000シリーズ Vol.69 THE ボードゲームコレクション\r\n.bin\" BINARY\r\n  TRACK 01 MODE2/2352\r\n    INDEX 01 00:00:00"
        );

        var result = await CueNormalizer.NormalizeAsync(cuePath, CancellationToken.None);

        Assert.Empty(result.UnresolvedNames);
        var reference = Assert.Single(result.References);
        Assert.True(reference.IsResolved);
        Assert.Equal(name, reference.ResolvedName);
        Assert.True(result.NeedsRewrite);
        Assert.Contains(
            $"FILE \"{name}\" BINARY",
            result.CanonicalCueText,
            StringComparison.Ordinal
        );
        Assert.DoesNotContain(
            "\n.bin\" BINARY",
            result.CanonicalCueText,
            StringComparison.Ordinal
        );
    }

    [Fact]
    public async Task NormalizeAsyncWrappedQuotedCp932FileLineResolvesAndCanonicalizes()
    {
        const string name = "SIMPLE2000シリーズ Vol.24 ボウリングHYPER.bin";
        CreateFile(name, "dummy");
        CreateFile("another.bin", "dummy");
        var cuePath = CreateFile(
            "game.cue",
            "FILE \"SIMPLE2000シリーズ Vol.24 ボウリングHYPER\r\n.bin\" BINARY\r\n  TRACK 01 MODE2/2352\r\n    INDEX 01 00:00:00",
            Encoding.GetEncoding(932)
        );

        var result = await CueNormalizer.NormalizeAsync(cuePath, CancellationToken.None);

        Assert.Equal(932, result.SourceEncoding.CodePage);
        Assert.Empty(result.UnresolvedNames);
        var reference = Assert.Single(result.References);
        Assert.True(reference.IsResolved);
        Assert.Equal(name, reference.ResolvedName);
        Assert.Contains(
            $"FILE \"{name}\" BINARY",
            result.CanonicalCueText,
            StringComparison.Ordinal
        );
    }
}
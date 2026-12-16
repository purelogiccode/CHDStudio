using System.Buffers.Binary;
using CHDStudio.Services;

namespace CHDStudio.Tests;

public class EncoderDiagnosticsTests : IDisposable
{
    private readonly string _tempDir;

    public EncoderDiagnosticsTests()
    {
        _tempDir = Path.Join(
            Path.GetTempPath(),
            $"EncoderDiagnosticsTests_{Guid.NewGuid():N}"
        );
        Directory.CreateDirectory(_tempDir);
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_tempDir)) Directory.Delete(_tempDir, true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Best-effort temp cleanup.
        }

        GC.SuppressFinalize(this);
    }

    private string TempPathFor(string name)
    {
        return Path.Join(_tempDir, name);
    }

    private static byte[] BuildChdHeader(
        uint version = 5,
        ulong logicalBytes = 0,
        ulong mapOffset = 124,
        ulong metaOffset = 0,
        uint hunkBytes = 19584,
        uint unitBytes = 2448
    )
    {
        var header = new byte[124];
        "MComprHD"u8.CopyTo(header.AsSpan(0, 8));
        BinaryPrimitives.WriteUInt32BigEndian(header.AsSpan(8, 4), 124);
        BinaryPrimitives.WriteUInt32BigEndian(header.AsSpan(12, 4), version);
        BinaryPrimitives.WriteUInt32BigEndian(header.AsSpan(16, 4), 0x6C7A6D61);
        BinaryPrimitives.WriteUInt32BigEndian(header.AsSpan(20, 4), 0x7A6C6962);
        BinaryPrimitives.WriteUInt32BigEndian(header.AsSpan(24, 4), 0x68756666);
        BinaryPrimitives.WriteUInt32BigEndian(header.AsSpan(28, 4), 0x666C6163);
        BinaryPrimitives.WriteUInt64BigEndian(header.AsSpan(32, 8), logicalBytes);
        BinaryPrimitives.WriteUInt64BigEndian(header.AsSpan(40, 8), mapOffset);
        BinaryPrimitives.WriteUInt64BigEndian(header.AsSpan(48, 8), metaOffset);
        BinaryPrimitives.WriteUInt32BigEndian(header.AsSpan(56, 4), hunkBytes);
        BinaryPrimitives.WriteUInt32BigEndian(header.AsSpan(60, 4), unitBytes);
        return header;
    }

    [Fact]
    public void DescribeChdFile_ParsesV5HeaderAndCompressedMapHeader()
    {
        var bytes = new byte[150];
        BuildChdHeader(logicalBytes: 0x12340000, metaOffset: 140).CopyTo(bytes, 0);
        BinaryPrimitives.WriteUInt32BigEndian(bytes.AsSpan(124, 4), 8);
        bytes[128] = 0;
        bytes[129] = 0;
        bytes[130] = 1;
        bytes[131] = 2;
        bytes[132] = 3;
        bytes[133] = 4;
        BinaryPrimitives.WriteUInt16BigEndian(bytes.AsSpan(134, 2), 0xABCD);
        bytes[136] = 16;
        bytes[137] = 1;
        bytes[138] = 2;
        bytes[139] = 0;

        var path = TempPathFor("valid.chd");
        File.WriteAllBytes(path, bytes);

        var description = EncoderDiagnostics.DescribeChdFile(path);

        Assert.Contains("size=150", description, StringComparison.Ordinal);
        Assert.Contains("version=5", description, StringComparison.Ordinal);
        Assert.Contains("compressors=lzma,zlib,huff,flac", description, StringComparison.Ordinal);
        Assert.Contains("logical=305397760", description, StringComparison.Ordinal);
        Assert.Contains("hunk=19584", description, StringComparison.Ordinal);
        Assert.Contains("unit=2448", description, StringComparison.Ordinal);
        Assert.Contains("mapOffset=124", description, StringComparison.Ordinal);
        Assert.Contains("metaOffset=140", description, StringComparison.Ordinal);
        Assert.Contains("complen=8", description, StringComparison.Ordinal);
        Assert.Contains("firstoffs=16909060", description, StringComparison.Ordinal);
        Assert.Contains("mapcrc=0xABCD", description, StringComparison.Ordinal);
        Assert.Contains("lengthbits=16", description, StringComparison.Ordinal);
        Assert.Contains("selfbits=1", description, StringComparison.Ordinal);
        Assert.Contains("parentbits=2", description, StringComparison.Ordinal);
        Assert.Contains("reserved=0", description, StringComparison.Ordinal);
        Assert.Contains("payloadFits=True", description, StringComparison.Ordinal);
        Assert.Contains("payloadAvailable=10", description, StringComparison.Ordinal);
    }

    [Fact]
    public void DescribeChdFile_ReportsNonV5AndOutOfRangeMapHeaders()
    {
        var nonV5 = TempPathFor("v4.chd");
        File.WriteAllBytes(nonV5, BuildChdHeader(version: 4));
        var nonV5Description = EncoderDiagnostics.DescribeChdFile(nonV5);
        Assert.Contains("version=4", nonV5Description, StringComparison.Ordinal);
        Assert.Contains("mapHeader=(not-v5)", nonV5Description, StringComparison.Ordinal);

        var outOfRange = TempPathFor("bad-map.chd");
        File.WriteAllBytes(outOfRange, BuildChdHeader(mapOffset: 500));
        var outOfRangeDescription = EncoderDiagnostics.DescribeChdFile(outOfRange);
        Assert.Contains("mapOffset=500", outOfRangeDescription, StringComparison.Ordinal);
        Assert.Contains("mapHeader=(out-of-range)", outOfRangeDescription, StringComparison.Ordinal);
    }

    [Fact]
    public void DescribeChdFile_HandlesShortBadMagicMissingAndNull()
    {
        Assert.Equal("(none)", EncoderDiagnostics.DescribeChdFile(null));

        var shortPath = TempPathFor("short.chd");
        File.WriteAllBytes(shortPath, new byte[100]);
        Assert.Equal("size=100; header=too-short", EncoderDiagnostics.DescribeChdFile(shortPath));

        var badMagicPath = TempPathFor("bad-magic.chd");
        File.WriteAllBytes(badMagicPath, new byte[124]);
        Assert.Equal("size=124; header=bad-magic", EncoderDiagnostics.DescribeChdFile(badMagicPath));

        var missing = EncoderDiagnostics.DescribeChdFile(TempPathFor("missing.chd"));
        Assert.StartsWith("unreadable (", missing, StringComparison.Ordinal);
    }

    [Fact]
    public void DescribeInput_IncludesNameAndSizeAndHandlesMissing()
    {
        var input = TempPathFor("game.iso");
        File.WriteAllBytes(input, new byte[1234]);

        Assert.Equal("game.iso (1,234 bytes)", EncoderDiagnostics.DescribeInput(input));
        Assert.Equal("(none)", EncoderDiagnostics.DescribeInput(null));
        Assert.Equal("gone.iso (missing)", EncoderDiagnostics.DescribeInput(TempPathFor("gone.iso")));
    }

    [Fact]
    public void BuildChdmanContext_IncludesFailureAndStagedChdDetails()
    {
        var input = TempPathFor("sample.iso");
        File.WriteAllBytes(input, new byte[1234]);
        var effectiveInput = TempPathFor("prepared.iso");
        File.WriteAllBytes(effectiveInput, new byte[128]);
        var longError = new string('a', 400) + "TAIL";

        var context = EncoderDiagnostics.BuildChdmanContext(
            "chdman.exe",
            "createdvd",
            input,
            effectiveInput,
            8,
            "lzma,zlib",
            true,
            false,
            false,
            true,
            1,
            longError,
            "size=10; header=bad-magic"
        );

        Assert.Contains("encoder=chdman(chdman.exe)", context, StringComparison.Ordinal);
        Assert.Contains("command=createdvd", context, StringComparison.Ordinal);
        Assert.Contains("input=sample.iso (1,234 bytes)", context, StringComparison.Ordinal);
        Assert.Contains("effectiveInput=prepared.iso (128 bytes)", context, StringComparison.Ordinal);
        Assert.Contains("exitCode=1", context, StringComparison.Ordinal);
        Assert.Contains("stderr=...", context, StringComparison.Ordinal);
        Assert.Contains("TAIL", context, StringComparison.Ordinal);
        Assert.Contains("codecs=lzma,zlib", context, StringComparison.Ordinal);
        Assert.Contains("workers=8", context, StringComparison.Ordinal);
        Assert.Contains(
            "flags=forceCd:True,forceDvd:False,pspHunk:False,delta:True",
            context,
            StringComparison.Ordinal
        );
        Assert.Contains("stagedChd=size=10; header=bad-magic", context, StringComparison.Ordinal);
    }

    [Fact]
    public void BuildChdSharpContext_IncludesCodecsAttemptsAndPreviousChdman()
    {
        var input = TempPathFor("game.iso");
        File.WriteAllBytes(input, new byte[2048]);
        var effectiveInput = TempPathFor("prepared.iso");
        File.WriteAllBytes(effectiveInput, new byte[100]);

        var context = EncoderDiagnostics.BuildChdSharpContext(
            "createdvd",
            input,
            effectiveInput,
            4,
            "lzma,zlib,huff,flac",
            "zlib",
            "none",
            4096,
            2048,
            true,
            "exitCode=1; stderr=invalid data",
            "first reason",
            "second reason",
            "third reason",
            "size=1",
            "size=2",
            "size=3"
        );

        Assert.Contains($"encoder=CHDSharp {EncoderDiagnostics.ChdSharpVersion}", context, StringComparison.Ordinal);
        Assert.Contains("command=createdvd", context, StringComparison.Ordinal);
        Assert.Contains("input=game.iso (2,048 bytes)", context, StringComparison.Ordinal);
        Assert.Contains("effectiveInput=prepared.iso (100 bytes)", context, StringComparison.Ordinal);
        Assert.Contains("hunk=4096", context, StringComparison.Ordinal);
        Assert.Contains("unit=2048", context, StringComparison.Ordinal);
        Assert.Contains(
            "codecs=default:lzma,zlib,huff,flac, compatible:zlib, uncompressed:none",
            context,
            StringComparison.Ordinal
        );
        Assert.Contains("workers=4", context, StringComparison.Ordinal);
        Assert.Contains("delta=True", context, StringComparison.Ordinal);
        Assert.Contains("previousChdman=exitCode=1; stderr=invalid data", context, StringComparison.Ordinal);
        Assert.Contains("attempt1Failure=first reason", context, StringComparison.Ordinal);
        Assert.Contains("attempt1Chd=size=1", context, StringComparison.Ordinal);
        Assert.Contains("attempt2Failure=second reason", context, StringComparison.Ordinal);
        Assert.Contains("attempt2Chd=size=2", context, StringComparison.Ordinal);
        Assert.Contains("attempt3Failure=third reason", context, StringComparison.Ordinal);
        Assert.Contains("attempt3Chd=size=3", context, StringComparison.Ordinal);
    }

    [Fact]
    public void BuildChdSharpContext_UsesFrameDynamicGeometryAndOmitsMissingAttempts()
    {
        var input = TempPathFor("movie.avi");
        File.WriteAllBytes(input, new byte[16]);

        var context = EncoderDiagnostics.BuildChdSharpContext(
            "createld",
            input,
            null,
            2,
            "avhu",
            "avhu",
            "avhu",
            0,
            0,
            false,
            null,
            null,
            null,
            null,
            null,
            null,
            null
        );

        Assert.Contains("hunk=frame-dynamic", context, StringComparison.Ordinal);
        Assert.Contains("unit=frame-dynamic", context, StringComparison.Ordinal);
        Assert.DoesNotContain("effectiveInput=", context, StringComparison.Ordinal);
        Assert.DoesNotContain("previousChdman=", context, StringComparison.Ordinal);
        Assert.DoesNotContain("attempt1Failure=", context, StringComparison.Ordinal);
        Assert.DoesNotContain("attempt3Chd=", context, StringComparison.Ordinal);
    }

    [Fact]
    public void BuildChdSharpContext_CollapsesWhitespaceAndTruncatesLongFields()
    {
        var input = TempPathFor("game.iso");
        File.WriteAllBytes(input, new byte[16]);
        var longReason = "line1\n\tline2 " + new string('x', 500);

        var context = EncoderDiagnostics.BuildChdSharpContext(
            "createdvd",
            input,
            null,
            1,
            "lzma",
            "zlib",
            "none",
            4096,
            2048,
            false,
            null,
            longReason,
            null,
            null,
            null,
            null,
            null
        );

        Assert.Contains("attempt1Failure=line1 line2 ", context, StringComparison.Ordinal);
        Assert.Contains("...", context, StringComparison.Ordinal);
        Assert.DoesNotContain("\n", context, StringComparison.Ordinal);
        Assert.DoesNotContain("\t", context, StringComparison.Ordinal);
        Assert.Contains(new string('x', 20), context, StringComparison.Ordinal);
        Assert.DoesNotContain(new string('x', 330), context, StringComparison.Ordinal);
    }

    [Fact]
    public void Append_AddsDiagnosticsSuffixAndCapsLength()
    {
        Assert.Equal("base", EncoderDiagnostics.Append("base", null));
        Assert.Equal("base", EncoderDiagnostics.Append("base", " "));
        Assert.Equal(
            "base [encoder diagnostics: context]",
            EncoderDiagnostics.Append("base", "context")
        );

        var hugeContext = new string('z', 5000);
        var appended = EncoderDiagnostics.Append("base message", hugeContext);

        Assert.StartsWith(
            "base message [encoder diagnostics: zzz",
            appended,
            StringComparison.Ordinal
        );
        Assert.EndsWith("...]", appended, StringComparison.Ordinal);
        Assert.True(appended.Length <= 3300);

        var nearlyFull = EncoderDiagnostics.Append(new string('m', 3270), "abcdefghij");
        Assert.True(nearlyFull.Length <= 3300);
        Assert.EndsWith("abc...]", nearlyFull, StringComparison.Ordinal);

        var overlong = EncoderDiagnostics.Append(new string('m', 4000), "context");
        Assert.True(overlong.Length <= 3300);
        Assert.EndsWith("...", overlong, StringComparison.Ordinal);
    }
}

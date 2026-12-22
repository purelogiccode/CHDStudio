using System.Buffers.Binary;
using System.Text;
using PBPSharp;
using PBPSharp.Models;

namespace CHDStudio.Tests;

public class PbpFileTests : IDisposable
{
    private readonly string _tempDir;

    public PbpFileTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), $"PbpFileTests_{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempDir);
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_tempDir))
                Directory.Delete(_tempDir, true);
        }
        catch
        {
            /* ignore */
        }

        GC.SuppressFinalize(this);
    }

    [Fact]
    public void OpenNonExistentFileReturnsFileNotFound()
    {
        var path = Path.Combine(_tempDir, "nonexistent.pbp");
        var error = PbpFile.Open(path, out var pbp);
        Assert.Equal(PbpError.FileNotFound, error);
        Assert.Null(pbp);
    }

    [Fact]
    public void OpenEmptyFileReturnsInvalidHeader()
    {
        var path = Path.Combine(_tempDir, "empty.pbp");
        File.WriteAllBytes(path, []);
        var error = PbpFile.Open(path, out var pbp);
        Assert.Equal(PbpError.InvalidHeader, error);
        Assert.Null(pbp);
    }

    [Fact]
    public void OpenFileWithWrongMagicReturnsInvalidHeader()
    {
        var path = Path.Combine(_tempDir, "wrongmagic.pbp");
        var data = new byte[100];
        BitConverter.GetBytes(0x12345678u).CopyTo(data, 0);
        File.WriteAllBytes(path, data);
        var error = PbpFile.Open(path, out var pbp);
        Assert.Equal(PbpError.InvalidHeader, error);
        Assert.Null(pbp);
    }

    [Fact]
    public void OpenFileWithShortHeaderReturnsInvalidHeader()
    {
        var path = Path.Combine(_tempDir, "short.pbp");
        var data = new byte[20]; // less than HeaderSize (40)
        BitConverter.GetBytes(PbpHeader.MagicValue).CopyTo(data, 0);
        File.WriteAllBytes(path, data);
        var error = PbpFile.Open(path, out var pbp);
        Assert.Equal(PbpError.InvalidHeader, error);
        Assert.Null(pbp);
    }

    [Fact]
    public void OpenFileWithInvalidPsarReturnsInvalidPsarHeader()
    {
        var path = CreatePbpWithInvalidPsar();
        var error = PbpFile.Open(path, out var pbp);
        Assert.Equal(PbpError.InvalidPsarHeader, error);
        Assert.Null(pbp);
    }

    [Fact]
    public void OpenFileWithInvalidSfoMagicFallsThroughToPsarValidation()
    {
        var path = Path.Combine(_tempDir, $"badsfo_{Guid.NewGuid():N}.pbp");

        using var ms = new MemoryStream();
        WriteStandardPbpHeader(ms);

        var sfo = BuildMinimalSfo();
        BitConverter.GetBytes(0xDEADBEEFu).CopyTo(sfo, 0); // corrupt the SFO magic
        ms.Write(sfo);

        while (ms.Position < 0x210)
            ms.WriteByte(0);

        File.WriteAllBytes(path, ms.ToArray());

        // A corrupt SFO no longer rejects the file; without a valid PSAR the open still
        // fails, but with the PSAR error rather than the SFO one.
        var error = PbpFile.Open(path, out var pbp);
        Assert.Equal(PbpError.InvalidPsarHeader, error);
        Assert.Null(pbp);
    }

    [Fact]
    public void OpenPbpWithCorruptSfoStillOpensWithEmptyMetadata()
    {
        var path = Path.Combine(_tempDir, $"badsfo_full_{Guid.NewGuid():N}.pbp");
        var data = new PbpTestFileBuilder().Build();
        BitConverter.GetBytes(0xDEADBEEFu).CopyTo(data, 0x28); // corrupt the SFO magic
        File.WriteAllBytes(path, data);

        var error = PbpFile.Open(path, out var pbp);

        Assert.Equal(PbpError.None, error);
        Assert.NotNull(pbp);
        Assert.Null(pbp.Title);
        Assert.Null(pbp.DiscId);
        Assert.Empty(pbp.SfoData.Entries);
        Assert.Single(pbp.Discs);
    }

    [Fact]
    public void OpenPopFeStyleMultiDiscPbpSucceeds()
    {
        // pop-fe leaves the four "random" template DWORDs zero in multi-disc PBPs; the disc
        // position table at +0x200 is what locates the discs and it must still be honoured.
        var path = Path.Combine(_tempDir, $"popfe_multi_{Guid.NewGuid():N}.pbp");
        new PbpTestFileBuilder()
            .WithPopFeStyleTitleHeader()
            .AsMultiDisc(0x200000, 0x400000)
            .WithBlockCount(2)
            .BuildTo(path);

        var error = PbpFile.Open(path, out var pbp);

        Assert.Equal(PbpError.None, error);
        Assert.NotNull(pbp);
        Assert.True(pbp.IsMultiDisc);
        Assert.Equal(2, pbp.Discs.Count);
    }

    [Fact]
    public void OpenMultiDiscPbpWithDiscPastEndReturnsTruncatedPsar()
    {
        var path = Path.Combine(_tempDir, $"truncated_multi_{Guid.NewGuid():N}.pbp");
        var data = new PbpTestFileBuilder().AsMultiDisc(0x200000).Build();

        // Keep the PBP and PSAR headers and the disc-position table, but drop the disc data the
        // table points at. The old 32-bit arithmetic treated some large positions as a negative
        // Seek and reported IoError; the parser now recognises the file as truncated.
        Array.Resize(ref data, 0x1000);
        File.WriteAllBytes(path, data);

        var error = PbpFile.Open(path, out var pbp);

        Assert.Equal(PbpError.TruncatedPsar, error);
        Assert.Null(pbp);
    }

    [Fact]
    public void OpenPopFeStyleMultiDiscPbpExtractsBothDiscs()
    {
        var path = Path.Combine(_tempDir, $"popfe_multi2_{Guid.NewGuid():N}.pbp");
        new PbpTestFileBuilder()
            .WithPopFeStyleTitleHeader()
            .WithPopFeStyleIndexes()
            .AsMultiDisc(0x200000, 0x400000)
            .WithBlockCount(2)
            .BuildTo(path);

        var error = PbpFile.Open(path, out var pbp);

        Assert.Equal(PbpError.None, error);
        Assert.NotNull(pbp);
        foreach (var disc in pbp.Discs)
        {
            var result = disc.ExtractToBinCue(
                Path.Combine(_tempDir, $"{Guid.NewGuid():N}.bin"),
                cancellationToken: CancellationToken.None
            );
            Assert.Equal(PbpError.None, result);
        }
    }

    [Fact]
    public void OpenSingleDiscPbpWithNoIsoIndexReturnsTruncatedPsar()
    {
        var path = Path.Combine(_tempDir, $"noindex_{Guid.NewGuid():N}.pbp");

        using var ms = new MemoryStream();
        WriteStandardPbpHeader(ms);
        ms.Write(BuildMinimalSfo());

        while (ms.Position < 0x200)
            ms.WriteByte(0);

        // PSISOIMG0000 disc with GameID/TOC regions but no ISO index table.
        ms.Write("PSISOIMG0000"u8.ToArray());
        while (ms.Position < 0x200 + 0x800 + 0x20)
            ms.WriteByte(0);

        File.WriteAllBytes(path, ms.ToArray());

        var error = PbpFile.Open(path, out var pbp);
        Assert.Equal(PbpError.TruncatedPsar, error);
        Assert.Null(pbp);
    }

    [Fact]
    public void OpenTruncatedInIndexAreaReturnsTruncatedPsar()
    {
        // The file ends before the ISO index table: the PSAR header is readable but declares
        // data that is not there, which is a truncated download rather than an I/O fault.
        var bytes = new PbpTestFileBuilder().WithBlockCount(2).Build();
        var psarOffset = BinaryPrimitives.ReadInt32LittleEndian(bytes.AsSpan(0x24, 4));

        var path = Path.Combine(_tempDir, $"truncatedindex_{Guid.NewGuid():N}.pbp");
        File.WriteAllBytes(path, bytes[..(psarOffset + 0x3000)]);

        var error = PbpFile.Open(path, out var pbp);
        Assert.Equal(PbpError.TruncatedPsar, error);
        Assert.Null(pbp);
    }

    [Fact]
    public void ExtractToBinCueWithTruncatedDataReturnsTruncatedPsar()
    {
        // The tail of the ISO data is missing. Reading a block runs into the end of the file and
        // must be classified as truncation (user data), not as a generic I/O error.
        var path = Path.Combine(_tempDir, $"truncateddata_{Guid.NewGuid():N}.pbp");
        var bytes = new PbpTestFileBuilder()
            .WithIncompressibleBlocks()
            .WithBlockCount(4)
            .Build();
        File.WriteAllBytes(path, bytes[..^1024]);

        var error = PbpFile.Open(path, out var pbp);
        Assert.Equal(PbpError.None, error);
        Assert.NotNull(pbp);

        using (pbp)
        {
            var binPath = Path.Combine(_tempDir, $"{Guid.NewGuid():N}.bin");
            var extractError = pbp.Discs[0].ExtractToBinCue(binPath);
            Assert.Equal(PbpError.TruncatedPsar, extractError);
        }
    }

    [Fact]
    public void ExtractToAcceptsAShortFinalBlock()
    {
        // A disc whose sector count is not a multiple of 16 can store its last index block with
        // only the sectors the image actually contains. The block is complete at its own declared
        // size, not at the padded 16-sector size, and must extract successfully.
        var path = Path.Join(_tempDir, $"shortfinal_{Guid.NewGuid():N}.pbp");
        new PbpTestFileBuilder()
            .WithBlockCount(3)
            .WithFinalBlockSectors(7)
            .BuildTo(path);

        var error = PbpFile.Open(path, out var pbp);
        Assert.Equal(PbpError.None, error);
        Assert.NotNull(pbp);

        using (pbp)
        {
            const uint expectedIsoSize = 39 * PbpDiscInfo.IsoBlockSize;
            Assert.Equal(expectedIsoSize, pbp.Discs[0].IsoSize);

            using var outputStream = new MemoryStream();
            pbp.Discs[0].ExtractTo(outputStream);
            Assert.Equal(expectedIsoSize, (uint)outputStream.Length);

            var binPath = Path.Join(_tempDir, $"{Guid.NewGuid():N}.bin");
            var result = pbp.Discs[0].ExtractToBinCue(binPath);
            Assert.Equal(PbpError.None, result);
            Assert.Equal(expectedIsoSize, (uint)new FileInfo(binPath).Length);
        }
    }

    [Fact]
    public void ExtractToIgnoresIndexEntriesBeyondDeclaredIsoSize()
    {
        // Authoring tools can leave non-zero data after the real index entries (pop-fe writes a
        // subchannel blob there). Entries past the ISO size the disc declares are not image data
        // and must not fail the extraction of a complete image.
        var bytes = new PbpTestFileBuilder().WithBlockCount(2).Build();
        var psarOffset = BinaryPrimitives.ReadInt32LittleEndian(bytes.AsSpan(0x24, 4));
        var lastBlockEntry = psarOffset + 0x4000 + 1 * 32;
        var lastBlockOffset = BinaryPrimitives.ReadUInt32LittleEndian(
            bytes.AsSpan(lastBlockEntry, 4)
        );
        var lastBlockLength = BinaryPrimitives.ReadUInt32LittleEndian(
            bytes.AsSpan(lastBlockEntry + 4, 4)
        );
        var trailingEntry = psarOffset + 0x4000 + 2 * 32;
        BinaryPrimitives.WriteUInt32LittleEndian(
            bytes.AsSpan(trailingEntry, 4),
            lastBlockOffset + lastBlockLength
        );
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(trailingEntry + 4, 4), 0x20);

        var path = Path.Combine(_tempDir, $"trailingindex_{Guid.NewGuid():N}.pbp");
        File.WriteAllBytes(path, bytes);

        var error = PbpFile.Open(path, out var pbp);
        Assert.Equal(PbpError.None, error);
        Assert.NotNull(pbp);

        using (pbp)
        {
            using var outputStream = new MemoryStream();
            pbp.Discs[0].ExtractTo(outputStream);
            Assert.Equal(pbp.Discs[0].IsoSize, (uint)outputStream.Length);
        }
    }

    [Fact]
    public void ExtractToAcceptsIndexShorterThanDeclaredIsoSize()
    {
        // PBPs authored from multi-track discs with the audio track pregap stripped store
        // fewer indexed blocks than the ISO9660 volume descriptor declares (the descriptor
        // still counts the original disc length). Reference extractors write every indexed
        // block without requiring the total to equal the declared size.
        var block1 = new byte[16 * PbpDiscInfo.IsoBlockSize];
        BinaryPrimitives.WriteUInt32LittleEndian(block1.AsSpan(104, 4), 40);

        var path = Path.Join(_tempDir, $"shorterthanpvd_{Guid.NewGuid():N}.pbp");
        new PbpTestFileBuilder()
            .WithBlockCount(2)
            .WithCustomIsoBlock1Data(block1)
            .BuildTo(path);

        var error = PbpFile.Open(path, out var pbp);
        Assert.Equal(PbpError.None, error);
        Assert.NotNull(pbp);

        using (pbp)
        {
            var disc = pbp.Discs[0];
            Assert.Equal((uint)(40 * PbpDiscInfo.IsoBlockSize), disc.IsoSize);
            Assert.Equal(2, disc.BlockCount);

            using var outputStream = new MemoryStream();
            disc.ExtractTo(outputStream);
            Assert.Equal(2 * 16 * PbpDiscInfo.IsoBlockSize, (int)outputStream.Length);

            var binPath = Path.Join(_tempDir, $"{Guid.NewGuid():N}.bin");
            var result = disc.ExtractToBinCue(binPath);
            Assert.Equal(PbpError.None, result);
            Assert.Equal(2 * 16 * PbpDiscInfo.IsoBlockSize, new FileInfo(binPath).Length);
        }
    }

    [Fact]
    public void ExtractToAcceptsAShortFinalBlockBeforeTrailingIndexEntries()
    {
        // Authoring tools can leave a non-zero entry after the image data (pop-fe writes a
        // subchannel blob there). The short final block is then not the last index entry; its
        // expected size must still come from the declared ISO size, not from its table position.
        var bytes = new PbpTestFileBuilder().WithBlockCount(3).WithFinalBlockSectors(7).Build();
        var psarOffset = BinaryPrimitives.ReadInt32LittleEndian(bytes.AsSpan(0x24, 4));
        var lastBlockEntry = psarOffset + 0x4000 + 2 * 32;
        var lastBlockOffset = BinaryPrimitives.ReadUInt32LittleEndian(
            bytes.AsSpan(lastBlockEntry, 4)
        );
        var lastBlockLength = BinaryPrimitives.ReadUInt32LittleEndian(
            bytes.AsSpan(lastBlockEntry + 4, 4)
        );
        var trailingEntry = psarOffset + 0x4000 + 3 * 32;
        BinaryPrimitives.WriteUInt32LittleEndian(
            bytes.AsSpan(trailingEntry, 4),
            lastBlockOffset + lastBlockLength
        );
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(trailingEntry + 4, 4), 0x20);

        var path = Path.Join(_tempDir, $"shortfinaltrailing_{Guid.NewGuid():N}.pbp");
        File.WriteAllBytes(path, bytes);

        var error = PbpFile.Open(path, out var pbp);
        Assert.Equal(PbpError.None, error);
        Assert.NotNull(pbp);

        using (pbp)
        {
            const uint expectedIsoSize = 39 * PbpDiscInfo.IsoBlockSize;
            Assert.Equal(expectedIsoSize, pbp.Discs[0].IsoSize);

            using var outputStream = new MemoryStream();
            pbp.Discs[0].ExtractTo(outputStream);
            Assert.Equal(expectedIsoSize, (uint)outputStream.Length);
        }
    }

    [Fact]
    public void OpenSingleDiscPbpWithNegativeBlockLengthSucceedsAndReportsAtExtraction()
    {
        var path = Path.Combine(_tempDir, $"negativelen_{Guid.NewGuid():N}.pbp");

        using var ms = new MemoryStream();
        WriteStandardPbpHeader(ms);
        ms.Write(BuildMinimalSfo());

        while (ms.Position < 0x200)
            ms.WriteByte(0);

        ms.Write("PSISOIMG0000"u8.ToArray());

        while (ms.Position < 0x200 + 0x4000)
            ms.WriteByte(0);

        // index[0]: raw block at offset 0
        ms.Write(BitConverter.GetBytes(0u));
        ms.Write(BitConverter.GetBytes(0x9300));
        ms.Write(new byte[24]);
        // index[1]: negative (corrupt) length
        ms.Write(BitConverter.GetBytes(0x9300u));
        ms.Write(BitConverter.GetBytes(unchecked((int)0xFFFFFFFF)));
        ms.Write(new byte[24]);

        // The index area must be fully present (up to PSAR+0x100000) so the index read reaches
        // the corrupt entry instead of failing as a truncated file first.
        while (ms.Position < 0x200 + 0x100000)
            ms.WriteByte(0);

        // Block 0's stored data, so extraction succeeds on it and reaches block 1.
        ms.Write(new byte[16 * 0x930]);

        File.WriteAllBytes(path, ms.ToArray());

        // Opening no longer decompresses disc data, so a corrupt block entry cannot make a PBP
        // unopenable. The ISO size cannot be derived from block 1, so it reports 0 (unknown).
        var error = PbpFile.Open(path, out var pbp);
        Assert.Equal(PbpError.None, error);
        Assert.NotNull(pbp);

        using (pbp)
        {
            Assert.Equal(0u, pbp.Discs[0].IsoSize);

            // The corruption is reported when the block is actually read, together with the
            // diagnostic detail that names the block, its length and the disc.
            var thrown = Assert.Throws<InvalidDataException>(() =>
            {
                using var output = new MemoryStream();
                pbp.Discs[0].ExtractTo(output);
            });
            Assert.Contains("Invalid ISO block length", thrown.Message);

            var detail = PbpDiagnostics.TakeDetail();
            Assert.NotNull(detail);
            Assert.Contains("block 1", detail);
            Assert.Contains("invalid stored length", detail);
        }
    }

    [Fact]
    public void OpenSingleDiscPbpWithFullIndexAreaSucceeds()
    {
        // A disc that fills the whole index area (0xFC000 bytes / 32 bytes per entry = 32,256
        // blocks) is legal. The parser rejected the last entry as an overflow, so such a file
        // could not be opened at all and surfaced as an opaque corrupt-file report.
        var path = Path.Combine(_tempDir, $"fullindex_{Guid.NewGuid():N}.pbp");

        using var ms = new MemoryStream();
        WriteStandardPbpHeader(ms);
        ms.Write(BuildMinimalSfo());

        while (ms.Position < 0x200)
            ms.WriteByte(0);

        ms.Write("PSISOIMG0000"u8.ToArray());

        while (ms.Position < 0x200 + 0x4000)
            ms.WriteByte(0);

        const int maxIndexes = 0x7E00;
        for (var i = 0; i < maxIndexes; i++)
        {
            ms.Write(BitConverter.GetBytes((uint)(i * 0x9300)));
            ms.Write(BitConverter.GetBytes(0x9300));
            ms.Write(new byte[24]);
        }

        File.WriteAllBytes(path, ms.ToArray());

        var error = PbpFile.Open(path, out var pbp);
        Assert.Equal(PbpError.None, error);
        Assert.NotNull(pbp);

        using (pbp)
        {
            Assert.Equal(maxIndexes, pbp.Discs[0].BlockCount);
        }
    }

    [Fact]
    public void ExtractToBinCueWithCorruptBlockReturnsDecompressionError()
    {
        var path = Path.Combine(_tempDir, $"corruptblock_{Guid.NewGuid():N}.pbp");

        using var ms = new MemoryStream();
        WriteStandardPbpHeader(ms);
        ms.Write(BuildMinimalSfo());

        while (ms.Position < 0x200)
            ms.WriteByte(0);

        ms.Write("PSISOIMG0000"u8.ToArray());

        while (ms.Position < 0x200 + 0x4000)
            ms.WriteByte(0);

        // Two valid raw blocks, then a block with a negative (corrupt) length.
        for (var i = 0; i < 2; i++)
        {
            ms.Write(BitConverter.GetBytes((uint)(i * 0x9300)));
            ms.Write(BitConverter.GetBytes(0x9300));
            ms.Write(new byte[24]);
        }

        ms.Write(BitConverter.GetBytes(2u * 0x9300));
        ms.Write(BitConverter.GetBytes(unchecked((int)0xFFFFFFFF)));
        ms.Write(new byte[24]);

        // Raw ISO data for the two valid blocks (starts at psarOffset + 0x100000).
        while (ms.Position < 0x200 + 0x100000 + 2 * 0x9300)
            ms.WriteByte(0);

        File.WriteAllBytes(path, ms.ToArray());

        var error = PbpFile.Open(path, out var pbp);
        Assert.Equal(PbpError.None, error);
        Assert.NotNull(pbp);

        using (pbp)
        {
            Assert.Equal(3, pbp.Discs[0].BlockCount);

            var binPath = Path.Combine(_tempDir, $"corrupt_{Guid.NewGuid():N}.bin");
            var cuePath = Path.ChangeExtension(binPath, ".cue");
            var result = pbp.Discs[0].ExtractToBinCue(binPath, cuePath);
            Assert.Equal(PbpError.DecompressionError, result);
        }
    }

    [Fact]
    public void ExtractToBinCueWithGarbageCompressedBlockReturnsDecompressionError()
    {
        // Regression: malformed deflate data could drive the SharpZipLib Inflater into a raw
        // IndexOutOfRangeException, which previously escaped ExtractToBinCue's typed catches
        // and surfaced as an unclassified "Index was outside the bounds of the array" error
        // in the caller instead of a decompression failure.
        var path = Path.Combine(_tempDir, $"garbageblock_{Guid.NewGuid():N}.pbp");

        using var ms = new MemoryStream();
        WriteStandardPbpHeader(ms);
        ms.Write(BuildMinimalSfo());

        while (ms.Position < 0x200)
            ms.WriteByte(0);

        ms.Write("PSISOIMG0000"u8.ToArray());

        while (ms.Position < 0x200 + 0x4000)
            ms.WriteByte(0);

        // Two valid raw blocks, then a block with a valid but tiny length whose data is
        // pseudo-random garbage that no inflater can decode.
        for (var i = 0; i < 2; i++)
        {
            ms.Write(BitConverter.GetBytes((uint)(i * 0x9300)));
            ms.Write(BitConverter.GetBytes(0x9300));
            ms.Write(new byte[24]);
        }

        ms.Write(BitConverter.GetBytes(2u * 0x9300));
        ms.Write(BitConverter.GetBytes(0x40));
        ms.Write(new byte[24]);

        // Raw ISO data for the two valid blocks (starts at psarOffset + 0x100000).
        while (ms.Position < 0x200 + 0x100000 + 2 * 0x9300)
            ms.WriteByte(0);

        var garbage = new byte[0x40];
        var seed = 0x12345678;
        for (var i = 0; i < garbage.Length; i++)
        {
            seed = seed * 1103515245 + 12345;
            garbage[i] = (byte)((seed >> 16) & 0xFF);
        }

        ms.Write(garbage);

        File.WriteAllBytes(path, ms.ToArray());

        var error = PbpFile.Open(path, out var pbp);
        Assert.Equal(PbpError.None, error);
        Assert.NotNull(pbp);

        using (pbp)
        {
            Assert.Equal(3, pbp.Discs[0].BlockCount);

            var binPath = Path.Combine(_tempDir, $"garbage_{Guid.NewGuid():N}.bin");
            var cuePath = Path.ChangeExtension(binPath, ".cue");
            var result = pbp.Discs[0].ExtractToBinCue(binPath, cuePath);
            Assert.Equal(PbpError.DecompressionError, result);
        }
    }

    [Fact]
    public void OpenMultiDiscPbpWithAllZeroDiscPositionsReturnsInvalidPsar()
    {
        var path = Path.Join(_tempDir, $"zeropositions_{Guid.NewGuid():N}.pbp");
        new PbpTestFileBuilder()
            .WithPopFeStyleTitleHeader()
            .AsMultiDisc()
            .BuildTo(path);

        var error = PbpFile.Open(path, out var pbp);

        Assert.Equal(PbpError.InvalidPsarHeader, error);
        Assert.Null(pbp);
    }

    [Fact]
    public void ExtractToBinCueRejectsOutputsThatAliasThePbpOrEachOther()
    {
        var path = Path.Join(_tempDir, $"alias_{Guid.NewGuid():N}.pbp");
        new PbpTestFileBuilder().BuildTo(path);
        var original = File.ReadAllBytes(path);

        Assert.Equal(PbpError.None, PbpFile.Open(path, out var pbp));
        Assert.NotNull(pbp);

        using (pbp)
        {
            var samePathResult = pbp.Discs[0].ExtractToBinCue(path);
            Assert.Equal(PbpError.IoError, samePathResult);
            Assert.Equal(original, File.ReadAllBytes(path));

            var binPath = Path.Join(_tempDir, $"samecue_{Guid.NewGuid():N}.bin");
            var sameCueResult = pbp.Discs[0].ExtractToBinCue(binPath, binPath);
            Assert.Equal(PbpError.IoError, sameCueResult);
            Assert.False(File.Exists(binPath));
        }
    }

    private static void WriteStandardPbpHeader(
        Stream ms,
        int sfoOffset = 0x28,
        int dataPsarOffset = 0x200
    )
    {
        ms.Write(BitConverter.GetBytes(PbpHeader.MagicValue));
        ms.Write(BitConverter.GetBytes(1u)); // version
        ms.Write(BitConverter.GetBytes(sfoOffset));
        ms.Write(BitConverter.GetBytes(0x100)); // icon0
        ms.Write(BitConverter.GetBytes(0x100)); // icon1
        ms.Write(BitConverter.GetBytes(0x100)); // pic0
        ms.Write(BitConverter.GetBytes(0x100)); // pic1
        ms.Write(BitConverter.GetBytes(0x100)); // snd0
        ms.Write(BitConverter.GetBytes(0x100)); // dataPsp
        ms.Write(BitConverter.GetBytes(dataPsarOffset)); // dataPsar
    }

    [Fact]
    public void PbpErrorEnumHasExpectedValues()
    {
        Assert.Equal(0, (int)PbpError.None);
        Assert.Equal(1, (int)PbpError.InvalidHeader);
        Assert.Equal(2, (int)PbpError.FileNotFound);
        Assert.Equal(3, (int)PbpError.IoError);
        Assert.Equal(4, (int)PbpError.CorruptFile);
        Assert.Equal(5, (int)PbpError.InvalidPsarHeader);
        Assert.Equal(6, (int)PbpError.DiscOutOfRange);
        Assert.Equal(7, (int)PbpError.ResourceNotFound);
        Assert.Equal(8, (int)PbpError.DecompressionError);
    }

    [Fact]
    public void PbpDiscInfoIsoBlockSizeIsCorrect()
    {
        Assert.Equal(0x930, PbpDiscInfo.IsoBlockSize);
    }

    private string CreatePbpWithInvalidPsar()
    {
        var path = Path.Combine(_tempDir, $"test_{Guid.NewGuid():N}.pbp");

        const int sfoOffset = 0x28;
        const int dataPsarOffset = 0x200;

        using var ms = new MemoryStream();

        // PBP Header (40 bytes)
        ms.Write(BitConverter.GetBytes(PbpHeader.MagicValue));
        ms.Write(BitConverter.GetBytes(1u)); // version
        ms.Write(BitConverter.GetBytes(sfoOffset));
        ms.Write(BitConverter.GetBytes(0x100)); // icon0
        ms.Write(BitConverter.GetBytes(0x100)); // icon1
        ms.Write(BitConverter.GetBytes(0x100)); // pic0
        ms.Write(BitConverter.GetBytes(0x100)); // pic1
        ms.Write(BitConverter.GetBytes(0x100)); // snd0
        ms.Write(BitConverter.GetBytes(0x100)); // dataPsp
        ms.Write(BitConverter.GetBytes(dataPsarOffset)); // dataPsar

        // Minimal SFO at 0x28
        ms.Write(BuildMinimalSfo());

        // Pad to dataPsarOffset
        while (ms.Position < dataPsarOffset)
            ms.WriteByte(0);

        // Write invalid PSAR header (not PSISOIMG0000 or PSTITLEIMG000000)
        var invalidHeader = "INVALID_PSAR!"u8.ToArray();
        ms.Write(invalidHeader);
        ms.Write(new byte[4]); // pad to 16

        File.WriteAllBytes(path, ms.ToArray());
        return path;
    }

    private static byte[] BuildMinimalSfo()
    {
        using var ms = new MemoryStream();

        // SFO Header (16 bytes)
        ms.Write(BitConverter.GetBytes(0x46535000u)); // magic
        ms.Write(BitConverter.GetBytes(0x00000101u)); // version
        var keyTableOffsetPos = ms.Position;
        ms.Write(BitConverter.GetBytes(0u)); // placeholder
        var dataTableOffsetPos = ms.Position;
        ms.Write(BitConverter.GetBytes(0u)); // placeholder
        var entryCountPos = ms.Position;
        ms.Write(BitConverter.GetBytes(0u)); // placeholder

        var entries = new List<(string Key, ushort Format, byte[] Data)>
        {
            ("TITLE", 0x0204, "Test Game"u8.ToArray())
        };

        var entryCount = (uint)entries.Count;

        using var keyTable = new MemoryStream();
        using var dataTable = new MemoryStream();
        var dirEntries = new List<byte[]>();

        foreach (var (key, format, data) in entries)
        {
            var keyOffset = (ushort)keyTable.Position;
            var dataOffset = (uint)dataTable.Position;

            keyTable.Write(Encoding.ASCII.GetBytes(key));
            keyTable.WriteByte(0);

            dataTable.Write(data);

            var dirEntry = new byte[16];
            BitConverter.GetBytes(keyOffset).CopyTo(dirEntry, 0);
            BitConverter.GetBytes(format).CopyTo(dirEntry, 2);
            BitConverter.GetBytes((uint)data.Length).CopyTo(dirEntry, 4);
            BitConverter.GetBytes((uint)Math.Max(data.Length, 32)).CopyTo(dirEntry, 8);
            BitConverter.GetBytes(dataOffset).CopyTo(dirEntry, 12);
            dirEntries.Add(dirEntry);
        }

        foreach (var dirEntry in dirEntries)
            ms.Write(dirEntry);

        var keyTableOffset = 16 + entryCount * 16;
        var dataTableOffset = (uint)(keyTableOffset + keyTable.Length);

        ms.Write(keyTable.ToArray());
        ms.Write(dataTable.ToArray());

        var sfoBytes = ms.ToArray();
        BitConverter.GetBytes(keyTableOffset).CopyTo(sfoBytes, (int)keyTableOffsetPos);
        BitConverter.GetBytes(dataTableOffset).CopyTo(sfoBytes, (int)dataTableOffsetPos);
        BitConverter.GetBytes(entryCount).CopyTo(sfoBytes, (int)entryCountPos);

        return sfoBytes;
    }

    // --- Synthetic PBP tests using PbpTestFileBuilder ---

    [Fact]
    public void ExtractToBinCueWithPopFeStyleIndexesSucceeds()
    {
        // Regression: pop-fe writes the ISO index in the official 16-bit layout (uint16 size
        // at offset 4, flag byte at 6, SHA-1 at 8). A reader that treats the size field as a
        // full 32-bit int misreads those entries and rejects the file with DecompressionError.
        var path = Path.Combine(_tempDir, $"popfeidx_{Guid.NewGuid():N}.pbp");
        new PbpTestFileBuilder()
            .WithBlockCount(2)
            .WithCompressedBlocks(true)
            .WithPopFeStyleIndexes()
            .BuildTo(path);

        var error = PbpFile.Open(path, out var pbp);
        Assert.Equal(PbpError.None, error);
        Assert.NotNull(pbp);

        using (pbp)
        {
            var binPath = Path.Combine(_tempDir, $"popfeidx_{Guid.NewGuid():N}.bin");
            var cuePath = Path.ChangeExtension(binPath, ".cue");
            var result = pbp.Discs[0].ExtractToBinCue(binPath, cuePath);
            Assert.Equal(PbpError.None, result);
            Assert.True(File.Exists(binPath));
            Assert.Equal(2 * 16 * 0x930, new FileInfo(binPath).Length);
        }
    }

    [Fact]
    public void ExtractToBinCueWithUncompressedFlaggedBlocksSucceeds()
    {
        // Regression: pop-fe with compression disabled stores raw blocks and sets flag bit 0
        // on every index entry. Reading the flag byte as part of a 32-bit size turned the
        // size into 0x19300 and failed every block with DecompressionError.
        var path = Path.Combine(_tempDir, $"uncomprflag_{Guid.NewGuid():N}.pbp");
        new PbpTestFileBuilder()
            .WithBlockCount(2)
            .WithCompressedBlocks(false)
            .WithPopFeStyleIndexes()
            .BuildTo(path);

        var error = PbpFile.Open(path, out var pbp);
        Assert.Equal(PbpError.None, error);
        Assert.NotNull(pbp);

        using (pbp)
        {
            var binPath = Path.Combine(_tempDir, $"uncomprflag_{Guid.NewGuid():N}.bin");
            var cuePath = Path.ChangeExtension(binPath, ".cue");
            var result = pbp.Discs[0].ExtractToBinCue(binPath, cuePath);
            Assert.Equal(PbpError.None, result);
            Assert.True(File.Exists(binPath));
            Assert.Equal(2 * 16 * 0x930, new FileInfo(binPath).Length);
        }
    }

    [Fact]
    public void ExtractToBinCueWithZeroIsoSizeWritesEveryBlock()
    {
        // Regression: a PBP whose volume descriptor sector count is zero declares an unknown ISO
        // size. Capping each block against that zero wrote an empty BIN and still reported success.
        var path = Path.Combine(_tempDir, $"zeroiso_{Guid.NewGuid():N}.pbp");
        new PbpTestFileBuilder()
            .WithBlockCount(2)
            .WithCustomIsoBlock1Data(new byte[2048])
            .BuildTo(path);

        var error = PbpFile.Open(path, out var pbp);
        Assert.Equal(PbpError.None, error);
        Assert.NotNull(pbp);

        using (pbp)
        {
            var binPath = Path.Combine(_tempDir, $"zeroiso_{Guid.NewGuid():N}.bin");
            var cuePath = Path.ChangeExtension(binPath, ".cue");
            var result = pbp.Discs[0].ExtractToBinCue(binPath, cuePath);
            Assert.Equal(PbpError.None, result);
            Assert.True(File.Exists(binPath));
            Assert.Equal(2 * 16 * 0x930, new FileInfo(binPath).Length);
        }
    }

    [Fact]
    public void ExtractToBinCueWithZlibWrappedBlocksSucceeds()
    {
        // Regression: some PBP authoring tools compress PSAR blocks with zlib.compress,
        // wrapping each deflate stream in a zlib container (header + Adler-32) instead of
        // raw deflate as popstation/PSX2PSP/iPoPS do. Extraction must still succeed.
        var path = Path.Combine(_tempDir, $"zlibwrapped_{Guid.NewGuid():N}.pbp");
        new PbpTestFileBuilder()
            .WithBlockCount(2)
            .WithCompressedBlocks(true)
            .WithZlibWrappedBlocks()
            .BuildTo(path);

        var error = PbpFile.Open(path, out var pbp);
        Assert.Equal(PbpError.None, error);
        Assert.NotNull(pbp);

        using (pbp)
        {
            var binPath = Path.Combine(_tempDir, $"zlibwrapped_{Guid.NewGuid():N}.bin");
            var cuePath = Path.ChangeExtension(binPath, ".cue");
            var result = pbp.Discs[0].ExtractToBinCue(binPath, cuePath);
            Assert.Equal(PbpError.None, result);
            Assert.True(File.Exists(binPath));
            Assert.Equal(2 * 16 * 0x930, new FileInfo(binPath).Length);
        }
    }

    [Fact]
    public void ExtractToBinCueWithOversizedZlibWrappedBlocksSucceeds()
    {
        // Combined variant: an authoring tool that both wraps blocks in a zlib container and
        // stores incompressible blocks slightly larger than the raw 16-sector block (index
        // length > 0x9300). Both quirks must be tolerated in the same file.
        var path = Path.Combine(_tempDir, $"zliboversize_{Guid.NewGuid():N}.pbp");
        new PbpTestFileBuilder()
            .WithBlockCount(2)
            .WithCompressedBlocks(true)
            .WithIncompressibleBlocks()
            .WithZlibWrappedBlocks()
            .BuildTo(path);

        var error = PbpFile.Open(path, out var pbp);
        Assert.Equal(PbpError.None, error);
        Assert.NotNull(pbp);

        using (pbp)
        {
            var binPath = Path.Combine(_tempDir, $"zliboversize_{Guid.NewGuid():N}.bin");
            var cuePath = Path.ChangeExtension(binPath, ".cue");
            var result = pbp.Discs[0].ExtractToBinCue(binPath, cuePath);
            Assert.Equal(PbpError.None, result);
            Assert.True(File.Exists(binPath));
            Assert.Equal(2 * 16 * 0x930, new FileInfo(binPath).Length);
        }
    }

    [Fact]
    public void ExtractToBinCueWithCompressedBlockLargerThanRawBlockSucceeds()
    {
        // Regression: PSX2PSP and similar tools store incompressible blocks (FMV/audio-heavy
        // discs) as deflate streams a few bytes LARGER than the raw 16-sector block, so the
        // ISO index length exceeds one full block. Rejecting those lengths made extraction
        // fail with DecompressionError on files the reference implementation handles fine.
        var path = Path.Combine(_tempDir, $"oversizeblock_{Guid.NewGuid():N}.pbp");
        new PbpTestFileBuilder()
            .WithBlockCount(2)
            .WithCompressedBlocks(true)
            .WithIncompressibleBlocks()
            .BuildTo(path);

        var error = PbpFile.Open(path, out var pbp);
        Assert.Equal(PbpError.None, error);
        Assert.NotNull(pbp);

        using (pbp)
        {
            // The index lengths exceed one full 16-sector block; otherwise this test
            // would not exercise the oversized-block case.
            Assert.Equal(2, pbp.Discs[0].BlockCount);

            var binPath = Path.Combine(_tempDir, $"oversize_{Guid.NewGuid():N}.bin");
            var cuePath = Path.ChangeExtension(binPath, ".cue");
            var result = pbp.Discs[0].ExtractToBinCue(binPath, cuePath);
            Assert.Equal(PbpError.None, result);
            Assert.True(File.Exists(binPath));
            Assert.Equal(2 * 16 * 0x930, new FileInfo(binPath).Length);
        }
    }

    [Fact]
    public void ExtractToBinCueWithUnfinishedDeflateBlocksSucceeds()
    {
        // Regression: a writer that flushes each PSAR block with Z_SYNC_FLUSH instead of
        // finishing the deflate stream leaves a raw stream whose final block never sets
        // BFINAL. SharpZipLib's managed inflater rejects that with "Unexpected EOF" (the
        // error reported for several real PBPs), while the runtime's zlib-backed
        // DeflateStream inflates it, so extraction must retry through it.
        var path = Path.Combine(_tempDir, $"unfinished_{Guid.NewGuid():N}.pbp");
        new PbpTestFileBuilder()
            .WithBlockCount(2)
            .WithCompressedBlocks(true)
            .WithUnfinishedDeflateBlocks()
            .BuildTo(path);

        var error = PbpFile.Open(path, out var pbp);
        Assert.Equal(PbpError.None, error);
        Assert.NotNull(pbp);

        using (pbp)
        {
            var binPath = Path.Combine(_tempDir, $"unfinished_{Guid.NewGuid():N}.bin");
            var cuePath = Path.ChangeExtension(binPath, ".cue");
            var result = pbp.Discs[0].ExtractToBinCue(binPath, cuePath);
            Assert.Equal(PbpError.None, result);
            Assert.True(File.Exists(binPath));
            Assert.Equal(2 * 16 * 0x930, new FileInfo(binPath).Length);
        }
    }

    [Fact]
    public void ExtractToBinCueWithPaddedUnfinishedBlockSucceeds()
    {
        // Regression for the "the PSAR block did not inflate as raw deflate (broken
        // uncompressed block / Unknown block type 7 / Encountered invalid codelength 0)"
        // reports: a writer flushed each block without setting BFINAL and padded the stored
        // stream, so the index length covers bytes that are not part of the deflate stream.
        // Parsing those bytes as a continuation produced a bogus decompression error even
        // though the 16-sector block was complete. Inflation must stop at the full block.
        var path = Path.Combine(_tempDir, $"paddedblock_{Guid.NewGuid():N}.pbp");
        new PbpTestFileBuilder()
            .WithBlockCount(4)
            .WithCompressedBlocks(true)
            .WithUnfinishedDeflateBlocks()
            .WithTrailingPadding(2, 64)
            .BuildTo(path);

        var error = PbpFile.Open(path, out var pbp);
        Assert.Equal(PbpError.None, error);
        Assert.NotNull(pbp);

        using (pbp)
        {
            var binPath = Path.Combine(_tempDir, $"paddedblock_{Guid.NewGuid():N}.bin");
            var cuePath = Path.ChangeExtension(binPath, ".cue");
            var result = pbp.Discs[0].ExtractToBinCue(binPath, cuePath);
            Assert.Equal(PbpError.None, result);
            Assert.True(File.Exists(binPath));
            Assert.Equal(4 * 16 * 0x930, new FileInfo(binPath).Length);
        }
    }

    [Fact]
    public void ExtractToBinCueWithUnderstatedBlockLengthSucceeds()
    {
        // Regression: the index entry can under-state the stored stream length (a writer
        // that records a length before its final flush, or a lagging length). The next
        // entry still points at the true end of the block, so the reader must take the block
        // from the data area instead of failing with a short stream.
        var path = Path.Combine(_tempDir, $"shortindex_{Guid.NewGuid():N}.pbp");
        new PbpTestFileBuilder()
            .WithBlockCount(4)
            .WithCompressedBlocks(true)
            .WithShortIndexLength(2, 6)
            .BuildTo(path);

        var error = PbpFile.Open(path, out var pbp);
        Assert.Equal(PbpError.None, error);
        Assert.NotNull(pbp);

        using (pbp)
        {
            var binPath = Path.Combine(_tempDir, $"shortindex_{Guid.NewGuid():N}.bin");
            var cuePath = Path.ChangeExtension(binPath, ".cue");
            var result = pbp.Discs[0].ExtractToBinCue(binPath, cuePath);
            Assert.Equal(PbpError.None, result);
            Assert.True(File.Exists(binPath));
            Assert.Equal(4 * 16 * 0x930, new FileInfo(binPath).Length);
        }
    }

    [Fact]
    public void ExtractToBinCueWithTruncatedDeflateBlockReturnsDecompressionError()
    {
        // A block cut in half must fail, never be accepted as a short block: silently writing
        // the partial output would shift every later block and produce a corrupt image that
        // still reports success.
        var path = Path.Combine(_tempDir, $"truncated_{Guid.NewGuid():N}.pbp");
        new PbpTestFileBuilder()
            .WithBlockCount(3)
            .WithCompressedBlocks(true)
            .WithTruncatedBlock(2)
            .BuildTo(path);

        var error = PbpFile.Open(path, out var pbp);
        Assert.Equal(PbpError.None, error);
        Assert.NotNull(pbp);

        using (pbp)
        {
            var binPath = Path.Combine(_tempDir, $"truncated_{Guid.NewGuid():N}.bin");
            var cuePath = Path.ChangeExtension(binPath, ".cue");
            var result = pbp.Discs[0].ExtractToBinCue(binPath, cuePath);
            Assert.Equal(PbpError.DecompressionError, result);
        }
    }

    [Fact]
    public void ExtractToBinCueWithZeroLengthStoredBlockReturnsDecompressionError()
    {
        // A stored index entry (flag bit 0) that declares zero bytes is a corrupt index;
        // accepting it would write no data for the block and shift every later block.
        var path = Path.Combine(_tempDir, $"zerolen_{Guid.NewGuid():N}.pbp");
        new PbpTestFileBuilder()
            .WithBlockCount(3)
            .WithPopFeStyleIndexes()
            .WithZeroLengthStoredBlock(2)
            .BuildTo(path);

        var error = PbpFile.Open(path, out var pbp);
        Assert.Equal(PbpError.None, error);
        Assert.NotNull(pbp);

        using (pbp)
        {
            var binPath = Path.Combine(_tempDir, $"zerolen_{Guid.NewGuid():N}.bin");
            var cuePath = Path.ChangeExtension(binPath, ".cue");
            var result = pbp.Discs[0].ExtractToBinCue(binPath, cuePath);
            Assert.Equal(PbpError.DecompressionError, result);
        }
    }

    [Fact]
    public void ExtractToBinCueWithZeroLengthCompressedBlockReturnsDecompressionError()
    {
        // A compressed entry with no data must not borrow the next block's stream. The reader
        // extends a short entry only when it has at least a minimal deflate stream; a zero-length
        // entry is a corrupt index.
        var path = Path.Combine(_tempDir, $"zerolen_compressed_{Guid.NewGuid():N}.pbp");
        new PbpTestFileBuilder()
            .WithBlockCount(3)
            .WithCompressedBlocks(true)
            .WithZeroLengthCompressedBlock(2)
            .BuildTo(path);

        var error = PbpFile.Open(path, out var pbp);
        Assert.Equal(PbpError.None, error);
        Assert.NotNull(pbp);

        using (pbp)
        {
            var binPath = Path.Combine(_tempDir, $"zerolen_compressed_{Guid.NewGuid():N}.bin");
            var cuePath = Path.ChangeExtension(binPath, ".cue");
            var result = pbp.Discs[0].ExtractToBinCue(binPath, cuePath);
            Assert.Equal(PbpError.DecompressionError, result);
        }
    }

    [Fact]
    public void OpenSyntheticSingleDiscCompressedReturnsSuccess()
    {
        var path = Path.Combine(_tempDir, $"synth_compressed_{Guid.NewGuid():N}.pbp");
        new PbpTestFileBuilder()
            .WithTitle("Synthetic Game")
            .WithDiscId("SLUS00001")
            .WithBlockCount(2)
            .WithCompressedBlocks(true)
            .BuildTo(path);

        var error = PbpFile.Open(path, out var pbp);
        Assert.Equal(PbpError.None, error);
        Assert.NotNull(pbp);
        pbp.Dispose();
    }

    [Fact]
    public void OpenSyntheticSingleDiscUncompressedReturnsSuccess()
    {
        var path = Path.Combine(_tempDir, $"synth_uncompressed_{Guid.NewGuid():N}.pbp");
        new PbpTestFileBuilder().WithBlockCount(2).WithCompressedBlocks(false).BuildTo(path);

        var error = PbpFile.Open(path, out var pbp);
        Assert.Equal(PbpError.None, error);
        Assert.NotNull(pbp);
        pbp.Dispose();
    }

    [Fact]
    public void SyntheticPbpSfoMetadataIsParsed()
    {
        var path = Path.Combine(_tempDir, $"synth_sfo_{Guid.NewGuid():N}.pbp");
        new PbpTestFileBuilder()
            .WithTitle("My Test Game")
            .WithDiscId("SCUS94163")
            .WithCategory("ME")
            .BuildTo(path);

        var error = PbpFile.Open(path, out var pbp);
        Assert.Equal(PbpError.None, error);
        Assert.NotNull(pbp);

        Assert.Equal("My Test Game", pbp.Title);
        Assert.Equal("SCUS94163", pbp.DiscId);
        Assert.Equal("ME", pbp.Category);
        Assert.NotEmpty(pbp.SfoData.Entries);
        Assert.Equal("My Test Game", pbp.SfoData.GetString("TITLE"));
        Assert.Equal("SCUS94163", pbp.SfoData.GetString("DISC_ID"));
        Assert.Equal(1u, pbp.SfoData.GetUInt32("BOOTABLE"));
        Assert.True(pbp.SfoData.Size > 0);
        Assert.True(pbp.SfoData.Size <= pbp.Header.DataPsarOffset - pbp.Header.SfoOffset);

        pbp.Dispose();
    }

    [Fact]
    public void SyntheticPbpSfoDecodesUtf8Strings()
    {
        var path = Path.Join(_tempDir, $"synth_utf8_sfo_{Guid.NewGuid():N}.pbp");
        const string title = "Caf\u00e9 \u65e5\u672c\u8a9e";
        new PbpTestFileBuilder().WithTitle(title).BuildTo(path);

        var error = PbpFile.Open(path, out var pbp);

        Assert.Equal(PbpError.None, error);
        Assert.NotNull(pbp);
        Assert.Equal(title, pbp.Title);
        Assert.Equal(title, pbp.SfoData.GetString("TITLE"));
        pbp.Dispose();
    }

    [Fact]
    public void SfoStringLengthBeyondTheSfoRegionIsIgnored()
    {
        var path = Path.Join(_tempDir, $"synth_big_sfo_entry_{Guid.NewGuid():N}.pbp");
        var data = new PbpTestFileBuilder().Build();
        // Corrupt TITLE's declared length to exceed the SFO region while still fitting inside the
        // whole PBP file. Reading it must stop at the SFO boundary instead of crossing into PSAR.
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(0x28 + 20 + 4, 4), 1024 * 1024);
        var extended = new byte[data.Length + 2 * 1024 * 1024];
        data.CopyTo(extended, 0);
        File.WriteAllBytes(path, extended);

        var error = PbpFile.Open(path, out var pbp);

        Assert.Equal(PbpError.None, error);
        Assert.NotNull(pbp);
        Assert.Null(pbp.Title);
        Assert.Single(pbp.Discs);
        pbp.Dispose();
    }

    [Fact]
    public void SyntheticPbpHeaderIsValid()
    {
        var path = Path.Combine(_tempDir, $"synth_header_{Guid.NewGuid():N}.pbp");
        new PbpTestFileBuilder().BuildTo(path);

        var error = PbpFile.Open(path, out var pbp);
        Assert.Equal(PbpError.None, error);
        Assert.NotNull(pbp);
        Assert.True(pbp.Header.IsValid);
        Assert.Equal(0x50425000u, PbpHeader.MagicValue);
        pbp.Dispose();
    }

    [Fact]
    public void SyntheticPbpIsSingleDisc()
    {
        var path = Path.Combine(_tempDir, $"synth_single_{Guid.NewGuid():N}.pbp");
        new PbpTestFileBuilder().BuildTo(path);

        var error = PbpFile.Open(path, out var pbp);
        Assert.Equal(PbpError.None, error);
        Assert.NotNull(pbp);
        Assert.Single(pbp.Discs);
        Assert.False(pbp.IsMultiDisc);
        pbp.Dispose();
    }

    [Fact]
    public void SyntheticPbpDiscHasTocEntries()
    {
        var path = Path.Combine(_tempDir, $"synth_toc_{Guid.NewGuid():N}.pbp");
        new PbpTestFileBuilder().BuildTo(path);

        var error = PbpFile.Open(path, out var pbp);
        Assert.Equal(PbpError.None, error);
        Assert.NotNull(pbp);

        var disc = pbp.Discs[0];
        Assert.NotEmpty(disc.Toc);
        Assert.True(disc.Toc[0].TrackNo > 0);

        pbp.Dispose();
    }

    [Fact]
    public void SyntheticPbpDiscHasPositiveBlockCount()
    {
        var path = Path.Combine(_tempDir, $"synth_blocks_{Guid.NewGuid():N}.pbp");
        new PbpTestFileBuilder().WithBlockCount(3).BuildTo(path);

        var error = PbpFile.Open(path, out var pbp);
        Assert.Equal(PbpError.None, error);
        Assert.NotNull(pbp);

        Assert.Equal(3, pbp.Discs[0].BlockCount);
        Assert.True(pbp.Discs[0].IsoSize > 0);

        pbp.Dispose();
    }

    [Fact]
    public void SyntheticPbpReadBlockReturnsData()
    {
        var path = Path.Combine(_tempDir, $"synth_readblock_{Guid.NewGuid():N}.pbp");
        new PbpTestFileBuilder().WithBlockCount(2).BuildTo(path);

        var error = PbpFile.Open(path, out var pbp);
        Assert.Equal(PbpError.None, error);
        Assert.NotNull(pbp);

        var disc = pbp.Discs[0];
        var buffer = new byte[16 * PbpDiscInfo.IsoBlockSize];
        disc.ReadBlock(0, buffer, out var bytesRead);
        Assert.True(bytesRead > 0);

        // Verify the ISO size is encoded at bytes 104-107
        var sectorCount = BitConverter.ToUInt32(buffer, 104);
        Assert.True(sectorCount > 0);

        pbp.Dispose();
    }

    [Fact]
    public void SyntheticPbpReadBlockOutOfRangeThrows()
    {
        var path = Path.Combine(_tempDir, $"synth_oob_{Guid.NewGuid():N}.pbp");
        new PbpTestFileBuilder().WithBlockCount(2).BuildTo(path);

        var error = PbpFile.Open(path, out var pbp);
        Assert.Equal(PbpError.None, error);
        Assert.NotNull(pbp);

        var buffer = new byte[16 * PbpDiscInfo.IsoBlockSize];
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            pbp.Discs[0].ReadBlock(999, buffer, out _)
        );
        Assert.Throws<ArgumentOutOfRangeException>(() => pbp.Discs[0].ReadBlock(-1, buffer, out _));

        pbp.Dispose();
    }

    [Fact]
    public void SyntheticPbpExtractToProducesCorrectSize()
    {
        var path = Path.Combine(_tempDir, $"synth_extract_{Guid.NewGuid():N}.pbp");
        new PbpTestFileBuilder().WithBlockCount(2).BuildTo(path);

        var error = PbpFile.Open(path, out var pbp);
        Assert.Equal(PbpError.None, error);
        Assert.NotNull(pbp);

        var disc = pbp.Discs[0];
        var expectedSize = disc.IsoSize;

        using var outputStream = new MemoryStream();
        disc.ExtractTo(outputStream);

        Assert.Equal(expectedSize, (uint)outputStream.Length);

        pbp.Dispose();
    }

    [Fact]
    public void SyntheticPbpExtractToReportsProgress()
    {
        var path = Path.Combine(_tempDir, $"synth_progress_{Guid.NewGuid():N}.pbp");
        new PbpTestFileBuilder().WithBlockCount(3).BuildTo(path);

        var error = PbpFile.Open(path, out var pbp);
        Assert.Equal(PbpError.None, error);
        Assert.NotNull(pbp);

        var progressValues = new List<uint>();
        using var outputStream = new MemoryStream();
        pbp.Discs[0].ExtractTo(outputStream, p => progressValues.Add(p));

        Assert.NotEmpty(progressValues);
        // Progress should be monotonically increasing
        for (var i = 1; i < progressValues.Count; i++)
            Assert.True(progressValues[i] >= progressValues[i - 1]);

        pbp.Dispose();
    }

    [Fact]
    public void SyntheticPbpExtractToRespectsCancellation()
    {
        var path = Path.Combine(_tempDir, $"synth_cancel_{Guid.NewGuid():N}.pbp");
        new PbpTestFileBuilder().WithBlockCount(5).BuildTo(path);

        var error = PbpFile.Open(path, out var pbp);
        Assert.Equal(PbpError.None, error);
        Assert.NotNull(pbp);

        using var cts = new CancellationTokenSource();
        cts.Cancel(); // pre-cancel

        using var outputStream = new MemoryStream();
        Assert.Throws<OperationCanceledException>(() =>
            pbp.Discs[0].ExtractTo(outputStream, null, cts.Token)
        );

        pbp.Dispose();
    }

    [Fact]
    public void SyntheticPbpExtractToBinCueReturnsSuccess()
    {
        var path = Path.Combine(_tempDir, $"synth_bincue_{Guid.NewGuid():N}.pbp");
        new PbpTestFileBuilder().WithBlockCount(2).BuildTo(path);

        var error = PbpFile.Open(path, out var pbp);
        Assert.Equal(PbpError.None, error);
        Assert.NotNull(pbp);

        var binPath = Path.Combine(_tempDir, $"synth_{Guid.NewGuid():N}.bin");
        var cuePath = Path.ChangeExtension(binPath, ".cue");

        error = pbp.Discs[0].ExtractToBinCue(binPath, cuePath);
        Assert.Equal(PbpError.None, error);
        Assert.True(File.Exists(binPath));
        Assert.True(File.Exists(cuePath));

        var binSize = new FileInfo(binPath).Length;
        Assert.True(binSize > 0);

        var cueContent = File.ReadAllText(cuePath);
        Assert.Contains("FILE", cueContent, StringComparison.Ordinal);
        Assert.Contains("TRACK", cueContent, StringComparison.Ordinal);
        Assert.Contains("INDEX", cueContent, StringComparison.Ordinal);

        pbp.Dispose();
    }

    [Fact]
    public void SyntheticPbpExtractToBinCueGeneratesValidCue()
    {
        var path = Path.Combine(_tempDir, $"synth_cue_{Guid.NewGuid():N}.pbp");
        new PbpTestFileBuilder().WithBlockCount(2).BuildTo(path);

        var error = PbpFile.Open(path, out var pbp);
        Assert.Equal(PbpError.None, error);
        Assert.NotNull(pbp);

        var disc = pbp.Discs[0];
        var generatedCue = CueSheetWriter.GenerateCueSheet("test.bin", disc.Toc);

        Assert.Contains("FILE \"test.bin\" BINARY", generatedCue, StringComparison.Ordinal);
        Assert.Contains("TRACK 01 MODE2/2352", generatedCue, StringComparison.Ordinal);
        Assert.Contains("INDEX 01", generatedCue, StringComparison.Ordinal);

        pbp.Dispose();
    }

    [Fact]
    public void OpenSyntheticPbpFromStreamReturnsSuccess()
    {
        var bytes = new PbpTestFileBuilder().Build();
        using var stream = new MemoryStream(bytes);

        var error = PbpFile.Open(stream, false, out var pbp);
        Assert.Equal(PbpError.None, error);
        Assert.NotNull(pbp);
        Assert.Equal("Test Game", pbp.Title);
        pbp.Dispose();
    }

    [Fact]
    public void OpenSyntheticPbpFromStreamWithOwnershipDisposesStream()
    {
        var bytes = new PbpTestFileBuilder().Build();
        var stream = new MemoryStream(bytes);

        var error = PbpFile.Open(stream, true, out var pbp);
        Assert.Equal(PbpError.None, error);
        Assert.NotNull(pbp);

        pbp.Dispose();

        // Stream should be disposed after PbpFile disposal
        Assert.Throws<ObjectDisposedException>(() => stream.ReadByte());
    }

    [Fact]
    public void OpenSyntheticPbpFromStreamWithoutOwnershipDoesNotDisposeStream()
    {
        var bytes = new PbpTestFileBuilder().Build();
        using var stream = new MemoryStream(bytes);

        var error = PbpFile.Open(stream, false, out var pbp);
        Assert.Equal(PbpError.None, error);
        Assert.NotNull(pbp);

        pbp.Dispose();

        // Stream should still be usable (ownership was not transferred)
        Assert.True(stream.CanRead);
        Assert.True(stream.CanSeek);
        stream.Seek(0, SeekOrigin.Begin);
        Assert.Equal(0, stream.ReadByte());
    }

    [Fact]
    public void OpenNonSeekableStreamReturnsIoError()
    {
        var bytes = new PbpTestFileBuilder().Build();
        using var stream = new NonSeekableStream(bytes);

        var error = PbpFile.Open(stream, false, out var pbp);
        Assert.Equal(PbpError.IoError, error);
        Assert.Null(pbp);
    }

    [Fact]
    public void OpenNonReadableStreamReturnsIoError()
    {
        var bytes = new PbpTestFileBuilder().Build();
        using var ms = new MemoryStream(bytes);
        using var stream = new WriteOnlyStream(ms);

        var error = PbpFile.Open(stream, false, out var pbp);
        Assert.Equal(PbpError.IoError, error);
        Assert.Null(pbp);
    }

    [Fact]
    public void SyntheticMultiDiscPbpReturnsSuccess()
    {
        var path = Path.Combine(_tempDir, $"synth_multidisc_{Guid.NewGuid():N}.pbp");
        new PbpTestFileBuilder().AsMultiDisc(0x200000, 0x400000).WithBlockCount(2).BuildTo(path);

        var error = PbpFile.Open(path, out var pbp);
        Assert.Equal(PbpError.None, error);
        Assert.NotNull(pbp);
        Assert.True(pbp.IsMultiDisc);
        Assert.Equal(2, pbp.Discs.Count);
        pbp.Dispose();
    }

    [Fact]
    public void SyntheticMultiDiscPbpDiscIdsAreCorrect()
    {
        var path = Path.Combine(_tempDir, $"synth_multidisc_id_{Guid.NewGuid():N}.pbp");
        new PbpTestFileBuilder()
            .WithDiscId("SLUS00001")
            .AsMultiDisc(0x200000, 0x400000)
            .BuildTo(path);

        var error = PbpFile.Open(path, out var pbp);
        Assert.Equal(PbpError.None, error);
        Assert.NotNull(pbp);

        foreach (var disc in pbp.Discs)
        {
            Assert.False(string.IsNullOrWhiteSpace(disc.DiscId));
            Assert.NotEmpty(disc.Toc);
        }

        pbp.Dispose();
    }

    [Fact]
    public void SyntheticMultiDiscPbpExtractToProducesData()
    {
        var path = Path.Combine(_tempDir, $"synth_multidisc_extract_{Guid.NewGuid():N}.pbp");
        new PbpTestFileBuilder().AsMultiDisc(0x200000, 0x400000).WithBlockCount(2).BuildTo(path);

        var error = PbpFile.Open(path, out var pbp);
        Assert.Equal(PbpError.None, error);
        Assert.NotNull(pbp);

        foreach (var disc in pbp.Discs)
        {
            using var outputStream = new MemoryStream();
            disc.ExtractTo(outputStream);
            Assert.True(outputStream.Length > 0);
            Assert.Equal(disc.IsoSize, (uint)outputStream.Length);
        }

        pbp.Dispose();
    }

    [Fact]
    public void SyntheticPbpDisposeMultipleTimesDoesNotThrow()
    {
        var path = Path.Combine(_tempDir, $"synth_dispose_{Guid.NewGuid():N}.pbp");
        new PbpTestFileBuilder().BuildTo(path);

        var error = PbpFile.Open(path, out var pbp);
        Assert.Equal(PbpError.None, error);
        Assert.NotNull(pbp);

        pbp.Dispose();
        var exception = Record.Exception(() => pbp.Dispose());
        Assert.Null(exception);
    }

    [Fact]
    public void SyntheticPbpExtractedDataIsConsistent()
    {
        var path = Path.Combine(_tempDir, $"synth_consistent_{Guid.NewGuid():N}.pbp");
        new PbpTestFileBuilder().WithBlockCount(2).BuildTo(path);

        var error = PbpFile.Open(path, out var pbp);
        Assert.Equal(PbpError.None, error);
        Assert.NotNull(pbp);

        var disc = pbp.Discs[0];

        // Extract twice and compare
        using var stream1 = new MemoryStream();
        disc.ExtractTo(stream1);

        // Reset and extract again (need to re-read blocks)
        using var stream2 = new MemoryStream();
        disc.ExtractTo(stream2);

        Assert.Equal(stream1.Length, stream2.Length);
        Assert.True(stream1.ToArray().SequenceEqual(stream2.ToArray()));

        pbp.Dispose();
    }

    [Fact]
    public void SyntheticPbpExtractedContentMatchesBuilderPattern()
    {
        // Round-trip check: extraction must reproduce the exact ISO data that was
        // packed into the PSAR, verifying offsets, decompression, and ordering.
        const int blockCount = 3;
        var path = Path.Combine(_tempDir, $"synth_roundtrip_{Guid.NewGuid():N}.pbp");
        new PbpTestFileBuilder()
            .WithBlockCount(blockCount)
            .WithCompressedBlocks(true)
            .BuildTo(path);

        var error = PbpFile.Open(path, out var pbp);
        Assert.Equal(PbpError.None, error);
        Assert.NotNull(pbp);

        const int blockSize = 16 * PbpDiscInfo.IsoBlockSize;
        var expected = new byte[blockCount * blockSize];

        // Block 1 carries a recognizable pattern plus the sector count at bytes 104-107;
        // all other blocks use the (i + block*17) pattern (see PbpTestFileBuilder).
        for (var i = 0; i < blockSize; i++)
            expected[blockSize + i] = (byte)((i + 1) & 0xFF);
        BitConverter.GetBytes((uint)(blockCount * 16)).CopyTo(expected, blockSize + 104);

        for (var b = 0; b < blockCount; b++)
        {
            if (b == 1)
                continue;
            for (var i = 0; i < blockSize; i++)
                expected[b * blockSize + i] = (byte)((i + b * 17) & 0xFF);
        }

        using var outputStream = new MemoryStream();
        pbp.Discs[0].ExtractTo(outputStream);

        Assert.Equal(expected.Length, outputStream.Length);
        Assert.True(
            expected.AsSpan().SequenceEqual(outputStream.ToArray()),
            "Extracted ISO data does not match the data written into the PBP"
        );

        pbp.Dispose();
    }

    [Fact]
    public void OpenSyntheticSingleBlockPbpSucceedsWithUnknownIsoSize()
    {
        // The PSAR format stores the ISO size inside block index 1 (the second block), so a PSAR
        // with a single indexed block has no place to store it. That is a property of the image,
        // not a reason to refuse the file: the disc is still extractable, and the size is simply
        // unknown (0). Refusing it here used to surface as an opaque "corrupt file" report.
        var path = Path.Combine(_tempDir, $"synth_singleblock_{Guid.NewGuid():N}.pbp");
        new PbpTestFileBuilder().WithBlockCount(1).BuildTo(path);

        var error = PbpFile.Open(path, out var pbp);
        Assert.Equal(PbpError.None, error);
        Assert.NotNull(pbp);

        using (pbp)
        {
            Assert.Equal(0u, pbp.Discs[0].IsoSize);

            // The block itself is valid, so extraction still produces the one block of data.
            using var output = new MemoryStream();
            pbp.Discs[0].ExtractTo(output);
            Assert.Equal(16 * PbpDiscInfo.IsoBlockSize, (int)output.Length);
        }
    }

    [Fact]
    public void SyntheticPbpLargeBlockCount()
    {
        var path = Path.Combine(_tempDir, $"synth_large_{Guid.NewGuid():N}.pbp");
        new PbpTestFileBuilder().WithBlockCount(10).BuildTo(path);

        var error = PbpFile.Open(path, out var pbp);
        Assert.Equal(PbpError.None, error);
        Assert.NotNull(pbp);

        var disc = pbp.Discs[0];
        Assert.Equal(10, disc.BlockCount);

        using var outputStream = new MemoryStream();
        disc.ExtractTo(outputStream);
        Assert.Equal(disc.IsoSize, (uint)outputStream.Length);

        pbp.Dispose();
    }

    /// <summary>
    ///     A stream that is not seekable, used to test PbpFile.Open rejection.
    /// </summary>
    private sealed class NonSeekableStream : MemoryStream
    {
        public NonSeekableStream(byte[] buffer)
            : base(buffer)
        {
        }

        public override bool CanSeek => false;
    }

    /// <summary>
    ///     A stream that is not readable, used to test PbpFile.Open rejection.
    /// </summary>
    private sealed class WriteOnlyStream : Stream
    {
        private readonly Stream _inner;

        public WriteOnlyStream(Stream inner)
        {
            _inner = inner;
        }

        public override bool CanRead => false;
        public override bool CanSeek => _inner.CanSeek;
        public override bool CanWrite => true;
        public override long Length => _inner.Length;

        public override long Position
        {
            get => _inner.Position;
            set => _inner.Position = value;
        }

        public override void Flush()
        {
            _inner.Flush();
        }

        public override int Read(byte[] buffer, int offset, int count)
        {
            throw new NotSupportedException();
        }

        public override long Seek(long offset, SeekOrigin origin)
        {
            return _inner.Seek(offset, origin);
        }

        public override void SetLength(long value)
        {
            _inner.SetLength(value);
        }

        public override void Write(byte[] buffer, int offset, int count)
        {
            _inner.Write(buffer, offset, count);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
                _inner.Dispose();
            base.Dispose(disposing);
        }
    }
}
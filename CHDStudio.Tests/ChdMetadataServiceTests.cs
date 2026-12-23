using CHDSharp;
using CHDSharp.Encoder;
using CHDSharp.Encoder.Models;
using CHDSharp.Models;
using CHDStudio.Services;

namespace CHDStudio.Tests;

/// <summary>
///     Tests for the CHD metadata reader/editor service, including combined SHA-1 updates and
///     payload validation.
/// </summary>
public class ChdMetadataServiceTests : IDisposable
{
    private readonly string _tempDir;

    public ChdMetadataServiceTests()
    {
        _tempDir = Path.Join(
            Path.GetTempPath(),
            $"ChdMetadataServiceTests_{Guid.NewGuid():N}"
        );
        Directory.CreateDirectory(_tempDir);
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_tempDir))
                Directory.Delete(_tempDir, true);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            /* ignore */
        }

        GC.SuppressFinalize(this);
    }

    private string PathFor(string name)
    {
        return Path.Join(_tempDir, name);
    }

    private string CreateRawChd(string name = "game.chd")
    {
        var input = PathFor("source.bin");
        var data = new byte[8192];
        for (var i = 0; i < data.Length; i++)
            data[i] = (byte)(i % 251);

        File.WriteAllBytes(input, data);
        var chdPath = PathFor(name);
        ChdSharpEncoderService.Encode(
            "createraw",
            input,
            chdPath,
            false,
            2,
            CancellationToken.None
        );
        return chdPath;
    }

    private static byte[] Text(string text)
    {
        Assert.True(
            ChdMetadataService.TryEncodeText(text, out var data, out var error),
            error
        );
        return data;
    }

    private static void AssertVerifies(string chdPath)
    {
        using var stream = File.OpenRead(chdPath);
        var result = Chd.CheckFile(stream, Path.GetFileName(chdPath), true);
        Assert.True(result.IsSuccess, $"CHD verification failed: {result.Error.GetMessage()}");
    }

    [Fact]
    public void Load_NewRawChd_HasNoMetadataAndIsEditable()
    {
        var chdPath = CreateRawChd();

        var snapshot = ChdMetadataService.Load(chdPath);

        Assert.Equal(5u, snapshot.Version);
        Assert.True(snapshot.CanEdit);
        Assert.Empty(snapshot.Entries);
    }

    [Fact]
    public void SetEntry_AddsTextEntryAndKeepsRawImageVerifiable()
    {
        var chdPath = CreateRawChd();
        var before = ReadHeader(chdPath);

        ChdMetadataService.SetEntry(chdPath, "GAME", Text("gauntlet"), 0, checksummed: true);

        var after = ReadHeader(chdPath);
        var snapshot = ChdMetadataService.Load(chdPath);
        var entry = Assert.Single(snapshot.Entries);
        Assert.Equal("GAME", entry.Tag);
        Assert.Equal(0u, entry.Index);
        Assert.Equal(9, entry.Length);
        Assert.True(entry.IsText);
        Assert.True(entry.Checksummed);
        Assert.Equal("gauntlet", entry.Preview);
        Assert.Equal("gauntlet", entry.GetEditableText());
        Assert.Equal(Text("gauntlet"), entry.Data);

        // Metadata editing must not touch the image data or raw SHA-1; it only changes the
        // metadata chain and the combined header SHA-1.
        Assert.Equal(Convert.ToHexString(before.RawSha1!), Convert.ToHexString(after.RawSha1!));
        Assert.False(
            string.Equals(
                Convert.ToHexString(before.Sha1!),
                Convert.ToHexString(after.Sha1!),
                StringComparison.Ordinal
            )
        );
        AssertVerifies(chdPath);
    }

    [Fact]
    public void SetEntry_ReplacesIndexedDuplicateAndPreservesOtherEntries()
    {
        var chdPath = CreateRawChd();
        ChdMetadataService.SetEntry(chdPath, "CHT2", Text("first"), 0, true);
        ChdMetadataService.SetEntry(chdPath, "CHT2", Text("second"), 1, true);
        ChdMetadataService.SetEntry(chdPath, "GAME", Text("test"), 0, true);

        ChdMetadataService.SetEntry(chdPath, "CHT2", Text("replaced"), 1, checksummed: false);

        var snapshot = ChdMetadataService.Load(chdPath);
        Assert.Equal(3, snapshot.Entries.Count);
        var first = snapshot.Entries.Single(entry =>
            string.Equals(entry.Tag, "CHT2", StringComparison.Ordinal) && entry.Index == 0
        );
        var replaced = snapshot.Entries.Single(entry =>
            string.Equals(entry.Tag, "CHT2", StringComparison.Ordinal) && entry.Index == 1
        );
        var game = snapshot.Entries.Single(entry =>
            string.Equals(entry.Tag, "GAME", StringComparison.Ordinal)
        );
        Assert.Equal("first", first.Preview);
        Assert.Equal("replaced", replaced.Preview);
        Assert.False(replaced.Checksummed);
        Assert.Equal("test", game.Preview);
        Assert.Equal(Text("replaced"), ChdMetadataService.ReadEntry(chdPath, "CHT2", 1));
        AssertVerifies(chdPath);
    }

    [Fact]
    public void DeleteEntry_RemovesOccurrenceAndRecomputesCombinedHash()
    {
        var chdPath = CreateRawChd();
        ChdMetadataService.SetEntry(chdPath, "GAME", Text("one"), 0, true);
        ChdMetadataService.SetEntry(chdPath, "GAME", Text("two"), 1, true);
        ChdMetadataService.SetEntry(chdPath, "DISC", Text("disc"), 0, true);

        ChdMetadataService.DeleteEntry(chdPath, "GAME");

        var snapshot = ChdMetadataService.Load(chdPath);
        Assert.Equal(2, snapshot.Entries.Count);
        var remainingGame = snapshot.Entries.Single(entry =>
            string.Equals(entry.Tag, "GAME", StringComparison.Ordinal)
        );
        Assert.Equal(0u, remainingGame.Index);
        Assert.Equal("two", remainingGame.Preview);
        Assert.Equal(
            "disc",
            snapshot.Entries
                .Single(entry => string.Equals(entry.Tag, "DISC", StringComparison.Ordinal))
                .Preview
        );
        AssertVerifies(chdPath);

        ChdMetadataService.DeleteEntry(chdPath, "DISC");
        snapshot = ChdMetadataService.Load(chdPath);
        Assert.Equal("GAME", Assert.Single(snapshot.Entries).Tag);

        ChdMetadataService.DeleteEntry(chdPath, "GAME");
        snapshot = ChdMetadataService.Load(chdPath);
        Assert.Empty(snapshot.Entries);
        AssertVerifies(chdPath);
    }

    [Fact]
    public void ReadEntry_ReturnsBinaryPayloadAndRejectsMissingEntry()
    {
        var chdPath = CreateRawChd();
        byte[] payload = [0, 1, 2, 255];
        ChdMetadataService.SetEntry(chdPath, "BIN ", payload, 0, true);

        var entry = Assert.Single(ChdMetadataService.Load(chdPath).Entries);

        Assert.False(entry.IsText);
        Assert.Contains("binary 4 bytes: 000102ff", entry.Preview, StringComparison.Ordinal);
        Assert.Equal(payload, ChdMetadataService.ReadEntry(chdPath, "BIN ", 0));
        Assert.Throws<InvalidDataException>(() =>
            ChdMetadataService.ReadEntry(chdPath, "BIN ", 1)
        );
        Assert.Throws<InvalidDataException>(() =>
            ChdMetadataService.ReadEntry(chdPath, "NOPE", 0)
        );
    }

    [Fact]
    public void Validation_RejectsInvalidTagsTextAndOversizedPayloads()
    {
        Assert.True(ChdMetadataService.TryValidateTag("GAME", out var error));
        Assert.Null(error);
        Assert.True(ChdMetadataService.TryValidateTag("DVD ", out _));
        Assert.False(ChdMetadataService.TryValidateTag("GAM", out _));
        Assert.False(ChdMetadataService.TryValidateTag("GAME ", out _));
        Assert.False(ChdMetadataService.TryValidateTag("GA\tE", out _));
        Assert.False(ChdMetadataService.TryValidateTag("GÉME", out _));
        Assert.False(ChdMetadataService.TryValidateTag(null, out _));

        Assert.True(ChdMetadataService.TryEncodeText("hello", out var text, out _));
        Assert.Equal("hello\0", System.Text.Encoding.ASCII.GetString(text));
        Assert.True(ChdMetadataService.TryEncodeText(string.Empty, out var empty, out _));
        Assert.Equal([(byte)0], empty);
        Assert.False(ChdMetadataService.TryEncodeText("café", out _, out _));
        Assert.False(ChdMetadataService.TryEncodeText("line\nbreak", out _, out _));
        Assert.False(ChdMetadataService.TryEncodeText("tab\there", out _, out _));

        Assert.True(
            ChdMetadataService.TryEncodeText(
                new string('A', ChdMetadataService.MaxEntryBytes - 1),
                out var maxText,
                out _
            )
        );
        Assert.Equal(ChdMetadataService.MaxEntryBytes, maxText.Length);
        Assert.False(
            ChdMetadataService.TryEncodeText(
                new string('A', ChdMetadataService.MaxEntryBytes),
                out _,
                out _
            )
        );

        Assert.True(
            ChdMetadataService.TryValidateData(new byte[ChdMetadataService.MaxEntryBytes], out _)
        );
        Assert.False(
            ChdMetadataService.TryValidateData(
                new byte[ChdMetadataService.MaxEntryBytes + 1],
                out _
            )
        );
        Assert.True(ChdMetadataService.TryValidateData(Array.Empty<byte>(), out _));
        Assert.False(ChdMetadataService.TryValidateData(null, out _));
    }

    [Fact]
    public void SetEntry_InvalidTagOrOversizedPayload_ThrowsBeforeWriting()
    {
        var chdPath = CreateRawChd();
        var before = new FileInfo(chdPath).Length;

        Assert.Throws<ArgumentException>(() =>
            ChdMetadataService.SetEntry(chdPath, "BAD", Text("x"), 0, true)
        );
        Assert.Throws<ArgumentException>(() =>
            ChdMetadataService.SetEntry(
                chdPath,
                "GAME",
                new byte[ChdMetadataService.MaxEntryBytes + 1],
                0,
                true
            )
        );
        Assert.Throws<ArgumentException>(() =>
            ChdMetadataService.DeleteEntry(chdPath, "BAD")
        );
        Assert.Throws<ArgumentException>(() =>
            ChdMetadataService.ReadEntry(chdPath, "BAD", 0)
        );

        Assert.Equal(before, new FileInfo(chdPath).Length);
    }

    [Fact]
    public void Load_UnreadableInputs_ReportFriendlyErrors()
    {
        var missing = PathFor("missing.chd");
        var missingError = Assert.Throws<InvalidDataException>(() =>
            ChdMetadataService.Load(missing)
        );
        Assert.Contains("not found", missingError.Message, StringComparison.OrdinalIgnoreCase);

        var notChd = PathFor("not-a-chd.chd");
        File.WriteAllBytes(notChd, new byte[1024]);
        var invalidError = Assert.Throws<InvalidDataException>(() =>
            ChdMetadataService.Load(notChd)
        );
        Assert.Contains("not a valid CHD", invalidError.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Load_ChildChd_ExplainsHowToConsolidate()
    {
        var parentPath = PathFor("parent.chd");
        var inputPath = PathFor("parent-source.bin");
        var data = new byte[8192];
        for (var i = 0; i < data.Length; i++)
            data[i] = (byte)(i % 13);
        File.WriteAllBytes(inputPath, data);
        ChdEncoder.EncodeRaw(inputPath, parentPath);

        var childPath = PathFor("child.chd");
        ChdEncoder.EncodeRaw(
            inputPath,
            childPath,
            options: new ChdEncodeOptions { ParentPath = parentPath }
        );

        var error = Assert.Throws<InvalidDataException>(() =>
            ChdMetadataService.Load(childPath)
        );
        Assert.Contains("child", error.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("Recompress", error.Message, StringComparison.OrdinalIgnoreCase);
    }

    private static ChdHeaderInfo ReadHeader(string chdPath)
    {
        var error = Chd.ReadHeader(chdPath, out var header);
        Assert.Equal(ChdError.Chderrnone, error);
        return header!;
    }
}

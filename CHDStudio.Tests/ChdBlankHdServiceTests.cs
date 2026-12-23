using CHDSharp;
using CHDSharp.Encoder.Models;
using CHDSharp.Models;
using CHDStudio.Models;
using CHDStudio.Services;

namespace CHDStudio.Tests;

/// <summary>
///     Tests for blank hard-disk CHD creation through CHDSharp's CreateBlank/CreateBlankWithChs
///     APIs, including geometry, templates, IDENT metadata and validation.
/// </summary>
public class ChdBlankHdServiceTests : IDisposable
{
    private readonly string _tempDir;

    public ChdBlankHdServiceTests()
    {
        _tempDir = Path.Join(
            Path.GetTempPath(),
            $"ChdBlankHdServiceTests_{Guid.NewGuid():N}"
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

    private static void AssertVerifies(string chdPath)
    {
        using var stream = File.OpenRead(chdPath);
        var result = Chd.CheckFile(stream, Path.GetFileName(chdPath), true);
        Assert.True(result.IsSuccess, $"CHD verification failed: {result.Error.GetMessage()}");
    }

    private static string ReadMetadataText(string chdPath, string tag)
    {
        var error = ChdFile.Open(chdPath, out var chd);
        Assert.Equal(ChdError.Chderrnone, error);
        Assert.NotNull(chd);
        using (chd)
        {
            var metaError = chd.GetMetadata(tag, 0, out var entry);
            Assert.Equal(ChdError.Chderrnone, metaError);
            Assert.NotNull(entry);
            return entry.GetText().TrimEnd('\0');
        }
    }

    private static byte[] ReadMetadataBytes(string chdPath, string tag)
    {
        var error = ChdFile.Open(chdPath, out var chd);
        Assert.Equal(ChdError.Chderrnone, error);
        Assert.NotNull(chd);
        using (chd)
        {
            var metaError = chd.GetMetadata(tag, 0, out var entry);
            Assert.Equal(ChdError.Chderrnone, metaError);
            Assert.NotNull(entry);
            return entry.Data;
        }
    }

    [Theory]
    [InlineData("104857600", 104857600UL)]
    [InlineData("100M", 104857600UL)]
    [InlineData("100MB", 104857600UL)]
    [InlineData("2G", 2147483648UL)]
    [InlineData("1T", 1099511627776UL)]
    [InlineData(" 512 ", 512UL)]
    [InlineData("4KB", 4096UL)]
    public void TryParseSize_AcceptsBytesAndSuffixes(string text, ulong expected)
    {
        Assert.True(ChdBlankHdService.TryParseSize(text, out var bytes, out var error));
        Assert.Null(error);
        Assert.Equal(expected, bytes);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("0")]
    [InlineData("abc")]
    [InlineData("10X")]
    [InlineData("1.5G")]
    [InlineData("99999999999999999999")]
    [InlineData("999999999999999999T")]
    public void TryParseSize_RejectsInvalidInput(string? text)
    {
        Assert.False(ChdBlankHdService.TryParseSize(text, out _, out var error));
        Assert.False(string.IsNullOrWhiteSpace(error));
    }

    [Theory]
    [InlineData((int)ChdCompressionPreset.Default, "none")]
    [InlineData((int)ChdCompressionPreset.Uncompressed, "none")]
    [InlineData((int)ChdCompressionPreset.Compatible, "zlib")]
    [InlineData((int)ChdCompressionPreset.Smallest, "zstd,lzma,zlib,huff")]
    [InlineData((int)ChdCompressionPreset.Auto, "none")]
    public void DescribeCodecs_MatchesBlankPresetDefaults(int presetValue, string expected)
    {
        Assert.Equal(
            expected,
            ChdBlankHdService.DescribeCodecs((ChdCompressionPreset)presetValue)
        );
    }

    [Fact]
    public void Create_SizeModeDefaultNone_ProducesVerifiableBlankDisk()
    {
        var chdPath = PathFor("blank.chd");
        const ulong requested = 1024UL * 1024UL;
        var request = new BlankHdCreateRequest(
            chdPath,
            BlankHdGeometryMode.Size,
            requested,
            0,
            0,
            0,
            ChdBlankHdService.DefaultSectorSize,
            ChdBlankHdService.DefaultHunkBytes,
            null,
            null,
            ChdCompressionPreset.Default
        );

        var result = ChdBlankHdService.Create(request, 2, null, CancellationToken.None);

        Assert.Equal("none", result.Codecs);
        Assert.Equal(512u, result.SectorSize);
        Assert.Equal(4096u, result.HunkBytes);
        Assert.True(result.TotalBytes >= requested);
        Assert.Equal(0UL, result.TotalBytes % result.SectorSize);
        Assert.Equal(
            result.TotalBytes,
            (ulong)result.Cylinders * result.Heads * result.Sectors * result.SectorSize
        );

        AssertVerifies(chdPath);
        var error = Chd.ReadHeader(chdPath, out var header);
        Assert.Equal(ChdError.Chderrnone, error);
        Assert.NotNull(header);
        Assert.Equal(5u, header.Version);
        Assert.Equal(result.TotalBytes, header.TotalBytes);
        Assert.All(header.Compression, codec => Assert.Equal(ChdCodec.None, codec));
        Assert.Equal(
            $"CYLS:{result.Cylinders},HEADS:{result.Heads},SECS:{result.Sectors},BPS:{result.SectorSize}",
            ReadMetadataText(chdPath, "GDDD")
        );
    }

    [Fact]
    public void Create_ChsModeWithIdent_EmbedsGeometryAndIdentMetadata()
    {
        var chdPath = PathFor("chs.chd");
        var ident = new byte[512];
        for (var i = 0; i < ident.Length; i++)
            ident[i] = (byte)((i * 7) % 251);
        var request = new BlankHdCreateRequest(
            chdPath,
            BlankHdGeometryMode.Chs,
            0,
            10,
            2,
            17,
            512,
            4096,
            null,
            ident,
            ChdCompressionPreset.Compatible
        );

        var result = ChdBlankHdService.Create(request, 2, null, CancellationToken.None);

        Assert.Equal("zlib", result.Codecs);
        Assert.Equal(10u * 2u * 17u * 512u, result.TotalBytes);
        Assert.Equal((10u, 2u, 17u, 512u), (result.Cylinders, result.Heads, result.Sectors, result.SectorSize));
        AssertVerifies(chdPath);
        Assert.Contains(ChdCodec.Zlib, ReadHeader(chdPath).Compression);
        Assert.Equal("CYLS:10,HEADS:2,SECS:17,BPS:512", ReadMetadataText(chdPath, "GDDD"));
        Assert.Equal(ident, ReadMetadataBytes(chdPath, "IDNT"));
    }

    [Fact]
    public void Create_TemplateMode_UsesTemplateGeometry()
    {
        var chdPath = PathFor("template.chd");
        var template = HardDiskTemplates.GetTemplate(1);
        var request = new BlankHdCreateRequest(
            chdPath,
            BlankHdGeometryMode.Template,
            0,
            0,
            0,
            0,
            0,
            4096,
            1,
            null,
            ChdCompressionPreset.Uncompressed
        );

        var result = ChdBlankHdService.Create(request, 2, null, CancellationToken.None);

        Assert.Equal(template.TotalBytes, result.TotalBytes);
        Assert.Equal(template.Cylinders, result.Cylinders);
        Assert.Equal(template.Heads, result.Heads);
        Assert.Equal(template.Sectors, result.Sectors);
        Assert.Equal(template.SectorSize, result.SectorSize);
        Assert.Equal("none", result.Codecs);
        AssertVerifies(chdPath);
        Assert.Equal(
            $"CYLS:{template.Cylinders},HEADS:{template.Heads},SECS:{template.Sectors},BPS:{template.SectorSize}",
            ReadMetadataText(chdPath, "GDDD")
        );
    }

    [Fact]
    public void Validate_RejectsInvalidRequests()
    {
        var output = PathFor("invalid.chd");
        var valid = new BlankHdCreateRequest(
            output,
            BlankHdGeometryMode.Chs,
            0,
            10,
            2,
            17,
            512,
            4096,
            null,
            null,
            ChdCompressionPreset.Default
        );

        ChdBlankHdService.Validate(valid);

        Assert.Throws<ArgumentException>(() =>
            ChdBlankHdService.Validate(valid with { OutputPath = " " })
        );
        Assert.Throws<ArgumentException>(() =>
            ChdBlankHdService.Validate(valid with { HunkBytes = 4095 })
        );
        Assert.Throws<ArgumentException>(() =>
            ChdBlankHdService.Validate(valid with { HunkBytes = 1000 })
        );
        Assert.Throws<ArgumentException>(() =>
            ChdBlankHdService.Validate(valid with { SectorSize = 0 })
        );
        Assert.Throws<ArgumentException>(() =>
            ChdBlankHdService.Validate(valid with { Cylinders = 0 })
        );
        Assert.Throws<ArgumentException>(() =>
            ChdBlankHdService.Validate(valid with { IdentData = new byte[511] })
        );
        Assert.Throws<ArgumentException>(() =>
            ChdBlankHdService.Validate(
                valid with
                {
                    GeometryMode = BlankHdGeometryMode.Template,
                    TemplateId = null
                }
            )
        );
        Assert.Throws<ArgumentException>(() =>
            ChdBlankHdService.Validate(
                valid with { GeometryMode = BlankHdGeometryMode.Size, SizeBytes = 0 }
            )
        );
        Assert.Throws<ArgumentException>(() =>
            ChdBlankHdService.Validate(
                valid with
                {
                    GeometryMode = BlankHdGeometryMode.Size,
                    SizeBytes = 513,
                    SectorSize = 512
                }
            )
        );
        Assert.Throws<ArgumentException>(() =>
            ChdBlankHdService.Validate(valid with { Cylinders = uint.MaxValue, Heads = uint.MaxValue })
        );
        Assert.Throws<ArgumentException>(() =>
            ChdBlankHdService.Validate(
                valid with
                {
                    GeometryMode = BlankHdGeometryMode.Template,
                    TemplateId = HardDiskTemplates.Templates.Length
                }
            )
        );
        Assert.False(File.Exists(output));
    }

    private static ChdHeaderInfo ReadHeader(string chdPath)
    {
        var error = Chd.ReadHeader(chdPath, out var header);
        Assert.Equal(ChdError.Chderrnone, error);
        return header!;
    }
}

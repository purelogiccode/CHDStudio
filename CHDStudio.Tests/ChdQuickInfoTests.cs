using CHDStudio.Models;
using CHDStudio.Services;
using CHDStudio.Utilities;

namespace CHDStudio.Tests;

/// <summary>Tests for the header-only CHD quick-info summaries used in file lists.</summary>
public class ChdQuickInfoTests : IDisposable
{
    private readonly string _tempDir;

    public ChdQuickInfoTests()
    {
        _tempDir = Path.Join(Path.GetTempPath(), $"ChdQuickInfoTests_{Guid.NewGuid():N}");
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

    [Fact]
    public void DescribeReportsCdTypeVersionSizesAndCodecs()
    {
        File.WriteAllBytes(PathFor("game.bin"), new byte[2352 * 5]);
        var cuePath = PathFor("game.cue");
        File.WriteAllText(
            cuePath,
            "FILE \"game.bin\" BINARY\n  TRACK 01 MODE1/2352\n    INDEX 01 00:00:00\n"
        );
        var chdPath = PathFor("game.chd");
        ChdSharpEncoderService.Encode(
            "createcd",
            cuePath,
            chdPath,
            false,
            2,
            CancellationToken.None
        );

        var info = ChdQuickInfo.Describe(chdPath);

        Assert.Equal("CD", info.Type);
        Assert.Contains("CD · V5", info.Details, StringComparison.Ordinal);
        Assert.Contains("hunk 19.13 KB", info.Details, StringComparison.Ordinal);
        Assert.Contains("CD Deflate", info.Details, StringComparison.Ordinal);
        Assert.Contains("Version: V5", info.ToolTip, StringComparison.Ordinal);
        Assert.Contains("Hunk size: 19,584 bytes", info.ToolTip, StringComparison.Ordinal);
        Assert.Contains("Codecs:", info.ToolTip, StringComparison.Ordinal);

        var item = new FileItem();
        item.ApplyQuickInfo(info);
        Assert.Equal("CD", item.ChdType);
        Assert.Equal(info.Details, item.ChdDetails);
        Assert.Equal(info.ToolTip, item.ChdToolTip);
    }

    [Fact]
    public void DescribeReportsDvdAndHddTypes()
    {
        File.WriteAllBytes(PathFor("disc.iso"), new byte[2048 * 20]);
        var dvdPath = PathFor("disc.chd");
        ChdSharpEncoderService.Encode(
            "createdvd",
            PathFor("disc.iso"),
            dvdPath,
            false,
            2,
            CancellationToken.None
        );
        File.WriteAllBytes(PathFor("disk.img"), new byte[512 * 2048]);
        var hddPath = PathFor("disk.chd");
        ChdSharpEncoderService.Encode(
            "createhd",
            PathFor("disk.img"),
            hddPath,
            false,
            2,
            CancellationToken.None
        );

        var dvd = ChdQuickInfo.Describe(dvdPath);
        var hdd = ChdQuickInfo.Describe(hddPath);

        Assert.Equal("DVD", dvd.Type);
        Assert.Contains("V5", dvd.Details, StringComparison.Ordinal);
        Assert.Equal("HDD", hdd.Type);
        Assert.Contains("V5", hdd.Details, StringComparison.Ordinal);
    }

    [Fact]
    public void DescribeChildChdShowsParentRequirementWithoutOpeningParent()
    {
        var parentInput = PathFor("parent.bin");
        var childInput = PathFor("child.bin");
        var parentData = new byte[4096];
        var childData = new byte[4096];
        for (var i = 0; i < parentData.Length; i++)
        {
            parentData[i] = (byte)(i % 251);
            childData[i] = (byte)((i + 1) % 251);
        }
        File.WriteAllBytes(parentInput, parentData);
        File.WriteAllBytes(childInput, childData);
        var parentPath = PathFor("parent.chd");
        var childPath = PathFor("child.chd");
        ChdSharpEncoderService.Encode(
            "createraw",
            parentInput,
            parentPath,
            false,
            2,
            CancellationToken.None
        );
        ChdSharpEncoderService.Encode(
            "createraw",
            childInput,
            childPath,
            false,
            2,
            CancellationToken.None,
            parentPath: parentPath
        );

        var info = ChdQuickInfo.Describe(childPath);

        Assert.StartsWith("Child", info.Type, StringComparison.Ordinal);
        Assert.Contains("parent required", info.Details, StringComparison.Ordinal);
        Assert.Contains("Parent: required", info.ToolTip, StringComparison.Ordinal);
        Assert.Contains("Parent SHA-1:", info.ToolTip, StringComparison.Ordinal);
    }

    [Fact]
    public void DescribeDistinguishesRawChdFromLaserDisc()
    {
        var rawInput = PathFor("raw.bin");
        File.WriteAllBytes(rawInput, new byte[4096 * 4]);
        var rawPath = PathFor("raw.chd");
        ChdSharpEncoderService.Encode(
            "createraw",
            rawInput,
            rawPath,
            false,
            2,
            CancellationToken.None
        );

        var raw = ChdQuickInfo.Describe(rawPath);

        Assert.Equal("Raw", raw.Type);
        Assert.Contains("Type: Raw", raw.ToolTip, StringComparison.Ordinal);

        var aviPath = Path.Join(
            AppContext.BaseDirectory,
            "Fixtures",
            "laserdisc-small.avi"
        );
        Assert.True(File.Exists(aviPath), $"AVI fixture missing: {aviPath}");
        var laserDiscPath = PathFor("laserdisc.chd");
        ChdSharpEncoderService.Encode(
            "createld",
            aviPath,
            laserDiscPath,
            false,
            2,
            CancellationToken.None
        );

        var laserDisc = ChdQuickInfo.Describe(laserDiscPath);

        Assert.Equal("A/V (laserdisc)", laserDisc.Type);
        Assert.Contains("Type: A/V (laserdisc)", laserDisc.ToolTip, StringComparison.Ordinal);
    }

    [Fact]
    public void DescribeUnreadableFileReportsInsteadOfThrowing()
    {
        var path = PathFor("garbage.chd");
        File.WriteAllBytes(path, new byte[128]);

        var info = ChdQuickInfo.Describe(path);

        Assert.Equal(string.Empty, info.Type);
        Assert.Equal("Unreadable CHD", info.Details);
        Assert.Contains("could not be read", info.ToolTip, StringComparison.Ordinal);
    }
}

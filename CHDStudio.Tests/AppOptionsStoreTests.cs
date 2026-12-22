using CHDStudio.Models;
using CHDStudio.Services;

namespace CHDStudio.Tests;

public class AppOptionsStoreTests : IDisposable
{
    private readonly string _directory = Path.Join(
        Path.GetTempPath(),
        $"CHDStudio_AppOptions_{Guid.NewGuid():N}"
    );

    private string OptionsPath => Path.Join(_directory, "options.json");

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_directory))
            {
                Directory.Delete(_directory, recursive: true);
            }
        }
        catch (IOException)
        {
            // Best-effort cleanup only.
        }

        GC.SuppressFinalize(this);
    }

    [Fact]
    public void SaveAndLoadRoundTrip()
    {
        var original = new AppOptions
        {
            ConversionSearchSubfolders = true,
            ConversionDeleteOriginals = true,
            ConversionProcessSmallerFirst = true,
            ConversionTimeoutEnabled = true,
            ConversionTimeoutMinutes = "42",
            ConversionForceDvd = true,
            ConversionPspHunkSize = true,
            ConversionCompression = ChdCompressionPreset.Smallest,
            ConversionCreateDelta = true,
            ConversionSliceStart = "2048",
            ConversionSliceLength = "65536",
            VerificationSearchSubfolders = true,
            VerificationMoveSuccessFiles = true,
            VerificationMoveFailedFiles = true,
            VerificationExportChecksums = true,
            VerificationRepairHeaderHashes = true,
            VerificationAutoDetectParent = false,
            ExtractionFormat = ChdExtractionFormat.Gdi,
            ExtractionSearchSubfolders = true,
            ExtractionDeleteOriginal = true,
            ExtractionRawFrames = true,
            ExtractionCueStyle = ChdCueStyle.RedumpCatalog,
            ExtractionSliceStart = "1024",
            ExtractionSliceLength = "2048",
            ExtractionAutoDetectParent = false,
            RecompressCompression = ChdCompressionPreset.Uncompressed,
            RecompressVerify = false,
            RecompressDeleteOriginal = true,
            RecompressUpgradeMetadata = false,
            RecompressAutoDetectParent = false,
            RecompressHunkSize = "8192",
            RecompressCreateDelta = true,
            RecompressSliceStart = "4096",
            RecompressSliceLength = "16384"
        };

        AppOptionsStore.Save(original, OptionsPath);
        var loaded = AppOptionsStore.Load(OptionsPath);

        Assert.Equal(original.ConversionSearchSubfolders, loaded.ConversionSearchSubfolders);
        Assert.Equal(original.ConversionDeleteOriginals, loaded.ConversionDeleteOriginals);
        Assert.Equal(original.ConversionProcessSmallerFirst, loaded.ConversionProcessSmallerFirst);
        Assert.Equal(original.ConversionTimeoutEnabled, loaded.ConversionTimeoutEnabled);
        Assert.Equal(original.ConversionTimeoutMinutes, loaded.ConversionTimeoutMinutes);
        Assert.Equal(original.ConversionForceCd, loaded.ConversionForceCd);
        Assert.Equal(original.ConversionForceDvd, loaded.ConversionForceDvd);
        Assert.Equal(original.ConversionPspHunkSize, loaded.ConversionPspHunkSize);
        Assert.Equal(original.ConversionCompression, loaded.ConversionCompression);
        Assert.Equal(original.ConversionCreateDelta, loaded.ConversionCreateDelta);
        Assert.Equal(original.ConversionSliceStart, loaded.ConversionSliceStart);
        Assert.Equal(original.ConversionSliceLength, loaded.ConversionSliceLength);
        Assert.Equal(original.VerificationSearchSubfolders, loaded.VerificationSearchSubfolders);
        Assert.Equal(original.VerificationMoveSuccessFiles, loaded.VerificationMoveSuccessFiles);
        Assert.Equal(original.VerificationMoveFailedFiles, loaded.VerificationMoveFailedFiles);
        Assert.Equal(original.VerificationExportChecksums, loaded.VerificationExportChecksums);
        Assert.Equal(original.VerificationRepairHeaderHashes, loaded.VerificationRepairHeaderHashes);
        Assert.Equal(original.VerificationAutoDetectParent, loaded.VerificationAutoDetectParent);
        Assert.Equal(original.ExtractionFormat, loaded.ExtractionFormat);
        Assert.Equal(original.ExtractionSearchSubfolders, loaded.ExtractionSearchSubfolders);
        Assert.Equal(original.ExtractionDeleteOriginal, loaded.ExtractionDeleteOriginal);
        Assert.Equal(original.ExtractionRawFrames, loaded.ExtractionRawFrames);
        Assert.Equal(original.ExtractionCueStyle, loaded.ExtractionCueStyle);
        Assert.Equal(original.ExtractionSliceStart, loaded.ExtractionSliceStart);
        Assert.Equal(original.ExtractionSliceLength, loaded.ExtractionSliceLength);
        Assert.Equal(original.ExtractionAutoDetectParent, loaded.ExtractionAutoDetectParent);
        Assert.Equal(original.RecompressCompression, loaded.RecompressCompression);
        Assert.Equal(original.RecompressVerify, loaded.RecompressVerify);
        Assert.Equal(original.RecompressDeleteOriginal, loaded.RecompressDeleteOriginal);
        Assert.Equal(original.RecompressUpgradeMetadata, loaded.RecompressUpgradeMetadata);
        Assert.Equal(original.RecompressAutoDetectParent, loaded.RecompressAutoDetectParent);
        Assert.Equal(original.RecompressHunkSize, loaded.RecompressHunkSize);
        Assert.Equal(original.RecompressCreateDelta, loaded.RecompressCreateDelta);
        Assert.Equal(original.RecompressSliceStart, loaded.RecompressSliceStart);
        Assert.Equal(original.RecompressSliceLength, loaded.RecompressSliceLength);
    }

    [Fact]
    public void GetDefaultPath_UsesTheApplicationDataFolder()
    {
        var path = AppOptionsStore.GetDefaultPath();

        Assert.EndsWith(
            Path.Join(AppConfig.ApplicationName, "options.json"),
            path,
            StringComparison.Ordinal
        );
    }

    [Fact]
    public void SaveCreatesTheParentDirectory()
    {
        AppOptionsStore.Save(new AppOptions(), OptionsPath);

        Assert.True(File.Exists(OptionsPath));
    }

    [Fact]
    public void LoadReturnsTheDefaultsWhenTheFileIsMissing()
    {
        var loaded = AppOptionsStore.Load(OptionsPath);

        Assert.False(loaded.ConversionSearchSubfolders);
        Assert.False(loaded.ConversionDeleteOriginals);
        Assert.Equal("15", loaded.ConversionTimeoutMinutes);
        Assert.Equal("0", loaded.ConversionSliceStart);
        Assert.Equal(string.Empty, loaded.ConversionSliceLength);
        Assert.Equal(ChdCompressionPreset.Default, loaded.ConversionCompression);
        Assert.True(loaded.VerificationAutoDetectParent);
        Assert.Equal(ChdExtractionFormat.Auto, loaded.ExtractionFormat);
        Assert.False(loaded.ExtractionRawFrames);
        Assert.Equal(ChdCueStyle.Chdman, loaded.ExtractionCueStyle);
        Assert.Equal("0", loaded.ExtractionSliceStart);
        Assert.Equal(string.Empty, loaded.ExtractionSliceLength);
        Assert.True(loaded.ExtractionAutoDetectParent);
        Assert.True(loaded.RecompressVerify);
        Assert.True(loaded.RecompressUpgradeMetadata);
        Assert.True(loaded.RecompressAutoDetectParent);
        Assert.Equal(string.Empty, loaded.RecompressHunkSize);
        Assert.False(loaded.RecompressCreateDelta);
        Assert.Equal("0", loaded.RecompressSliceStart);
        Assert.Equal(string.Empty, loaded.RecompressSliceLength);
    }

    [Fact]
    public void LoadReturnsTheDefaultsWhenTheFileIsInvalid()
    {
        Directory.CreateDirectory(_directory);
        File.WriteAllText(OptionsPath, "{not json");

        var loaded = AppOptionsStore.Load(OptionsPath);

        Assert.False(loaded.ConversionSearchSubfolders);
        Assert.Equal("15", loaded.ConversionTimeoutMinutes);
        Assert.Equal(ChdCompressionPreset.Default, loaded.ConversionCompression);
        Assert.Equal(ChdExtractionFormat.Auto, loaded.ExtractionFormat);
    }
}

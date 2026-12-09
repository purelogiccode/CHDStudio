using CHDStudio.Services;

namespace CHDStudio.Tests;

/// <summary>
///     Tests for the startup probe that guards the compiled XAML against a damaged single-file
///     installation (bug 70894: FileNotFoundException for VideoGameFileSystemParser while the main
///     window was being created).
/// </summary>
public class StartupDiagnosticsTests
{
    [Fact]
    public void TryVerifyBundledAssemblies_SucceedsWhenTheBundleIsComplete()
    {
        Assert.True(
            StartupDiagnostics.TryVerifyBundledAssemblies(out var error),
            $"A bundled assembly did not load in the test host: {error}"
        );
        Assert.Empty(error);
    }

    [Fact]
    public void BuildMissingAssemblyMessage_NamesTheFolderAndTheRemedy()
    {
        var message = StartupDiagnostics.BuildMissingAssemblyMessage(
            "Could not load file or assembly 'VideoGameFileSystemParser'."
        );

        Assert.Contains(
            StartupDiagnostics.MissingBundledAssemblyMessage,
            message,
            StringComparison.Ordinal
        );
        Assert.Contains("VideoGameFileSystemParser", message, StringComparison.Ordinal);
        Assert.Contains(AppContext.BaseDirectory, message, StringComparison.Ordinal);
        Assert.Contains("extract every file", message, StringComparison.OrdinalIgnoreCase);
    }
}

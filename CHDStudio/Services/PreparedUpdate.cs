using CHDStudio.Models;

namespace CHDStudio.Services;

/// <summary>
///     A verified update downloaded to temporary storage and ready to be installed after the app exits.
/// </summary>
internal sealed class PreparedUpdate
{
    /// <summary>Gets the selected update package and installation style.</summary>
    internal required UpdateInstallPlan Plan { get; init; }

    /// <summary>Gets the temporary directory holding the downloaded update.</summary>
    internal required string UpdateDirectory { get; init; }

    /// <summary>
    ///     Gets the executable, installer or AppImage path used to restart the application after updating.
    /// </summary>
    internal required string LaunchPath { get; init; }

    /// <summary>Gets the directory containing the installed application.</summary>
    internal required string TargetDirectory { get; init; }

    /// <summary>Gets the staged payload directory for copy-over updates, or null.</summary>
    internal string? StagingDirectory { get; init; }

    /// <summary>Gets the downloaded installer path for Windows setup updates, or null.</summary>
    internal string? InstallerPath { get; init; }

    /// <summary>
    ///     Gets the staged replacement file next to the target for AppImage updates, or null. The
    ///     helper moves it into place after the application exits.
    /// </summary>
    internal string? StagedReplacementPath { get; init; }

    /// <summary>Gets a value indicating whether the Windows installer should install per-user.</summary>
    internal bool IsPerUserInstall { get; init; }
}

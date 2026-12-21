namespace CHDStudio.Models;

/// <summary>Selected release asset and installation style for an automatic update.</summary>
/// <param name="Asset">The release asset to download.</param>
/// <param name="Kind">How the downloaded asset is installed.</param>
/// <param name="Version">The release version parsed from the tag.</param>
/// <param name="RuntimeIdentifier">The runtime identifier matching the current platform.</param>
internal sealed record UpdateInstallPlan(
    GitHubReleaseAsset Asset,
    UpdateInstallKind Kind,
    string Version,
    string RuntimeIdentifier
);

using CHDStudio.Models;

namespace CHDStudio.Services;

/// <summary>
///     Selects the release asset that matches the current platform and installation style.
/// </summary>
internal static class UpdatePackageSelector
{
    /// <summary>
    ///     Tries to select an automatic-update package for <paramref name="release" />.
    /// </summary>
    /// <param name="release">The release advertised by GitHub.</param>
    /// <param name="platform">The platform and installation style to match.</param>
    /// <param name="plan">The selected update plan when the selection succeeds.</param>
    /// <param name="reason">A user-facing reason when automatic updating is unavailable.</param>
    /// <returns><see langword="true" /> when an automatic-update package was selected.</returns>
    internal static bool TrySelect(
        GitHubRelease release,
        UpdatePlatformInfo platform,
        out UpdateInstallPlan? plan,
        out string reason
    )
    {
        ArgumentNullException.ThrowIfNull(release);
        ArgumentNullException.ThrowIfNull(platform);

        plan = null;
        reason = string.Empty;

        if (!platform.IsWindows && !platform.IsLinux && !platform.IsMacOs)
        {
            reason = "Automatic updates are not supported on this operating system.";
            return false;
        }

        if (platform.IsLinux && platform.IsFlatpak)
        {
            reason =
                "Automatic updates are not available for Flatpak installations. Update through your software center or the release page.";
            return false;
        }

        var arch = platform.Architecture switch
        {
            System.Runtime.InteropServices.Architecture.X64 => "x64",
            System.Runtime.InteropServices.Architecture.Arm64 => "arm64",
            _ => null
        };
        if (arch is null)
        {
            reason =
                $"Automatic updates are not available for the {platform.Architecture} architecture.";
            return false;
        }

        var version = UpdateService.ParseVersionFromTag(release.TagName);
        if (string.IsNullOrWhiteSpace(version))
        {
            reason = "The release version could not be determined.";
            return false;
        }

        string rid;
        UpdateInstallKind kind;
        string suffix;
        if (platform.IsWindows)
        {
            rid = $"win-{arch}";
            if (platform.IsWindowsInstalled)
            {
                kind = UpdateInstallKind.WindowsSetup;
                suffix = "-setup.exe";
            }
            else
            {
                kind = UpdateInstallKind.WindowsZip;
                suffix = ".zip";
            }
        }
        else if (platform.IsMacOs)
        {
            rid = $"osx-{arch}";
            kind = UpdateInstallKind.MacDmg;
            suffix = ".dmg";
        }
        else if (platform.IsAppImage)
        {
            rid = $"linux-{arch}";
            kind = UpdateInstallKind.LinuxAppImage;
            suffix = ".AppImage";
        }
        else
        {
            rid = $"linux-{arch}";
            kind = UpdateInstallKind.LinuxTarGz;
            suffix = ".tar.gz";
        }

        var expectedName = $"release_{version}_{rid}{suffix}";
        var asset = release.Assets.FirstOrDefault(candidate =>
            string.Equals(candidate.Name, expectedName, StringComparison.Ordinal)
        );
        if (asset is null)
        {
            reason = $"The release does not include the required package: {expectedName}.";
            return false;
        }

        if (!TryGetDownloadUri(asset, out _))
        {
            reason = $"The download URL for {expectedName} is not a trusted GitHub HTTPS address.";
            return false;
        }

        plan = new UpdateInstallPlan(asset, kind, version, rid);
        return true;
    }

    /// <summary>
    ///     Validates that an asset's download URL is an HTTPS URL on github.com.
    /// </summary>
    /// <param name="asset">The release asset to validate.</param>
    /// <param name="uri">The parsed download URI when valid.</param>
    /// <returns><see langword="true" /> when the download URI is trusted.</returns>
    internal static bool TryGetDownloadUri(GitHubReleaseAsset asset, out Uri? uri)
    {
        ArgumentNullException.ThrowIfNull(asset);

        if (
            !Uri.TryCreate(asset.BrowserDownloadUrl, UriKind.Absolute, out var parsed)
            || !string.Equals(parsed.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase)
            || !string.Equals(parsed.Host, "github.com", StringComparison.OrdinalIgnoreCase)
        )
        {
            uri = null;
            return false;
        }

        uri = parsed;
        return true;
    }
}

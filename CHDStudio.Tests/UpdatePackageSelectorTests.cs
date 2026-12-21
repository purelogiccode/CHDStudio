using System.Runtime.InteropServices;
using CHDStudio.Models;
using CHDStudio.Services;

namespace CHDStudio.Tests;

public class UpdatePackageSelectorTests
{
    private const string Tag = "release_3.21.4";
    private const string DownloadRoot =
        "https://github.com/purelogiccode/CHDStudio/releases/download/release_3.21.4/";

    private static GitHubRelease CreateRelease(params string[] assetNames)
    {
        return new GitHubRelease
        {
            TagName = Tag,
            HtmlUrl = "https://github.com/purelogiccode/CHDStudio/releases/tag/release_3.21.4",
            Assets = assetNames
                .Select(static name => new GitHubReleaseAsset
                {
                    Name = name,
                    BrowserDownloadUrl = DownloadRoot + name,
                    Size = 1234,
                    Digest = "sha256:" + new string('a', 64)
                })
                .ToList()
        };
    }

    private static UpdatePlatformInfo CreatePlatform(
        bool isWindows = false,
        bool isLinux = false,
        bool isMacOs = false,
        Architecture architecture = Architecture.X64,
        bool isWindowsInstalled = false,
        bool isFlatpak = false,
        bool isAppImage = false
    )
    {
        return new UpdatePlatformInfo(
            isWindows,
            isLinux,
            isMacOs,
            architecture,
            isWindowsInstalled,
            isFlatpak,
            isAppImage
        );
    }

    [Fact]
    public void SelectsWindowsSetupWhenInstalled()
    {
        var release = CreateRelease("release_3.21.4_win-x64-setup.exe");
        var platform = CreatePlatform(isWindows: true, isWindowsInstalled: true);

        var selected = UpdatePackageSelector.TrySelect(
            release,
            platform,
            out var plan,
            out var reason
        );

        Assert.True(selected, reason);
        Assert.NotNull(plan);
        Assert.Equal(UpdateInstallKind.WindowsSetup, plan.Kind);
        Assert.Equal("release_3.21.4_win-x64-setup.exe", plan.Asset.Name);
        Assert.Equal("3.21.4", plan.Version);
        Assert.Equal("win-x64", plan.RuntimeIdentifier);
        Assert.Equal(string.Empty, reason);
    }

    [Fact]
    public void SelectsWindowsPortableZipWhenNotInstalled()
    {
        var release = CreateRelease("release_3.21.4_win-x64.zip");
        var platform = CreatePlatform(isWindows: true);

        Assert.True(
            UpdatePackageSelector.TrySelect(release, platform, out var plan, out var reason),
            reason
        );
        Assert.NotNull(plan);
        Assert.Equal(UpdateInstallKind.WindowsZip, plan.Kind);
        Assert.Equal("release_3.21.4_win-x64.zip", plan.Asset.Name);
    }

    [Fact]
    public void SelectsWindowsArm64PortableZip()
    {
        var release = CreateRelease("release_3.21.4_win-arm64.zip");
        var platform = CreatePlatform(
            isWindows: true,
            architecture: Architecture.Arm64
        );

        Assert.True(
            UpdatePackageSelector.TrySelect(release, platform, out var plan, out var reason),
            reason
        );
        Assert.NotNull(plan);
        Assert.Equal("release_3.21.4_win-arm64.zip", plan.Asset.Name);
        Assert.Equal("win-arm64", plan.RuntimeIdentifier);
    }

    [Fact]
    public void SelectsLinuxAppImageWhenRunningFromAppImage()
    {
        var release = CreateRelease("release_3.21.4_linux-arm64.AppImage");
        var platform = CreatePlatform(
            isLinux: true,
            architecture: Architecture.Arm64,
            isAppImage: true
        );

        Assert.True(
            UpdatePackageSelector.TrySelect(release, platform, out var plan, out var reason),
            reason
        );
        Assert.NotNull(plan);
        Assert.Equal(UpdateInstallKind.LinuxAppImage, plan.Kind);
        Assert.Equal("release_3.21.4_linux-arm64.AppImage", plan.Asset.Name);
        Assert.Equal("linux-arm64", plan.RuntimeIdentifier);
    }

    [Fact]
    public void SelectsLinuxTarGzForPortableInstallations()
    {
        var release = CreateRelease("release_3.21.4_linux-x64.tar.gz");
        var platform = CreatePlatform(isLinux: true);

        Assert.True(
            UpdatePackageSelector.TrySelect(release, platform, out var plan, out var reason),
            reason
        );
        Assert.NotNull(plan);
        Assert.Equal(UpdateInstallKind.LinuxTarGz, plan.Kind);
        Assert.Equal("release_3.21.4_linux-x64.tar.gz", plan.Asset.Name);
    }

    [Fact]
    public void SelectsMacDiskImage()
    {
        var release = CreateRelease("release_3.21.4_osx-arm64.dmg");
        var platform = CreatePlatform(
            isMacOs: true,
            architecture: Architecture.Arm64
        );

        Assert.True(
            UpdatePackageSelector.TrySelect(release, platform, out var plan, out var reason),
            reason
        );
        Assert.NotNull(plan);
        Assert.Equal(UpdateInstallKind.MacDmg, plan.Kind);
        Assert.Equal("release_3.21.4_osx-arm64.dmg", plan.Asset.Name);
        Assert.Equal("osx-arm64", plan.RuntimeIdentifier);
    }

    [Fact]
    public void RejectsFlatpakInstallations()
    {
        var release = CreateRelease("release_3.21.4_linux-x64.flatpak");
        var platform = CreatePlatform(isLinux: true, isFlatpak: true);

        var selected = UpdatePackageSelector.TrySelect(
            release,
            platform,
            out var plan,
            out var reason
        );

        Assert.False(selected);
        Assert.Null(plan);
        Assert.Contains("Flatpak", reason, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void RejectsUnsupportedArchitecture()
    {
        var release = CreateRelease("release_3.21.4_win-x64.zip");
        var platform = CreatePlatform(
            isWindows: true,
            architecture: Architecture.X86
        );

        var selected = UpdatePackageSelector.TrySelect(
            release,
            platform,
            out var plan,
            out var reason
        );

        Assert.False(selected);
        Assert.Null(plan);
        Assert.Contains("X86", reason, StringComparison.Ordinal);
    }

    [Fact]
    public void RejectsUnsupportedOperatingSystem()
    {
        var release = CreateRelease("release_3.21.4_linux-x64.tar.gz");
        var platform = CreatePlatform();

        var selected = UpdatePackageSelector.TrySelect(
            release,
            platform,
            out var plan,
            out var reason
        );

        Assert.False(selected);
        Assert.Null(plan);
        Assert.Contains("operating system", reason, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void RejectsInvalidReleaseVersion()
    {
        var release = new GitHubRelease
        {
            TagName = "not-a-version",
            Assets = []
        };
        var platform = CreatePlatform(isLinux: true);

        var selected = UpdatePackageSelector.TrySelect(
            release,
            platform,
            out var plan,
            out var reason
        );

        Assert.False(selected);
        Assert.Null(plan);
        Assert.Contains("version", reason, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void RejectsMissingPlatformAsset()
    {
        var release = CreateRelease("release_3.21.4_linux-x64.AppImage");
        var platform = CreatePlatform(isLinux: true);

        var selected = UpdatePackageSelector.TrySelect(
            release,
            platform,
            out var plan,
            out var reason
        );

        Assert.False(selected);
        Assert.Null(plan);
        Assert.Contains(
            "release_3.21.4_linux-x64.tar.gz",
            reason,
            StringComparison.Ordinal
        );
    }

    [Theory]
    [InlineData("http://github.com/purelogiccode/CHDStudio/releases/download/release_3.21.4/release_3.21.4_linux-x64.tar.gz")]
    [InlineData("https://example.com/release_3.21.4_linux-x64.tar.gz")]
    public void RejectsUntrustedDownloadUrl(string downloadUrl)
    {
        var release = new GitHubRelease
        {
            TagName = Tag,
            Assets =
            [
                new GitHubReleaseAsset
                {
                    Name = "release_3.21.4_linux-x64.tar.gz",
                    BrowserDownloadUrl = downloadUrl
                }
            ]
        };
        var platform = CreatePlatform(isLinux: true);

        var selected = UpdatePackageSelector.TrySelect(
            release,
            platform,
            out var plan,
            out var reason
        );

        Assert.False(selected);
        Assert.Null(plan);
        Assert.Contains("trusted", reason, StringComparison.OrdinalIgnoreCase);
    }
}

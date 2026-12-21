using System.Runtime.InteropServices;

namespace CHDStudio.Services;

/// <summary>
///     Describes the current platform and installation style for update package selection.
/// </summary>
/// <param name="IsWindows">Whether the process runs on Windows.</param>
/// <param name="IsLinux">Whether the process runs on Linux.</param>
/// <param name="IsMacOs">Whether the process runs on macOS.</param>
/// <param name="Architecture">The process architecture.</param>
/// <param name="IsWindowsInstalled">Whether Windows has an Inno Setup uninstaller beside the app.</param>
/// <param name="IsFlatpak">Whether the process runs inside a Flatpak sandbox.</param>
/// <param name="IsAppImage">Whether the process runs from a Linux AppImage.</param>
internal sealed record UpdatePlatformInfo(
    bool IsWindows,
    bool IsLinux,
    bool IsMacOs,
    Architecture Architecture,
    bool IsWindowsInstalled,
    bool IsFlatpak,
    bool IsAppImage
)
{
    /// <summary>Detects the current operating system, architecture and installation style.</summary>
    /// <returns>The detected platform information.</returns>
    internal static UpdatePlatformInfo DetectCurrent()
    {
        var architecture = RuntimeInformation.ProcessArchitecture;

        if (OperatingSystem.IsWindows())
        {
            var uninstaller = Path.Join(AppContext.BaseDirectory, "unins000.exe");
            return new UpdatePlatformInfo(
                IsWindows: true,
                IsLinux: false,
                IsMacOs: false,
                architecture,
                IsWindowsInstalled: File.Exists(uninstaller),
                IsFlatpak: false,
                IsAppImage: false
            );
        }

        if (OperatingSystem.IsMacOS())
        {
            return new UpdatePlatformInfo(
                IsWindows: false,
                IsLinux: false,
                IsMacOs: true,
                architecture,
                IsWindowsInstalled: false,
                IsFlatpak: false,
                IsAppImage: false
            );
        }

        if (OperatingSystem.IsLinux())
        {
            var isFlatpak =
                !string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("FLATPAK_ID"))
                || File.Exists("/.flatpak-info");
            var appImagePath = Environment.GetEnvironmentVariable("APPIMAGE");
            var appImageDirectory = Environment.GetEnvironmentVariable("APPDIR");
            var processPath = Environment.ProcessPath;
            var isAppImage =
                !isFlatpak
                && !string.IsNullOrWhiteSpace(appImagePath)
                && File.Exists(appImagePath)
                && !string.IsNullOrWhiteSpace(appImageDirectory)
                && Directory.Exists(appImageDirectory)
                && !string.IsNullOrWhiteSpace(processPath)
                && IsPathInsideDirectory(processPath, appImageDirectory);

            return new UpdatePlatformInfo(
                IsWindows: false,
                IsLinux: true,
                IsMacOs: false,
                architecture,
                IsWindowsInstalled: false,
                IsFlatpak: isFlatpak,
                IsAppImage: isAppImage
            );
        }

        return new UpdatePlatformInfo(
            IsWindows: false,
            IsLinux: false,
            IsMacOs: false,
            architecture,
            IsWindowsInstalled: false,
            IsFlatpak: false,
            IsAppImage: false
        );
    }

    /// <summary>Returns true when <paramref name="path" /> lies inside <paramref name="directory" />.</summary>
    /// <param name="path">File path to test.</param>
    /// <param name="directory">Containing directory.</param>
    /// <returns>True when the normalized path is inside the directory.</returns>
    private static bool IsPathInsideDirectory(string path, string directory)
    {
        var fullPath = Path.GetFullPath(path);
        var fullDirectory =
            Path.TrimEndingDirectorySeparator(Path.GetFullPath(directory))
            + Path.DirectorySeparatorChar;
        return fullPath.StartsWith(fullDirectory, StringComparison.Ordinal);
    }
}

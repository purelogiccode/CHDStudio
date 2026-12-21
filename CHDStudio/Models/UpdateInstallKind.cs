namespace CHDStudio.Models;

/// <summary>Installation style of a release package.</summary>
internal enum UpdateInstallKind
{
    /// <summary>A Windows Inno Setup installer executable.</summary>
    WindowsSetup,

    /// <summary>A portable Windows ZIP archive extracted over the application folder.</summary>
    WindowsZip,

    /// <summary>A Linux AppImage that replaces the running AppImage file.</summary>
    LinuxAppImage,

    /// <summary>A portable Linux tar.gz archive extracted over the application folder.</summary>
    LinuxTarGz,

    /// <summary>A macOS disk image containing the portable application folder.</summary>
    MacDmg
}

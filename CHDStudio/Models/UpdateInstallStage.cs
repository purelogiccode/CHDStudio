namespace CHDStudio.Models;

/// <summary>Stage of preparing an application update for installation.</summary>
internal enum UpdateInstallStage
{
    /// <summary>The release asset is being downloaded.</summary>
    Downloading,

    /// <summary>The downloaded asset checksum is being checked.</summary>
    Verifying,

    /// <summary>The downloaded asset is being unpacked or staged.</summary>
    Extracting,

    /// <summary>The update is ready to install and restart the application.</summary>
    Ready
}

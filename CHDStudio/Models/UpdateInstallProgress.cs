namespace CHDStudio.Models;

/// <summary>Progress of downloading and preparing an application update.</summary>
/// <param name="Stage">Current preparation stage.</param>
/// <param name="BytesReceived">Bytes downloaded so far.</param>
/// <param name="TotalBytes">Expected download size, or 0 when unknown.</param>
internal sealed record UpdateInstallProgress(
    UpdateInstallStage Stage,
    long BytesReceived,
    long TotalBytes
)
{
    /// <summary>Gets download completion as a percentage between 0 and 100.</summary>
    public double PercentComplete =>
        TotalBytes <= 0 ? 0 : Math.Clamp(BytesReceived * 100.0 / TotalBytes, 0, 100);
}

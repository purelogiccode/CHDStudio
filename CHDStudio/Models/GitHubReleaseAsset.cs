using System.Text.Json.Serialization;

namespace CHDStudio.Models;

/// <summary>
///     Represents one downloadable asset attached to a GitHub release.
/// </summary>
internal sealed class GitHubReleaseAsset
{
    /// <summary>Gets or sets the asset file name.</summary>
    [JsonPropertyName("name")]
    public string Name { get; set; } = string.Empty;

    /// <summary>Gets or sets the direct download URL.</summary>
    [JsonPropertyName("browser_download_url")]
    public string BrowserDownloadUrl { get; set; } = string.Empty;

    /// <summary>Gets or sets the declared asset size in bytes.</summary>
    [JsonPropertyName("size")]
    public long Size { get; set; }

    /// <summary>Gets or sets the GitHub-supplied digest, such as <c>sha256:...</c>.</summary>
    [JsonPropertyName("digest")]
    public string? Digest { get; set; }
}

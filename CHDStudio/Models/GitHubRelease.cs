using System.Diagnostics.CodeAnalysis;
using System.Text.Json.Serialization;

namespace CHDStudio.Models;

/// <summary>
///     Represents the structure of a GitHub release JSON response.
///     Properties are public for System.Text.Json deserialization.
/// </summary>
internal sealed class GitHubRelease
{
    private List<GitHubReleaseAsset> _assets = [];

    [JsonPropertyName("tag_name")] public string TagName { get; set; } = string.Empty;

    [JsonPropertyName("html_url")] public string HtmlUrl { get; set; } = string.Empty;

    [JsonPropertyName("name")] public string Name { get; set; } = string.Empty;

    [JsonPropertyName("body")] public string Body { get; set; } = string.Empty;

    [JsonPropertyName("prerelease")] public bool Prerelease { get; set; }

    [JsonPropertyName("draft")] public bool Draft { get; set; }

    /// <summary>Gets or sets the release assets. A missing or null JSON array becomes empty.</summary>
    [AllowNull]
    [JsonPropertyName("assets")]
    public List<GitHubReleaseAsset> Assets
    {
        get => _assets;
        set => _assets = value ?? [];
    }
}

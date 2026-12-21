using System.Net;
// ReSharper disable once RedundantUsingDirective
using System.Net.Http;
using System.Reflection;
using System.Text.Json;
using CHDStudio.Models;

namespace CHDStudio.Services;

/// <summary>
///     Service for checking and notifying about application updates from GitHub releases.
/// </summary>
internal class UpdateService
{
    private static readonly JsonSerializerOptions JsonSerializerOptions = new()
    {
        PropertyNameCaseInsensitive = true
    };

    /// <summary>
    ///     Upper bound for the GitHub update check. The shared client's default timeout is 100
    ///     seconds, which leaves the status bar looking hung on a blocked connection; a slow or
    ///     filtered network is a routine environment condition and must never become a bug report.
    /// </summary>
    private static readonly TimeSpan UpdateCheckTimeout = TimeSpan.FromSeconds(30);

    internal UpdateService(string applicationName)
        : this(applicationName, UpdateHttpClient.Client)
    {
    }

    internal UpdateService(string applicationName, HttpClient httpClient)
    {
        ApplicationName = applicationName;
        Client = httpClient;
    }

    /// <summary>Gets the application name used in the User-Agent. Exposed for diagnostics and tests.</summary>
    internal string ApplicationName { get; }

    /// <summary>Gets the HTTP client used for requests. Exposed for diagnostics and tests.</summary>
    internal HttpClient Client { get; }

    /// <summary>
    ///     Gets or sets an optional callback invoked when a newer version is found. The handler owns
    ///     the user-facing prompt (including any browser-launch fallback), so the service itself
    ///     stays UI-framework agnostic. When null, the check only logs and updates the status bar.
    /// </summary>
    internal Func<GitHubRelease, Task>? ShowUpdatePromptAsync { get; set; }

    /// <summary>
    ///     Checks GitHub for a newer version of the application and prompts the user to download if available.
    /// </summary>
    /// <param name="onLog">Callback for logging messages.</param>
    /// <param name="onStatusUpdate">Callback for status bar updates.</param>
    /// <param name="onBugReport">Callback for reporting errors.</param>
    internal Task CheckForNewVersionAsync(
        Action<string> onLog,
        Action<string> onStatusUpdate,
        Func<string, Exception?, Task> onBugReport
    )
    {
        return CheckForNewVersionAsync(
            Client,
            Assembly.GetExecutingAssembly().GetName().Version,
            onLog,
            onStatusUpdate,
            onBugReport
        );
    }

    /// <summary>
    ///     Internal overload for testing that accepts a custom <see cref="HttpClient" /> and version.
    ///     Performs the actual update check against the configured GitHub release URL.
    /// </summary>
    /// <param name="httpClient">The <see cref="HttpClient" /> to use for the request.</param>
    /// <param name="currentVersion">The current application version to compare against.</param>
    /// <param name="onLog">Callback for logging messages.</param>
    /// <param name="onStatusUpdate">Callback for status bar updates.</param>
    /// <param name="onBugReport">Callback for reporting errors.</param>
    internal Task CheckForNewVersionAsync(
        HttpClient httpClient,
        Version? currentVersion,
        Action<string> onLog,
        Action<string> onStatusUpdate,
        Func<string, Exception?, Task> onBugReport
    )
    {
        return CheckForNewVersionAsync(
            httpClient,
            AppConfig.PrimaryGitHubApiLatestReleaseUrl,
            currentVersion,
            onLog,
            onStatusUpdate,
            onBugReport
        );
    }

    /// <summary>
    ///     Internal overload for testing that accepts a custom <see cref="HttpClient" />, release URL
    ///     and version. Performs the actual update check against the GitHub API, compares versions,
    ///     and prompts the user to download if a newer version is available.
    /// </summary>
    /// <param name="httpClient">The <see cref="HttpClient" /> to use for the request.</param>
    /// <param name="releaseUrl">The release API URL to query.</param>
    /// <param name="currentVersion">The current application version to compare against.</param>
    /// <param name="onLog">Callback for logging messages.</param>
    /// <param name="onStatusUpdate">Callback for status bar updates.</param>
    /// <param name="onBugReport">Callback for reporting errors.</param>
    internal async Task CheckForNewVersionAsync(
        HttpClient httpClient,
        string releaseUrl,
        Version? currentVersion,
        Action<string> onLog,
        Action<string> onStatusUpdate,
        Func<string, Exception?, Task> onBugReport
    )
    {
        try
        {
            onLog("Checking for updates on GitHub...");

            using var request = new HttpRequestMessage(HttpMethod.Get, releaseUrl);
            request.Headers.UserAgent.ParseAdd(ApplicationName);

            using var timeoutCts = new CancellationTokenSource(UpdateCheckTimeout);
            using var response = await httpClient
                .SendAsync(request, timeoutCts.Token)
                .ConfigureAwait(false);

            if (
                response.StatusCode
                is HttpStatusCode.Forbidden
                or HttpStatusCode.TooManyRequests
            )
            {
                onLog("GitHub API rate limit exceeded. Skipping update check.");
                onStatusUpdate("Update check skipped (rate limit)");
                return;
            }

            if (!response.IsSuccessStatusCode)
            {
                var statusCode = (int)response.StatusCode;

                if (statusCode is >= 500 and < 600)
                {
                    onLog($"Update check skipped: GitHub server error ({statusCode}).");
                    onStatusUpdate("Update check skipped (server error)");
                    return;
                }

                response.EnsureSuccessStatusCode();
            }

            var responseBody = await response.Content.ReadAsStringAsync().ConfigureAwait(false);
            var latestRelease = JsonSerializer.Deserialize<GitHubRelease>(
                responseBody,
                JsonSerializerOptions
            );
            if (
                latestRelease?.Draft != false
                || latestRelease.Prerelease
                || string.IsNullOrWhiteSpace(latestRelease.TagName)
            )
            {
                onLog("Latest release is invalid, draft, or prerelease. Skipping.");
                onStatusUpdate("Update check skipped");
                return;
            }

            var remoteVersionString = ParseVersionFromTag(latestRelease.TagName);

            if (
                !TryNormalizeVersions(
                    currentVersion,
                    remoteVersionString,
                    out var normalizedCurrent,
                    out var normalizedRemote
                )
            )
            {
                onLog(
                    $"Could not compare versions. Current: {currentVersion}, Remote: {remoteVersionString}"
                );
                onStatusUpdate("Update check skipped (version)");
                return;
            }

            onLog($"Current version: {normalizedCurrent}");
            onLog($"Latest version: {normalizedRemote}");

            if (normalizedRemote > normalizedCurrent)
            {
                // Set the availability status before the prompt so a failure status written by
                // the prompt handler (for example "Update failed") is not overwritten afterwards.
                onStatusUpdate($"Update available: v{remoteVersionString}");

                if (ShowUpdatePromptAsync is { } showUpdatePrompt)
                {
                    await showUpdatePrompt(latestRelease).ConfigureAwait(false);
                }
            }
            else
            {
                onLog("Application is up to date.");
                onStatusUpdate("Application is up to date");
            }
        }
        catch (Exception ex) when (ex is TaskCanceledException or TimeoutException)
        {
            // The update check timing out is the user's network blocking or slowing GitHub,
            // not an application defect; log it and leave the bug tracker alone.
            onLog($"Update check failed (network timeout): {ex.Message}");
            onStatusUpdate("Update check failed (network)");
        }
        catch (HttpRequestException ex) when (ex.StatusCode == null)
        {
            onLog($"Update check failed (Network/SSL): {ex.Message}");
            onStatusUpdate("Update check failed (network)");
        }
        catch (HttpRequestException ex)
        {
            onLog($"Update check failed: {ex.Message}");
            onStatusUpdate("Update check failed");
            await onBugReport("Update check failed", ex).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            onLog($"Update check failed: {ex.Message}");
            onStatusUpdate("Update check failed");
            await onBugReport("Error checking for updates", ex).ConfigureAwait(false);
        }
    }

    /// <summary>
    ///     Normalizes versions to ensure consistent comparison (handles 2-part vs 4-part versions).
    ///     If Build or Revision is -1 (undefined), defaults to 0 to avoid ArgumentOutOfRangeException.
    ///     Returns false if either version cannot be parsed.
    /// </summary>
    internal static bool TryNormalizeVersions(
        Version? current,
        string remoteTag,
        out Version? normalizedCurrent,
        out Version? normalizedRemote
    )
    {
        normalizedCurrent = null;
        normalizedRemote = null;

        if (current == null || !Version.TryParse(remoteTag, out var remoteVersion)) return false;

        normalizedCurrent = new Version(
            current.Major,
            current.Minor,
            current.Build < 0 ? 0 : current.Build,
            current.Revision < 0 ? 0 : current.Revision
        );
        normalizedRemote = new Version(
            remoteVersion.Major,
            remoteVersion.Minor,
            remoteVersion.Build < 0 ? 0 : remoteVersion.Build,
            remoteVersion.Revision < 0 ? 0 : remoteVersion.Revision
        );

        return true;
    }

    /// <summary>
    ///     Parses a semantic version string from a GitHub release tag name by stripping
    ///     common prefixes such as "release", "version", or "v", and removing any leading
    ///     non-digit characters.
    /// </summary>
    /// <param name="tagName">The raw tag name from the GitHub release (e.g., "v2.11.0").</param>
    /// <returns>The cleaned version string, or <see cref="string.Empty" /> if the input is null or whitespace.</returns>
    internal static string ParseVersionFromTag(string tagName)
    {
        if (string.IsNullOrWhiteSpace(tagName)) return string.Empty;

        var tag = tagName.Trim();
        var prefixes = new[] { "release", "version", "v" };
        foreach (var prefix in prefixes)
        {
            if (tag.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            {
                tag = tag[prefix.Length..];
                break;
            }
        }

        while (tag.Length > 0 && !char.IsDigit(tag[0])) tag = tag[1..];

        return tag;
    }
}
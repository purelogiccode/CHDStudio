namespace CHDStudio.Models;

/// <summary>
///     Cache and preload settings used when opening a CHD for Explorer inspection tools.
/// </summary>
internal sealed record ChdInspectionOptions
{
    /// <summary>Default number of decompressed hunks retained by the inspection cache.</summary>
    internal const int DefaultCacheHunks = 16;

    /// <summary>Largest accepted number of decompressed hunks in the inspection cache.</summary>
    internal const int MaxCacheHunks = 4096;

    /// <summary>Default preload memory limit in megabytes.</summary>
    internal const long DefaultPreloadLimitMb = 256;

    /// <summary>Largest accepted preload memory limit in megabytes.</summary>
    internal const long MaxPreloadLimitMb = 8192;

    /// <summary>Gets the number of decompressed hunks retained by the CHDSharp LRU cache.</summary>
    public int CacheHunks { get; init; } = DefaultCacheHunks;

    /// <summary>Gets a value indicating whether the compressed CHD is loaded into memory.</summary>
    public bool PreloadInMemory { get; init; }

    /// <summary>Gets the largest compressed file size, in bytes, that may be preloaded.</summary>
    public long MaxPreloadBytes { get; init; } = DefaultPreloadLimitMb * 1024 * 1024;

    /// <summary>
    ///     Parses the Explorer cache and preload controls into validated options.
    /// </summary>
    /// <param name="cacheText">Cache size in hunks as entered by the user.</param>
    /// <param name="preload">Whether the preload option is enabled.</param>
    /// <param name="limitMbText">Preload limit in megabytes as entered by the user.</param>
    /// <param name="options">Receives the validated options on success.</param>
    /// <param name="error">Receives a user-facing validation error, or null on success.</param>
    /// <returns>True when the settings are valid.</returns>
    internal static bool TryParse(
        string? cacheText,
        bool preload,
        string? limitMbText,
        out ChdInspectionOptions options,
        out string? error
    )
    {
        options = new ChdInspectionOptions();
        error = null;

        if (
            !int.TryParse(
                cacheText?.Trim(),
                System.Globalization.NumberStyles.None,
                System.Globalization.CultureInfo.InvariantCulture,
                out var cacheHunks
            )
            || cacheHunks < 1
            || cacheHunks > MaxCacheHunks
        )
        {
            error =
                $"Cache size must be a whole number of hunks between 1 and {MaxCacheHunks.ToString(System.Globalization.CultureInfo.InvariantCulture)}.";
            return false;
        }

        if (
            !long.TryParse(
                limitMbText?.Trim(),
                System.Globalization.NumberStyles.None,
                System.Globalization.CultureInfo.InvariantCulture,
                out var limitMb
            )
            || limitMb < 1
            || limitMb > MaxPreloadLimitMb
        )
        {
            error =
                $"Preload limit must be a whole number of megabytes between 1 and {MaxPreloadLimitMb.ToString(System.Globalization.CultureInfo.InvariantCulture)}.";
            return false;
        }

        options = new ChdInspectionOptions
        {
            CacheHunks = cacheHunks,
            PreloadInMemory = preload,
            MaxPreloadBytes = checked(limitMb * 1024 * 1024),
        };
        return true;
    }
}

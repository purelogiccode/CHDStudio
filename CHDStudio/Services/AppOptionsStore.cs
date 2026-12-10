using System.Text.Json;
using CHDStudio.Models;
using Serilog;

namespace CHDStudio.Services;

/// <summary>
///     Reads and writes the operation options remembered between sessions. The file lives in the
///     application's AppData folder so it survives upgrades and works when the install folder is
///     read-only.
/// </summary>
internal static class AppOptionsStore
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true
    };

    /// <summary>Gets the default path of the saved options file.</summary>
    /// <returns>The full path under the local application data folder.</returns>
    internal static string GetDefaultPath()
    {
        return Path.Join(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            AppConfig.ApplicationName,
            "options.json"
        );
    }

    /// <summary>Loads the saved options, or the defaults when none can be read.</summary>
    /// <param name="path">Optional options file path override (used by tests).</param>
    /// <returns>The loaded options. Unreadable files are treated as missing.</returns>
    internal static AppOptions Load(string? path = null)
    {
        var optionsPath = path ?? GetDefaultPath();
        try
        {
            if (!File.Exists(optionsPath))
            {
                return new AppOptions();
            }

            var json = File.ReadAllText(optionsPath);
            return JsonSerializer.Deserialize<AppOptions>(json, JsonOptions) ?? new AppOptions();
        }
        catch (Exception ex)
            when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            Log.Warning(ex, "Could not read the saved options.");
            return new AppOptions();
        }
    }

    /// <summary>Writes the options, ignoring failures so closing the window is never blocked.</summary>
    /// <param name="options">Options to persist.</param>
    /// <param name="path">Optional options file path override (used by tests).</param>
    internal static void Save(AppOptions options, string? path = null)
    {
        ArgumentNullException.ThrowIfNull(options);

        var optionsPath = path ?? GetDefaultPath();
        try
        {
            var directory = Path.GetDirectoryName(optionsPath);
            if (!string.IsNullOrEmpty(directory))
            {
                Directory.CreateDirectory(directory);
            }

            File.WriteAllText(optionsPath, JsonSerializer.Serialize(options, JsonOptions));
        }
        catch (Exception ex)
            when (ex
                  is IOException
                  or UnauthorizedAccessException
                  or JsonException
                  or NotSupportedException
            )
        {
            Log.Warning(ex, "Could not save the options.");
        }
    }
}

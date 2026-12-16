using System.Globalization;
using System.Text;
using Serilog;

namespace CHDStudio.Utilities;

/// <summary>
///     Provides utility methods for path manipulation and validation.
/// </summary>
internal static class PathUtils
{
    /// <summary>
    ///     Maximum path length chdman handles reliably. chdman's CRT file APIs use ANSI paths
    ///     capped at MAX_PATH (260); longer input/output paths fail with "No such file or directory"
    ///     even when the file exists.
    /// </summary>
    internal const int MaxChdmanPath = 260;

    private static readonly char[] InvalidFileNameChars = Path.GetInvalidFileNameChars();
    private static readonly ILogger Logger = Log.ForContext(typeof(PathUtils));

    /// <summary>
    ///     True when every character of <paramref name="path" /> is ASCII (&lt;= 127). chdman converts
    ///     its UTF-16 command line down to the ANSI code page, so paths containing non-ASCII
    ///     characters (accented user names such as "C:\Users\Kauê", non-Latin folder names) can be
    ///     mangled before they reach its file APIs and fail with "No such file or directory".
    /// </summary>
    internal static bool IsAsciiPath(string path)
    {
        foreach (var c in path)
        {
            if (c > 127)
                return false;
        }

        return true;
    }

    /// <summary>
    ///     True when a path is safe to hand to chdman as-is: pure ASCII and below
    ///     <see cref="MaxChdmanPath" />.
    /// </summary>
    internal static bool IsChdmanSafePath(string path)
    {
        return path.Length < MaxChdmanPath && IsAsciiPath(path);
    }

    /// <summary>
    ///     Makes a tool file executable on Unix, adding the execute bits when an extractor dropped
    ///     them. The release zips carry mode 0755 on the bundled tools, but some archive managers
    ///     (and copies through filesystems without Unix modes) produce 0644; starting such a file
    ///     fails with "Permission denied" before the tool can run. Windows needs no equivalent, so
    ///     this is a no-op there.
    /// </summary>
    /// <param name="path">Full path of the tool file.</param>
    /// <returns>
    ///     <see langword="true" /> when the file exists and has an execute bit (or was given one);
    ///     <see langword="false" /> when the file is missing or its mode cannot be read or changed,
    ///     so discovery can try the next candidate.
    /// </returns>
    internal static bool TryEnsureExecutable(string path)
    {
        if (!File.Exists(path)) return false;
        if (OperatingSystem.IsWindows()) return true;

        try
        {
            var mode = File.GetUnixFileMode(path);
            var executeBits =
                UnixFileMode.UserExecute | UnixFileMode.GroupExecute | UnixFileMode.OtherExecute;
            if ((mode & executeBits) != UnixFileMode.None) return true;

            File.SetUnixFileMode(path, mode | executeBits);
            Logger.Information("Added execute permission to tool {Path}", path);
            return true;
        }
        catch (Exception ex)
            when (ex
                is IOException
                    or UnauthorizedAccessException
                    or ArgumentException
                    or NotSupportedException
            )
        {
            Logger.Information(ex, "Could not make tool {Path} executable", path);
            return false;
        }
    }

    /// <summary>
    ///     Creates a unique temporary directory whose full path is pure ASCII and well below
    ///     MAX_PATH, for staging files that cannot be handed to chdman directly because their own
    ///     path contains non-ASCII characters or is too long. The system temp directory is preferred,
    ///     but it lives under the user profile and can be unsafe itself (e.g.
    ///     "C:\Users\José\AppData\Local\Temp"), so an ASCII-named folder on the root of a fixed drive
    ///     is used as fallback - the same folder <see cref="GetPossibleTempBasePaths" /> cleans up at
    ///     startup.
    /// </summary>
    internal static string CreateAsciiSafeTempDirectory(string tempDirPrefix)
    {
        var guid = Guid.NewGuid().ToString("N");

        try
        {
            var systemTemp = Path.GetTempPath();
            var candidate = Path.Combine(systemTemp, $"{tempDirPrefix}{guid}");
            if (IsChdmanSafePath(candidate))
            {
                Directory.CreateDirectory(candidate);
                return candidate;
            }
        }
        catch (Exception ex)
            when (ex is ArgumentException or IOException or NotSupportedException
                or UnauthorizedAccessException
            )
        {
            Logger.Verbose(ex, "Failed to create a temp directory under the system temp path");
        }

        var tempName = $"{tempDirPrefix}{guid}";
        var candidates = new List<(long FreeBytes, string Path)>();
        foreach (var drive in DriveInfo.GetDrives())
        {
            try
            {
                if (drive is not { DriveType: DriveType.Fixed, IsReady: true })
                    continue;

                candidates.Add((
                    drive.AvailableFreeSpace,
                    Path.Join(
                        TrimRootSeparator(drive.RootDirectory.FullName),
                        "CHDStudio_Temp",
                        tempName
                    )
                ));
            }
            catch (Exception ex)
                when (ex is ArgumentException or IOException or NotSupportedException
                    or UnauthorizedAccessException
                )
            {
                Logger.Verbose(ex, "Failed to query drive {Root} while creating a temp directory", drive.Name);
            }
        }

        foreach (
            var candidate in candidates
                .OrderByDescending(static candidate => candidate.FreeBytes)
                .Select(static candidate => candidate.Path)
        )
        {
            try
            {
                Directory.CreateDirectory(candidate);
                return candidate;
            }
            catch (Exception ex)
            {
                Logger.Verbose(ex, "Failed to create a temp directory under {Path}", candidate);
            }
        }

        // Best effort: nothing ASCII-safe worked; use the system temp location anyway so the
        // operation still gets a chance to run.
        return Path.Join(Path.GetTempPath(), $"{tempDirPrefix}{guid}");
    }

    /// <summary>
    ///     Removes the NUL characters a descriptor can carry into a referenced file name. Alcohol
    ///     descriptors and some cue writers store names in fixed-size, NUL-padded fields, so the
    ///     combined path contains an embedded NUL that every <see cref="Path" /> helper accepts but
    ///     <see cref="FileInfo" /> and the file APIs reject with "Null character in path". Only the
    ///     text before the first NUL can be a real file name, so that is what this returns.
    /// </summary>
    /// <param name="pathOrName">Path or file name read from a descriptor.</param>
    /// <returns>The text before the first NUL, with padding spaces removed; unchanged otherwise.</returns>
    internal static string TrimAtNullCharacter(string pathOrName)
    {
        if (string.IsNullOrEmpty(pathOrName)) return pathOrName;

        var nul = pathOrName.IndexOf('\0');
        if (nul < 0) return pathOrName;

        // Fixed-size descriptor fields pad the unused tail with NULs and sometimes spaces.
        return pathOrName[..nul].TrimEnd(' ', '\t');
    }

    /// <summary>
    ///     Sanitizes a file name by replacing invalid characters with underscores.
    ///     Also removes trailing periods which are problematic on Windows.
    /// </summary>
    /// <param name="name">The file name to sanitize.</param>
    /// <returns>A sanitized file name safe for use in the file system.</returns>
    internal static string SanitizeFileName(string name)
    {
        if (string.IsNullOrEmpty(name)) return string.Empty;

        var sb = new StringBuilder(name.Length);
        foreach (var c in name)
        {
            if (Array.IndexOf(InvalidFileNameChars, c) >= 0)
                sb.Append('_');
            else
                sb.Append(c);
        }

        // Windows silently strips trailing periods from file names, so make the last character a
        // safe underscore instead. Replacing (rather than trimming all of them) keeps the name as
        // close to the original as possible: "file..." becomes "file.._", which is a valid name,
        // and an all-periods name like "..." stays recognizable instead of collapsing to nothing
        // and triggering the random-name fallback below.
        while (sb.Length > 0 && (sb[^1] == '.' || sb[^1] == ' ')) sb[^1] = '_';

        var sanitizedName = sb.ToString();

        if (sanitizedName.Length == 0 || sanitizedName.All(static c => c == '_'))
            sanitizedName = Guid.NewGuid().ToString("N");

        return sanitizedName;
    }

    /// <summary>
    ///     Generates a safe temporary file name based on the original file name.
    /// </summary>
    /// <param name="originalFileNameWithExtension">The original file name with extension.</param>
    /// <param name="desiredExtensionWithoutDot">The desired extension without the dot (e.g., "iso").</param>
    /// <param name="tempDirectory">The temporary directory path.</param>
    /// <returns>A full path to a safe temporary file.</returns>
    internal static string GetSafeTempFileName(
        string originalFileNameWithExtension,
        string desiredExtensionWithoutDot,
        string tempDirectory
    )
    {
        var sanitizedName = SanitizeFileName(
            Path.GetFileNameWithoutExtension(originalFileNameWithExtension)
        );
        var safeBaseName = string.IsNullOrEmpty(sanitizedName)
            ? Guid.NewGuid().ToString("N")
            : sanitizedName;
        var ext = desiredExtensionWithoutDot.TrimStart('.');
        return Path.Combine(tempDirectory, safeBaseName + "." + ext);
    }

    /// <summary>
    ///     Computes a relative path from <paramref name="relativeTo" /> to <paramref name="path" />,
    ///     falling back to "." when the paths are on different drives/roots (which
    ///     <see cref="Path.GetRelativePath" /> does not support and will throw for).
    /// </summary>
    internal static string GetSafeRelativePath(string relativeTo, string path)
    {
        try
        {
            var root1 = Path.GetPathRoot(relativeTo);
            var root2 = Path.GetPathRoot(path);
            if (string.Equals(root1, root2, StringComparison.OrdinalIgnoreCase))
            {
                var relative = Path.GetRelativePath(relativeTo, path);
                if (
                    !Path.IsPathRooted(relative)
                    && !relative.Equals("..", StringComparison.Ordinal)
                    && !relative.StartsWith(
                        ".." + Path.DirectorySeparatorChar,
                        StringComparison.Ordinal
                    )
                    && !relative.StartsWith(
                        ".." + Path.AltDirectorySeparatorChar,
                        StringComparison.Ordinal
                    )
                )
                {
                    return relative;
                }
            }
        }
        catch (Exception ex)
        {
            Logger.Verbose(ex, "Failed to query drive during candidate enumeration");
        }

        return ".";
    }

    /// <summary>
    ///     Returns the full path to a new unique temporary directory, selecting the drive
    ///     with the most available free space from among the input file's drive, the output
    ///     folder's drive and the system temp drive. Other drives are deliberately not probed:
    ///     enumerating every volume can block for many seconds on a disconnected network drive
    ///     or a sleeping external disk, and the UI thread calls this method before extraction.
    ///     When <paramref name="requiredBytes" /> is specified, prefers a drive that has enough
    ///     free space for the operation, even if it is not the drive with the most total free
    ///     space. Falls back to the system temp path if no suitable alternative is found.
    /// </summary>
    internal static string GetBestTempDirectory(
        string? inputFilePath,
        string? outputFolderPath,
        string tempDirPrefix,
        long requiredBytes = 0
    )
    {
        const long minFreeBytes = 1024L * 1024 * 1024; // 1 GB minimum to consider a drive viable

        var candidates = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        AddCandidateRoot(inputFilePath);
        AddCandidateRoot(outputFolderPath);

        var systemTempRoot = Path.GetPathRoot(Path.GetTempPath());
        if (!string.IsNullOrEmpty(systemTempRoot))
            candidates.Add(systemTempRoot);

        string? bestRoot = null;
        long bestFree = 0;
        string? bestRootMeetingRequirement = null;
        long bestFreeMeetingRequirement = 0;

        foreach (var root in candidates)
        {
            try
            {
                var drive = new DriveInfo(root);

                // Check DriveType before IsReady: a disconnected network mapping can make
                // IsReady block until the SMB timeout, which is exactly the multi-second stall
                // this method must never introduce on the UI thread.
                if (drive.DriveType == DriveType.Network || !drive.IsReady)
                    continue;

                if (drive.AvailableFreeSpace > bestFree)
                {
                    bestFree = drive.AvailableFreeSpace;
                    bestRoot = root;
                }

                if (
                    requiredBytes > 0
                    && drive.AvailableFreeSpace >= requiredBytes
                    && drive.AvailableFreeSpace > bestFreeMeetingRequirement
                )
                {
                    bestFreeMeetingRequirement = drive.AvailableFreeSpace;
                    bestRootMeetingRequirement = root;
                }
            }
            catch (Exception ex)
            {
                Logger.Verbose(
                    ex,
                    "Failed to query drive {Root} during best-root enumeration",
                    root
                );
            }
        }

        var selectedRoot = bestRootMeetingRequirement ?? bestRoot;
        var selectedFree =
            bestRootMeetingRequirement != null ? bestFreeMeetingRequirement : bestFree;

        var guid = Guid.NewGuid().ToString("N");
        var requiredFree = requiredBytes > 0 ? requiredBytes : minFreeBytes;

        // The system temp folder is the default: it needs no folder at a drive root and the OS
        // reclaims it. It is only bypassed when its own path is unsafe to hand to chdman (non-ASCII
        // or near MAX_PATH) or its volume cannot hold the operation, because a fallback folder on a
        // drive root otherwise litters every drive the app happens to see.
        var systemTemp = Path.GetTempPath();
        var systemTempCandidate = Path.Combine(systemTemp, $"{tempDirPrefix}{guid}");
        if (
            IsChdmanSafePath(systemTempCandidate)
            && GetAvailableFreeSpace(systemTempRoot) >= requiredFree
            && IsRootDirectoryWritable(systemTemp)
        )
        {
            return systemTempCandidate;
        }

        if (selectedRoot != null && !IsRootDirectoryWritable(selectedRoot))
        {
            // Informational: the fallback is expected behavior, not an error condition.
            Logger.Information(
                "Selected temp root {Root} is not writable, falling back to system temp",
                selectedRoot
            );
            selectedRoot = null;
            selectedFree = 0;
        }

        var basePath =
            selectedRoot != null && selectedFree >= requiredFree
                ? Path.Combine(TrimRootSeparator(selectedRoot), "CHDStudio_Temp")
                : systemTemp;

        return Path.Combine(basePath, $"{tempDirPrefix}{guid}");

        void AddCandidateRoot(string? path)
        {
            if (string.IsNullOrEmpty(path))
                return;

            try
            {
                var root = Path.GetPathRoot(Path.GetFullPath(path));
                if (!string.IsNullOrEmpty(root))
                    candidates.Add(root);
            }
            catch (Exception ex)
            {
                Logger.Verbose(ex, "Failed to get path root for drive candidate {Path}", path);
            }
        }
    }

    /// <summary>
    ///     Returns a path under <paramref name="parentDirectory" /> named after <paramref name="baseName" />
    ///     that nothing currently occupies, adding " (2)", " (3)" and so on until one is free. The
    ///     directory is not created.
    ///     Used to give an extraction somewhere to land when files of the same name are already present,
    ///     so existing files are kept without the user having to choose anything.
    /// </summary>
    /// <param name="parentDirectory">Directory the new subdirectory will sit in.</param>
    /// <param name="baseName">Preferred name, sanitised before use.</param>
    internal static string ReserveFreeSubdirectory(string parentDirectory, string baseName)
    {
        var safeName = SanitizeFileName(baseName);
        if (safeName.Length == 0) safeName = Guid.NewGuid().ToString("N");

        var candidate = Path.Combine(parentDirectory, safeName);
        if (!Directory.Exists(candidate) && !File.Exists(candidate)) return candidate;

        // A bounded search: a folder holding this many same-named discs is pathological, and looping
        // forever would be worse than falling back to a name that cannot collide.
        for (var suffix = 2; suffix <= 999; suffix++)
        {
            candidate = Path.Combine(
                parentDirectory,
                $"{safeName} ({suffix.ToString(CultureInfo.InvariantCulture)})"
            );
            if (!Directory.Exists(candidate) && !File.Exists(candidate)) return candidate;
        }

        return Path.Combine(parentDirectory, $"{safeName}_{Guid.NewGuid():N}");
    }

    /// <summary>
    ///     True when <paramref name="candidate" /> is the same directory as <paramref name="root" />, or is
    ///     nested inside it. Used to tell the user when results will land among their source files.
    ///     Comparing the normalized full paths matters: "D:\Games" and "D:\Games\" and "D:\Games\..\Games"
    ///     are the same folder, and a plain string equality test on the raw text would miss that. The
    ///     separator is appended before the prefix test so "D:\Games2" is not read as being inside
    ///     "D:\Games".
    /// </summary>
    /// <param name="root">The directory to test against.</param>
    /// <param name="candidate">The directory that may be the same or nested.</param>
    internal static bool IsSameOrInsideDirectory(string? root, string? candidate)
    {
        if (string.IsNullOrWhiteSpace(root) || string.IsNullOrWhiteSpace(candidate)) return false;

        try
        {
            var separators = new[] { Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar };
            var rootFull = Path.GetFullPath(root).TrimEnd(separators);
            var candidateFull = Path.GetFullPath(candidate).TrimEnd(separators);

            // Windows paths are case-insensitive; on Linux/macOS two paths differing only in case
            // are different directories, and treating them as equal would let a descriptor delete
            // a file outside the chosen input folder.
            var comparison = OperatingSystem.IsWindows()
                ? StringComparison.OrdinalIgnoreCase
                : StringComparison.Ordinal;

            if (string.Equals(rootFull, candidateFull, comparison)) return true;

            return candidateFull.StartsWith(rootFull + Path.DirectorySeparatorChar, comparison);
        }
        catch (Exception ex)
        {
            Logger.Verbose(ex, "Failed to compare {Root} and {Candidate}", root, candidate);
            return false;
        }
    }

    /// <summary>
    ///     Creates a temporary directory on the same volume as <paramref name="referencePath" /> and
    ///     returns it, or null when none could be created there.
    ///     <see cref="GetBestTempDirectory" /> deliberately picks the roomiest drive, which is right when
    ///     a whole image is being written but wrong for a generated cue: chdman resolves a cue's FILE
    ///     entry by joining it to the cue's own directory, so a cue that is not on the image's volume can
    ///     only reach it by an absolute path, and chdman concatenates that too - producing
    ///     "C:\temp\D:\game.iso" and "couldn't find bin file". A few hundred bytes of cue therefore has
    ///     to sit on the image's volume, however little free space that volume has.
    /// </summary>
    /// <param name="referencePath">File whose volume the directory must be on.</param>
    /// <param name="tempDirPrefix">Prefix for the directory name.</param>
    internal static string? CreateTempDirectoryOnSameVolume(
        string referencePath,
        string tempDirPrefix
    )
    {
        string? volumeRoot;
        try
        {
            volumeRoot = Path.GetPathRoot(Path.GetFullPath(referencePath));
        }
        catch (Exception ex)
        {
            Logger.Verbose(ex, "Failed to get the volume root of {Path}", referencePath);
            return null;
        }

        if (string.IsNullOrEmpty(volumeRoot)) return null;

        foreach (var basePath in GetSameVolumeTempBasePaths(volumeRoot))
        {
            var candidate = Path.Combine(basePath, $"{tempDirPrefix}{Guid.NewGuid():N}");
            try
            {
                Directory.CreateDirectory(candidate);
                return candidate;
            }
            catch (Exception ex)
            {
                Logger.Verbose(
                    ex,
                    "Failed to create a same-volume temp directory at {Path}",
                    candidate
                );
            }
        }

        return null;
    }

    /// <summary>
    ///     Places to try for a temp directory on <paramref name="volumeRoot" />, best first. The system
    ///     temp directory is preferred when it happens to be on that volume AND its path is safe to
    ///     hand to chdman (pure ASCII, below MAX_PATH) - it needs no special permissions; otherwise
    ///     the same drive-root folder <see cref="GetBestTempDirectory" /> uses comes first, so startup
    ///     cleanup already knows to look there.
    /// </summary>
    private static IEnumerable<string> GetSameVolumeTempBasePaths(string volumeRoot)
    {
        var systemTemp = Path.GetTempPath();
        string? systemTempRoot = null;
        try
        {
            systemTempRoot = Path.GetPathRoot(systemTemp);
        }
        catch (Exception ex)
        {
            Logger.Verbose(ex, "Failed to get the volume root of the system temp directory");
        }

        var systemTempOnVolume =
            !string.IsNullOrEmpty(systemTempRoot)
            && string.Equals(systemTempRoot, volumeRoot, StringComparison.OrdinalIgnoreCase);

        if (systemTempOnVolume && IsChdmanSafePath(systemTemp)) yield return systemTemp;

        yield return Path.Combine(
            volumeRoot.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
            + Path.DirectorySeparatorChar,
            "CHDStudio_Temp"
        );

        // Last resort: an unsafe %TEMP% path still usually beats failing outright - the generated
        // cue may still convert if chdman tolerates the path, and the failure message will name it.
        if (systemTempOnVolume && !IsChdmanSafePath(systemTemp)) yield return systemTemp;
    }

    /// <summary>
    ///     Tests whether a directory can be created and removed under <paramref name="rootPath" />.
    /// </summary>
    /// <param name="rootPath">The directory to test.</param>
    /// <returns><see langword="true" /> when the directory is writable.</returns>
    private static bool IsRootDirectoryWritable(string rootPath)
    {
        var testDir = Path.Combine(rootPath, $"writetest_{Guid.NewGuid():N}");
        try
        {
            Directory.CreateDirectory(testDir);
            Directory.Delete(testDir);
            return true;
        }
        catch (Exception ex)
        {
            Logger.Verbose(ex, "Failed to test write access for root {RootPath}", rootPath);
            try
            {
                if (Directory.Exists(testDir))
                    Directory.Delete(testDir);
            }
            catch
            {
                /* ignored */
            }

            return false;
        }
    }

    /// <summary>
    ///     Removes a trailing directory separator from a root path while keeping the Unix root
    ///     <c>"/"</c> and Windows drive roots such as <c>"C:\"</c> intact, so
    ///     <see cref="Path.Combine(string, string)" /> never turns them into relative or
    ///     drive-relative paths.
    /// </summary>
    /// <param name="root">The root path to trim.</param>
    /// <returns>The trimmed root path.</returns>
    private static string TrimRootSeparator(string root)
    {
        var trimmed = root.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        return trimmed.Length == 0 || trimmed.EndsWith(Path.VolumeSeparatorChar) ? root : trimmed;
    }

    /// <summary>
    ///     Creates <paramref name="directory" /> when it does not exist and converts the usual
    ///     filesystem failures into a message that names the real cause: a removed or unready
    ///     drive, denied access, an overlong path, or the OS error text as a last resort.
    /// </summary>
    /// <param name="directory">Directory to create.</param>
    /// <param name="error">User-facing failure description when creation fails.</param>
    /// <returns><see langword="true" /> when the directory exists afterwards.</returns>
    internal static bool TryCreateDirectory(string directory, out string error)
    {
        error = string.Empty;
        try
        {
            if (Directory.Exists(directory)) return true;

            Directory.CreateDirectory(directory);
            return true;
        }
        catch (Exception ex)
            when (ex
                is IOException
                    or UnauthorizedAccessException
                    or NotSupportedException
                    or ArgumentException
            )
        {
            error = DescribeDirectoryFailure(directory, ex);
            Logger.Verbose(ex, "Failed to create directory {Directory}", directory);
            return false;
        }
    }

    /// <summary>
    ///     Returns whether the volume holding <paramref name="directory" /> has at least
    ///     <paramref name="requiredBytes" /> free. The check is skipped when the volume cannot be
    ///     queried, so an unusual filesystem never blocks an operation that might succeed.
    /// </summary>
    /// <param name="directory">Directory whose volume is checked.</param>
    /// <param name="requiredBytes">Free space required, in bytes.</param>
    /// <returns>True when the volume appears to have enough free space.</returns>
    internal static bool HasFreeSpaceForDirectory(string directory, long requiredBytes)
    {
        if (requiredBytes <= 0) return true;

        string? root = null;
        try
        {
            root = Path.GetPathRoot(Path.GetFullPath(directory));
        }
        catch (Exception ex)
            when (ex is ArgumentException or IOException or NotSupportedException
                or UnauthorizedAccessException
            )
        {
            Logger.Verbose(ex, "Failed to resolve the volume of {Directory}", directory);
        }

        var freeBytes = GetAvailableFreeSpace(root);
        return freeBytes <= 0 || freeBytes >= requiredBytes;
    }

    /// <summary>
    ///     Builds a user-facing explanation for a directory that could not be created. A failed
    ///     operation on a removed, unready or read-only drive is the common case in reports
    ///     ("Could not find a part of the path 'F:\'", "The device is not ready"), and naming the
    ///     drive is far more actionable than the raw exception text.
    /// </summary>
    /// <param name="directory">Directory that could not be created.</param>
    /// <param name="exception">The failure raised by the filesystem.</param>
    /// <returns>A description suitable for an activity-log line.</returns>
    private static string DescribeDirectoryFailure(string directory, Exception exception)
    {
        string? root = null;
        try
        {
            root = Path.GetPathRoot(Path.GetFullPath(directory));
        }
        catch (Exception ex)
            when (ex is ArgumentException or IOException or NotSupportedException
                or UnauthorizedAccessException
            )
        {
            Logger.Verbose(ex, "Failed to resolve the volume of {Directory}", directory);
        }

        if (exception is UnauthorizedAccessException)
            return root is null ? "access was denied" : $"access to {root} was denied";

        if (
            exception is DirectoryNotFoundException or DriveNotFoundException
            || !IsDriveReady(root)
        )
        {
            return root is null
                ? "the folder does not exist"
                : $"the drive {root} is not available or is not ready";
        }

        if (exception is PathTooLongException)
            return "the path is too long for the file system";

        return exception.Message;
    }

    /// <summary>
    ///     Returns whether the volume rooted at <paramref name="root" /> is ready. An unknown
    ///     state reports ready so callers never blame the drive for an unrelated failure.
    /// </summary>
    /// <param name="root">Drive/volume root to test.</param>
    /// <returns>False only when the volume is known to be unavailable.</returns>
    private static bool IsDriveReady(string? root)
    {
        if (string.IsNullOrEmpty(root)) return true;

        try
        {
            return new DriveInfo(root).IsReady;
        }
        catch (Exception ex)
            when (ex is ArgumentException or IOException or UnauthorizedAccessException)
        {
            Logger.Verbose(ex, "Failed to query readiness of {Root}", root);
            return true;
        }
    }

    /// <summary>
    ///     Returns the free bytes on the volume containing <paramref name="root" />, or 0 when it
    ///     cannot be queried.
    /// </summary>
    /// <param name="root">A path on the volume.</param>
    private static long GetAvailableFreeSpace(string? root)
    {
        if (string.IsNullOrEmpty(root)) return 0;

        try
        {
            var drive = new DriveInfo(root);
            return drive.IsReady ? drive.AvailableFreeSpace : 0;
        }
        catch (Exception ex)
            when (ex is ArgumentException or IOException or UnauthorizedAccessException)
        {
            Logger.Verbose(ex, "Failed to query free space for {Root}", root);
            return 0;
        }
    }

    /// <summary>
    ///     Removes the <c>CHDStudio_Temp</c> folder a just-deleted temp directory lived in
    ///     when it has become empty, so the fallback staging folder does not linger on drive roots.
    /// </summary>
    /// <param name="tempDirectory">A temp directory that was just deleted.</param>
    internal static void TryDeleteEmptyTempParent(string tempDirectory)
    {
        TryDeleteEmptyTempFolder(Path.GetDirectoryName(tempDirectory));
    }

    /// <summary>
    ///     Removes a <c>CHDStudio_Temp</c> folder when it is empty. Any other folder name is
    ///     ignored, so this can never delete a directory the app did not create.
    /// </summary>
    /// <param name="folder">Folder to remove when empty.</param>
    internal static void TryDeleteEmptyTempFolder(string? folder)
    {
        if (string.IsNullOrEmpty(folder)) return;
        if (!Path.GetFileName(folder).Equals("CHDStudio_Temp", StringComparison.Ordinal))
            return;

        try
        {
            if (Directory.Exists(folder) && !Directory.EnumerateFileSystemEntries(folder).Any())
                Directory.Delete(folder);
        }
        catch (Exception ex)
        {
            Logger.Verbose(ex, "Could not remove the empty temp folder {Folder}", folder);
        }
    }

    /// <summary>
    ///     Collects all base paths that may contain CHDStudio temp directories,
    ///     for use by startup cleanup. Includes the system temp path and the
    ///     CHDStudio_Temp folder on the root of every ready fixed drive.
    /// </summary>
    internal static IEnumerable<string> GetPossibleTempBasePaths()
    {
        var paths = new List<string> { Path.GetTempPath() };

        foreach (var drive in DriveInfo.GetDrives())
        {
            try
            {
                if (drive is { DriveType: DriveType.Fixed, IsReady: true })
                {
                    var altPath = Path.Combine(
                        TrimRootSeparator(drive.RootDirectory.FullName),
                        "CHDStudio_Temp"
                    );
                    if (Directory.Exists(altPath))
                        paths.Add(altPath);
                }
            }
            catch (Exception ex)
            {
                Logger.Verbose(ex, "Failed to enumerate drive during temp-path discovery");
            }
        }

        return paths;
    }

    /// <summary>
    ///     Validates and normalizes a directory path. Returns null if invalid.
    /// </summary>
    internal static string? ValidateAndNormalizePath(
        string? path,
        string pathName,
        Action<string> onError,
        Action<string> onLog
    )
    {
        try
        {
            if (string.IsNullOrWhiteSpace(path))
            {
                onError($"Please select a {pathName}.");
                return null;
            }

            var normalizedPath = Path.GetFullPath(path);

            if (!Directory.Exists(normalizedPath))
            {
                onLog($"ERROR: {pathName} does not exist: {normalizedPath}");
                onError(
                    $"The {pathName} does not exist or is not accessible:\n\n{normalizedPath}\n\nPlease verify the path and try again."
                );
                return null;
            }

            onLog($"Validated {pathName}: {normalizedPath}");
            return normalizedPath;
        }
        catch (Exception ex)
        {
            onLog($"ERROR: Invalid path for {pathName}: {path}. {ex.Message}");
            onError($"The {pathName} path is invalid:\n\n{path}\n\nError: {ex.Message}");
            return null;
        }
    }
}
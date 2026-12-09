using System.Runtime.CompilerServices;

namespace CHDStudio.Services;

/// <summary>
///     Startup checks for the managed libraries the main window needs. The release bundle is a
///     single file, but a partial copy, a damaged download or an extractor that skipped the
///     executable payload can still leave the app unable to load one of its own assemblies. The
///     XAML runtime then throws <see cref="FileNotFoundException" /> while the main window is being
///     built, which used to surface as an anonymous crash report. Probing the assemblies before
///     that point lets the app explain the installation problem instead.
/// </summary>
internal static class StartupDiagnostics
{
    /// <summary>
    ///     Message logged and shown when a bundled managed library cannot be loaded. Matched by
    ///     <see cref="BugReportService.IsExcludedFromBugReport" /> so a broken installation does not
    ///     file an application defect.
    /// </summary>
    internal const string MissingBundledAssemblyMessage =
        "Could not load a bundled application library";

    /// <summary>
    ///     Touches one type from every managed library the main window's XAML needs at startup, so
    ///     a missing or damaged assembly fails here rather than inside the window constructor.
    /// </summary>
    /// <param name="error">Receives the loader's message when an assembly cannot be loaded.</param>
    /// <returns><see langword="true" /> when every required assembly loaded.</returns>
    internal static bool TryVerifyBundledAssemblies(out string error)
    {
        error = string.Empty;
        try
        {
            // The call is in a separate method so a JIT failure while resolving the type still
            // happens inside this try block instead of while this method itself is compiled.
            TouchBundledAssemblies();
            return true;
        }
        catch (Exception ex)
            when (ex
                is FileNotFoundException
                    or FileLoadException
                    or TypeLoadException
                    or BadImageFormatException
                    or NotSupportedException
            )
        {
            error = ex.Message;
            return false;
        }
    }

    /// <summary>
    ///     Builds the explanation shown when <see cref="TryVerifyBundledAssemblies" /> fails.
    /// </summary>
    /// <param name="error">The loader's message naming the missing assembly.</param>
    /// <returns>A user-facing description with the installation remedy.</returns>
    internal static string BuildMissingAssemblyMessage(string error)
    {
        return $"{MissingBundledAssemblyMessage}: {error}\n\n"
               + "The installation is incomplete or damaged. Download the release archive again and "
               + "extract every file into the same folder as the executable, then start the app again.\n\n"
               + $"Application folder: {AppContext.BaseDirectory}";
    }

    /// <summary>
    ///     Resolves the assemblies through their types. Kept out of line so the loader failure is
    ///     caught by the caller's try block.
    /// </summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void TouchBundledAssemblies()
    {
        // VideoGameFileSystemParser is referenced from MainWindow.axaml (the console type
        // template), so a missing copy makes the compiled XAML populate throw.
        _ = typeof(VideoGameFileSystemParser.Models.ConsoleTypeInfo);
        _ = typeof(MDSSharp.MdsParser);
        _ = typeof(CHDSharp.ChdFile);
    }
}

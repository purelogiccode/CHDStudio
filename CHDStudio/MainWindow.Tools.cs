using System.Diagnostics.CodeAnalysis;
using Avalonia.Interactivity;
using CHDStudio.Dialogs;

namespace CHDStudio;

/// <summary>Small tool dialogs launched from the main window tabs.</summary>
[SuppressMessage(
    "ReSharper",
    "AsyncVoidEventHandlerMethod",
    Justification = "Event handler signatures are fixed by Avalonia."
)]
[SuppressMessage(
    "ReSharper",
    "UnusedMember.Local",
    Justification = "Event handler referenced from XAML."
)]
[SuppressMessage(
    "ReSharper",
    "UnusedParameter.Local",
    Justification = "Event handler signatures are fixed by Avalonia."
)]
internal partial class MainWindow
{
    /// <summary>Opens the CUE style detector and converter dialog.</summary>
    /// <param name="sender">Event sender.</param>
    /// <param name="e">Click event arguments.</param>
    private async void ExtractCueToolsButton_ClickAsync(object? sender, RoutedEventArgs e)
    {
        try
        {
            var dialog = new CueStyleWindow();
            await dialog.ShowDialog(this);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            LogError($"CUE tools failed: {ex.Message}", ex);
            ShowError($"The CUE tools dialog failed: {ex.Message}");
        }
    }
}

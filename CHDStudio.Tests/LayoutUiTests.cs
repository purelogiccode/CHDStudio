using Avalonia.Controls;
using Avalonia.Threading;
using Avalonia.VisualTree;
using CHDStudio.Models;

namespace CHDStudio.Tests;

/// <summary>
///     Headless layout tests for responsive tab options at smaller window sizes.
/// </summary>
[Collection("Avalonia UI")]
public class LayoutUiTests
{
    [Fact]
    public void ExpandedOptionsStayInsideTheTabAndScrollAtSmallWindowHeights()
    {
        UiTestSession.Run(() =>
        {
            using var window = new MainWindow(new DonationState());
            window.Width = 1064;
            window.Height = 650;
            window.Show();
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
            Dispatcher.UIThread.RunJobs();

            var tabControl = window.FindControl<TabControl>("MainTabControl");
            Assert.NotNull(tabControl);

            foreach (var tabName in new[] { "ConvertTab", "VerifyTab", "ExtractTab", "RecompressTab" })
            {
                var tab = window.FindControl<TabItem>(tabName);
                Assert.NotNull(tab);
                tabControl.SelectedItem = tab;
                Dispatcher.UIThread.RunJobs();
                window.UpdateLayout();
                Dispatcher.UIThread.RunJobs();

                var expander = window
                    .GetVisualDescendants()
                    .OfType<Expander>()
                    .First(static candidate =>
                        string.Equals(candidate.Header as string, "Options", StringComparison.Ordinal)
                    );
                expander.IsExpanded = true;
                Dispatcher.UIThread.RunJobs();
                window.UpdateLayout();
                Dispatcher.UIThread.RunJobs();

                var grid = Assert.IsType<Grid>(expander.Parent);
                var scroll = expander.GetVisualDescendants().OfType<ScrollViewer>().First();
                var bottomAction = Assert.IsAssignableFrom<Control>(grid.Children[^1]);

                Assert.True(scroll.Bounds.Height > 0, $"{tabName} options scroll has no height.");
                Assert.True(scroll.MaxHeight > 0, $"{tabName} options scroll has no max height.");
                Assert.True(
                    bottomAction.Bounds.Bottom <= grid.Bounds.Height + 0.5,
                    $"{tabName} bottom action is clipped: {bottomAction.Bounds.Bottom} > {grid.Bounds.Height}."
                );
                Assert.True(
                    scroll.Extent.Height > scroll.Viewport.Height,
                    $"{tabName} options content should scroll at 650px window height."
                );

                expander.IsExpanded = false;
                Dispatcher.UIThread.RunJobs();
            }
        });
    }
}

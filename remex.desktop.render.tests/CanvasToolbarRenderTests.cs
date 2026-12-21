using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Avalonia.VisualTree;
using FluentAssertions;
using Remex.Desktop.Services;
using Remex.Desktop.Views;

namespace Remex.Desktop.Render.Tests;

/// <summary>
/// L-007/L-008 (RemEx-a17sh.2): the Sensors toolbar ran its last buttons off the window's right edge, and its title was
/// a disabled outlined button where every other view has a plain page title.
/// </summary>
public sealed class CanvasToolbarRenderTests
{
    private static (Window Window, CanvasView View) Open(double width)
    {
        var view = new CanvasView();
        var window = new Window { Width = width, Height = 800, Content = view };
        window.Show();
        for (var i = 0; i < 20; i++)
        {
            Dispatcher.UIThread.RunJobs();
            Thread.Sleep(10);
        }
        return (window, view);
    }

    [AvaloniaFact]
    public void EveryToolbarButton_FitsInsideTheView()
    {
        // A 1200 px window less the open navigation drawer.
        const double width = 900;
        var (window, view) = Open(width);

        var toolbar = view.FindControl<Grid>("CanvasToolbar")!;
        var buttons = toolbar.GetVisualDescendants().OfType<Button>().Where(b => b.IsEffectivelyVisible).ToList();
        buttons.Should().HaveCountGreaterThanOrEqualTo(9, "the scan must see the toolbar's buttons to judge them");
        var bounds = new Rect(0, 0, view.Bounds.Width, view.Bounds.Height).Inflate(0.5);
        foreach (var button in buttons)
        {
            var r = new Rect(button.TranslatePoint(default, view)!.Value, button.Bounds.Size);
            bounds.Contains(r).Should().BeTrue($"'{AutomationProperties.GetName(button)}' at {r} must sit inside the {width} px view");
        }
        window.Close();
    }

    [AvaloniaFact]
    public void TheHeader_IsAPlainPageTitle_NotAButton()
    {
        var (window, view) = Open(1200);

        var toolbar = view.FindControl<Grid>("CanvasToolbar")!;
        var title = toolbar.GetVisualDescendants().OfType<TextBlock>()
            .Single(t => t.Text == LocalizationService.Instance["Canvas_Header"]);
        title.Classes.Should().Contain("page-title");
        title.FindAncestorOfType<Button>().Should().BeNull("a title wrapped in a button draws that button's outline round it");
        window.Close();
    }
}

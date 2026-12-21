using Avalonia.Automation.Peers;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless.XUnit;
using Avalonia.Layout;
using Avalonia.Threading;
using Avalonia.VisualTree;
using FluentAssertions;
using Remex.Desktop.Services;

namespace Remex.Desktop.Render.Tests;

/// <summary>
/// L-033 (RemEx-a17sh.2): Material's ScrollBar line buttons carry a bare Path, so UI Automation
/// named every one of them "Avalonia.Controls.Shapes.Path" in every view.
/// </summary>
public sealed class ScrollBarLineButtonNameRenderTests
{
    [AvaloniaFact]
    public void EveryLineButton_HasItsLocalizedDirection_AsItsAutomationName()
    {
        var viewer = new ScrollViewer
        {
            HorizontalScrollBarVisibility = ScrollBarVisibility.Visible,
            VerticalScrollBarVisibility = ScrollBarVisibility.Visible,
            Content = new Border { Width = 2000, Height = 2000 },
        };
        var window = new Window { Width = 300, Height = 300, Content = viewer };
        window.Show();
        Dispatcher.UIThread.RunJobs();
        try
        {
            var names = viewer.GetVisualDescendants().OfType<ScrollBar>()
                .SelectMany(bar => bar.GetVisualDescendants().OfType<RepeatButton>()
                    .Where(b => b.Name is "PART_LineUpButton" or "PART_LineDownButton")
                    .Select(b => (bar.Orientation, b.Name, Peer: ControlAutomationPeer.CreatePeerForElement(b).GetName())))
                .ToList();

            names.Should().HaveCount(4, "both scrollbars are visible and each has two line buttons");

            var t = LocalizationService.Instance;
            names.Should().BeEquivalentTo(new[]
            {
                (Orientation.Vertical, "PART_LineUpButton", t["A11y_ScrollUp"]),
                (Orientation.Vertical, "PART_LineDownButton", t["A11y_ScrollDown"]),
                (Orientation.Horizontal, "PART_LineUpButton", t["A11y_ScrollLeft"]),
                (Orientation.Horizontal, "PART_LineDownButton", t["A11y_ScrollRight"]),
            });
            names.Select(n => n.Peer).Should().NotContain(n => n.Contains("Path"));
        }
        finally
        {
            window.Close();
        }
    }
}

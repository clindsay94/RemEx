using Avalonia;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using FluentAssertions;
using Remex.Desktop.Services;
using Remex.Desktop.Views;

namespace Remex.Desktop.Render.Tests;

/// <summary>
/// One strip of the watching border (RemEx-ntn1d) against the real App resources: it opens ownerless and
/// without taking the foreground, and its accent glow is strongest at the screen edge and fades inward.
/// </summary>
public sealed class WatchingBorderWindowRenderTests
{
    private static WatchingBorderWindow Open(BorderEdge edge)
    {
        var bounds = new PixelRect(0, 0, 400, 300);
        var window = new WatchingBorderWindow { Edge = edge, AnimateFades = false };
        window.PlaceOn(TrayPlacement.EdgeStrips(bounds, WatchingBorderWindow.ThicknessLogical, 1)[(int)edge], 1);
        window.ShowPassive();
        Dispatcher.UIThread.RunJobs();
        return window;
    }

    [AvaloniaFact]
    public void ItOpensOwnerlessWithoutTakingTheForeground()
    {
        var window = Open(BorderEdge.Top);

        window.Owner.Should().BeNull("the border must not depend on the main window existing");
        window.Topmost.Should().BeTrue();
        window.ShowActivated.Should().BeFalse();
        window.IsHitTestVisible.Should().BeFalse();
        window.IsVisible.Should().BeTrue();
        window.Bounds.Height.Should().Be(WatchingBorderWindow.ThicknessLogical);

        window.Dismiss(immediate: true);
    }

    [AvaloniaTheory]
    [InlineData(BorderEdge.Top)]
    [InlineData(BorderEdge.Bottom)]
    [InlineData(BorderEdge.Left)]
    [InlineData(BorderEdge.Right)]
    public void TheGlowIsStrongestAtTheScreenEdgeAndFadesInward(BorderEdge edge)
    {
        var window = Open(edge);

        var frame = window.CaptureRenderedFrame();
        frame.Should().NotBeNull();
        var pixels = FramePixels.From(frame!);
        var (w, h) = (pixels.Size.Width, pixels.Size.Height);
        (w * h).Should().BeGreaterThan(0, "the strip must have been laid out");

        var (outer, inner) = edge switch
        {
            BorderEdge.Top => (pixels.ColorAt(w / 2, 0), pixels.ColorAt(w / 2, h - 1)),
            BorderEdge.Bottom => (pixels.ColorAt(w / 2, h - 1), pixels.ColorAt(w / 2, 0)),
            BorderEdge.Left => (pixels.ColorAt(0, h / 2), pixels.ColorAt(w - 1, h / 2)),
            _ => (pixels.ColorAt(w - 1, h / 2), pixels.ColorAt(0, h / 2)),
        };

        outer.A.Should().BeGreaterThan(128, "the outer edge of the strip must actually paint the accent");
        outer.A.Should().BeGreaterThan(inner.A, "the glow fades from the screen edge toward the inside");

        window.Dismiss(immediate: true);
    }

    [AvaloniaFact]
    public void DismissClosesTheStrip()
    {
        var window = Open(BorderEdge.Left);

        window.Dismiss(immediate: true);
        Dispatcher.UIThread.RunJobs();

        window.IsVisible.Should().BeFalse();
    }
}

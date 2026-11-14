using Avalonia;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using FluentAssertions;
using Remex.Desktop.Controls.WatchingBorder;
using Remex.Desktop.Views;

namespace Remex.Desktop.Render.Tests;

/// <summary>
/// The watching border (RemEx-ntn1d) against the real App resources: one ownerless, non-activating window
/// over the whole monitor that, at rest, paints all four edges and nothing in the middle.
/// </summary>
public sealed class WatchingBorderWindowRenderTests
{
    private static WatchingBorderWindow Open(WatchingBorderStyle style, double seconds, int width = 640, int height = 400)
    {
        var window = new WatchingBorderWindow();
        window.PlaceOn(new PixelRect(0, 0, width, height), 1);
        window.ShowPassive(style, reducedMotion: false, skipIntro: false);
        window.Surface.Freeze(seconds);
        Dispatcher.UIThread.RunJobs();
        return window;
    }

    private static FramePixels Capture(WatchingBorderWindow window)
    {
        var frame = window.CaptureRenderedFrame();
        frame.Should().NotBeNull();
        var pixels = FramePixels.From(frame!);
        (pixels.Size.Width * pixels.Size.Height).Should().BeGreaterThan(0, "the border must have been laid out");
        return pixels;
    }

    // How far a pixel is from the nearest monitor edge.
    private static int EdgeDistance(FramePixels p, int x, int y) =>
        Math.Min(Math.Min(x, y), Math.Min(p.Size.Width - 1 - x, p.Size.Height - 1 - y));

    private static int MaxAlphaDeeperThan(FramePixels p, float depth)
    {
        var max = 0;
        for (var y = 0; y < p.Size.Height; y++)
        for (var x = 0; x < p.Size.Width; x++)
        {
            if (EdgeDistance(p, x, y) > depth) max = Math.Max(max, p.ColorAt(x, y).A);
        }
        return max;
    }

    [AvaloniaFact]
    public void ItOpensOwnerlessWithoutTakingTheForeground_OverTheWholeMonitor()
    {
        var window = Open(WatchingBorderStyle.Aura, 10);

        window.Owner.Should().BeNull("the border must not depend on the main window existing");
        window.Topmost.Should().BeTrue();
        window.ShowActivated.Should().BeFalse();
        window.IsHitTestVisible.Should().BeFalse();
        window.IsVisible.Should().BeTrue();
        window.Bounds.Width.Should().BeApproximately(640, 1);
        window.Bounds.Height.Should().BeApproximately(400, 1);

        window.Dismiss(immediate: true);
    }

    [AvaloniaTheory]
    [InlineData(WatchingBorderStyle.Aura)]
    [InlineData(WatchingBorderStyle.Glow)]
    public void AtRest_AllFourEdgesGlow_AndTheMiddleIsUntouched(WatchingBorderStyle style)
    {
        var window = Open(style, 10);
        var p = Capture(window);
        var (w, h) = (p.Size.Width, p.Size.Height);
        var line = (int)(WatchingBorderRenderer.InsetLogical + (WatchingBorderRenderer.LineLogical / 2));

        // The line itself, halfway along each edge: the strips this replaced lost the bottom and the right.
        p.ColorAt(w / 2, line).A.Should().BeGreaterThan(60, "top edge");
        p.ColorAt(w / 2, h - 1 - line).A.Should().BeGreaterThan(60, "bottom edge");
        p.ColorAt(line, h / 2).A.Should().BeGreaterThan(60, "left edge");
        p.ColorAt(w - 1 - line, h / 2).A.Should().BeGreaterThan(60, "right edge");

        p.ColorAt(w / 2, h / 2).A.Should().Be(0, "the centre of the monitor is never drawn at rest");
        MaxAlphaDeeperThan(p, WatchingBorderRenderer.BandLogical(style)).Should().Be(0,
            "a resting frame touches only the perimeter band");

        window.Dismiss(immediate: true);
    }

    [AvaloniaFact]
    public void AuraAtItsIntroPeak_BloomsFurtherInThanTheRestingBand()
    {
        var window = Open(WatchingBorderStyle.Aura, 1.6, 1280, 720);
        var p = Capture(window);

        MaxAlphaDeeperThan(p, WatchingBorderRenderer.BandLogical(WatchingBorderStyle.Aura)).Should().BeGreaterThan(20,
            "the aura reaches into the monitor before it settles");

        window.Dismiss(immediate: true);
    }

    [AvaloniaFact]
    public void GlowHalfwayThroughItsIntro_HasDrawnPartOfTheLine_AndNothingOutsideTheBand()
    {
        var window = Open(WatchingBorderStyle.Glow, WatchingBorderTimeline.GlowIntroSeconds / 2);
        var p = Capture(window);
        var (w, h) = (p.Size.Width, p.Size.Height);
        var line = (int)(WatchingBorderRenderer.InsetLogical + (WatchingBorderRenderer.LineLogical / 2));

        p.ColorAt(w / 2, line).A.Should().BeGreaterThan(60, "the line draws on from the top centre");
        p.ColorAt(w / 2, h - 1 - line).A.Should().Be(0, "halfway through, the line has not reached the bottom centre");
        MaxAlphaDeeperThan(p, WatchingBorderRenderer.BandLogical(WatchingBorderStyle.Glow)).Should().Be(0,
            "Glow never draws in the monitor's interior");

        window.Dismiss(immediate: true);
    }

    [AvaloniaFact]
    public void TheFrameTimerRunsWhileShown_AndStopsWhenTheBorderCloses()
    {
        var window = new WatchingBorderWindow();
        window.PlaceOn(new PixelRect(0, 0, 640, 400), 1);
        window.ShowPassive(WatchingBorderStyle.Aura, reducedMotion: false, skipIntro: false);
        Dispatcher.UIThread.RunJobs();
        window.Surface.IsTicking.Should().BeTrue("the intro animates");

        window.Dismiss(immediate: true);
        Dispatcher.UIThread.RunJobs();

        window.Surface.IsTicking.Should().BeFalse("a closed border, as over a full-screen app, costs nothing");
    }

    [AvaloniaFact]
    public void DismissClosesTheBorder()
    {
        var window = Open(WatchingBorderStyle.Glow, 10);

        window.Dismiss(immediate: true);
        Dispatcher.UIThread.RunJobs();

        window.IsVisible.Should().BeFalse();
    }
}

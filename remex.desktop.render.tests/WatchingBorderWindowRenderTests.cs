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

        // Glow stays in its band. Aura breathes a little way in, but never as far as its intro.
        var deepest = WatchingBorderRenderer.BandLogical(style);
        if (style == WatchingBorderStyle.Aura)
        {
            deepest = Math.Max(deepest, WatchingBorderRenderer.BloomReach(Math.Min(w, h), WatchingBorderTimeline.AuraRestBloom));
            deepest.Should().BeLessThan(Math.Min(w, h) / 2f, "or the check below could not fail");
        }

        MaxAlphaDeeperThan(p, deepest).Should().Be(0, "a resting frame touches only the perimeter");

        window.Dismiss(immediate: true);
    }

    [AvaloniaFact]
    public void AuraAtRest_RunsThroughAtLeastFourClearlyDifferentHuesAroundTheLine()
    {
        var window = Open(WatchingBorderStyle.Aura, 10);
        var p = Capture(window);
        var (w, h) = (p.Size.Width, p.Size.Height);
        var line = (int)(WatchingBorderRenderer.InsetLogical + (WatchingBorderRenderer.LineLogical / 2));

        var hues = new List<double>();
        for (var x = 40; x < w - 40; x += 8) { hues.AddIfHue(p.ColorAt(x, line)); hues.AddIfHue(p.ColorAt(x, h - 1 - line)); }
        for (var y = 40; y < h - 40; y += 8) { hues.AddIfHue(p.ColorAt(line, y)); hues.AddIfHue(p.ColorAt(w - 1 - line, y)); }
        hues.Should().HaveCountGreaterThan(50, "the line must have been sampled, or the count below proves nothing");

        // Greedy: a hue counts as new only if it is at least 35 degrees from every one already counted.
        var distinct = new List<double>();
        foreach (var hue in hues)
        {
            if (distinct.All(d => HueGap(d, hue) >= 35)) distinct.Add(hue);
        }

        distinct.Should().HaveCountGreaterThanOrEqualTo(4, "the pearl palette walks the whole hue wheel");
        window.Dismiss(immediate: true);
    }

    private static double HueGap(double a, double b)
    {
        var d = Math.Abs(a - b) % 360;
        return d > 180 ? 360 - d : d;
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

internal static class HueSampling
{
    // Only clearly visible, clearly coloured pixels: greys and faint edges carry no reliable hue.
    public static void AddIfHue(this List<double> hues, Avalonia.Media.Color c)
    {
        if (c.A < 60) return;
        double r = c.R, g = c.G, b = c.B;
        var max = Math.Max(r, Math.Max(g, b));
        var min = Math.Min(r, Math.Min(g, b));
        var spread = max - min;
        if (spread < 12) return;

        double hue;
        if (max == r) hue = 60 * (((g - b) / spread) % 6);
        else if (max == g) hue = 60 * (((b - r) / spread) + 2);
        else hue = 60 * (((r - g) / spread) + 4);
        hues.Add(hue < 0 ? hue + 360 : hue);
    }
}

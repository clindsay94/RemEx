using Avalonia;
using FluentAssertions;
using Remex.Desktop.Services;
using Xunit;

namespace Remex.Desktop.Tests.Services;

/// <summary>
/// Tray windows land inside the corner at every display scaling (RemEx-q7ak).
/// </summary>
/// <remarks>
/// The flyout subtracted a LOGICAL window size from a PHYSICAL screen edge and scaled the result.
/// That is correct at 100% — which is what a developer's own machine is most likely to be set to —
/// and drifts further off the bottom-right corner the higher the scaling goes, so the bug is
/// invisible exactly where it would be found by accident.
/// </remarks>
public class TrayPlacementTests
{
    // A 1920x1080 logical desktop at each scaling, with a 40-logical-pixel taskbar.
    private static PixelRect WorkArea(double scaling) =>
        new(0, 0, (int)(1920 * scaling), (int)((1080 - 40) * scaling));

    [Theory]
    [InlineData(1.0)]
    [InlineData(1.25)]
    [InlineData(1.5)]
    [InlineData(2.0)]
    public void TheWindowLandsFullyInsideTheWorkAreaAtEveryScaling(double scaling)
    {
        var area = WorkArea(scaling);

        var at = TrayPlacement.BottomRight(area, widthLogical: 320, heightLogical: 220, scaling, marginLogical: 12);

        // BOTH EDGES, because the old form failed on both and a check of one alone would have
        // passed a fix that scaled the width and forgot the height.
        (at.X + (int)(320 * scaling)).Should().BeLessThanOrEqualTo(area.Right,
            "the right edge of the window must not run past the work area");
        (at.Y + (int)(220 * scaling)).Should().BeLessThanOrEqualTo(area.Bottom,
            "the bottom edge of the window must not run past the work area");
        at.X.Should().BeGreaterThan(0);
        at.Y.Should().BeGreaterThan(0);
    }

    [Fact]
    public void TheMarginIsTheSameAPPARENTSizeAtEveryScaling()
    {
        // The margin is given in logical units, so it must grow with the display rather than
        // shrinking to nothing at 200% — a 12px gap on a 2x display would read as 6.
        var at100 = TrayPlacement.BottomRight(WorkArea(1.0), 320, 220, 1.0, 12);
        var at200 = TrayPlacement.BottomRight(WorkArea(2.0), 320, 220, 2.0, 12);

        var gap100 = WorkArea(1.0).Right - (at100.X + (int)(320 * 1.0));
        var gap200 = WorkArea(2.0).Right - (at200.X + (int)(320 * 2.0));

        gap200.Should().BeInRange((gap100 * 2) - 2, (gap100 * 2) + 2,
            "a logical margin doubles in physical pixels when the display does");
    }

    [Theory]
    [InlineData(1.0)]
    [InlineData(1.25)]
    [InlineData(1.5)]
    [InlineData(2.0)]
    public void CenterPutsTheWindowInTheMiddleOfTheWorkAreaAtEveryScaling(double scaling)
    {
        // The routine countdown (RemEx-pp0rt.16): centred, in the screen's own physical pixels.
        var area = WorkArea(scaling);

        var at = TrayPlacement.Center(area, widthLogical: 400, heightLogical: 260, scaling);

        var width = (int)Math.Ceiling(400 * scaling);
        var height = (int)Math.Ceiling(260 * scaling);
        var leftGap = at.X - area.X;
        var rightGap = area.Right - (at.X + width);
        var topGap = at.Y - area.Y;
        var bottomGap = area.Bottom - (at.Y + height);
        Math.Abs(leftGap - rightGap).Should().BeLessThanOrEqualTo(1);
        Math.Abs(topGap - bottomGap).Should().BeLessThanOrEqualTo(1);
    }

    [Fact]
    public void CenterIsRelativeToTheWorkAreaNotTheDesktopOrigin()
    {
        // A primary screen that is not at (0,0) of the virtual desktop, with a taskbar on top.
        var area = new PixelRect(2560, 48, 2560, 1392);

        var at = TrayPlacement.Center(area, 400, 200, 1.0);

        at.Should().Be(new PixelPoint(2560 + 1080, 48 + 596));
    }

    [Fact]
    public void AWindowLargerThanTheWorkAreaIsPinnedToItsTopLeft()
    {
        var area = new PixelRect(100, 50, 800, 600);

        var at = TrayPlacement.Center(area, 1000, 700, 1.0);

        at.Should().Be(new PixelPoint(100, 50), "the title bar and Cancel must stay on screen");
    }

    [Fact]
    public void ScalingTheRESULTIsWhatWasWrong()
    {
        // The old arithmetic, spelled out: subtract the logical size from the physical edge, then
        // scale. At 100% it agrees with the fix; at 200% it lands nearly a window-width past the
        // corner, which is the drift users saw.
        const double scaling = 2.0;
        var area = WorkArea(scaling);

        var correct = TrayPlacement.BottomRight(area, 320, 220, scaling, 12).X;
        var old = (int)((area.Right - 320 - 12) * scaling);

        old.Should().BeGreaterThan(area.Right - (int)(320 * scaling),
            "the old form put the window's left edge so far right that it ran off the screen");
        correct.Should().BeLessThan(old);
    }

    // ── TopCentre: the watching pill (RemEx-vvzv5) ───────────────────────────

    [Theory]
    [InlineData(1.0)]
    [InlineData(1.5)]
    [InlineData(2.0)]
    public void TopCentre_CentresTheScaledWidth_AndScalesTheTopMargin(double scaling)
    {
        var area = WorkArea(scaling);

        var at = TrayPlacement.TopCentre(area, widthLogical: 360, scaling, marginLogical: 12);

        var physicalWidth = (int)Math.Ceiling(360 * scaling);
        var leftGap = at.X - area.X;
        var rightGap = area.Right - (at.X + physicalWidth);
        Math.Abs(leftGap - rightGap).Should().BeLessThanOrEqualTo(1,
            "the pill is centred by its PHYSICAL width, or it drifts right as scaling rises");
        at.Y.Should().BeInRange(area.Y + (int)(12 * scaling) - 1, area.Y + (int)Math.Ceiling(12 * scaling) + 1,
            "the logical margin grows with the display");
    }

    [Theory]
    [InlineData(1.0)]
    [InlineData(1.5)]
    public void TopCentre_OnAMonitorLeftOfThePrimary_StaysOnThatMonitor(double scaling)
    {
        // Negative X: a monitor to the left of the primary. Centring on 0 instead of the area would
        // put the pill on the wrong screen.
        var area = new PixelRect(-2560, -200, 2560, 1400);

        var at = TrayPlacement.TopCentre(area, 360, scaling, 12);

        var physicalWidth = (int)Math.Ceiling(360 * scaling);
        at.X.Should().BeGreaterThanOrEqualTo(area.X);
        (at.X + physicalWidth).Should().BeLessThanOrEqualTo(area.Right);
        Math.Abs((at.X - area.X) - (area.Right - (at.X + physicalWidth))).Should().BeLessThanOrEqualTo(1);
        at.Y.Should().BeGreaterThan(area.Y).And.BeLessThan(area.Y + 100);
    }

    [Fact]
    public void TopCentre_APillWiderThanTheArea_IsPinnedToItsLeftEdgeRatherThanPushedOff()
    {
        var area = new PixelRect(-800, 0, 800, 600);

        var at = TrayPlacement.TopCentre(area, 1000, 1.0, 12);

        at.X.Should().Be(area.X, "Stop must stay reachable");
    }

    // ── CoverScreen: the watching border (RemEx-ntn1d) ──────────────────────

    // What Avalonia's Win32 resize does with a logical size: multiply by the scaling and truncate.
    private static int PhysicalAfterResize(double logical, double scaling) => (int)(logical * scaling);

    [Theory]
    [InlineData(1.0)]
    [InlineData(1.25)]
    [InlineData(1.5)]
    [InlineData(2.0)]
    public void CoverScreen_PutsTheWindowExactlyOverTheBounds(double scaling)
    {
        var bounds = new PixelRect(0, 0, (int)(2560 * scaling), (int)(1440 * scaling));

        var (position, width, height) = TrayPlacement.CoverScreen(bounds, scaling);

        position.Should().Be(bounds.Position, "Position is physical pixels, so it is the bounds' corner unscaled");
        PhysicalAfterResize(width, scaling).Should().Be(bounds.Width, "the right edge must reach the screen's right edge");
        PhysicalAfterResize(height, scaling).Should().Be(bounds.Height, "the bottom edge must reach the screen's bottom edge");
        width.Should().BeApproximately(bounds.Width / scaling, 0.5, "Width is logical units");
    }

    [Fact]
    public void CoverScreen_OnAMonitorAtNegativeCoordinates_StaysOnThatMonitor()
    {
        // A monitor left of and above the primary, at 150%.
        var bounds = new PixelRect(-3840, -2160, 3840, 2160);

        var (position, width, height) = TrayPlacement.CoverScreen(bounds, 1.5);

        position.Should().Be(new PixelPoint(-3840, -2160));
        PhysicalAfterResize(width, 1.5).Should().Be(3840);
        PhysicalAfterResize(height, 1.5).Should().Be(2160);
    }

    [Fact]
    public void CoverScreen_SurvivesTheResizeTruncatingAQuotientThatRoundsDown()
    {
        // 230 / 1.75 * 1.75 is 229.99..., which a plain division would lose a pixel to.
        PhysicalAfterResize(230 / 1.75, 1.75).Should().Be(229, "the case this guards must exist, or the test proves nothing");

        var gaps = new List<string>();
        for (var size = 100; size <= 8000; size++)
        {
            foreach (var scaling in new[] { 1.0, 1.25, 1.5, 1.75, 2.0, 2.25, 2.5, 3.0 })
            {
                var (_, width, _) = TrayPlacement.CoverScreen(new PixelRect(0, 0, size, 100), scaling);
                if (PhysicalAfterResize(width, scaling) != size) gaps.Add($"{size} px at {scaling:P0}");
            }
        }

        gaps.Should().BeEmpty();
    }
}

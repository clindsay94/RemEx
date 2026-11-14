using Avalonia;

namespace Remex.Desktop.Services;

/// <summary>
/// Where a tray-anchored window sits, in the screen's own units (RemEx-q7ak).
/// </summary>
/// <remarks>
/// <para>
/// **WorkingArea IS PHYSICAL PIXELS AND Width IS LOGICAL UNITS.** Subtracting a logical size from a
/// physical edge and scaling the RESULT lands correctly at 100% and drifts further off the
/// bottom-right corner the higher the display scaling goes — the window size has to be scaled INTO
/// the screen's space instead. The flyout did it the wrong way round; the balloon, written later
/// against the same corner, did it correctly, and two copies of arithmetic where one is already
/// wrong is the case for having one copy.
/// </para>
/// <para>
/// A pure function because that is the only way to test it: both callers are Avalonia windows that a
/// headless assembly cannot construct, and the failure is invisible at 100% scaling — which is the
/// setting a developer's own machine is most likely to be on.
/// </para>
/// </remarks>
public static class TrayPlacement
{
    /// <summary>Parks a window just inside the bottom-right of a work area.</summary>
    /// <param name="workingArea">The screen's work area, in PHYSICAL pixels.</param>
    /// <param name="widthLogical">The window's width, in LOGICAL units.</param>
    /// <param name="heightLogical">The window's height, in LOGICAL units.</param>
    /// <param name="scaling">Physical pixels per logical unit — 1.0 at 100%, 1.5 at 150%.</param>
    /// <param name="marginLogical">The gap from the corner, in LOGICAL units, so it looks the
    /// same size at every scaling rather than shrinking as the display gets denser.</param>
    public static PixelPoint BottomRight(
        PixelRect workingArea, double widthLogical, double heightLogical,
        double scaling, double marginLogical) =>
        new(
            (int)(workingArea.Right - ((widthLogical + marginLogical) * scaling)),
            (int)(workingArea.Bottom - ((heightLogical + marginLogical) * scaling)));

    /// <summary>
    /// Centres a window in a work area (the routine countdown, routines spec §8.6). A window larger
    /// than the area is pinned to its top-left rather than pushed off it, so its title bar and its
    /// Cancel stay reachable.
    /// </summary>
    /// <param name="workingArea">The screen's work area, in PHYSICAL pixels.</param>
    /// <param name="widthLogical">The window's width, in LOGICAL units.</param>
    /// <param name="heightLogical">The window's height, in LOGICAL units.</param>
    /// <param name="scaling">Physical pixels per logical unit of THAT screen.</param>
    public static PixelPoint Center(
        PixelRect workingArea, double widthLogical, double heightLogical, double scaling)
    {
        var width = (int)Math.Ceiling(widthLogical * scaling);
        var height = (int)Math.Ceiling(heightLogical * scaling);
        return new PixelPoint(
            workingArea.X + Math.Max(0, (workingArea.Width - width) / 2),
            workingArea.Y + Math.Max(0, (workingArea.Height - height) / 2));
    }

    /// <summary>
    /// Parks a window at the top centre of a work area (the watching pill, RemEx-vvzv5). A window wider
    /// than the area is pinned to its left edge rather than pushed off it.
    /// </summary>
    /// <param name="workingArea">The screen's work area, in PHYSICAL pixels.</param>
    /// <param name="widthLogical">The window's width, in LOGICAL units.</param>
    /// <param name="scaling">Physical pixels per logical unit of THAT screen.</param>
    /// <param name="marginLogical">The gap from the top edge, in LOGICAL units.</param>
    public static PixelPoint TopCentre(
        PixelRect workingArea, double widthLogical, double scaling, double marginLogical)
    {
        var width = (int)Math.Ceiling(widthLogical * scaling);
        return new PixelPoint(
            workingArea.X + Math.Max(0, (workingArea.Width - width) / 2),
            workingArea.Y + (int)Math.Round(marginLogical * scaling));
    }

    /// <summary>
    /// A window that covers exactly one screen (the watching border, RemEx-ntn1d): its position in PHYSICAL
    /// pixels and its size in LOGICAL units.
    /// </summary>
    /// <remarks>
    /// The half pixel is deliberate. Avalonia's Win32 resize TRUNCATES <c>Width × scaling</c>, and an exact
    /// quotient can round down (230 / 1.75 × 1.75 is 229.99…), which would leave a one-pixel gap at the edge.
    /// </remarks>
    /// <param name="bounds">The screen's FULL bounds (not its work area), in PHYSICAL pixels.</param>
    /// <param name="scaling">Physical pixels per logical unit of THAT screen.</param>
    public static (PixelPoint Position, double WidthLogical, double HeightLogical) CoverScreen(PixelRect bounds, double scaling)
    {
        var s = scaling > 0 ? scaling : 1;
        return (bounds.Position, (bounds.Width + 0.5) / s, (bounds.Height + 0.5) / s);
    }
}

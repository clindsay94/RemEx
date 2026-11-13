using System.Collections.Generic;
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
    /// The four strips of the watching border (RemEx-ntn1d), in <see cref="BorderEdge"/> order. Each runs
    /// the full length of its edge, so the strips overlap at the corners instead of needing corner pieces.
    /// </summary>
    /// <param name="bounds">The screen's FULL bounds (not its work area), in PHYSICAL pixels.</param>
    /// <param name="thicknessLogical">How thick each strip is, in LOGICAL units.</param>
    /// <param name="scaling">Physical pixels per logical unit of THAT screen.</param>
    public static IReadOnlyList<PixelRect> EdgeStrips(PixelRect bounds, double thicknessLogical, double scaling)
    {
        var physical = Math.Max(1, (int)Math.Round(thicknessLogical * (scaling > 0 ? scaling : 1)));
        var tall = Math.Min(physical, bounds.Height);
        var wide = Math.Min(physical, bounds.Width);
        return
        [
            new PixelRect(bounds.X, bounds.Y, bounds.Width, tall),
            new PixelRect(bounds.X, bounds.Bottom - tall, bounds.Width, tall),
            new PixelRect(bounds.X, bounds.Y, wide, bounds.Height),
            new PixelRect(bounds.Right - wide, bounds.Y, wide, bounds.Height),
        ];
    }
}

/// <summary>Which screen edge a watching-border strip sits on; also its index in <see cref="TrayPlacement.EdgeStrips"/>.</summary>
public enum BorderEdge
{
    Top,
    Bottom,
    Left,
    Right,
}

using System;
using System.Collections.Generic;
using Avalonia;
using Avalonia.Controls;
using Remex.Core.Models;

namespace Remex.Desktop.Services;

/// <summary>One screen as the placement rules see it: its working area in desktop pixels, and its scaling.</summary>
public readonly record struct ScreenArea(PixelRect WorkingArea, double Scaling);

/// <summary>Saved bounds that survived <see cref="WindowPlacementRules.Resolve"/>, ready to apply.</summary>
/// <param name="Bounds">The window's normal bounds, in desktop pixels, fully inside one screen's working area.</param>
/// <param name="Scaling">The scaling of the screen the bounds sit on.</param>
/// <param name="IsMaximized">Whether to maximize the window once these normal bounds are set.</param>
public readonly record struct RestoredPlacement(PixelRect Bounds, double Scaling, bool IsMaximized)
{
    /// <summary>The bounds' size in device-independent units, which is what a window's Width and Height take.</summary>
    public Size SizeInDips => new(Bounds.Width / Scaling, Bounds.Height / Scaling);
}

/// <summary>
/// Decides whether the main window's saved bounds (RemEx-pp4cm.6) still make sense on the screens
/// attached right now. Pure, so every monitor layout can be tested without a window.
/// </summary>
public static class WindowPlacementRules
{
    /// <summary>
    /// How much of the window must still land on one screen for its saved bounds to be kept. Measured
    /// against the smaller of the window and that screen, so a window larger than the screen still counts.
    /// </summary>
    public const double MinimumVisibleFraction = 0.5;

    /// <summary>
    /// The bounds to open the window with, or <c>null</c> to open at the default size, centred.
    /// </summary>
    /// <param name="saved">What the profile holds; <c>null</c> when nothing was ever saved.</param>
    /// <param name="screens">Every screen attached now.</param>
    /// <param name="minimumDips">The window's minimum size, in device-independent units.</param>
    /// <remarks>
    /// Null when there is nothing saved, no screen, or less than <see cref="MinimumVisibleFraction"/> of
    /// the window on any one screen (off-screen, or on a monitor that is gone). Otherwise the size is
    /// clamped to the screen it mostly sits on (never below the minimum) and the rect is moved fully
    /// inside that screen's working area, so the title bar is always reachable.
    /// </remarks>
    public static RestoredPlacement? Resolve(WindowPlacement? saved, IReadOnlyList<ScreenArea> screens, Size minimumDips)
    {
        ArgumentNullException.ThrowIfNull(screens);
        if (saved is null || saved.Width <= 0 || saved.Height <= 0 || screens.Count == 0)
            return null;

        var window = new PixelRect(saved.X, saved.Y, saved.Width, saved.Height);

        ScreenArea? host = null;
        long hostOverlap = 0;
        foreach (var screen in screens)
        {
            var overlap = OverlapArea(window, screen.WorkingArea);
            if (overlap > hostOverlap)
            {
                hostOverlap = overlap;
                host = screen;
            }
        }

        if (host is not { } chosen)
            return null;

        var area = chosen.WorkingArea;
        var comparable = Math.Min(Area(window), Area(area));
        if (comparable <= 0 || hostOverlap < comparable * MinimumVisibleFraction)
            return null;

        var scaling = chosen.Scaling > 0 ? chosen.Scaling : 1.0;
        var minWidth = (int)Math.Ceiling(minimumDips.Width * scaling);
        var minHeight = (int)Math.Ceiling(minimumDips.Height * scaling);

        // The minimum wins over a tiny working area, as in MainWindow.FitStartSize.
        var width = Math.Max(minWidth, Math.Min(window.Width, area.Width));
        var height = Math.Max(minHeight, Math.Min(window.Height, area.Height));

        // When the minimum forces the window wider than the screen, Max keeps the left/top edge on it.
        var x = Math.Max(area.X, Math.Min(window.X, area.Right - width));
        var y = Math.Max(area.Y, Math.Min(window.Y, area.Bottom - height));

        return new RestoredPlacement(new PixelRect(x, y, width, height), scaling, saved.IsMaximized);
    }

    /// <summary>
    /// The placement to save for a window in its normal state: its position as reported (desktop pixels)
    /// and its client size converted from device-independent units at the window's own scaling.
    /// </summary>
    public static WindowPlacement Capture(PixelPoint position, Size clientSizeDips, double scaling, bool isMaximized)
    {
        var scale = scaling > 0 ? scaling : 1.0;
        return new WindowPlacement
        {
            X = position.X,
            Y = position.Y,
            Width = (int)Math.Round(clientSizeDips.Width * scale),
            Height = (int)Math.Round(clientSizeDips.Height * scale),
            IsMaximized = isMaximized,
        };
    }

    /// <summary>
    /// The state to raise the window in from the tray: only Minimized is resolved, back to maximized when the window
    /// was maximized before it was minimized. Normal and Maximized stay as they are.
    /// </summary>
    public static WindowState Reopened(WindowState current, bool wasMaximized) => current == WindowState.Minimized
        ? (wasMaximized ? WindowState.Maximized : WindowState.Normal)
        : current;

    private static long Area(PixelRect rect) => (long)Math.Max(0, rect.Width) * Math.Max(0, rect.Height);

    private static long OverlapArea(PixelRect a, PixelRect b)
    {
        long width = Math.Min(a.Right, b.Right) - Math.Max(a.X, b.X);
        long height = Math.Min(a.Bottom, b.Bottom) - Math.Max(a.Y, b.Y);
        return width > 0 && height > 0 ? width * height : 0;
    }
}

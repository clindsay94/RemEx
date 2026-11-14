using System;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Remex.Desktop.Controls.WatchingBorder;
using Remex.Desktop.Services;
using SkiaSharp;

namespace Remex.Desktop.Views;

/// <summary>
/// The glowing border around one streamed display (RemEx-ntn1d): one transparent window covering exactly
/// that monitor's bounds, created and placed by <see cref="WatchingPillPresenter"/> alongside the pill.
/// </summary>
/// <remarks>
/// <para>
/// ONE MONITOR-SIZED WINDOW, NOT EDGE STRIPS. Avalonia's undecorated window is not WS_POPUP, so Windows
/// clamps it to the minimum window size: a 9 px strip came back 39 px tall. The bottom and right strips grew
/// off the screen from their top-left and showed only their transparent inner end. A monitor-sized window
/// has no such limit, and only it can draw rounded corners and an inward bloom.
/// </para>
/// <para>
/// OWNERLESS, NEVER ACTIVATED, AND CLICK-THROUGH on Windows (<see cref="WatchingPillWin32.ApplyBorder"/>):
/// it lies over the whole screen, so it must never take a click.
/// </para>
/// </remarks>
public partial class WatchingBorderWindow : Window
{
    private PixelPoint _position;
    private double _widthLogical;
    private double _heightLogical;
    private bool _placed;
    private bool _closing;

    public WatchingBorderWindow()
    {
        InitializeComponent();
        Opened += OnOpened;
        Closed += (_, _) => Aura.Stop();
        ScalingChanged += (_, _) => Reposition();
    }

    /// <summary>The drawing surface; for tests.</summary>
    internal WatchingBorderControl Surface => Aura;

    /// <summary>Covers <paramref name="bounds"/> (the screen's full bounds, physical pixels) on a screen of <paramref name="scaling"/>.</summary>
    public void PlaceOn(PixelRect bounds, double scaling)
    {
        (_position, _widthLogical, _heightLogical) = TrayPlacement.CoverScreen(bounds, scaling);
        _placed = true;
        Reposition();
    }

    /// <summary>Shows the border without activating it and starts its animation.</summary>
    /// <param name="skipIntro">Start at rest: this display's border was already introduced during this stream.</param>
    public void ShowPassive(WatchingBorderStyle style, bool reducedMotion, bool skipIntro)
    {
        Reposition();
        Show();
        Aura.Play(style, reducedMotion, ReadPalette(), skipIntro);
    }

    /// <summary>
    /// Applies a style or motion change to a border already showing. A new style plays its intro, so the
    /// change is visible; a motion change alone resumes at rest.
    /// </summary>
    public void Restyle(WatchingBorderStyle style, bool reducedMotion)
    {
        if (_closing || (Aura.Style == style && Aura.ReducedMotion == reducedMotion)) return;
        Aura.Play(style, reducedMotion, ReadPalette(), skipIntro: Aura.Style == style);
    }

    /// <summary>Fades the border out and closes it. Immediate when <paramref name="immediate"/>.</summary>
    public void Dismiss(bool immediate)
    {
        if (_closing) return;
        _closing = true;

        if (immediate || !IsVisible)
        {
            Close();
            return;
        }

        Aura.FadeOut(Close);
    }

    /// <summary>
    /// The accent, secondary and tertiary roles as the theme paints them now, so a palette change shows on the
    /// next show. Neutral fallbacks only if a brush is missing.
    /// </summary>
    internal static WatchingBorderPalette ReadPalette()
    {
        var accent = BrushColour("AccentPrimaryBrush") ?? new SKColor(0x8A, 0xB4, 0xF8);
        var secondary = BrushColour("PaletteSecondaryBrush") ?? accent;
        var tertiary = BrushColour("PaletteTertiaryBrush") ?? secondary;
        return new WatchingBorderPalette(accent, secondary, tertiary);
    }

    private static SKColor? BrushColour(string key)
    {
        var app = Application.Current;
        if (app is null || !app.TryGetResource(key, app.ActualThemeVariant, out var value)) return null;
        if (value is not ISolidColorBrush brush) return null;
        var c = brush.Color;
        return new SKColor(c.R, c.G, c.B, 255);
    }

    // Position first: moving onto a monitor of another DPI rescales the window, and the size set after it then
    // lands in the right units.
    private void Reposition()
    {
        if (!_placed) return;
        Position = _position;
        Width = _widthLogical;
        Height = _heightLogical;
    }

    private void OnOpened(object? sender, EventArgs e)
    {
        Reposition();
        if (OperatingSystem.IsWindows())
            WatchingPillWin32.ApplyBorder(TryGetPlatformHandle()?.Handle ?? IntPtr.Zero);
    }
}

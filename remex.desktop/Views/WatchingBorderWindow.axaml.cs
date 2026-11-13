using System;
using Avalonia;
using Avalonia.Animation;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Threading;
using Remex.Desktop.Services;

namespace Remex.Desktop.Views;

/// <summary>
/// One edge of the glowing border around a streamed display (RemEx-ntn1d). Four of these per display,
/// created and placed by <see cref="WatchingPillPresenter"/> alongside the pill.
/// </summary>
/// <remarks>
/// <para>
/// FOUR THIN STRIPS, NOT ONE FULL-SCREEN OVERLAY. A topmost window the size of the monitor is composed on
/// every frame and can knock a game off independent flip; four strips a few pixels wide cost next to nothing.
/// </para>
/// <para>
/// OWNERLESS, NEVER ACTIVATED, AND CLICK-THROUGH on Windows (<see cref="WatchingPillWin32.ApplyBorder"/>):
/// the strips lie over scrollbars, hot corners and resize grips, so they must never take a click.
/// </para>
/// <para>NO LOOPING ANIMATION, only the pill's one-off fade, which reduced motion skips.</para>
/// </remarks>
public partial class WatchingBorderWindow : Window
{
    /// <summary>How thick each strip is, in logical units.</summary>
    internal const double ThicknessLogical = 6;

    private PixelRect _rect;
    private double _scaling = 1;
    private bool _placed;
    private bool _closing;
    private BorderEdge _edge;

    public WatchingBorderWindow()
    {
        InitializeComponent();
        Glow.OpacityMask = MaskFor(_edge);
        Opened += OnOpened;
        ScalingChanged += (_, _) => Reposition();
    }

    /// <summary>Which edge this strip sits on; the glow fades from that edge inward.</summary>
    public BorderEdge Edge
    {
        get => _edge;
        set
        {
            _edge = value;
            Glow.OpacityMask = MaskFor(value);
        }
    }

    /// <summary>Whether the opacity fades run. False under reduced motion.</summary>
    public bool AnimateFades { get; set; } = true;

    /// <summary>Puts the strip exactly over <paramref name="rect"/> (physical pixels) on a screen of <paramref name="scaling"/>.</summary>
    public void PlaceOn(PixelRect rect, double scaling)
    {
        _rect = rect;
        _scaling = scaling > 0 ? scaling : 1;
        _placed = true;
        Reposition();
    }

    /// <summary>Shows the strip without activating it, faded in unless reduced motion is on.</summary>
    public void ShowPassive()
    {
        Glow.Transitions = AnimateFades
            ? [new DoubleTransition { Property = OpacityProperty, Duration = WatchingPillWindow.FadeDuration }]
            : null;
        Glow.Opacity = AnimateFades ? 0 : 1;
        Reposition();
        Show();
        if (AnimateFades) Dispatcher.UIThread.Post(() => Glow.Opacity = 1, DispatcherPriority.Background);
    }

    /// <summary>Fades the strip out and closes it. Immediate when <paramref name="immediate"/> or under reduced motion.</summary>
    public void Dismiss(bool immediate)
    {
        if (_closing) return;
        _closing = true;

        if (immediate || !AnimateFades || !IsVisible)
        {
            Close();
            return;
        }

        Glow.Opacity = 0;
        DispatcherTimer.RunOnce(Close, WatchingPillWindow.FadeDuration);
    }

    // Alpha only: fading the accent toward a transparent colour stop would darken the glow on the way.
    private static LinearGradientBrush MaskFor(BorderEdge edge)
    {
        var (start, end) = edge switch
        {
            BorderEdge.Bottom => (new RelativePoint(0, 1, RelativeUnit.Relative), new RelativePoint(0, 0, RelativeUnit.Relative)),
            BorderEdge.Left => (new RelativePoint(0, 0, RelativeUnit.Relative), new RelativePoint(1, 0, RelativeUnit.Relative)),
            BorderEdge.Right => (new RelativePoint(1, 0, RelativeUnit.Relative), new RelativePoint(0, 0, RelativeUnit.Relative)),
            _ => (new RelativePoint(0, 0, RelativeUnit.Relative), new RelativePoint(0, 1, RelativeUnit.Relative)),
        };

        return new LinearGradientBrush
        {
            StartPoint = start,
            EndPoint = end,
            GradientStops =
            {
                new GradientStop(Colors.Black, 0),
                new GradientStop(Color.FromArgb(110, 0, 0, 0), 0.45),
                new GradientStop(Colors.Transparent, 1),
            },
        };
    }

    private void Reposition()
    {
        if (!_placed) return;
        Width = _rect.Width / _scaling;
        Height = _rect.Height / _scaling;
        Position = _rect.Position;
    }

    private void OnOpened(object? sender, EventArgs e)
    {
        Reposition();
        if (OperatingSystem.IsWindows())
            WatchingPillWin32.ApplyBorder(TryGetPlatformHandle()?.Handle ?? IntPtr.Zero);
    }
}

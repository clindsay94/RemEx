using System;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Animation;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Remex.Desktop.Services;

namespace Remex.Desktop.Views;

/// <summary>
/// The "&lt;phone&gt; is viewing this screen" pill shown at the top centre of each streamed display
/// (RemEx-vvzv5). Created and placed by <see cref="WatchingPillPresenter"/>.
/// </summary>
/// <remarks>
/// <para>
/// OWNERLESS AND NEVER ACTIVATED. It has no owner, never takes focus and is never activated: it
/// appears over whatever the user is doing, often a full-screen app, and stealing the foreground
/// there would be worse than not showing it. Its Stop button is not focusable for the same reason;
/// the keyboard-reachable Stop is the tray menu's.
/// </para>
/// <para>
/// NO LOOPING ANIMATION, only a one-off opacity fade that reduced motion skips. When the pill is
/// visible in the stream, anything that keeps repainting wakes capture and costs the phone bitrate.
/// </para>
/// </remarks>
public partial class WatchingPillWindow : Window
{
    /// <summary>The gap between the pill and the top of the work area, in logical units.</summary>
    internal const double TopMarginLogical = 12;

    internal static readonly TimeSpan FadeDuration = TimeSpan.FromMilliseconds(180);

    private PixelRect _workingArea;
    private double _scaling = 1;
    private bool _placed;
    private bool _closing;

    public WatchingPillWindow()
    {
        InitializeComponent();
        Opened += OnOpened;
        SizeChanged += (_, _) => Reposition();
        ScalingChanged += (_, _) => Reposition();
    }

    /// <summary>What Stop does. The presenter sets it; null makes Stop a no-op.</summary>
    public Func<Task>? StopRequested { get; set; }

    /// <summary>Whether the opacity fades run. False under reduced motion.</summary>
    public bool AnimateFades { get; set; } = true;

    /// <summary>The line the pill shows.</summary>
    public string ViewingText
    {
        get => ViewingTextBlock.Text ?? string.Empty;
        set => ViewingTextBlock.Text = value;
    }

    /// <summary>Places the pill at the top centre of <paramref name="workingArea"/> (physical pixels).</summary>
    public void PlaceOn(PixelRect workingArea, double scaling)
    {
        _workingArea = workingArea;
        _scaling = scaling > 0 ? scaling : 1;
        _placed = true;
        Reposition();
    }

    /// <summary>Shows the pill without activating it, faded in unless reduced motion is on.</summary>
    public void ShowPassive()
    {
        Pill.Transitions = AnimateFades
            ? [new DoubleTransition { Property = OpacityProperty, Duration = FadeDuration }]
            : null;
        Pill.Opacity = AnimateFades ? 0 : 1;
        Reposition();
        Show();
        if (AnimateFades) Dispatcher.UIThread.Post(() => Pill.Opacity = 1, DispatcherPriority.Background);
    }

    /// <summary>Fades the pill out and closes it. Immediate when <paramref name="immediate"/> or under reduced motion.</summary>
    public void Dismiss(bool immediate)
    {
        if (_closing) return;
        _closing = true;

        if (immediate || !AnimateFades || !IsVisible)
        {
            Close();
            return;
        }

        Pill.Opacity = 0;
        DispatcherTimer.RunOnce(Close, FadeDuration);
    }

    private void Reposition()
    {
        if (!_placed) return;

        var width = Bounds.Width;
        if (width <= 0)
        {
            // Before the first layout the window has no size yet; measure the pill so the very first
            // Show already lands centred instead of at the OS's cascade position.
            Pill.Measure(Size.Infinity);
            width = Pill.DesiredSize.Width;
        }

        Position = TrayPlacement.TopCentre(_workingArea, width, _scaling, TopMarginLogical);
    }

    private void OnOpened(object? sender, EventArgs e)
    {
        Reposition();
        if (OperatingSystem.IsWindows())
            WatchingPillWin32.Apply(TryGetPlatformHandle()?.Handle ?? IntPtr.Zero);
    }

    // NOT async void over the Stop: an exception escaping one is raised on the dispatcher and takes
    // the process down (RemEx-ajk3).
    private void OnStopClick(object? sender, RoutedEventArgs e) =>
        StopRequested?.Invoke().FireAndForget("stop screen viewing from the pill");
}

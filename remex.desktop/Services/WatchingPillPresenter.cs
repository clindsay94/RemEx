using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Threading;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Threading;
using Microsoft.Extensions.Logging;
using Remex.Core.Guards;
using Remex.Core.Logging;
using Remex.Core.Models;
using Remex.Desktop.ViewModels;
using Remex.Desktop.Views;

namespace Remex.Desktop.Services;

/// <summary>
/// Keeps one <see cref="WatchingPillWindow"/> and four <see cref="WatchingBorderWindow"/> edge strips per
/// streamed display while a phone is viewing this PC (RemEx-vvzv5, RemEx-ntn1d). Both come from the same
/// inputs, so they appear and go together; only the strips hide while a full-screen app is in front.
/// </summary>
/// <remarks>
/// <para>
/// CREATED AT APP INIT AND INDEPENDENT OF THE MAIN WINDOW. A <c>--minimized</c> logon start never
/// builds the main window, and that is exactly when a phone is most likely to connect, so nothing here may
/// depend on it.
/// </para>
/// <para>
/// LEVEL-TRIGGERED: every change (viewers, the tray-only setting, the screen layout, a grace expiring)
/// re-runs <see cref="Reconcile"/>, which reads the current state and makes the windows match it,
/// rather than applying deltas that could drift.
/// </para>
/// </remarks>
public sealed class WatchingPillPresenter
{
    // Only while a border is wanted; checking for a full-screen app costs nothing worth paying otherwise.
    private static readonly TimeSpan FullScreenPollInterval = TimeSpan.FromSeconds(2);

    private readonly DesktopViewerMonitor _monitor;
    private readonly DashboardLayoutService _layout;
    private readonly TimeProvider _time;
    private readonly bool _platformSupportsPill;
    private readonly bool _platformSupportsBorder;
    private readonly WatchingPillGrace _grace;
    private readonly Dictionary<string, WatchingPillWindow> _windows = new(StringComparer.Ordinal);
    private readonly Dictionary<string, WatchingBorderWindow> _strips = new(StringComparer.Ordinal);
    private ITimer? _deadlineTimer;
    private DispatcherTimer? _fullScreenTimer;
    private bool _hiddenForFullScreen;
    private int _reconcilePosted;
    private bool _started;
    private bool _dismissImmediately;

    public WatchingPillPresenter(
        DesktopViewerMonitor monitor,
        DashboardLayoutService layout,
        TimeProvider time,
        bool platformSupportsPill,
        bool platformSupportsBorder)
    {
        _monitor = Guard.NotNull(monitor);
        _layout = Guard.NotNull(layout);
        _time = Guard.NotNull(time);
        _platformSupportsPill = platformSupportsPill;
        _platformSupportsBorder = platformSupportsBorder;
        _grace = new WatchingPillGrace(time);
    }

    /// <summary>
    /// Whether this platform shows the pill at all. Linux uses the same Avalonia window properties
    /// without the Win32 extras; whether no-activate and stacking hold there is checked on CachyOS
    /// (spike S6), and a failure there turns this off for Linux.
    /// </summary>
    public static bool PlatformSupportsPill => OperatingSystem.IsWindows() || OperatingSystem.IsLinux();

    /// <summary>
    /// Whether this platform shows the border around a streamed display (RemEx-ntn1d). Windows only: X11 and
    /// Wayland give no reliable click-through, and a strip on a screen edge that takes clicks is worse than none.
    /// </summary>
    public static bool PlatformSupportsBorder => OperatingSystem.IsWindows();

    /// <summary>How many pill windows are open; for tests.</summary>
    internal int WindowCount => _windows.Count;

    /// <summary>How many border strips are open; for tests.</summary>
    internal int StripCount => _strips.Count;

    /// <summary>Subscribes to everything that changes what should show. Call once, on the UI thread.</summary>
    public void Start()
    {
        if (_started) return;
        _started = true;

        _monitor.PropertyChanged += OnMonitorChanged;
        _monitor.StopRequested += OnStopRequested;
        _layout.ProfileSaved += PostReconcile;
        _layout.ProfileReplaced += PostReconcile;
        Reconcile();
    }

    /// <summary>Makes the open pill windows match the current viewers, setting and screens.</summary>
    public void Reconcile()
    {
        if (!Dispatcher.UIThread.CheckAccess())
        {
            PostReconcile();
            return;
        }

        try
        {
            ReconcileCore();
        }
        catch (Exception ex)
        {
            // The tray still carries the state, so a pill that cannot be drawn is logged, not fatal.
            InMemoryLogSink.Append(LogLevel.Warning, "Watching", "Updating the viewing pill failed", ex);
        }
    }

    private void ReconcileCore()
    {
        var visible = _grace.Visible(_monitor.Viewers);
        ScheduleDeadline(_grace.NextDeadline);

        var profile = _layout.CurrentProfile;
        var immediate = _dismissImmediately || profile.WatchingIndicatorTrayOnly;
        var animate = !SystemMotionPreference.Resolve(
            profile.IsReducedMotion, profile.IsReducedMotionSet, SystemMotionPreference.TryGetOsPrefersReducedMotion());

        ReconcilePills(visible, profile.WatchingIndicatorTrayOnly, immediate, animate);
        ReconcileBorder(visible, profile.WatchingIndicatorTrayOnly, immediate, animate);
    }

    private void ReconcilePills(IReadOnlyList<DesktopViewer> visible, bool trayOnly, bool immediate, bool animate)
    {
        var displays = DesktopViewing.DisplaysToShow(visible, trayOnly, _platformSupportsPill);
        var wanted = displays.ToDictionary(DesktopViewing.DisplayKey, StringComparer.Ordinal);

        foreach (var key in _windows.Keys.Where(k => !wanted.ContainsKey(k)).ToList())
        {
            var window = _windows[key];
            _windows.Remove(key);
            window.Dismiss(immediate);
        }

        if (wanted.Count == 0) return;

        var text = DesktopViewerMonitor.FormatLine(DesktopViewing.Describe(visible));

        foreach (var (key, display) in wanted)
        {
            var isNew = !_windows.TryGetValue(key, out var window);
            if (window is null)
            {
                window = CreateWindow(key);
                _windows[key] = window;
            }

            window.AnimateFades = animate;
            window.ViewingText = text;
            var (workingArea, _, scaling) = ResolveScreen(window, display);
            window.PlaceOn(workingArea, scaling);
            if (isNew) window.ShowPassive();
        }
    }

    private void ReconcileBorder(IReadOnlyList<DesktopViewer> visible, bool trayOnly, bool immediate, bool animate)
    {
        var displays = DesktopViewing.DisplaysToShow(visible, trayOnly, _platformSupportsBorder);
        UpdateFullScreenPolling(displays.Count > 0);
        _hiddenForFullScreen = displays.Count > 0 && IsFullScreenAppInFront();

        var wanted = DesktopViewing.BorderStrips(displays, _hiddenForFullScreen);
        foreach (var key in _strips.Keys.Where(k => !wanted.ContainsKey(k)).ToList())
        {
            var strip = _strips[key];
            _strips.Remove(key);
            strip.Dismiss(immediate || _hiddenForFullScreen);
        }

        foreach (var (key, (display, edge)) in wanted)
        {
            var isNew = !_strips.TryGetValue(key, out var strip);
            if (strip is null)
            {
                strip = CreateStrip(key, edge);
                _strips[key] = strip;
            }

            strip.AnimateFades = animate;
            var (_, bounds, scaling) = ResolveScreen(strip, display);
            strip.PlaceOn(TrayPlacement.EdgeStrips(bounds, WatchingBorderWindow.ThicknessLogical, scaling)[(int)edge], scaling);
            if (isNew) strip.ShowPassive();
        }
    }

    private WatchingBorderWindow CreateStrip(string key, BorderEdge edge)
    {
        var strip = new WatchingBorderWindow { Edge = edge };
        strip.Closed += (_, _) =>
        {
            if (_strips.TryGetValue(key, out var current) && ReferenceEquals(current, strip))
                _strips.Remove(key);
        };
        strip.Screens.Changed += (_, _) => PostReconcile();
        return strip;
    }

    private void UpdateFullScreenPolling(bool bordersWanted)
    {
        if (!bordersWanted)
        {
            _fullScreenTimer?.Stop();
            return;
        }

        if (_fullScreenTimer is null)
        {
            _fullScreenTimer = new DispatcherTimer { Interval = FullScreenPollInterval };
            _fullScreenTimer.Tick += (_, _) =>
            {
                if (IsFullScreenAppInFront() != _hiddenForFullScreen) Reconcile();
            };
        }

        if (!_fullScreenTimer.IsEnabled) _fullScreenTimer.Start();
    }

    private bool IsFullScreenAppInFront() =>
        _platformSupportsBorder && OperatingSystem.IsWindows() && WatchingPillWin32.IsFullScreenAppInFront();

    private WatchingPillWindow CreateWindow(string key)
    {
        var window = new WatchingPillWindow { StopRequested = _monitor.StopAllAsync };
        window.Closed += (_, _) =>
        {
            if (_windows.TryGetValue(key, out var current) && ReferenceEquals(current, window))
                _windows.Remove(key);
        };
        window.Screens.Changed += (_, _) => PostReconcile();
        return window;
    }

    private static (PixelRect WorkingArea, PixelRect Bounds, double Scaling) ResolveScreen(Window window, DesktopDisplayInfo display)
    {
        var screens = window.Screens.All;
        if (screens.Count == 0)
        {
            var rect = new PixelRect(display.Left, display.Top, display.Width, display.Height);
            return (rect, rect, 1);
        }

        var primary = 0;
        for (var i = 0; i < screens.Count; i++)
        {
            if (screens[i].IsPrimary) { primary = i; break; }
        }

        var index = DesktopViewing.MatchScreen(display, screens.Select(s => s.Bounds).ToList(), primary);
        var screen = screens[index];
        return (screen.WorkingArea, screen.Bounds, screen.Scaling);
    }

    private void ScheduleDeadline(DateTimeOffset? deadline)
    {
        _deadlineTimer?.Dispose();
        _deadlineTimer = null;
        if (deadline is not { } at) return;

        var due = at - _time.GetUtcNow();
        if (due < TimeSpan.Zero) due = TimeSpan.Zero;
        _deadlineTimer = _time.CreateTimer(_ => PostReconcile(), null, due, Timeout.InfiniteTimeSpan);
    }

    private void OnMonitorChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(DesktopViewerMonitor.Viewers) or nameof(DesktopViewerMonitor.ViewingText))
            Reconcile();
    }

    private void OnStopRequested()
    {
        _grace.UserStopped(_monitor.Viewers.Select(v => v.ClientId));
        _dismissImmediately = true;
        try { Reconcile(); }
        finally { _dismissImmediately = false; }
    }

    // Coalesced: a screen change reaches every pill and strip window at once.
    private void PostReconcile()
    {
        if (Interlocked.Exchange(ref _reconcilePosted, 1) == 1) return;
        Dispatcher.UIThread.Post(() =>
        {
            Interlocked.Exchange(ref _reconcilePosted, 0);
            Reconcile();
        });
    }
}

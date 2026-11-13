using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Threading;
using Avalonia;
using Avalonia.Threading;
using Microsoft.Extensions.Logging;
using Remex.Core.Logging;
using Remex.Core.Models;
using Remex.Desktop.ViewModels;
using Remex.Desktop.Views;

namespace Remex.Desktop.Services;

/// <summary>
/// Keeps one <see cref="WatchingPillWindow"/> per streamed display while a phone is viewing this PC
/// (RemEx-vvzv5).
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
    private readonly DesktopViewerMonitor _monitor;
    private readonly DashboardLayoutService _layout;
    private readonly TimeProvider _time;
    private readonly bool _platformSupportsPill;
    private readonly WatchingPillGrace _grace;
    private readonly Dictionary<string, WatchingPillWindow> _windows = new(StringComparer.Ordinal);
    private ITimer? _deadlineTimer;
    private bool _started;
    private bool _dismissImmediately;

    public WatchingPillPresenter(
        DesktopViewerMonitor monitor,
        DashboardLayoutService layout,
        TimeProvider time,
        bool platformSupportsPill)
    {
        _monitor = monitor ?? throw new ArgumentNullException(nameof(monitor));
        _layout = layout ?? throw new ArgumentNullException(nameof(layout));
        _time = time ?? throw new ArgumentNullException(nameof(time));
        _platformSupportsPill = platformSupportsPill;
        _grace = new WatchingPillGrace(time);
    }

    /// <summary>
    /// Whether this platform shows the pill at all. Linux uses the same Avalonia window properties
    /// without the Win32 extras; whether no-activate and stacking hold there is checked on CachyOS
    /// (spike S6), and a failure there turns this off for Linux.
    /// </summary>
    public static bool PlatformSupportsPill => OperatingSystem.IsWindows() || OperatingSystem.IsLinux();

    /// <summary>How many pill windows are open; for tests.</summary>
    internal int WindowCount => _windows.Count;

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
        var displays = DesktopViewing.DisplaysToShow(visible, profile.WatchingIndicatorTrayOnly, _platformSupportsPill);
        var wanted = displays.ToDictionary(DesktopViewing.DisplayKey, StringComparer.Ordinal);

        var immediate = _dismissImmediately || profile.WatchingIndicatorTrayOnly;
        foreach (var key in _windows.Keys.Where(k => !wanted.ContainsKey(k)).ToList())
        {
            var window = _windows[key];
            _windows.Remove(key);
            window.Dismiss(immediate);
        }

        if (wanted.Count == 0) return;

        var text = DesktopViewerMonitor.FormatLine(DesktopViewing.Describe(visible));
        var animate = !SystemMotionPreference.Resolve(
            profile.IsReducedMotion, profile.IsReducedMotionSet, SystemMotionPreference.TryGetOsPrefersReducedMotion());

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
            Place(window, display);
            if (isNew) window.ShowPassive();
        }
    }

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

    private static void Place(WatchingPillWindow window, DesktopDisplayInfo display)
    {
        var screens = window.Screens.All;
        if (screens.Count == 0)
        {
            window.PlaceOn(new PixelRect(display.Left, display.Top, display.Width, display.Height), 1);
            return;
        }

        var primary = 0;
        for (var i = 0; i < screens.Count; i++)
        {
            if (screens[i].IsPrimary) { primary = i; break; }
        }

        var index = DesktopViewing.MatchScreen(display, screens.Select(s => s.Bounds).ToList(), primary);
        var screen = screens[index];
        window.PlaceOn(screen.WorkingArea, screen.Scaling);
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

    private void PostReconcile() => Dispatcher.UIThread.Post(Reconcile);
}

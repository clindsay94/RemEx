using System;
using System.Diagnostics;
using System.Globalization;
using Microsoft.Extensions.Logging;
using Remex.Core.Guards;
using Remex.Core.Logging;
using Remex.Desktop.ViewModels;

namespace Remex.Desktop.Services;

/// <summary>
/// Announces live link moments on the PC (RemEx-d1od5): a hello toast and one Aurora swell when a phone
/// comes back after a long absence, and an opt-in "lock this PC?" toast a minute after the last one leaves.
/// </summary>
/// <remarks>
/// Built at app init beside <see cref="WatchingPillPresenter"/>, so a <c>--minimized</c> logon start still
/// sees every poll. Every poll goes into the tracker whatever the settings say, so turning a setting on
/// does not replay a stale edge.
/// </remarks>
public sealed class PresenceMomentsPresenter
{
    // A wall-clock step this much bigger than the monotonic one is read as a suspend.
    private static readonly TimeSpan SuspendSlack = TimeSpan.FromSeconds(5);

    private readonly PhonePresenceMonitor _monitor;
    private readonly DashboardLayoutService _layout;
    private readonly Func<ShellViewModel> _shell;
    private readonly TimeProvider _time;
    private readonly PresenceMomentTracker _tracker;
    private readonly Stopwatch _monotonic = Stopwatch.StartNew();
    private DateTimeOffset _lastWall;
    private TimeSpan _lastMonotonic;
    private TimeSpan _suspended;
    private bool _started;

    public PresenceMomentsPresenter(
        PhonePresenceMonitor monitor, DashboardLayoutService layout, Func<ShellViewModel> shell, TimeProvider time)
    {
        _monitor = Guard.NotNull(monitor);
        _layout = Guard.NotNull(layout);
        _shell = Guard.NotNull(shell);
        _time = Guard.NotNull(time);
        _lastWall = time.GetUtcNow();
        _tracker = new PresenceMomentTracker(Elapsed);
    }

    /// <summary>Starts listening to the presence poll. Call once, on the UI thread.</summary>
    public void Start()
    {
        if (_started) return;
        _started = true;
        _monitor.Polled += OnPolled;
    }

    /// <summary>
    /// Time since start that keeps counting through sleep. The monotonic clock pauses during a suspend on
    /// some platforms, and the resume gap is what puts the 2 minute quiet back after a wake.
    /// </summary>
    private TimeSpan Elapsed()
    {
        var wall = _time.GetUtcNow();
        var monotonic = _monotonic.Elapsed;
        var missing = (wall - _lastWall) - (monotonic - _lastMonotonic);
        if (missing > SuspendSlack) _suspended += missing;
        _lastWall = wall;
        _lastMonotonic = monotonic;
        return monotonic + _suspended;
    }

    private void OnPolled(object? sender, EventArgs e)
    {
        try
        {
            if (_tracker.Observe(_monitor.State, _monitor.DeviceName) is { } moment)
                Announce(moment);
        }
        catch (Exception ex)
        {
            // A moment is a nicety; the presence dot and the tray carry the real state.
            InMemoryLogSink.Append(LogLevel.Warning, "Presence", "Announcing a phone arrival or departure failed", ex);
        }
    }

    private void Announce(PresenceMoment moment)
    {
        var profile = _layout.CurrentProfile;
        var notifications = NotificationService.Instance;
        var windowVisible = notifications.WindowVisibleProbe?.Invoke() ?? false;
        var strings = LocalizationService.Instance;

        if (moment.Kind == PresenceMomentKind.Arrival)
        {
            if (!profile.ArrivalMomentsEnabled) return;

            var message = moment.DeviceName is { } name
                ? string.Format(CultureInfo.CurrentCulture, strings["PresenceMoment_ArrivalMessage"], name)
                : strings["PresenceMoment_ArrivalMessageGeneric"];
            notifications.Present(NotificationImportance.Outcome, strings["PresenceMoment_ArrivalTitle"], message, windowVisible);

            // Only a visible window has a shell to swell; asking for one otherwise would build it.
            if (windowVisible) _shell().TriggerAuroraSwell();
            return;
        }

        if (!profile.DepartureLockToastEnabled) return;

        // Offers only: a departure never locks the PC on its own.
        var actions = new[]
        {
            new NotificationAction(strings["PresenceMoment_LockAction"], LockPc),
            new NotificationAction(strings["PresenceMoment_RoutineAction"], OpenRoutines),
        };
        notifications.Present(
            NotificationImportance.Outcome,
            strings["PresenceMoment_DepartureTitle"],
            strings["PresenceMoment_DepartureMessage"],
            windowVisible,
            actions);
    }

    private void LockPc() =>
        _shell().Connection.LockCommand.ExecuteAsync(null).FireAndForget("lock the PC from the departure toast");

    private void OpenRoutines()
    {
        App.BringMainWindowToFront();
        _shell().NavigateToRoutines();
    }
}

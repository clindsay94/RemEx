using System;
using Remex.Core.Guards;

namespace Remex.Desktop.Services;

/// <summary>Which edge of phone presence a moment marks (live link, RemEx-d1od5).</summary>
public enum PresenceMomentKind
{
    /// <summary>A phone came back after a long absence.</summary>
    Arrival,

    /// <summary>The last phone has been gone for a minute.</summary>
    Departure
}

/// <summary>One moment worth telling the person at the PC about.</summary>
/// <param name="Kind">Arrival or departure.</param>
/// <param name="DeviceName">The last phone name seen, or null when none was ever known.</param>
public readonly record struct PresenceMoment(PresenceMomentKind Kind, string? DeviceName);

/// <summary>
/// Turns the 3 s presence poll into debounced arrival and departure moments. Pure: the clock is passed in.
/// </summary>
/// <remarks>
/// The poll is level-sampled, so a phone reconnecting can read as absent for a tick or two. Moments are
/// aggregate ("any phone attached"), never per device, and the delays below are what keep a reconnect from
/// reading as a goodbye and a hello.
/// </remarks>
public sealed class PresenceMomentTracker
{
    /// <summary>How long no phone must be attached before a return counts as an arrival.</summary>
    public static readonly TimeSpan ArrivalMinAbsence = TimeSpan.FromMinutes(10);

    /// <summary>How long the last phone must stay gone before the departure moment fires.</summary>
    public static readonly TimeSpan DepartureDelay = TimeSpan.FromSeconds(60);

    /// <summary>Nothing fires this soon after the first observation, or after a resume.</summary>
    public static readonly TimeSpan StartupQuiet = TimeSpan.FromMinutes(2);

    /// <summary>A gap between observations longer than this means the PC slept, so the quiet window re-arms.</summary>
    public static readonly TimeSpan ResumeGap = TimeSpan.FromSeconds(30);

    private readonly Func<TimeSpan> _elapsed;
    private bool _started;
    private TimeSpan _quietUntil;
    private TimeSpan _lastObservation;
    private bool _present;
    private TimeSpan _absentSince;
    private bool _departureArmed;
    private string? _lastName;

    public PresenceMomentTracker(Func<TimeSpan> elapsed)
    {
        _elapsed = Guard.NotNull(elapsed);
    }

    /// <summary>Feeds one poll. Returns the moment it completes, if any.</summary>
    public PresenceMoment? Observe(ShellConnectionState state, string? deviceName)
    {
        var now = _elapsed();

        // HostDown means the session source is not registered yet, not that the phone left. It still
        // proves the poll is ticking, so it counts against the resume gap.
        if (state == ShellConnectionState.HostDown)
        {
            if (_started) _lastObservation = now;
            return null;
        }

        if (!_started)
        {
            _started = true;
            _quietUntil = now + StartupQuiet;
            _absentSince = now;
        }
        else if (now - _lastObservation > ResumeGap)
        {
            _quietUntil = now + StartupQuiet;
        }

        _lastObservation = now;
        var quiet = now < _quietUntil;

        if (state == ShellConnectionState.PhoneAttached)
        {
            // Two phones overlapping during a reconnect publish a null name; keep the last real one.
            if (deviceName is not null) _lastName = deviceName;

            if (_present) return null;
            _present = true;
            _departureArmed = false;
            var absence = now - _absentSince;
            return absence >= ArrivalMinAbsence && !quiet
                ? new PresenceMoment(PresenceMomentKind.Arrival, _lastName)
                : null;
        }

        if (_present)
        {
            _present = false;
            _absentSince = now;
            _departureArmed = true;
        }

        if (!_departureArmed || now - _absentSince < DepartureDelay) return null;

        // Dropped, not deferred: a departure that lands in the quiet window is stale by the time it ends.
        _departureArmed = false;
        return quiet ? null : new PresenceMoment(PresenceMomentKind.Departure, _lastName);
    }
}

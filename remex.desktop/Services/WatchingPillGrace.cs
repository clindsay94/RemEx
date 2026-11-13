using System;
using System.Collections.Generic;
using System.Linq;

namespace Remex.Desktop.Services;

/// <summary>
/// Decides which viewers still get a pill, given the live ones (RemEx-vvzv5). Pure apart from the
/// injected clock, so the grace rules can be tested without a window.
/// </summary>
/// <remarks>
/// <para>
/// A VIEWER THAT DROPS KEEPS ITS PILL FOR <see cref="DefaultGrace"/>, and the hide is cancelled if the
/// same <c>clientId</c> comes back inside it: a phone reconnecting goes through a take-over, which
/// briefly leaves no viewer, and a pill that blinked off and on for that would read as a glitch.
/// </para>
/// <para>
/// A USER STOP SKIPS THE GRACE and hides at once. Those viewers stay hidden until they drain, or for
/// <see cref="StopSuppression"/> at most: if a stream somehow survives its Stop, the pill comes back
/// rather than leaving a stream unannounced.
/// </para>
/// <para>The tray has no grace; only the pill uses this.</para>
/// </remarks>
public sealed class WatchingPillGrace
{
    /// <summary>How long a dropped viewer's pill lingers.</summary>
    public static readonly TimeSpan DefaultGrace = TimeSpan.FromSeconds(2);

    /// <summary>The longest a stopped viewer stays hidden while it is still in the snapshot.</summary>
    public static readonly TimeSpan StopSuppression = TimeSpan.FromSeconds(5);

    private readonly TimeProvider _time;
    private readonly TimeSpan _grace;
    private readonly Dictionary<string, (DesktopViewer Viewer, DateTimeOffset Until)> _lingering = new(StringComparer.Ordinal);
    private readonly Dictionary<string, DateTimeOffset> _stopped = new(StringComparer.Ordinal);
    // Live viewers only. Tracking lingering ones here too would restart an expired grace forever.
    private IReadOnlyList<DesktopViewer> _lastShownLive = [];

    // A stop whose viewer drained before the next Visible call is already out of _stopped by then,
    // and must still not linger.
    private readonly HashSet<string> _stoppedSinceLastVisible = new(StringComparer.Ordinal);

    public WatchingPillGrace(TimeProvider time, TimeSpan? grace = null)
    {
        _time = time ?? throw new ArgumentNullException(nameof(time));
        _grace = grace ?? DefaultGrace;
    }

    /// <summary>The earliest moment <see cref="Visible"/> would answer differently, or null.</summary>
    public DateTimeOffset? NextDeadline =>
        _lingering.Values.Select(v => (DateTimeOffset?)v.Until)
            .Concat(_stopped.Values.Select(v => (DateTimeOffset?)v))
            .Min();

    /// <summary>The viewers that should have a pill now, given the live <paramref name="current"/> ones.</summary>
    public IReadOnlyList<DesktopViewer> Visible(IReadOnlyList<DesktopViewer> current)
    {
        ArgumentNullException.ThrowIfNull(current);
        var now = _time.GetUtcNow();
        var currentIds = new HashSet<string>(current.Select(v => v.ClientId), StringComparer.Ordinal);

        foreach (var id in _lingering.Where(p => p.Value.Until <= now || currentIds.Contains(p.Key)).Select(p => p.Key).ToList())
            _lingering.Remove(id);

        // A stopped viewer that has drained is done; one past its suppression shows again.
        foreach (var id in _stopped.Where(p => p.Value <= now || !currentIds.Contains(p.Key)).Select(p => p.Key).ToList())
            _stopped.Remove(id);

        foreach (var shown in _lastShownLive)
        {
            if (!currentIds.Contains(shown.ClientId) && !_lingering.ContainsKey(shown.ClientId) && !WasStopped(shown.ClientId))
                _lingering[shown.ClientId] = (shown, now + _grace);
        }

        var shownLive = current.Where(v => !_stopped.ContainsKey(v.ClientId)).ToList();
        var visible = shownLive.Concat(_lingering.Values.Select(v => v.Viewer)).ToList();
        _lastShownLive = shownLive;
        _stoppedSinceLastVisible.Clear();
        return visible;
    }

    /// <summary>The user clicked Stop for these viewers: hide them now, with no grace.</summary>
    public void UserStopped(IEnumerable<string> clientIds)
    {
        ArgumentNullException.ThrowIfNull(clientIds);
        var until = _time.GetUtcNow() + StopSuppression;
        foreach (var id in clientIds)
        {
            _stopped[id] = until;
            _stoppedSinceLastVisible.Add(id);
            _lingering.Remove(id);
        }
    }

    private bool WasStopped(string clientId) =>
        _stopped.ContainsKey(clientId) || _stoppedSinceLastVisible.Contains(clientId);
}

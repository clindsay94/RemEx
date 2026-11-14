using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using Microsoft.Extensions.Logging;
using Remex.Core.Models;
using Remex.Desktop.Services;

namespace Remex.Agent.Services.RemoteDesktop;

/// <summary>
/// Singleton registry that enforces the invariant of at most one active
/// <c>StreamFramesAsync</c> loop per <c>clientId</c> at any moment in time.
///
/// When a new <c>/ws/desktop</c> connection arrives for a <c>clientId</c> that
/// already has an active loop, <see cref="TakeOverAsync"/> cancels the prior
/// <see cref="CancellationTokenSource"/> and awaits its drain signal (with a
/// configurable timeout) before returning the new one.
///
/// Thread safety: all public methods are safe to call from any thread.
///
/// It is also the desktop's <see cref="IDesktopViewerSource"/> (RemEx-vvzv5). A session becomes a
/// viewer only when the handler reports a started stream through <see cref="ReportViewing"/>, never at
/// take-over, which runs before the socket is accepted or proven.
/// </summary>
public sealed class DesktopSessionRegistry : IDesktopViewerSource
{
    // Maps clientId → the CTS that is currently active for that client.
    private readonly ConcurrentDictionary<string, CancellationTokenSource> _activeSessions = new();

    // Prefix of the synthetic key a loopback (empty clientId) session is registered under.
    private const string LoopbackKeyPrefix = "__loopback__:";

    // Maps CTS → its drain signal. Keyed by CTS reference so MarkDrained can fire
    // the signal for a superseded session even after it has been evicted from _activeSessions.
    private readonly ConditionalWeakTable<CancellationTokenSource, TaskCompletionSource> _drainSignals = new();

    private readonly ILogger<DesktopSessionRegistry> _logger;

    // Viewers keyed by the session's CTS reference, not clientId, so a superseded session's drain
    // cannot remove the viewer its replacement reported. At most one per clientId.
    private readonly object _viewerGate = new();
    private readonly List<(CancellationTokenSource Cts, DesktopViewer Viewer, bool SupportsStopNotice)> _viewers = [];
    private volatile IReadOnlyList<DesktopViewer> _viewerSnapshot = [];

    private readonly TimeProvider _time;

    // clientId -> when the Stop hold ends. In memory only: a restart forgets every hold.
    private readonly ConcurrentDictionary<string, DateTimeOffset> _stopHolds = new(StringComparer.Ordinal);

    // clientId -> when the peek pause ends. Never lifted early: an in-band Stop lifts the stream hold, not this.
    private readonly ConcurrentDictionary<string, DateTimeOffset> _peekPauses = new(StringComparer.Ordinal);

    private readonly ConditionalWeakTable<CancellationTokenSource, DesktopStopNotice> _stopNotices = new();

    // Clients that have advertised supportsStopNotice this process lifetime, so a later start that
    // carries no capabilities cannot drop a capable phone back onto the held path.
    private readonly ConcurrentDictionary<string, bool> _stopNoticeClients = new(StringComparer.Ordinal);

    /// <summary>How long Stop waits for the handler to deliver the in-band notice before cancelling.</summary>
    public static readonly TimeSpan StopNoticeTimeout = TimeSpan.FromSeconds(1);

    // The capture target is host-wide and outlives sessions, so a start that names none keeps this one.
    private readonly object _targetGate = new();
    private DesktopCaptureTarget? _lastReportedTarget;

    /// <summary>
    /// How long a Stop from the PC refuses the new streams of a phone that was not told in-band. Such a
    /// phone retries any dropped stream by itself, so without the hold Stop is undone a few seconds later.
    /// </summary>
    public static readonly TimeSpan StopHold = TimeSpan.FromSeconds(60);

    /// <summary>How long a Stop from the PC refuses live peeks from that phone (RemEx-xxz5f).</summary>
    public static readonly TimeSpan PeekPause = TimeSpan.FromSeconds(60);

    /// <inheritdoc />
    public event Action? Changed;

    public DesktopSessionRegistry(ILogger<DesktopSessionRegistry> logger, TimeProvider? timeProvider = null)
    {
        _logger = logger;
        _time = timeProvider ?? TimeProvider.System;
    }

    /// <summary>
    /// Registers a new session for <paramref name="clientId"/>, cancels any prior
    /// session for the same key, and awaits its drain (bounded by <paramref name="drainTimeout"/>).
    ///
    /// Returns a fresh <see cref="CancellationTokenSource"/> linked to <paramref name="ct"/>.
    /// The caller is responsible for passing this CTS's <see cref="CancellationTokenSource.Token"/>
    /// to the handler loop and for calling <see cref="MarkDrained"/> in a <c>finally</c> block.
    /// </summary>
    public async Task<CancellationTokenSource> TakeOverAsync(
        string clientId,
        TimeSpan drainTimeout,
        CancellationToken ct)
    {
        // Empty clientId arises from loopback/in-process connections. Assign a unique
        // synthetic key so multiple concurrent loopback sessions don't cancel each other.
        var registryKey = string.IsNullOrEmpty(clientId)
            ? $"{LoopbackKeyPrefix}{Guid.NewGuid()}"
            : clientId;

        var newCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var newDrain = new TaskCompletionSource();
        _drainSignals.Add(newCts, newDrain);
        _stopNotices.Add(newCts, new DesktopStopNotice());

        // Snapshot the old CTS, then atomically replace it.
        _activeSessions.TryGetValue(registryKey, out var priorCts);
        _activeSessions[registryKey] = newCts;

        if (priorCts is not null && RemoveViewer(priorCts))
            RaiseChanged();

        if (priorCts is not null && !ReferenceEquals(priorCts, newCts))
        {
            _logger.LogInformation(
                "Taking over desktop session for clientId={ClientIdPrefix}; cancelling prior loop.",
                RedactKey(registryKey));

            try { await priorCts.CancelAsync(); }
            catch (Exception ex) { _logger.LogWarning(ex, "Prior CTS cancel threw."); }

            // Wait for the prior session's handler to call MarkDrained.
            if (_drainSignals.TryGetValue(priorCts, out var priorDrain))
            {
                var drainTask = priorDrain.Task;
                var timeoutTask = Task.Delay(drainTimeout, ct);
                var winner = await Task.WhenAny(drainTask, timeoutTask);

                if (!ReferenceEquals(winner, drainTask))
                {
                    _logger.LogWarning(
                        "Prior session for clientId={ClientIdPrefix} did not drain within {TimeoutMs}ms; proceeding anyway.",
                        RedactKey(registryKey),
                        (int)drainTimeout.TotalMilliseconds);
                }
            }

            // Dispose the superseded CTS now that we're done waiting.
            try { priorCts.Dispose(); }
            catch { /* best effort */ }
        }

        return newCts;
    }

    /// <summary>
    /// Cancels the streaming loop for a client whose pairing has been revoked (RemEx-6nkht).
    /// Returns true when there was one to cancel.
    /// </summary>
    /// <remarks>See <see cref="CancelRegisteredSessionAsync"/>, which this shares with <see cref="StopViewerAsync"/>.</remarks>
    public Task<bool> CancelSessionsForAsync(string clientId) =>
        CancelRegisteredSessionAsync(clientId, "pairing revoked");

    /// <summary>
    /// Ends one phone's screen stream because the user clicked Stop on the PC (RemEx-vvzv5). The
    /// pairing and the <c>/ws</c> session are untouched, and the viewer leaves <see cref="Snapshot"/>
    /// when the loop drains, not here.
    /// </summary>
    /// <remarks>
    /// <para>
    /// A streaming session is told in-band first (<see cref="DesktopStopNotice"/>), and gets up to
    /// <see cref="StopNoticeTimeout"/> to end by itself before the cancel below, which stays as the fallback.
    /// </para>
    /// <para>
    /// The <see cref="StopHold"/> is set before anything else, so a reconnect racing this is refused,
    /// and lifted only when the viewer advertised <c>supportsStopNotice</c> AND the notice was delivered:
    /// that phone will not retry, and its user's own Start right after must work. Any other phone keeps
    /// the hold, because it retries a dropped stream on its own.
    /// </para>
    /// </remarks>
    public async Task<bool> StopViewerAsync(string clientId)
    {
        if (string.IsNullOrWhiteSpace(clientId)) return false;

        var now = _time.GetUtcNow();
        var until = now + StopHold;
        _stopHolds[clientId] = until;
        _peekPauses[clientId] = now + PeekPause;

        var stoppedInBand = false;
        if (_activeSessions.TryGetValue(clientId, out var cts)
            && _stopNotices.TryGetValue(cts, out var notice)
            && notice.IsListening)
        {
            // Read before the request: the row leaves with the drain the request causes.
            var capable = ViewerSupportsStopNotice(cts);
            await notice.RequestAsync();
            if (_drainSignals.TryGetValue(cts, out var drain))
                await Task.WhenAny(drain.Task, Task.Delay(StopNoticeTimeout, _time));

            stoppedInBand = notice.Delivered;
            if (stoppedInBand && capable)
                _stopHolds.TryRemove(new KeyValuePair<string, DateTimeOffset>(clientId, until));
        }

        var cancelled = await CancelRegisteredSessionAsync(clientId, "stopped from the PC");
        return stoppedInBand || cancelled;
    }

    /// <summary>The in-band Stop for the session owning <paramref name="ownedCts"/>; the handler listens on it.</summary>
    public DesktopStopNotice StopNoticeFor(CancellationTokenSource ownedCts)
    {
        ArgumentNullException.ThrowIfNull(ownedCts);
        return _stopNotices.GetValue(ownedCts, _ => new DesktopStopNotice());
    }

    // A session that never reported viewing is treated as one that would retry.
    private bool ViewerSupportsStopNotice(CancellationTokenSource cts)
    {
        lock (_viewerGate)
        {
            foreach (var entry in _viewers)
            {
                if (ReferenceEquals(entry.Cts, cts)) return entry.SupportsStopNotice;
            }
        }

        return false;
    }

    /// <summary>
    /// Whether a new <c>/ws/desktop</c> stream from this client must be refused because the PC user
    /// stopped it less than <see cref="StopHold"/> ago. Loopback is never held.
    /// </summary>
    public bool RefusesStream(string clientId, bool isLoopback)
    {
        if (isLoopback || string.IsNullOrWhiteSpace(clientId)) return false;
        if (!_stopHolds.TryGetValue(clientId, out var until)) return false;
        if (_time.GetUtcNow() < until) return true;

        _stopHolds.TryRemove(new KeyValuePair<string, DateTimeOffset>(clientId, until));
        return false;
    }

    /// <summary>
    /// Whether a live peek from this phone must be answered <c>held</c>: its stream is refused, or the
    /// PC user pressed Stop for it less than <see cref="PeekPause"/> ago (RemEx-xxz5f).
    /// </summary>
    public bool RefusesPeek(string clientId)
    {
        if (string.IsNullOrWhiteSpace(clientId)) return false;
        if (RefusesStream(clientId, isLoopback: false)) return true;
        if (!_peekPauses.TryGetValue(clientId, out var until)) return false;
        if (_time.GetUtcNow() < until) return true;

        _peekPauses.TryRemove(new KeyValuePair<string, DateTimeOffset>(clientId, until));
        return false;
    }

    /// <summary>Cancels the loop currently registered for <paramref name="clientId"/>.</summary>
    /// <remarks>
    /// <para>
    /// CANCEL, NOT ABORT, and that difference is the whole reason this lives here rather than being
    /// done to the socket from outside. <see cref="TakeOverAsync"/>'s contract is that a loop ends by
    /// its token and then calls <see cref="MarkDrained"/> in a <c>finally</c>; killing the socket
    /// underneath it would end the loop through an exception path instead, leaving the capture
    /// session to be torn down by whatever unwinding happened to run. Cancelling uses the drain the
    /// handler already implements.
    /// </para>
    /// <para>
    /// NOT REMOVED FROM <c>_activeSessions</c> HERE. The loop's own <see cref="MarkDrained"/> does
    /// that, and only when it is still the registered CTS — removing it here would let a reconnect
    /// racing the revocation register a fresh session that the draining old one then evicts.
    /// </para>
    /// <para>
    /// A revoked client cannot reconnect: <c>/ws/desktop</c> checks <c>IsClientPaired</c> before it
    /// reaches <see cref="TakeOverAsync"/>. This closes the window where it is already inside.
    /// </para>
    /// <para>
    /// <c>CancelAsync</c>, NOT <c>Cancel</c>, AND IT IS LOAD-BEARING RATHER THAN STYLISTIC. <c>Cancel</c>
    /// runs every token registration INLINE and does not return until they have all finished — so this
    /// method would not yield a Task until the streaming teardown was already complete, and
    /// <c>PairedDeviceDisconnector</c>'s drain budget would be applied to something that had by then
    /// finished. Swapping it back would silently un-bound that wait while leaving the code that bounds
    /// it in place and looking correct: a wedged capture teardown would hang the confirmation with a
    /// timeout sitting right there (review). It also matches <see cref="TakeOverAsync"/> sixty lines
    /// above, which uses it for the inline-callback reason.
    /// </para>
    /// </remarks>
    private async Task<bool> CancelRegisteredSessionAsync(string clientId, string reason)
    {
        // A blank id is loopback, which is keyed synthetically and has no pairing to revoke.
        if (string.IsNullOrWhiteSpace(clientId)) return false;
        if (!_activeSessions.TryGetValue(clientId, out var cts)) return false;

        _logger.LogInformation(
            "Cancelling desktop session for clientId={ClientIdPrefix}: {Reason}.",
            RedactKey(clientId),
            reason);

        // A handler that has finished can dispose its CTS between the lookup and here — the `using
        // var sessionCts` in the /ws/desktop delegate disposes AFTER its finally calls MarkDrained,
        // so there is a real window where the entry is gone but this reference is not.
        try { await cts.CancelAsync(); }
        catch (ObjectDisposedException) { return false; }

        return true;
    }

    /// <summary>
    /// Signals that the session associated with <paramref name="ownedCts"/> has finished
    /// draining, and removes it from the active session registry.
    ///
    /// Must be called from the handler's <c>finally</c> block, passing the same
    /// <see cref="CancellationTokenSource"/> returned by <see cref="TakeOverAsync"/>.
    /// </summary>
    public void MarkDrained(string clientId, CancellationTokenSource ownedCts)
    {
        // Fire the drain signal so any concurrent TakeOverAsync can proceed.
        if (_drainSignals.TryGetValue(ownedCts, out var signal))
            signal.TrySetResult();

        // Remove from the active map only if this CTS is still the registered one.
        // A newer TakeOver may have already replaced it. The key+value TryRemove makes that
        // check-and-remove one atomic step (CTS does not override Equals, so the value match is by
        // reference).
        if (!string.IsNullOrEmpty(clientId))
        {
            _activeSessions.TryRemove(new KeyValuePair<string, CancellationTokenSource>(clientId, ownedCts));
        }
        else
        {
            // Loopback: the synthetic key is not known at the call site, so find this CTS's own entry.
            // This used to be skipped, which left every loopback session's entry — and the CTS it
            // references — in the map for the life of the process (perf audit P3-41). Loopback sessions
            // are rare and the map holds one entry per live session, so the scan is trivial.
            foreach (var entry in _activeSessions)
            {
                if (ReferenceEquals(entry.Value, ownedCts) &&
                    entry.Key.StartsWith(LoopbackKeyPrefix, StringComparison.Ordinal))
                {
                    _activeSessions.TryRemove(entry);
                    break;
                }
            }
        }

        // After the drain signal and the removal, so a subscriber can never delay a take-over.
        if (RemoveViewer(ownedCts))
            RaiseChanged();
    }

    /// <summary>
    /// Records that the session owning <paramref name="ownedCts"/> has started streaming (or switched
    /// target), so the PC can show it is being watched (RemEx-vvzv5).
    /// </summary>
    /// <remarks>
    /// Ignored for a blank id and for a session that is no longer the one registered for that client,
    /// so a superseded loop cannot re-add itself. The capture target is host-wide, not per session
    /// (one phone's switch moves every stream), so the reported target applies to every viewer.
    /// <paramref name="supportsStopNotice"/> is the session's <c>supportsStopNotice</c>; once a client
    /// has advertised it, it counts for that client's later sessions too.
    /// </remarks>
    public void ReportViewing(
        CancellationTokenSource ownedCts, string clientId, string? deviceName,
        DesktopCaptureMode captureMode, IReadOnlyList<DesktopDisplayInfo> displays,
        bool supportsStopNotice = false)
    {
        ArgumentNullException.ThrowIfNull(ownedCts);
        ArgumentNullException.ThrowIfNull(displays);
        if (string.IsNullOrWhiteSpace(clientId)) return;

        if (supportsStopNotice) _stopNoticeClients[clientId] = true;
        else supportsStopNotice = _stopNoticeClients.ContainsKey(clientId);

        var displaysCopy = displays.ToArray();
        bool changed;
        lock (_viewerGate)
        {
            // Checked under the gate: TakeOverAsync replaces the CTS before it removes the prior
            // viewer under this same gate, so a stale report either sees the new CTS here or is
            // removed straight after.
            if (!_activeSessions.TryGetValue(clientId, out var registered) || !ReferenceEquals(registered, ownedCts))
                return;

            var before = _viewerSnapshot;
            _viewers.RemoveAll(v => string.Equals(v.Viewer.ClientId, clientId, StringComparison.Ordinal)
                                    && !ReferenceEquals(v.Cts, ownedCts));

            var index = _viewers.FindIndex(v => ReferenceEquals(v.Cts, ownedCts));
            var viewer = new DesktopViewer(clientId, deviceName, captureMode, displaysCopy);
            if (index >= 0) _viewers[index] = (ownedCts, viewer, supportsStopNotice);
            else _viewers.Add((ownedCts, viewer, supportsStopNotice));

            for (var i = 0; i < _viewers.Count; i++)
                _viewers[i] = _viewers[i] with { Viewer = _viewers[i].Viewer with { CaptureMode = captureMode, Displays = displaysCopy } };

            PublishSnapshotLocked();
            changed = !DesktopViewing.SameViewers(before, _viewerSnapshot);
        }

        if (changed) RaiseChanged();
    }

    /// <summary>
    /// The target a stream is really capturing, for the indicator. An explicit target is remembered for
    /// the life of the process; null (a start that named none, such as the phone's input-path recovery)
    /// means "unchanged" and gives the last one, or null (the whole desktop) when there was none.
    /// </summary>
    /// <remarks>
    /// Null used to mean every display, while capture kept the earlier monitor, so a reconnect lit a
    /// pill on a screen nobody was watching (RemEx-vvzv5).
    /// </remarks>
    public DesktopCaptureTarget? ResolveReportedTarget(DesktopCaptureTarget? reported)
    {
        lock (_targetGate)
        {
            if (reported is not null) _lastReportedTarget = reported;
            return _lastReportedTarget;
        }
    }

    /// <inheritdoc />
    public IReadOnlyList<DesktopViewer> Snapshot() => _viewerSnapshot;

    private bool RemoveViewer(CancellationTokenSource cts)
    {
        lock (_viewerGate)
        {
            if (_viewers.RemoveAll(v => ReferenceEquals(v.Cts, cts)) == 0) return false;
            PublishSnapshotLocked();
            return true;
        }
    }

    private void PublishSnapshotLocked() =>
        _viewerSnapshot = _viewers.Select(v => v.Viewer).ToArray();

    // Never under the gate, and each subscriber isolated: a throwing UI handler must not break a
    // drain or a take-over.
    private void RaiseChanged()
    {
        var handlers = Changed;
        if (handlers is null) return;
        foreach (var handler in handlers.GetInvocationList())
        {
            try { ((Action)handler)(); }
            catch (Exception ex) { _logger.LogWarning(ex, "A desktop viewer subscriber threw; ignoring it."); }
        }
    }

    /// <summary>Number of registered sessions; for tests (P3-41).</summary>
    internal int ActiveSessionCount => _activeSessions.Count;

    private static string RedactKey(string key)
    {
        if (key.StartsWith(LoopbackKeyPrefix, StringComparison.Ordinal))
            return "<loopback>";
        return key.Length > 8 ? key[..8] + "..." : key;
    }
}

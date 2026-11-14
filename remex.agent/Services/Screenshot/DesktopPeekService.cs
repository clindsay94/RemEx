using Microsoft.Extensions.Logging;
using Remex.Agent.Services.RemoteDesktop;
using Remex.Agent.Services.Routines;
using Remex.Core.Guards;
using Remex.Core.Messages;
using Remex.Core.Models;
using Remex.Core.Services;
using Remex.Core.Validation;
using Remex.Desktop.Services;

namespace Remex.Agent.Services.Screenshot;

/// <summary>
/// Answers <c>desktop_peek_request</c> with one small JPEG of the screen (RemEx-xxz5f).
/// </summary>
/// <remarks>
/// <para>
/// Captures through the screenshot path only. It never enters <see cref="DesktopSessionRegistry"/>'s
/// viewers, never takes a stream over and never touches the session guard, so a peek cannot evict or
/// slow a real remote-desktop stream. It also never moves the capture target: a peek shows whatever
/// display the shared capture service is on.
/// </para>
/// <para>
/// Nothing is captured while the phone is held by a Stop, while the PC is locked, while the display is
/// off, or while any stream is live. Those answer <c>held</c>, <c>locked</c>, <c>unavailable</c> and
/// <c>busy</c> without a capture call.
/// </para>
/// </remarks>
public sealed class DesktopPeekService : IDesktopPeekSource, IDisposable
{
    /// <summary>How long the tray keeps its peek dot after the last answered peek.</summary>
    public static readonly TimeSpan PeekingLinger = TimeSpan.FromSeconds(5);

    private static readonly TimeSpan MinInterval = TimeSpan.FromMilliseconds(DesktopPeekValidation.MinRequestIntervalMs);

    private readonly IScreenshotService _screenshots;
    private readonly IScreenCaptureService _capture;
    private readonly ISessionLockProbe _lockProbe;
    private readonly DesktopSessionRegistry _sessions;
    private readonly ILogger<DesktopPeekService> _logger;
    private readonly TimeProvider _time;

    private readonly object _gate = new();
    private readonly Dictionary<string, DateTimeOffset> _lastRequest = new(StringComparer.Ordinal);
    private Task<DesktopPeekImage?>? _inFlight;
    private DateTimeOffset _lastOk;
    private bool _isPeeking;
    private ITimer? _lingerTimer;
    private bool _disposed;

    /// <inheritdoc />
    public event Action? Changed;

    public DesktopPeekService(
        IScreenshotService screenshots,
        IScreenCaptureService capture,
        ISessionLockProbe lockProbe,
        DesktopSessionRegistry sessions,
        ILogger<DesktopPeekService> logger,
        TimeProvider? timeProvider = null)
    {
        _screenshots = Guard.NotNull(screenshots);
        _capture = Guard.NotNull(capture);
        _lockProbe = Guard.NotNull(lockProbe);
        _sessions = Guard.NotNull(sessions);
        _logger = Guard.NotNull(logger);
        _time = timeProvider ?? TimeProvider.System;
    }

    /// <inheritdoc />
    public bool IsPeeking
    {
        get
        {
            lock (_gate) return _isPeeking;
        }
    }

    /// <summary>
    /// Answers one peek from a proven, non-loopback session. A second request from the same phone
    /// inside <see cref="DesktopPeekValidation.MinRequestIntervalMs"/> gets no reply at all.
    /// </summary>
    public async Task HandleAsync(
        string clientId,
        DesktopPeekRequest request,
        string? correlationId,
        Func<RemexMessage, Task> reply,
        CancellationToken ct)
    {
        Guard.NotNull(clientId);
        Guard.NotNull(request);
        Guard.NotNull(reply);
        if (!DesktopPeekValidation.IsValidRequest(request)) return;

        if (!TryAdmit(clientId)) return;

        var response = await AnswerAsync(clientId, request.MaxWidth, ct);
        await reply(new RemexMessage
        {
            Type = MessageTypes.DesktopPeekResponse,
            CorrelationId = correlationId,
            DesktopPeekResponse = response,
        });

        if (response.State == DesktopPeekValidation.StateOk) MarkPeeked();
    }

    private bool TryAdmit(string clientId)
    {
        var now = _time.GetUtcNow();
        lock (_gate)
        {
            if (_lastRequest.TryGetValue(clientId, out var last) && now - last < MinInterval) return false;
            _lastRequest[clientId] = now;
            return true;
        }
    }

    private async Task<DesktopPeekResponse> AnswerAsync(string clientId, int maxWidth, CancellationToken ct)
    {
        if (_sessions.RefusesPeek(clientId)) return Empty(DesktopPeekValidation.StateHeld);
        if (_lockProbe.IsLocked()) return Empty(DesktopPeekValidation.StateLocked);
        if (_capture.IsDisplayPoweredOff) return Empty(DesktopPeekValidation.StateUnavailable);
        if (_sessions.Snapshot().Count > 0) return Empty(DesktopPeekValidation.StateBusy);

        DesktopPeekImage? image;
        try
        {
            image = await CaptureSharedAsync(maxWidth).WaitAsync(ct);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Live peek capture failed.");
            return Empty(DesktopPeekValidation.StateUnavailable);
        }

        if (image is null || image.Jpeg.Length == 0 || image.Jpeg.Length > DesktopPeekValidation.MaxJpegBytes)
            return Empty(DesktopPeekValidation.StateUnavailable);

        return new DesktopPeekResponse
        {
            State = DesktopPeekValidation.StateOk,
            JpegBase64 = Convert.ToBase64String(image.Jpeg),
            Width = image.Width,
            Height = image.Height,
        };
    }

    // Two phones peeking at once share one capture rather than queueing two.
    private Task<DesktopPeekImage?> CaptureSharedAsync(int maxWidth)
    {
        lock (_gate)
        {
            if (_inFlight is { IsCompleted: false } running) return running;
            _inFlight = Task.Run(() => CaptureTimedAsync(maxWidth));
            return _inFlight;
        }
    }

    private async Task<DesktopPeekImage?> CaptureTimedAsync(int maxWidth)
    {
        var started = _time.GetTimestamp();
        var image = await _screenshots.CapturePeekAsync(maxWidth, CancellationToken.None);
        _logger.LogDebug(
            "Live peek captured and encoded in {ElapsedMs:F1} ms ({Bytes} bytes).",
            _time.GetElapsedTime(started).TotalMilliseconds,
            image?.Jpeg.Length ?? 0);
        return image;
    }

    private void MarkPeeked()
    {
        bool raise;
        lock (_gate)
        {
            if (_disposed) return;
            _lastOk = _time.GetUtcNow();
            raise = !_isPeeking;
            _isPeeking = true;
            if (_lingerTimer is null)
                _lingerTimer = _time.CreateTimer(_ => OnLingerElapsed(), null, PeekingLinger, Timeout.InfiniteTimeSpan);
            else
                _lingerTimer.Change(PeekingLinger, Timeout.InfiniteTimeSpan);
        }

        if (raise) Changed?.Invoke();
    }

    private void OnLingerElapsed()
    {
        bool raise;
        lock (_gate)
        {
            if (!_isPeeking) return;
            var remaining = PeekingLinger - (_time.GetUtcNow() - _lastOk);
            // A timer tick that raced a fresh ok must not clear the dot early.
            if (remaining > TimeSpan.Zero)
            {
                _lingerTimer?.Change(remaining, Timeout.InfiniteTimeSpan);
                return;
            }

            _isPeeking = false;
            raise = true;
        }

        if (raise) Changed?.Invoke();
    }

    private static DesktopPeekResponse Empty(string state) => new() { State = state };

    /// <inheritdoc />
    public void Dispose()
    {
        ITimer? timer;
        lock (_gate)
        {
            _disposed = true;
            timer = _lingerTimer;
            _lingerTimer = null;
        }

        timer?.Dispose();
    }
}

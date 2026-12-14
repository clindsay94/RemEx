using Remex.Core.Services.PhoneScreen;

namespace Remex.Desktop.Tests.Fakes;

/// <summary>Records what the phone window asks of the host and lets a test play the host's side.</summary>
internal sealed class FakePhoneScreenService : IPhoneScreenService
{
    public static readonly PhoneScreenPhone PhoneA = new("phone-a", "Pixel A");
    public static readonly PhoneScreenPhone PhoneB = new("phone-b", "Pixel B");

    public List<PhoneScreenPhone> Phones { get; } = [PhoneA];

    public List<(string ClientId, PhoneScreenPreset Preset, string? OfferId)> Requests { get; } = [];

    public List<string> Stops { get; } = [];

    public List<(int Fps, int BitrateKbps)> Tunes { get; } = [];

    public int KeyframeRequests { get; private set; }

    public List<PhoneScreenInput> Inputs { get; } = [];

    /// <summary>What <see cref="SendInput"/> answers; the input is recorded whatever it is.</summary>
    public PhoneScreenInputResult InputResult { get; set; } = PhoneScreenInputResult.Queued;

    public Exception? RequestFailure { get; set; }

    public bool DecoderAvailable { get; set; } = true;

    public PhoneScreenSessionState State { get; private set; } = Idle(true);

    public event EventHandler<PhoneScreenSessionState>? StateChanged;

    public event EventHandler<PhoneScreenFrame>? FrameReady;

    public event EventHandler<PhoneScreenOffer>? OfferReceived;

    public int StateChangedSubscribers => StateChanged?.GetInvocationList().Length ?? 0;

    public IReadOnlyList<PhoneScreenPhone> AvailablePhones() => Phones.ToList();

    public Task RequestAsync(string clientId, PhoneScreenPreset preset, string? inReplyToOfferId, CancellationToken cancellationToken)
    {
        Requests.Add((clientId, preset, inReplyToOfferId));
        if (RequestFailure is not null)
            throw RequestFailure;

        SetPhase(PhoneScreenPhase.Requesting, clientId);
        return Task.CompletedTask;
    }

    public Task StopAsync(string reason)
    {
        Stops.Add(reason);
        Publish(State with { Phase = PhoneScreenPhase.Ended, EndReason = reason });
        return Task.CompletedTask;
    }

    public void Tune(int fps, int bitrateKbps) => Tunes.Add((fps, bitrateKbps));

    public void RequestKeyframe() => KeyframeRequests++;

    public PhoneScreenInputResult SendInput(PhoneScreenInput input)
    {
        Inputs.Add(input);
        return InputResult;
    }

    public void SetPhase(PhoneScreenPhase phase, string? clientId = null, string? endReason = null, int width = 1080, int height = 2400)
    {
        var id = clientId ?? State.ClientId ?? PhoneA.ClientId;
        Publish(new PhoneScreenSessionState(
            phase, id, id, "session-1", endReason, width, height, 0, "screen", DecoderAvailable));
    }

    /// <summary>The phone's latest capability report for the running session.</summary>
    public void SetControl(bool control, bool typing = true, string? blockedReason = null) =>
        Publish(State with
        {
            ControlAvailable = control,
            TypingAvailable = control && typing,
            ControlBlockedReason = control ? null : blockedReason,
        });

    public void Publish(PhoneScreenSessionState state)
    {
        State = state;
        StateChanged?.Invoke(this, state);
    }

    /// <summary>Raises a 2×2 frame whose first byte is <paramref name="marker"/>.</summary>
    public void RaiseFrame(byte marker, long sequence = 1)
    {
        var pixels = new byte[2 * 2 * 4];
        pixels[0] = marker;
        FrameReady?.Invoke(this, new PhoneScreenFrame(2, 2, 8, pixels, sequence));
    }

    /// <summary>Raises a blank frame of the given size.</summary>
    public void RaiseFrame(int width, int height, long sequence = 1) =>
        FrameReady?.Invoke(this, new PhoneScreenFrame(width, height, width * 4, new byte[width * height * 4], sequence));

    public void RaiseOffer(PhoneScreenOffer offer) => OfferReceived?.Invoke(this, offer);

    private static PhoneScreenSessionState Idle(bool decoder) =>
        new(PhoneScreenPhase.Idle, null, null, null, null, 0, 0, 0, "screen", decoder);
}

/// <summary>A clock a test moves by hand; its timers fire as it passes their due time.</summary>
internal sealed class ManualTimeProvider : TimeProvider
{
    private readonly List<ManualTimer> _timers = [];
    private DateTimeOffset _now = new(2026, 12, 9, 12, 0, 0, TimeSpan.Zero);

    public override DateTimeOffset GetUtcNow() => _now;

    public int ActiveTimers => _timers.Count(t => t.Due is not null);

    public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
    {
        var timer = new ManualTimer(this, callback, state);
        _timers.Add(timer);
        timer.Change(dueTime, period);
        return timer;
    }

    public void Advance(TimeSpan by)
    {
        var target = _now + by;
        while (true)
        {
            var next = _timers.Where(t => t.Due is { } due && due <= target).MinBy(t => t.Due);
            if (next is null)
                break;

            _now = next.Due!.Value;
            next.Fire();
        }

        _now = target;
    }

    private sealed class ManualTimer(ManualTimeProvider owner, TimerCallback callback, object? state) : ITimer
    {
        private TimeSpan _period = Timeout.InfiniteTimeSpan;

        public DateTimeOffset? Due { get; private set; }

        public bool Change(TimeSpan dueTime, TimeSpan period)
        {
            _period = period;
            Due = dueTime == Timeout.InfiniteTimeSpan ? null : owner._now + dueTime;
            return true;
        }

        public void Fire()
        {
            Due = _period == Timeout.InfiniteTimeSpan || _period == TimeSpan.Zero ? null : Due + _period;
            callback(state);
        }

        public void Dispose()
        {
            Due = null;
            owner._timers.Remove(this);
        }

        public ValueTask DisposeAsync()
        {
            Dispose();
            return ValueTask.CompletedTask;
        }
    }
}

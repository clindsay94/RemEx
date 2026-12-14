using System.Net.WebSockets;
using Microsoft.Extensions.Logging;
using Remex.Agent.Services.FileTransfer;
using Remex.Agent.Services.Security;
using Remex.Agent.Services.Video;
using Remex.Core.Guards;
using Remex.Core.Messages;
using Remex.Core.Messages.PhoneScreen;
using Remex.Core.Models;
using Remex.Core.Services.PhoneScreen;
using Remex.Core.Validation;
using Remex.Desktop.Services;

namespace Remex.Agent.Services.PhoneScreen;

/// <summary>
/// The PC side of a phone screen session (RemEx-lycq5, spec §3 and the cross-unit contract in
/// docs/PLAN-PHONE-WINDOW-PHASE-1.md): asks down the phone's <c>/ws</c>, reads its <c>/ws/phone-screen</c>
/// uplink, and decodes what arrives.
/// </summary>
/// <remarks>
/// <para>
/// ONE SESSION PER PC. A second <see cref="RequestAsync"/> ends the first with <c>replaced</c>, and an offer that
/// arrives while one is running is dropped.
/// </para>
/// <para>
/// THE UPLINK IS ADMITTED BEFORE IT GETS HERE (<c>HostBootstrapper.AdmitUplinkAsync</c>: no loopback, a paired
/// id, proof of possession, then the token), and <see cref="RunUplinkAsync"/> still refuses one that is not for
/// the session in progress. Everything read from it goes through <see cref="PhoneScreenValidation"/> and
/// <see cref="PhoneFrameEnvelope.TryRead"/>.
/// </para>
/// </remarks>
public sealed class PhoneScreenSessionService : IPhoneScreenService, IDisposable
{
    internal const int MaxTextBytes = 16 * 1024;
    internal const int MaxBinaryBytes = PhoneFrameEnvelope.HeaderSize + PhoneFrameEnvelope.MaxPayloadBytes;
    internal const long KeyframeIntervalMs = 1_000;
    internal const int InputQueueCapacity = 32, InputMaxAgeMs = 750, ScrollIntervalMs = 50;
    private const int InputBurst = 20;
    private const double InputTokensPerMs = 60 / 1000.0;
    private const int InitialReceiveBytes = 64 * 1024;

    /// <summary>A close or stop must not hold the UI's "close window" for long (plan J2: sharing ends within 2 s).</summary>
    private static readonly TimeSpan GoodbyeTimeout = TimeSpan.FromSeconds(2);

    /// <summary>The host's own end codes (contract table, <c>EndReason</c>).</summary>
    internal static class EndReasons
    {
        public const string Timeout = "timeout";
        public const string Disconnected = "disconnected";
        public const string NotConnected = "not_connected";
        public const string DecoderMissing = "decoder_missing";
        public const string DecoderFailed = "decoder_failed";
        public const string Protocol = "protocol";
        public const string Replaced = "replaced";

        /// <summary>The phone has no <c>supportsPhoneScreen</c>; the same words as the phone's own reason.</summary>
        public const string Unsupported = PhoneScreenResponseReasons.Unsupported;

        /// <summary>The caller cancelled <see cref="RequestAsync"/>.</summary>
        public const string Closed = "closed";
    }

    private readonly ILogger<PhoneScreenSessionService> _logger;
    private readonly PhoneScreenRelay _relay;
    private readonly PhoneScreenOfferRegistry _tokens;
    private readonly ClientSessionRegistry _sessions;
    private readonly IPairedDeviceSource _devices;
    private readonly Func<IH264Decoder> _decoderFactory;
    private readonly Func<long> _nowMs;
    private readonly Lazy<bool> _decoderProbe;
    private readonly Lock _gate = new();
    private readonly Lock _raiseGate = new();

    private Session? _current;
    private PhoneScreenSessionState? _state;
    private long _stateVersion;
    private long _raisedVersion;

    public PhoneScreenSessionService(
        ILogger<PhoneScreenSessionService> logger,
        PhoneScreenRelay relay,
        PhoneScreenOfferRegistry tokens,
        ClientSessionRegistry sessions,
        IPairedDeviceSource devices,
        Func<IH264Decoder> decoderFactory)
        : this(logger, relay, tokens, sessions, devices, decoderFactory, static () => Environment.TickCount64)
    {
    }

    /// <summary>Test seam for the clock the keyframe limit reads.</summary>
    internal PhoneScreenSessionService(
        ILogger<PhoneScreenSessionService> logger,
        PhoneScreenRelay relay,
        PhoneScreenOfferRegistry tokens,
        ClientSessionRegistry sessions,
        IPairedDeviceSource devices,
        Func<IH264Decoder> decoderFactory,
        Func<long> nowMs)
    {
        _logger = Guard.NotNull(logger);
        _relay = Guard.NotNull(relay);
        _tokens = Guard.NotNull(tokens);
        _sessions = Guard.NotNull(sessions);
        _devices = Guard.NotNull(devices);
        _decoderFactory = Guard.NotNull(decoderFactory);
        _nowMs = Guard.NotNull(nowMs);
        _decoderProbe = new Lazy<bool>(ProbeDecoder);

        _relay.ResponseReceived += OnResponse;
        _relay.StateReceived += OnState;
        _relay.OfferReceived += OnOffer;
        _sessions.ProvenSessionChanged += OnProvenSessionChanged;
    }

    /// <summary>How long the phone has to bring the uplink live after the request: the token's own lifetime.</summary>
    internal TimeSpan UplinkTimeout { get; init; } = TimeSpan.FromMilliseconds(PhoneScreenOfferRegistry.TokenLifetimeMs);

    public event EventHandler<PhoneScreenSessionState>? StateChanged;

    public event EventHandler<PhoneScreenFrame>? FrameReady;

    public event EventHandler<PhoneScreenOffer>? OfferReceived;

    public PhoneScreenSessionState State
    {
        get
        {
            lock (_gate)
            {
                if (_state is not null)
                    return _state;
            }

            var idle = new PhoneScreenSessionState(
                PhoneScreenPhase.Idle, null, null, null, null, 0, 0, 0, string.Empty, _decoderProbe.Value);
            lock (_gate)
            {
                return _state ??= idle;
            }
        }
    }

    public IReadOnlyList<PhoneScreenPhone> AvailablePhones() =>
        [.. _devices.PairedDevices()
            .Where(row => row.IsOnline && _relay.IsReachable(row.ClientId) && _sessions.SupportsPhoneScreen(row.ClientId))
            .Select(row => new PhoneScreenPhone(row.ClientId, DisplayName(row)))];

    public async Task RequestAsync(string clientId, PhoneScreenPreset preset, string? inReplyToOfferId, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(clientId);
        Guard.NotNull(preset);
        ArgumentOutOfRangeException.ThrowIfLessThan(preset.MaxLongEdge, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(preset.MaxLongEdge, PhoneScreenValidation.MaxDimension);
        ValidateRate(preset.Fps, preset.BitrateKbps);
        if (inReplyToOfferId is not null && !PhoneScreenValidation.IsWellFormedId(inReplyToOfferId))
            throw new ArgumentException("The offer id is not a well-formed id.", nameof(inReplyToOfferId));

        Session? previous;
        lock (_gate)
            previous = _current is { Ended: false } running ? running : null;
        if (previous is not null)
            await EndAsync(previous, EndReasons.Replaced, sendStop: true);

        var session = new Session(clientId, PhoneName(clientId), Guid.NewGuid().ToString("N"), preset, _decoderFactory());
        session.Decoder.FrameDecoded += (_, frame) => OnFrameDecoded(session, frame);
        session.Decoder.KeyframeNeeded += (_, _) => SendKeyframe(session);
        session.Decoder.Failed += (_, _) => Observe(EndAsync(session, EndReasons.DecoderFailed, sendStop: true));

        lock (_gate)
            _current = session;

        if (!session.Decoder.IsAvailable)
        {
            await EndAsync(session, EndReasons.DecoderMissing, sendStop: false);
            return;
        }

        if (!_relay.IsReachable(clientId))
        {
            await EndAsync(session, EndReasons.NotConnected, sendStop: false);
            return;
        }

        // An older phone's router has no phone_screen_ forward: asking it would be dropped in silence.
        if (!_sessions.SupportsPhoneScreen(clientId))
        {
            await EndAsync(session, EndReasons.Unsupported, sendStop: false);
            return;
        }

        Publish(session, PhoneScreenPhase.Requesting);

        var request = new PhoneScreenRequestPayload
        {
            RequestId = session.RequestId,
            InReplyTo = inReplyToOfferId,
            StreamToken = _tokens.Mint(clientId, session.RequestId),
            PcName = Environment.MachineName,
            WantsControl = preset.WantsControl,
            MaxFps = preset.Fps,
            MaxLongEdge = preset.MaxLongEdge,
            BitrateKbps = preset.BitrateKbps,
        };

        bool sent;
        try
        {
            sent = await _relay.SendRequestAsync(clientId, request, cancellationToken);
        }
        catch (OperationCanceledException)
        {
            await EndAsync(session, EndReasons.Closed, sendStop: true);
            throw;
        }

        if (!sent)
        {
            await EndAsync(session, EndReasons.NotConnected, sendStop: false);
            return;
        }

        // A decline can land before the send returns; then the session has already ended and stays ended.
        if (Advance(session, PhoneScreenPhase.Requesting, PhoneScreenPhase.WaitingForPhone))
            Observe(EndIfNotLiveAsync(session));
    }

    public async Task StopAsync(string reason)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(reason);
        var code = PhoneScreenValidation.NormalizeReason(reason);

        Session? running;
        lock (_gate)
            running = _current is { Ended: false } current ? current : null;

        if (running is not null)
        {
            await EndAsync(running, code, sendStop: true);
            return;
        }

        PhoneScreenSessionState ended;
        long version;
        var basis = State;
        lock (_gate)
        {
            ended = (_state ?? basis) with { Phase = PhoneScreenPhase.Ended, EndReason = code };
            _state = ended;
            version = ++_stateVersion;
        }

        Raise(ended, version);
    }

    public void Tune(int fps, int bitrateKbps)
    {
        ValidateRate(fps, bitrateKbps);

        Session? session;
        lock (_gate)
            session = _current is { Ended: false, Uplink: not null } current ? current : null;
        if (session is null)
            return;

        SendOnUplink(session, new RemexMessage
        {
            Type = MessageTypes.PhoneScreenTune,
            PhoneScreenTune = new PhoneScreenTunePayload { SessionId = session.RequestId, Fps = fps, BitrateKbps = bitrateKbps },
        });
    }

    public void RequestKeyframe()
    {
        Session? session;
        lock (_gate)
            session = _current;
        if (session is not null)
            SendKeyframe(session);
    }

    /// <remarks>
    /// The only place a <c>phone_screen_input</c> is built. The gate, the validation and the queue run under one
    /// lock, so a meta turning control off can never let one more input through.
    /// </remarks>
    public PhoneScreenInputResult SendInput(PhoneScreenInput input)
    {
        if (input is null)
            return PhoneScreenInputResult.Invalid;

        PhoneScreenInputResult result;
        string? error = null;
        lock (_gate)
        {
            result = Admit(_current, input, out error);
        }

        if (error is not null)
            _logger.LogDebug("Refused a phone screen input: {Error}.", error);
        return result;
    }

    private PhoneScreenInputResult Admit(Session? session, PhoneScreenInput input, out string? error)
    {
        error = null;
        if (session is null)
            return PhoneScreenInputResult.NotLive;
        if (Refusal(session, input.Kind) is { } refused)
            return refused;

        // Seq is stamped as the pump sends; 1 here only gets the payload past the validator.
        var candidate = new PhoneScreenInputPayload
        {
            SessionId = session.RequestId,
            Seq = 1,
            StreamSerial = session.Serial!.Value,
            Kind = input.Kind,
            X = input.X,
            Y = input.Y,
            X2 = input.X2,
            Y2 = input.Y2,
            DurationMs = input.DurationMs,
            Dy = input.Dy,
            Scale = input.Scale,
            KeyName = input.KeyName,
            Meta = input.Kind == PhoneScreenInputKinds.Key ? input.Meta : null,
            Text = input.Text,
            Phase = input.Phase,
        };
        if (!PhoneScreenInputValidation.TryNormalize(candidate, out var payload, out error))
            return PhoneScreenInputResult.Invalid;

        var now = _nowMs();
        var queue = session.Inputs;
        while (queue.First?.Value is { } head && Expired(head, now))
            queue.RemoveFirst();

        if (payload.Kind == PhoneScreenInputKinds.Scroll && queue.Last?.Value is { } tail && CanMerge(tail.Payload, payload))
        {
            tail.Payload = tail.Payload with { Dy = tail.Payload.Dy + payload.Dy };
            return PhoneScreenInputResult.Queued;
        }

        if (IsTouchMove(payload) && queue.Last?.Value is { } tailMove && IsTouchMove(tailMove.Payload)
            && tailMove.Payload.StreamSerial == payload.StreamSerial)
        {
            // A fresh node, so the age rule counts from the newest position, not the first one it replaced.
            queue.RemoveLast();
            queue.AddLast(new QueuedInput(payload, now));
            return PhoneScreenInputResult.Queued;
        }

        if (IsTouchLift(payload))
        {
            // A lift must reach the phone or a finger stays down there, so it skips the rate and capacity limits.
            if (queue.Last?.Value is { } tailLift && IsTouchLift(tailLift.Payload))
                return PhoneScreenInputResult.Queued;
            // With no touch to evict it goes in one over the cap. Nothing else can join behind it: other inputs see a full
            // queue and another lift sees a lift at the tail, so the queue never holds more than the cap plus one.
            if (queue.Count >= InputQueueCapacity)
                EvictForLift(queue);
        }
        else
        {
            if (queue.Count >= InputQueueCapacity)
                return PhoneScreenInputResult.Busy;
            if (payload.Kind != PhoneScreenInputKinds.Scroll && !TryTakeToken(session, now))
                return PhoneScreenInputResult.Throttled;
        }

        queue.AddLast(new QueuedInput(payload, now));
        if (session.InputSignal.CurrentCount == 0)
            session.InputSignal.Release();
        return PhoneScreenInputResult.Queued;
    }

    private static bool IsTouchMove(PhoneScreenInputPayload payload) =>
        payload.Kind == PhoneScreenInputKinds.Touch && payload.Phase == PhoneScreenTouchPhases.Move;

    private static bool IsTouchLift(PhoneScreenInputPayload payload) =>
        payload.Kind == PhoneScreenInputKinds.Touch && payload.Phase is PhoneScreenTouchPhases.Up or PhoneScreenTouchPhases.Cancel;

    /// <summary>
    /// Makes room for a lift in a full queue from touch inputs only: the oldest <c>move</c>, else the oldest
    /// <c>down</c>. A tap, key or text already answered Queued is never dropped for it.
    /// </summary>
    private static void EvictForLift(LinkedList<QueuedInput> queue)
    {
        LinkedListNode<QueuedInput>? down = null;
        for (var node = queue.First; node is not null; node = node.Next)
        {
            var payload = node.Value.Payload;
            if (IsTouchMove(payload))
            {
                queue.Remove(node);
                return;
            }

            if (down is null && payload is { Kind: PhoneScreenInputKinds.Touch, Phase: PhoneScreenTouchPhases.Down })
                down = node;
        }

        if (down is not null)
            queue.Remove(down);
    }

    /// <summary>Why <paramref name="session"/> may not send a <paramref name="kind"/> now; null when it may.</summary>
    /// <remarks>Asked at admission and again at dequeue: a meta can take control away from inputs already queued.</remarks>
    private static PhoneScreenInputResult? Refusal(Session session, string? kind)
    {
        if (session.Ended || session.Phase != PhoneScreenPhase.Live || session.Uplink is null || session.Serial is null)
            return PhoneScreenInputResult.NotLive;
        if (!session.Preset.WantsControl)
            return PhoneScreenInputResult.ControlOff;
        if (session.CapturedScope != PhoneScreenCapturedScopes.Screen)
            return PhoneScreenInputResult.AppScoped;
        if (!session.Control)
            return PhoneScreenInputResult.ControlOff;
        if (kind is PhoneScreenInputKinds.Key or PhoneScreenInputKinds.Text && !session.Typing)
            return PhoneScreenInputResult.TypingOff;
        return null;
    }

    private static bool Expired(QueuedInput input, long now) =>
        now - input.EnqueuedMs > InputMaxAgeMs && !IsTouchLift(input.Payload);

    private static bool CanMerge(PhoneScreenInputPayload queued, PhoneScreenInputPayload next) =>
        queued.Kind == PhoneScreenInputKinds.Scroll
        && queued.StreamSerial == next.StreamSerial
        && queued.X == next.X && queued.Y == next.Y
        && queued.Dy is { } had && next.Dy is { } more
        && Math.Sign(had) == Math.Sign(more)
        && Math.Abs(had + more) <= PhoneScreenInputValidation.MaxScrollDetents;

    private static bool TryTakeToken(Session session, long now)
    {
        if (session.TokensCountedMs is { } last && now > last)
            session.InputTokens = Math.Min(InputBurst, session.InputTokens + ((now - last) * InputTokensPerMs));
        session.TokensCountedMs = now;

        if (session.InputTokens < 1)
            return false;
        session.InputTokens -= 1;
        return true;
    }

    internal int InputQueueDepth
    {
        get
        {
            lock (_gate)
                return _current?.Inputs.Count ?? 0;
        }
    }

    internal Task? InputPump
    {
        get
        {
            lock (_gate)
                return _current?.InputPump;
        }
    }

    /// <summary>
    /// Reads an admitted uplink until the session ends. Refuses, and closes, an uplink that is not for the
    /// session in progress or arrives after one is already attached.
    /// </summary>
    public async Task RunUplinkAsync(string clientId, string requestId, WebSocket ws, CancellationToken ct)
    {
        Guard.NotNull(ws);

        Session? session;
        lock (_gate)
        {
            session = _current;
            if (session is null || session.Ended || session.Uplink is not null
                || !string.Equals(session.ClientId, clientId, StringComparison.Ordinal)
                || !string.Equals(session.RequestId, requestId, StringComparison.Ordinal))
            {
                session = null;
            }
            else
            {
                session.Uplink = ws;
            }
        }

        if (session is null)
        {
            _logger.LogWarning(
                "Closed a phone screen uplink from {ClientId}: it is not for the session in progress.",
                LogRedaction.RedactClientId(clientId));
            await CloseQuietlyAsync(ws, WebSocketCloseStatus.PolicyViolation, "No such session.");
            return;
        }

        var pump = PumpInputAsync(session);
        lock (_gate)
            session.InputPump = pump;
        Observe(pump);

        var reason = EndReasons.Disconnected;
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, session.Cts.Token);
        try
        {
            reason = await ReadUplinkAsync(session, ws, linked.Token);
        }
        catch (OperationCanceledException)
        {
            // Ended elsewhere, or the host is stopping.
        }
        catch (Exception ex) when (ex is WebSocketException or IOException or ObjectDisposedException)
        {
            _logger.LogInformation(ex, "The phone screen uplink dropped.");
        }

        await EndAsync(session, reason, sendStop: true);
    }

    public void Dispose()
    {
        _relay.ResponseReceived -= OnResponse;
        _relay.StateReceived -= OnState;
        _relay.OfferReceived -= OnOffer;
        _sessions.ProvenSessionChanged -= OnProvenSessionChanged;

        Session? session;
        lock (_gate)
            session = _current;
        session?.Cts.Cancel();
    }

    // ─── The uplink ───────────────────────────────────────────────────────────────

    /// <returns>The end reason, once the uplink has said something that ends the session.</returns>
    private async Task<string> ReadUplinkAsync(Session session, WebSocket ws, CancellationToken ct)
    {
        var inbound = new InboundBuffer();
        while (true)
        {
            var (type, count) = await ReceiveMessageAsync(ws, inbound, ct);
            if (type == WebSocketMessageType.Close)
                return EndReasons.Disconnected;

            if (count < 0)
            {
                _logger.LogWarning("Closed the phone screen uplink: a {Type} message over its size limit.", type);
                return EndReasons.Protocol;
            }

            var refusal = type == WebSocketMessageType.Text
                ? OnText(session, inbound.Data.AsSpan(0, count))
                : OnFrame(session, inbound.Data.AsSpan(0, count));
            if (refusal is not null)
                return refusal;
        }
    }

    /// <summary>One whole message; a count of -1 when it ran past its type's limit.</summary>
    private static async Task<(WebSocketMessageType Type, int Count)> ReceiveMessageAsync(
        WebSocket ws, InboundBuffer inbound, CancellationToken ct)
    {
        var count = 0;
        while (true)
        {
            if (count == inbound.Data.Length)
                Array.Resize(ref inbound.Data, Math.Min(inbound.Data.Length * 2, MaxBinaryBytes + 1));

            var result = await ws.ReceiveAsync(inbound.Data.AsMemory(count), ct);
            if (result.MessageType == WebSocketMessageType.Close)
                return (WebSocketMessageType.Close, 0);

            count += result.Count;
            var limit = result.MessageType == WebSocketMessageType.Text ? MaxTextBytes : MaxBinaryBytes;
            if (count > limit)
                return (result.MessageType, -1);
            if (result.EndOfMessage)
                return (result.MessageType, count);
        }
    }

    private string? OnText(Session session, ReadOnlySpan<byte> json)
    {
        var message = MessageSerializer.Deserialize(json);
        if (message?.Type != MessageTypes.PhoneScreenMeta)
        {
            _logger.LogDebug("Ignored a {Type} on the phone screen uplink.", message?.Type ?? "unreadable message");
            return null;
        }

        var meta = message.PhoneScreenMeta;
        if (!PhoneScreenValidation.TryValidateMeta(meta, out var error) || meta is null)
        {
            _logger.LogWarning("Closed the phone screen uplink: its meta was refused ({Error}).", error);
            return EndReasons.Protocol;
        }

        if (!string.Equals(meta.SessionId, session.RequestId, StringComparison.Ordinal))
        {
            _logger.LogWarning("Closed the phone screen uplink: its meta names another session.");
            return EndReasons.Protocol;
        }

        // Never larger than asked: the PC sized its window and its decoder for the request.
        var allowed = (session.Preset.MaxLongEdge + 15) / 16 * 16;
        if (Math.Max(meta.Width, meta.Height) > allowed)
        {
            _logger.LogWarning(
                "Closed the phone screen uplink: {Width}x{Height} is larger than the {Allowed} long edge asked for.",
                meta.Width, meta.Height, allowed);
            return EndReasons.Protocol;
        }

        bool restart;
        lock (_gate)
        {
            if (session.Ended)
                return null;

            if (session.Serial is { } current && meta.StreamSerial < current)
                return null;

            restart = session.Serial is not { } known || meta.StreamSerial > known;
            if (!restart && (meta.Width != session.Width || meta.Height != session.Height))
            {
                // A size change must come with a new serial, or frames already queued would be read at the wrong size.
                _logger.LogDebug("Ignored a phone screen meta that changed size without a new serial.");
                return null;
            }

            session.Serial = meta.StreamSerial;
            if (restart)
            {
                session.NextSequence = null;
                session.AwaitingKeyframe = false;
            }
            session.Width = meta.Width;
            session.Height = meta.Height;
            session.Rotation = meta.Rotation;
            session.CapturedScope = meta.CapturedScope;
            if (meta.Capabilities is { } capabilities)
            {
                session.Control = capabilities.Control;
                session.Typing = capabilities.Typing;
                session.CapabilitiesFromMeta = true;
            }
        }

        if (restart && !session.Decoder.Start(meta.Width, meta.Height))
            return EndReasons.DecoderFailed;

        Publish(session, PhoneScreenPhase.Live);
        return null;
    }

    private string? OnFrame(Session session, ReadOnlySpan<byte> frame)
    {
        if (!PhoneFrameEnvelope.TryRead(frame, out var header, out var payload))
        {
            _logger.LogWarning("Closed the phone screen uplink: a binary message is not a phone frame.");
            return EndReasons.Protocol;
        }

        long? serial;
        lock (_gate)
            serial = session.Ended ? null : session.Serial;

        // Before meta, from an older stream, or from one meta has not announced yet: nothing to decode it at.
        if (serial != header.StreamSerial)
            return null;

        var keyFrame = (header.Flags & PhoneFrameFlags.KeyFrame) != 0;
        bool drop, ask;
        lock (_gate)
        {
            // The phone counts every unit it encodes, so a gap means a dropped unit and the deltas behind it
            // reference a picture the decoder never got.
            var gap = session.NextSequence is { } next && header.Sequence != next;
            session.NextSequence = header.Sequence + 1;
            ask = !keyFrame && gap && !session.AwaitingKeyframe;
            if (keyFrame)
                session.AwaitingKeyframe = false;
            else if (gap)
                session.AwaitingKeyframe = true;
            drop = session.AwaitingKeyframe;
        }

        if (ask)
            SendKeyframe(session);
        if (drop)
            return null;

        // Copied: the receive buffer is reused for the next message while the decoder may still hold this one.
        session.Decoder.TrySubmit(payload.ToArray(), keyFrame);
        return null;
    }

    private void OnFrameDecoded(Session session, H264DecodedFrame frame)
    {
        lock (_gate)
        {
            if (session.Ended || !ReferenceEquals(_current, session))
                return;
        }

        try
        {
            FrameReady?.Invoke(this, new PhoneScreenFrame(frame.Width, frame.Height, frame.Stride, frame.Bgra, frame.Sequence));
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "A phone screen frame subscriber threw.");
        }
    }

    private void SendKeyframe(Session session)
    {
        lock (_gate)
        {
            if (session.Ended || session.Uplink is null)
                return;

            var now = _nowMs();
            if (session.LastKeyframeMs is { } last && now - last < KeyframeIntervalMs)
            {
                // Remembered, not dropped: the decoder asks only once per hold, so a lost ask freezes the picture
                // until the phone's own IDR.
                if (!session.KeyframeDeferred)
                {
                    session.KeyframeDeferred = true;
                    Observe(SendDeferredKeyframeAsync(session, KeyframeIntervalMs - (now - last)));
                }
                return;
            }
            session.LastKeyframeMs = now;
            session.KeyframeDeferred = false;
        }

        SendOnUplink(session, new RemexMessage
        {
            Type = MessageTypes.PhoneScreenKeyframe,
            PhoneScreenKeyframe = new PhoneScreenKeyframePayload { SessionId = session.RequestId },
        });
    }

    private async Task SendDeferredKeyframeAsync(Session session, long delayMs)
    {
        try
        {
            await Task.Delay(TimeSpan.FromMilliseconds(delayMs), session.Cts.Token);
        }
        catch (OperationCanceledException)
        {
            return;
        }

        lock (_gate)
        {
            // An ask that got through after the throttle opened already covered this one.
            if (!session.KeyframeDeferred || session.Ended || session.Uplink is null)
                return;
            session.KeyframeDeferred = false;
            session.LastKeyframeMs = _nowMs();
        }

        SendOnUplink(session, new RemexMessage
        {
            Type = MessageTypes.PhoneScreenKeyframe,
            PhoneScreenKeyframe = new PhoneScreenKeyframePayload { SessionId = session.RequestId },
        });
    }

    /// <summary>
    /// The one reader of the input queue: sends in order through <see cref="SendOnUplinkAsync"/>, so input shares
    /// the socket's send gate with keyframe and tune. Ends when the session's token is cancelled.
    /// </summary>
    private async Task PumpInputAsync(Session session)
    {
        var ct = session.Cts.Token;
        try
        {
            while (true)
            {
                var (message, waitMs, discarded) = NextInput(session);
                if (discarded > 0)
                    _logger.LogDebug("Discarded {Count} queued phone screen input(s): too old, or the phone no longer allows them.", discarded);

                if (message is not null)
                    await SendOnUplinkAsync(session, message);
                else if (waitMs > 0)
                    await Task.Delay(TimeSpan.FromMilliseconds(waitMs), ct);
                else
                    await session.InputSignal.WaitAsync(ct);
            }
        }
        catch (OperationCanceledException)
        {
            // The session ended.
        }
    }

    private (RemexMessage? Message, long WaitMs, int Discarded) NextInput(Session session)
    {
        lock (_gate)
        {
            if (session.Ended)
                return (null, 0, 0);

            var now = _nowMs();
            var discarded = 0;
            while (session.Inputs.First?.Value is { } head)
            {
                if (Expired(head, now))
                {
                    session.Inputs.RemoveFirst();
                    discarded++;
                    continue;
                }

                if (Refusal(session, head.Payload.Kind) is not null || head.Payload.StreamSerial != session.Serial)
                {
                    session.Inputs.RemoveFirst();
                    discarded++;
                    continue;
                }

                var scroll = head.Payload.Kind == PhoneScreenInputKinds.Scroll;
                if (scroll && !head.Paced && session.LastScrollSentMs is { } last && now - last < ScrollIntervalMs)
                {
                    // Held back once, not until the clock agrees: later wheel notches merge into it meanwhile.
                    head.Paced = true;
                    return (null, ScrollIntervalMs - (now - last), discarded);
                }

                session.Inputs.RemoveFirst();
                if (scroll)
                    session.LastScrollSentMs = now;

                return (new RemexMessage
                {
                    Type = MessageTypes.PhoneScreenInput,
                    PhoneScreenInput = head.Payload with { Seq = ++session.InputSeq },
                }, 0, discarded);
            }

            return (null, 0, discarded);
        }
    }

    private void SendOnUplink(Session session, RemexMessage message) => Observe(SendOnUplinkAsync(session, message));

    private async Task SendOnUplinkAsync(Session session, RemexMessage message)
    {
        var ws = session.Uplink;
        if (ws is null)
            return;

        try
        {
            await MessageSerializer.SendAsync(ws, message, session.Cts.Token);
        }
        catch (Exception ex) when (ex is WebSocketException or IOException or ObjectDisposedException
                                       or InvalidOperationException or OperationCanceledException)
        {
            _logger.LogDebug(ex, "Could not send {Type} up the phone screen uplink.", message.Type);
        }
    }

    // ─── The phone's answers on /ws ──────────────────────────────────────────────

    private void OnResponse(string clientId, PhoneScreenResponsePayload response)
    {
        if (Running(clientId, response.RequestId) is not { } session)
            return;

        if (!response.Accepted)
        {
            Observe(EndAsync(session, PhoneScreenValidation.NormalizeReason(response.Reason), sendStop: false));
            return;
        }

        if (response.Capabilities is not { } capabilities)
            return;

        PhoneScreenSessionState state;
        long version;
        lock (_gate)
        {
            // The response and the first meta race on two sockets; a meta that already reported is the newer truth.
            if (session.Ended || session.CapabilitiesFromMeta || !ReferenceEquals(_current, session))
                return;
            session.Control = capabilities.Control;
            session.Typing = capabilities.Typing;
            state = Snapshot(session, endReason: null);
            if (state == _state)
                return;
            _state = state;
            version = ++_stateVersion;
        }

        Raise(state, version);
    }

    private void OnState(string clientId, PhoneScreenStatePayload state)
    {
        if (state.State != PhoneScreenStates.Stopped || Running(clientId, state.SessionId) is not { } session)
            return;

        Observe(EndAsync(session, PhoneScreenValidation.NormalizeReason(state.Reason), sendStop: false));
    }

    private void OnOffer(string clientId, PhoneScreenOfferPayload offer)
    {
        lock (_gate)
        {
            if (_current is { Ended: false })
            {
                _logger.LogInformation(
                    "Dropped a screen offer from {ClientId}: a phone screen session is already running.",
                    LogRedaction.RedactClientId(clientId));
                return;
            }
        }

        try
        {
            OfferReceived?.Invoke(this, new PhoneScreenOffer(new PhoneScreenPhone(clientId, PhoneName(clientId)), offer.OfferId));
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "A phone screen offer subscriber threw.");
        }
    }

    private void OnProvenSessionChanged(string clientId)
    {
        Session? session;
        lock (_gate)
        {
            session = _current is { Ended: false } current
                && string.Equals(current.ClientId, clientId, StringComparison.Ordinal) ? current : null;
        }

        // Ask, do not assume: a phone that redialled raises this on the way out of its old session.
        if (session is not null && !_relay.IsReachable(clientId))
            Observe(EndAsync(session, EndReasons.Disconnected, sendStop: false));
    }

    private Session? Running(string clientId, string requestId)
    {
        lock (_gate)
        {
            return _current is { Ended: false } current
                && string.Equals(current.ClientId, clientId, StringComparison.Ordinal)
                && string.Equals(current.RequestId, requestId, StringComparison.Ordinal)
                ? current
                : null;
        }
    }

    // ─── Ending ──────────────────────────────────────────────────────────────────

    private async Task EndIfNotLiveAsync(Session session)
    {
        try
        {
            await Task.Delay(UplinkTimeout, session.Cts.Token);
        }
        catch (OperationCanceledException)
        {
            return;
        }

        bool live;
        lock (_gate)
            live = session.Phase == PhoneScreenPhase.Live;
        if (!live)
            await EndAsync(session, EndReasons.Timeout, sendStop: true);
    }

    /// <summary>
    /// Ends <paramref name="session"/> once; later calls do nothing. The state, the token and the relay's
    /// outstanding request are settled before the first await, so a caller sees <see cref="PhoneScreenPhase.Ended"/>
    /// as soon as this returns its task, and a new session can never lose its token to this one's cleanup.
    /// </summary>
    private async Task EndAsync(Session session, string reason, bool sendStop)
    {
        WebSocket? uplink;
        PhoneScreenSessionState state;
        long version;
        lock (_gate)
        {
            if (session.Ended)
                return;
            session.Ended = true;
            session.Phase = PhoneScreenPhase.Ended;
            session.Inputs.Clear();
            uplink = session.Uplink;
            state = Snapshot(session, reason);
            version = -1;
            if (ReferenceEquals(_current, session))
            {
                _state = state;
                version = ++_stateVersion;
            }
        }

        // The goodbye can throw (an IOException escapes the /ws send); the pump and its delays must still end.
        try
        {
            _logger.LogInformation(
                "Phone screen session with {ClientId} ended: {Reason}.", LogRedaction.RedactClientId(session.ClientId), reason);
            _tokens.Revoke(session.ClientId);
            _relay.Forget(session.ClientId);
            if (version > 0)
                Raise(state, version);

            if (sendStop)
            {
                using var timeout = new CancellationTokenSource(GoodbyeTimeout);
                try
                {
                    await _relay.SendStopAsync(session.ClientId, session.RequestId, timeout.Token);
                }
                catch (OperationCanceledException)
                {
                    _logger.LogDebug("The phone did not take phone_screen_stop in time.");
                }
            }

            if (uplink is not null)
            {
                var status = reason == EndReasons.Protocol ? WebSocketCloseStatus.PolicyViolation : WebSocketCloseStatus.NormalClosure;
                await CloseQuietlyAsync(uplink, status, reason);
            }
        }
        finally
        {
            session.Cts.Cancel();
            try
            {
                await session.Decoder.DisposeAsync();
            }
            catch (Exception ex)
            {
                _logger.LogDebug(ex, "The phone screen decoder threw while closing.");
            }
        }
    }

    private async Task CloseQuietlyAsync(WebSocket ws, WebSocketCloseStatus status, string description)
    {
        if (ws.State is not (WebSocketState.Open or WebSocketState.CloseReceived))
            return;

        using var timeout = new CancellationTokenSource(GoodbyeTimeout);
        try
        {
            await ws.CloseOutputAsync(status, description, timeout.Token);
        }
        catch (Exception ex) when (ex is WebSocketException or IOException or ObjectDisposedException
                                       or InvalidOperationException or OperationCanceledException)
        {
            _logger.LogDebug(ex, "Could not close the phone screen uplink politely.");
        }
    }

    // ─── State ───────────────────────────────────────────────────────────────────

    private bool Advance(Session session, PhoneScreenPhase from, PhoneScreenPhase to)
    {
        lock (_gate)
        {
            if (session.Ended || session.Phase != from)
                return false;
        }

        Publish(session, to);
        return true;
    }

    private void Publish(Session session, PhoneScreenPhase phase)
    {
        PhoneScreenSessionState state;
        long version;
        lock (_gate)
        {
            if (session.Ended || !ReferenceEquals(_current, session))
                return;
            session.Phase = phase;
            state = Snapshot(session, endReason: null);
            _state = state;
            version = ++_stateVersion;
        }

        Raise(state, version);
    }

    /// <summary>Raises in version order: a subscriber never sees an older state after a newer one.</summary>
    private void Raise(PhoneScreenSessionState state, long version)
    {
        lock (_raiseGate)
        {
            if (version <= _raisedVersion)
                return;
            _raisedVersion = version;

            try
            {
                StateChanged?.Invoke(this, state);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "A phone screen state subscriber threw.");
            }
        }
    }

    private static PhoneScreenSessionState Snapshot(Session session, string? endReason)
    {
        var live = session.Phase == PhoneScreenPhase.Live;
        var wholeScreen = session.CapturedScope == PhoneScreenCapturedScopes.Screen;
        var control = live && session.Preset.WantsControl && wholeScreen && session.Control;
        var blocked = !live || control ? null
            : !session.Preset.WantsControl ? PhoneScreenControlBlockedReasons.NotRequested
            : !wholeScreen ? PhoneScreenControlBlockedReasons.AppScope
            : PhoneScreenControlBlockedReasons.Off;

        return new(
            session.Phase,
            session.ClientId,
            session.PhoneName,
            session.RequestId,
            endReason,
            session.Width,
            session.Height,
            session.Rotation,
            session.CapturedScope,
            session.Decoder.IsAvailable,
            ControlAvailable: control,
            TypingAvailable: control && session.Typing,
            ControlBlockedReason: blocked);
    }

    private string PhoneName(string clientId)
    {
        foreach (var row in _devices.PairedDevices())
        {
            if (string.Equals(row.ClientId, clientId, StringComparison.Ordinal))
                return DisplayName(row);
        }

        return clientId;
    }

    // The client id is the documented fallback name (PairedDeviceRow); the UI never gets a blank one.
    private static string DisplayName(PairedDeviceRow row) => PhoneFileRelay.FriendlyName(row) ?? row.ClientId;

    private static void ValidateRate(int fps, int bitrateKbps)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(fps, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(fps, PhoneScreenValidation.MaxFps);
        ArgumentOutOfRangeException.ThrowIfLessThan(bitrateKbps, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(bitrateKbps, PhoneScreenValidation.MaxBitrateKbps);
    }

    private bool ProbeDecoder()
    {
        var probe = _decoderFactory();
        var available = probe.IsAvailable;
        Observe(probe.DisposeAsync().AsTask());
        return available;
    }

    private void Observe(Task task) => _ = ObserveAsync(task);

    private async Task ObserveAsync(Task task)
    {
        try
        {
            await task;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "A phone screen background step failed.");
        }
    }

    private sealed class InboundBuffer
    {
        public byte[] Data = new byte[InitialReceiveBytes];
    }

    private sealed class Session(string clientId, string phoneName, string requestId, PhoneScreenPreset preset, IH264Decoder decoder)
    {
        public string ClientId { get; } = clientId;
        public string PhoneName { get; } = phoneName;
        public string RequestId { get; } = requestId;
        public PhoneScreenPreset Preset { get; } = preset;
        public IH264Decoder Decoder { get; } = decoder;
        public CancellationTokenSource Cts { get; } = new();

        // Guarded by the service's _gate.
        public PhoneScreenPhase Phase = PhoneScreenPhase.Idle;
        public bool Ended;
        public WebSocket? Uplink;
        public long? Serial;
        public long? NextSequence;
        public bool AwaitingKeyframe;
        public int Width;
        public int Height;
        public int Rotation;
        public string CapturedScope = string.Empty;
        public long? LastKeyframeMs;
        public bool KeyframeDeferred;
        public bool Control;
        public bool Typing;
        public bool CapabilitiesFromMeta;
        public readonly LinkedList<QueuedInput> Inputs = new();
        public Task? InputPump;
        public long InputSeq;
        public long? LastScrollSentMs;
        public double InputTokens = InputBurst;
        public long? TokensCountedMs;

        public SemaphoreSlim InputSignal { get; } = new(0);
    }

    private sealed class QueuedInput(PhoneScreenInputPayload payload, long enqueuedMs)
    {
        public PhoneScreenInputPayload Payload = payload;
        public long EnqueuedMs { get; } = enqueuedMs;

        /// <summary>A scroll the pump has already held back once for the interval; it goes next time.</summary>
        public bool Paced;
    }
}

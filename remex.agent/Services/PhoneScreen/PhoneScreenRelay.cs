using Microsoft.Extensions.Logging;
using Remex.Agent.Services.Security;
using Remex.Core.Guards;
using Remex.Core.Messages;
using Remex.Core.Messages.PhoneScreen;
using Remex.Core.Validation;

namespace Remex.Agent.Services.PhoneScreen;

/// <summary>
/// The phone-screen messages on a phone's own <c>/ws</c> session (RemEx-lycq5, spec §3.3): the PC's
/// <c>phone_screen_request</c> and <c>phone_screen_stop</c> down, and the phone's response, state and
/// offer up.
/// </summary>
/// <remarks>
/// <para>
/// THE PHONE STILL OPENS EVERY SOCKET. Nothing here dials; requests ride the session the phone opened.
/// </para>
/// <para>
/// THE RULES ARE <see cref="FileTransfer.PhoneFileRelay"/>'s, IN ITS ORDER, AND EACH HAS A TEST. A request
/// goes only to a paired phone holding a proven session (<see cref="ClientSessionRegistry"/> never finds an
/// unproven one). A reply is refused from loopback or an unproven session before anything else is read,
/// then from a phone that is no longer paired, and a response or state counts only for a request this
/// relay sent to THAT sender. An offer is the one message that answers nothing, so it is rate-limited to
/// one per <see cref="OfferIntervalMs"/> per phone instead.
/// </para>
/// </remarks>
public sealed class PhoneScreenRelay
{
    internal const long OfferIntervalMs = 5_000;

    private readonly ILogger<PhoneScreenRelay> _logger;
    private readonly PairedClientRegistry _paired;
    private readonly ClientSessionRegistry _sessions;
    private readonly Func<long> _nowMs;
    private readonly Lock _gate = new();

    // One outstanding request per phone: the PC runs one stream at a time, and a new request to the same
    // phone supersedes the old one.
    private readonly Dictionary<string, Outstanding> _outstanding = new(StringComparer.Ordinal);
    private readonly Dictionary<string, long> _lastOfferMs = new(StringComparer.Ordinal);

    public PhoneScreenRelay(
        ILogger<PhoneScreenRelay> logger,
        PairedClientRegistry paired,
        ClientSessionRegistry sessions)
        : this(logger, paired, sessions, static () => Environment.TickCount64)
    {
    }

    /// <summary>Test seam for the clock the offer limit reads.</summary>
    internal PhoneScreenRelay(
        ILogger<PhoneScreenRelay> logger,
        PairedClientRegistry paired,
        ClientSessionRegistry sessions,
        Func<long> nowMs)
    {
        _logger = Guard.NotNull(logger);
        _paired = Guard.NotNull(paired);
        _sessions = Guard.NotNull(sessions);
        _nowMs = Guard.NotNull(nowMs);
    }

    /// <summary>The asked phone's answer, with its client id. Raised on that phone's reader loop.</summary>
    public event Action<string, PhoneScreenResponsePayload>? ResponseReceived;

    /// <summary>The asked phone's session started or stopped, with its client id.</summary>
    public event Action<string, PhoneScreenStatePayload>? StateReceived;

    /// <summary>A phone's owner started sharing from the phone, with its client id.</summary>
    public event Action<string, PhoneScreenOfferPayload>? OfferReceived;

    /// <summary>Paired, and holding a live proven session right now.</summary>
    internal bool IsReachable(string? clientId) =>
        !string.IsNullOrWhiteSpace(clientId)
        && _paired.IsClientPaired(clientId)
        && _sessions.IsConnected(clientId);

    /// <summary>
    /// Sends <paramref name="request"/> to <paramref name="clientId"/> and remembers it as that phone's one
    /// outstanding request. False when the phone is not reachable or the send failed.
    /// </summary>
    /// <exception cref="ArgumentException">The request id, token or <c>inReplyTo</c> is malformed.</exception>
    public async Task<bool> SendRequestAsync(string clientId, PhoneScreenRequestPayload request, CancellationToken ct)
    {
        Guard.NotNull(request);
        if (!PhoneScreenValidation.IsWellFormedId(request.RequestId))
            throw new ArgumentException("The request id is not a well-formed id.", nameof(request));
        if (!PhoneScreenValidation.IsWellFormedToken(request.StreamToken))
            throw new ArgumentException("The stream token is not a well-formed token.", nameof(request));
        if (request.InReplyTo is not null && !PhoneScreenValidation.IsWellFormedId(request.InReplyTo))
            throw new ArgumentException("inReplyTo is not a well-formed id.", nameof(request));

        if (!IsReachable(clientId))
            return false;

        var outstanding = new Outstanding(request.RequestId);
        lock (_gate)
        {
            _outstanding[clientId] = outstanding;
        }

        // NO CLIENT ID ON THE WAY OUT, as in PhoneFileRelay: a request naming a device would be a claim
        // made on the PC's behalf.
        var message = new RemexMessage { Type = MessageTypes.PhoneScreenRequest, PhoneScreenRequest = request };
        bool sent;
        try
        {
            sent = await _sessions.TrySendAsync(clientId, message, ct);
        }
        catch
        {
            Forget(clientId, outstanding);
            throw;
        }

        if (!sent)
            Forget(clientId, outstanding);
        return sent;
    }

    /// <summary>Sends <c>phone_screen_stop</c>. The request stays outstanding so the phone's "stopped" counts.</summary>
    public async Task<bool> SendStopAsync(string clientId, string sessionId, CancellationToken ct)
    {
        if (!PhoneScreenValidation.IsWellFormedId(sessionId) || !IsReachable(clientId))
            return false;

        var message = new RemexMessage
        {
            Type = MessageTypes.PhoneScreenStop,
            PhoneScreenStop = new PhoneScreenStopPayload { SessionId = sessionId },
        };
        return await _sessions.TrySendAsync(clientId, message, ct);
    }

    /// <summary>Forgets <paramref name="clientId"/>'s outstanding request, so nothing more from it counts.</summary>
    public void Forget(string clientId)
    {
        if (string.IsNullOrWhiteSpace(clientId))
            return;

        lock (_gate)
        {
            _outstanding.Remove(clientId);
        }
    }

    /// <summary>
    /// Takes a phone-screen message off a phone's <c>/ws</c> session. Returns false, and raises nothing,
    /// when the sender may not send it or nothing asked for it.
    /// </summary>
    /// <param name="senderClientId">The id the sending connection settled on.</param>
    /// <param name="identityProven">Whether that connection proved the id.</param>
    /// <param name="isLoopback">Whether that connection is this PC talking to itself.</param>
    public bool TryDeliverReply(string? senderClientId, bool identityProven, bool isLoopback, RemexMessage message)
    {
        if (message is null)
            return false;

        // LOOPBACK OR UNPROVEN IS REFUSED BEFORE ANYTHING ELSE (RemEx-4215). Loopback can claim any id, so
        // without this a local process could answer the PC's request, or offer, as a paired phone.
        if (isLoopback || !identityProven || string.IsNullOrWhiteSpace(senderClientId))
        {
            _logger.LogWarning(
                "Refused a {Type} from a connection that has not proved it is a paired phone.", message.Type);
            return false;
        }

        // Re-checked now: a message in flight across an unpair is not a paired phone's.
        if (!_paired.IsClientPaired(senderClientId))
        {
            _logger.LogWarning(
                "Dropped a {Type} from {ClientId}: that phone is no longer paired.",
                message.Type, LogRedaction.RedactClientId(senderClientId));
            return false;
        }

        return message.Type switch
        {
            MessageTypes.PhoneScreenResponse => TryDeliverResponse(senderClientId, message.PhoneScreenResponse),
            MessageTypes.PhoneScreenState => TryDeliverState(senderClientId, message.PhoneScreenState),
            MessageTypes.PhoneScreenOffer => TryDeliverOffer(senderClientId, message.PhoneScreenOffer),
            _ => false,
        };
    }

    private bool TryDeliverResponse(string sender, PhoneScreenResponsePayload? response)
    {
        if (!PhoneScreenValidation.TryValidateResponse(response, out var error) || response is null)
            return Dropped(MessageTypes.PhoneScreenResponse, sender, error ?? "missing payload");

        lock (_gate)
        {
            // THE SENDER'S OWN OUTSTANDING REQUEST, looked up by the sender's id, not the body's: a phone
            // that names another phone's request id finds nothing here.
            if (!_outstanding.TryGetValue(sender, out var outstanding)
                || !string.Equals(outstanding.RequestId, response.RequestId, StringComparison.Ordinal)
                || outstanding.Answered)
            {
                return Dropped(MessageTypes.PhoneScreenResponse, sender, "nothing on this PC is waiting for it");
            }

            if (response.Accepted)
                outstanding.Answered = true;
            else
                _outstanding.Remove(sender);
        }

        Raise(ResponseReceived, sender, response);
        return true;
    }

    private bool TryDeliverState(string sender, PhoneScreenStatePayload? state)
    {
        if (!PhoneScreenValidation.TryValidateState(state, out var error) || state is null)
            return Dropped(MessageTypes.PhoneScreenState, sender, error ?? "missing payload");

        lock (_gate)
        {
            if (!_outstanding.TryGetValue(sender, out var outstanding)
                || !string.Equals(outstanding.RequestId, state.SessionId, StringComparison.Ordinal))
            {
                return Dropped(MessageTypes.PhoneScreenState, sender, "no such session on this PC");
            }

            if (state.State == PhoneScreenStates.Stopped)
                _outstanding.Remove(sender);
        }

        Raise(StateReceived, sender, state);
        return true;
    }

    private bool TryDeliverOffer(string sender, PhoneScreenOfferPayload? offer)
    {
        if (!PhoneScreenValidation.TryValidateOffer(offer, out var error) || offer is null)
            return Dropped(MessageTypes.PhoneScreenOffer, sender, error ?? "missing payload");

        lock (_gate)
        {
            var now = _nowMs();
            if (_lastOfferMs.TryGetValue(sender, out var last) && now - last < OfferIntervalMs)
                return Dropped(MessageTypes.PhoneScreenOffer, sender, "another offer arrived less than 5 s ago");
            _lastOfferMs[sender] = now;
        }

        Raise(OfferReceived, sender, offer);
        return true;
    }

    private bool Dropped(string type, string sender, string reason)
    {
        _logger.LogDebug("Dropped a {Type} from {ClientId}: {Reason}.", type, LogRedaction.RedactClientId(sender), reason);
        return false;
    }

    private void Forget(string clientId, Outstanding outstanding)
    {
        lock (_gate)
        {
            if (_outstanding.TryGetValue(clientId, out var current) && ReferenceEquals(current, outstanding))
                _outstanding.Remove(clientId);
        }
    }

    private void Raise<T>(Action<string, T>? handler, string clientId, T payload)
    {
        try
        {
            handler?.Invoke(clientId, payload);
        }
        catch (Exception ex)
        {
            // Raised on the phone's reader loop: a subscriber's fault must not end the phone's session.
            _logger.LogWarning(ex, "A phone-screen subscriber threw.");
        }
    }

    private sealed class Outstanding(string requestId)
    {
        public string RequestId { get; } = requestId;

        /// <summary>The phone accepted; a second response is not believed.</summary>
        public bool Answered { get; set; }
    }
}

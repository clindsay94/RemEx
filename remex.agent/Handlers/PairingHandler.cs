using System.Net.WebSockets;
using System.Security.Cryptography;
using Microsoft.Extensions.Logging;
using Remex.Core.Guards;
using Remex.Core.Messages;
using Remex.Core.Models;
using Remex.Core.Models.IPC;
using Remex.Core.Services.Security;
using Remex.Agent.Services.Security;

namespace Remex.Agent.Handlers;

/// <summary>
/// Handles WebSocket pairing messages for the 2.0 security protocol.
/// Manages the PairingRequest → PairingResponse → PairingComplete handshake.
/// </summary>
public sealed class PairingHandler
{
    private readonly ILogger<PairingHandler> _logger;
    private readonly PairingService _pairingService;
    private readonly ICertificateService _certificateService;
    private readonly PairedClientRegistry _pairedClientRegistry;

    public PairingHandler(
        ILogger<PairingHandler> logger,
        PairingService pairingService,
        ICertificateService certificateService,
        PairedClientRegistry pairedClientRegistry)
    {
        _logger = Guard.NotNull(logger);
        _pairingService = Guard.NotNull(pairingService);
        _certificateService = Guard.NotNull(certificateService);
        _pairedClientRegistry = Guard.NotNull(pairedClientRegistry);
    }

    /// <summary>
    /// Handles an incoming pairing_request message.
    /// Starts or joins a pairing session and responds with the host's public key and certificate
    /// hash, and nothing derived from the PIN.
    /// </summary>
    public async Task<RemexMessage?> HandlePairingRequestAsync(RemexMessage message, CancellationToken ct)
    {
        if (message.PairingRequest is null)
        {
            _logger.LogWarning("Received pairing_request with null payload.");
            return MakeError("Missing pairing request payload.");
        }

        // Before any session access: a v1 client would read a v2 reply as a PIN mismatch, and an
        // absent version reads as 0, never as 2.
        if (!IsSupportedPairingRequest(message.PairingRequest))
        {
            _logger.LogWarning(
                "Pairing request refused: pairing version {Version} is not supported (this PC needs {Required}).",
                message.PairingRequest.PairingVersion,
                PairingProtocol.CurrentVersion);
            return MakeRefusal(message.CorrelationId);
        }

        var pairingSessionStarted = false;
        try
        {
            _logger.LogInformation("Pairing request received from client: {Name} v{Version} (ID: {ClientId})",
                message.PairingRequest.ClientName,
                message.PairingRequest.ClientVersion,
                Remex.Agent.Services.Security.LogRedaction.RedactClientId(message.PairingRequest.ClientId));

            // Reuse any desktop-generated active PIN session so QR/manual pairing and the
            // subsequent pairing_request are talking about the same host-side cryptographic
            // state. Only brand-new sessions are cancelled on failure recovery below.
            var acquisition = await _pairingService.AcquireNetworkPairingSessionAsync(ct);
            if (acquisition is null)
            {
                var remaining = _pairingService.GetPhonePairingBlockRemainingSeconds();
                return remaining > 0
                    ? MakeBlockedRefusal(message.CorrelationId, remaining)
                    : MakeRefusal(message.CorrelationId);
            }

            var state = acquisition.State;
            pairingSessionStarted = acquisition.StartedNewSession;

            // Derive session key from client's public key. If this throws (e.g. malformed
            // client public key, HKDF failure) the session in PairingService is still live;
            // the catch below must call CancelPairing only when this request created the
            // session. Reused desktop-generated sessions must remain intact for the real
            // operator-visible pairing flow.
            await _pairingService.DeriveSessionKeyAsync(
                message.PairingRequest.ClientPublicKeyBase64, ct);

            // No pinHmac (RemEx-i9r99): HMAC(sessionKey, PIN) handed to an unproven peer let it test
            // every PIN offline. The host's proof goes out only on the success reply.
            var response = new RemexMessage
            {
                Type = MessageTypes.PairingResponse,
                CorrelationId = message.CorrelationId,
                PairingResponse = new PairingResponse
                {
                    HostPublicKeyBase64 = state.HostPublicKeyBase64,
                    HostId = HostBootstrapper.HostId,
                    HostName = Environment.MachineName,
                    CertificateSpkiHashBase64 = _certificateService.GetSpkiSha256Base64(),
                    PairingVersion = PairingProtocol.CurrentVersion,
                    // Advertise that this host can relay the active PIN over /ws (pairing_pin_request).
                    // New apps only auto-fetch when they see this flag; older apps ignore it.
                    SupportsPinAutoFetch = true,
                },
            };

            // Never log the PIN value: the retained in-memory log buffer is a disclosure surface
            // (VULN-1, RemEx-s032.1). The PIN is shown on the host screen for the user to read.
            _logger.LogInformation("Pairing response sent. PIN is displayed on the host screen (not logged).");
            return response;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to handle pairing request.");
            if (pairingSessionStarted)
            {
                try
                {
                    _pairingService.CancelPairing();
                }
                catch (Exception cancelEx)
                {
                    _logger.LogWarning(cancelEx, "Failed to cancel pairing during error recovery.");
                }
            }
            // Generic message to the peer (PAIR-7 / RemEx-xk9): a malformed client ECDH public key
            // makes DeriveSessionKeyAsync throw, and interpolating ex.Message would leak crypto
            // internals to an unauthenticated caller. Full detail is logged host-side above.
            return MakeError("Pairing request failed: invalid pairing key or request.");
        }
    }

    /// <summary>
    /// Handles an incoming pairing_complete message.
    /// Verifies the client's proof; only a correct one gets the host's proof back.
    /// <paramref name="sessionHostPublicKeyBase64"/> names the session this connection was answered
    /// for; a proof aimed at any other session is refused and not counted.
    /// </summary>
    public async Task<RemexMessage?> HandlePairingCompleteAsync(
        RemexMessage message, string sessionHostPublicKeyBase64, CancellationToken ct)
    {
        if (message.PairingComplete is null)
        {
            _logger.LogWarning("Received pairing_complete with null payload.");
            return MakeError("Missing pairing complete payload.");
        }

        try
        {
            var verification = await _pairingService.VerifyClientHmacAndCaptureSecretAsync(
                message.PairingComplete.ClientPinHmacBase64, sessionHostPublicKeyBase64, ct);

            if (verification.Verified)
            {
                _logger.LogInformation("Pairing completed successfully.");

                try
                {
                    if (!string.IsNullOrWhiteSpace(message.PairingComplete.ClientId)
                        && verification.ReconnectSecret.Length > 0)
                    {
                        // Bind the client to its reconnect secret (the pairing session key) so future
                        // reconnects must prove possession of it (PAIR-1). The client derives the same
                        // key during pairing, so the secret never travels over the wire.
                        _pairedClientRegistry.RegisterClient(
                            message.PairingComplete.ClientId,
                            verification.ReconnectSecret);
                    }
                }
                finally
                {
                    // The registry copied the bytes it needed; zero our captured copy promptly.
                    CryptographicOperations.ZeroMemory(verification.ReconnectSecret);
                }

                return new RemexMessage
                {
                    Type = MessageTypes.PairingComplete,
                    CorrelationId = message.CorrelationId,
                    CommandSuccess = true,
                    CommandMessage = "Pairing verified.",
                    PairingResult = new PairingResult { HostProofBase64 = verification.HostProofBase64 },
                };
            }
            else
            {
                _logger.LogWarning("Pairing verification failed.");
                return verification.BlockSeconds > 0
                    ? MakeBlockedVerificationFailure(message.CorrelationId, verification.BlockSeconds)
                    : MakeVerificationFailure(message.CorrelationId);
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to handle pairing complete.");
            // Same generic message as the wrong-PIN path (line above) so a crypto/parse error can't
            // be distinguished from an incorrect PIN by the peer (PAIR-7 / RemEx-xk9).
            return MakeVerificationFailure(message.CorrelationId);
        }
    }

    /// <summary>True only for a v2 request; an older client's missing version reads as 0.</summary>
    public static bool IsSupportedPairingRequest(PairingRequest? request) =>
        request is not null && request.PairingVersion == PairingProtocol.CurrentVersion;

    /// <summary>The one refusal sent before a session exists (wrong version, or blocked).</summary>
    public static RemexMessage MakeRefusal(string? correlationId) => new()
    {
        Type = MessageTypes.PairingError,
        CorrelationId = correlationId,
        ErrorText = PairingRefusedText,
    };

    /// <summary>The one failure sent for any proof that did not pair, whatever the reason.</summary>
    public static RemexMessage MakeVerificationFailure(string? correlationId) => new()
    {
        Type = MessageTypes.PairingError,
        CorrelationId = correlationId,
        ErrorText = "PIN verification failed. Please try again.",
    };

    /// <summary><see cref="MakeRefusal"/> plus the block code and the whole seconds left (v2 requests only).</summary>
    public static RemexMessage MakeBlockedRefusal(string? correlationId, int retryAfterSeconds) =>
        MakeRefusal(correlationId) with { PairingErrorInfo = BlockInfo(retryAfterSeconds) };

    /// <summary><see cref="MakeVerificationFailure"/> plus the block this wrong proof started.</summary>
    public static RemexMessage MakeBlockedVerificationFailure(string? correlationId, int retryAfterSeconds) =>
        MakeVerificationFailure(correlationId) with { PairingErrorInfo = BlockInfo(retryAfterSeconds) };

    private static PairingErrorInfo BlockInfo(int retryAfterSeconds) => new()
    {
        Code = PairingProtocol.ErrorCodeBlocked,
        RetryAfterSeconds = retryAfterSeconds,
    };

    /// <summary>
    /// Handles an incoming <c>pairing_pin_request</c>: relays the currently-active pairing PIN over
    /// the pairing <c>/ws</c> socket so the Android app can auto-fill it without a trust-all HTTP
    /// fetch (ASI compliance, RemEx-1t0b). This is now the <em>only</em> PIN auto-fetch surface — the
    /// former <c>GET /pairing-pin</c> HTTP endpoint was retired (RemEx-0xp0) — and it carries exactly
    /// the capability that endpoint did: gated by the
    /// <see cref="TransportTrust.IsTrustedForPinAutoFetch"/> decision (computed at the <c>/ws</c> map
    /// site and passed in as <paramref name="isTrustedForPinAutoFetch"/>), it only ever
    /// <em>reads</em> an already-active PIN via <see cref="PairingService.TryGetActivePinInfo"/> — it
    /// never creates, extends, or mutates a session (it does not touch
    /// <c>AcquireNetworkPairingSessionAsync</c>).
    /// </summary>
    /// <returns>
    /// A <c>pairing_pin_response</c> whose payload is the active PIN when trusted, or null when the
    /// transport is untrusted OR no session is active. The two pin-less cases are byte-identical by
    /// design (the retired HTTP endpoint returned 404 for both; this preserves that
    /// indistinguishability), so a caller on an untrusted transport cannot probe whether a pairing
    /// session exists.
    /// </returns>
    public async Task<RemexMessage> HandlePairingPinRequestAsync(
        RemexMessage message, bool isTrustedForPinAutoFetch, CancellationToken ct)
    {
        PairingPinInfo? pinInfo = null;

        if (isTrustedForPinAutoFetch)
        {
            // TryGetActivePinInfo is a non-blocking _lock.Wait(0) snapshot that can transiently miss
            // under contention (why the old HTTP path retried). By the time a client asks, the session
            // is already active (AcquireNetworkPairingSessionAsync ran during pairing_request), so only lock
            // contention — not session absence — should cause a miss. A short retry covers it.
            for (var attempt = 0; attempt < 3; attempt++)
            {
                if (_pairingService.TryGetActivePinInfo(out var pin, out var expiresAtUnixMs))
                {
                    pinInfo = new PairingPinInfo(pin, expiresAtUnixMs);
                    break;
                }

                if (attempt < 2)
                    await Task.Delay(100, ct);
            }

            if (pinInfo is null)
                _logger.LogInformation("pairing_pin_request from a trusted transport, but no active PIN was readable.");
        }
        else
        {
            _logger.LogInformation("pairing_pin_request denied: transport is not trusted for PIN auto-fetch.");
        }

        return new RemexMessage
        {
            Type = MessageTypes.PairingPinResponse,
            CorrelationId = message.CorrelationId,
            // Null for BOTH "untrusted" and "no active session" — indistinguishable by design.
            PairingPin = pinInfo,
        };
    }

    // One text for every refusal before a session exists; a block now also says so and for how long (pairingErrorInfo).
    internal const string PairingRefusedText = "This PC isn't accepting pairing from the phone right now. Open pairing on the PC and try again.";

    private static RemexMessage MakeError(string errorText) => new()
    {
        Type = MessageTypes.PairingError,
        ErrorText = errorText,
    };

    /// <summary>Ends the session this connection was answered for, and leaves any newer one alone.</summary>
    public void CancelPairingSession(string sessionHostPublicKeyBase64) =>
        _pairingService.CancelPairingIfCurrent(sessionHostPublicKeyBase64);
}

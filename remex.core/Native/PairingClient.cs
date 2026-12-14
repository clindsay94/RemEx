using System.Security.Cryptography;
using System.Text;
using System.Net.WebSockets;
using Remex.Core.Messages;
using Remex.Core.Models;
using Remex.Core.Models.IPC;
using Remex.Core.Serialization;

namespace Remex.Core.Native;

public class PairingClient
{
    private readonly WebSocket _webSocket;
    private readonly Action<string>? _log;
    private ECDiffieHellman? _clientEcdh;
    private byte[]? _sessionKey;

    public string? ClientId { get; set; }

    /// <summary>
    /// On a successful <see cref="CompletePairingAsync"/>, holds the base64-encoded reconnect secret
    /// (the ECDH/HKDF-derived session key). The caller must persist this securely (Android keystore)
    /// and supply it on future connects so the host can verify proof-of-possession (PAIR-1). The host
    /// derives the identical key during pairing, so the secret itself is never sent over the wire.
    /// Null until pairing succeeds; cleared key material is never exposed beyond this value.
    /// </summary>
    public string? LastReconnectSecretBase64 { get; private set; }

    /// <summary>Why the last start or completion failed, for the native layer's error code.</summary>
    public PairingClientFailure LastFailure { get; private set; }

    /// <summary>Seconds the host said phone-opened pairing stays blocked; 0 unless <see cref="LastFailure"/> is Blocked.</summary>
    public int LastBlockSeconds { get; private set; }

    private const int MaxBlockSeconds = 900;

    // Constructor intentionally avoids any dependency on Microsoft.Extensions.Logging
    // because this type is invoked from the Android NativeAOT entrypoints
    // (AndroidNativeExports), which load before any DI container is built and
    // before Microsoft.Extensions.Logging.Abstractions can be resolved at runtime.
    public PairingClient(ClientWebSocket webSocket, Action<string>? log = null)
    {
        _webSocket = webSocket;
        _log = log;
    }

    // Test seam: lets a scripted WebSocket stand in for the ClientWebSocket without a network port.
    internal PairingClient(WebSocket webSocket, Action<string>? log = null)
    {
        _webSocket = webSocket;
        _log = log;
    }

    public async Task<PairingResponse?> StartPairingAsync(string clientName, string clientVersion, CancellationToken ct)
    {
        // Generate ephemeral P-256 ECDH keypair for client
        _clientEcdh = ECDiffieHellman.Create(ECCurve.NamedCurves.nistP256);

        var pubDer = _clientEcdh.PublicKey.ExportSubjectPublicKeyInfo();
        var clientPublicKeyBase64 = Convert.ToBase64String(pubDer);

        var req = new RemexMessage
        {
            Type = MessageTypes.PairingRequest,
            ProtocolVersion = 2,
            ClientId = ClientId,
            PairingRequest = new PairingRequest
            {
                ClientName = clientName,
                ClientVersion = clientVersion,
                ClientPublicKeyBase64 = clientPublicKeyBase64,
                ClientId = ClientId,
                PairingVersion = PairingProtocol.CurrentVersion,
            }
        };

        LastFailure = PairingClientFailure.None;
        LastBlockSeconds = 0;
        await MessageSerializer.SendAsync(_webSocket, req);
        _log?.Invoke("Sent PairingRequest with client ECDH P-256 public key to host.");

        RemexMessage? response = null;
        while (!ct.IsCancellationRequested)
        {
            response = await ReceiveMessageAsync(ct);
            if (IsClosed(response))
            {
                _log?.Invoke("Pairing socket closed before a PairingResponse arrived.");
                return null;
            }

            if (response?.Type == MessageTypes.PairingError)
            {
                // A v2 host refuses with pairing_error and keeps the socket open, so waiting on
                // would run out the whole handshake budget.
                _log?.Invoke($"Host refused the pairing request: {response.ErrorText}");
                LastFailure = RecordBlock(response) ? PairingClientFailure.Blocked : PairingClientFailure.Refused;
                return null;
            }

            if (response?.Type == MessageTypes.PairingResponse)
                break;

            _log?.Invoke($"Ignoring non-pairing message during handshake: {response?.Type}");
        }

        if (response?.PairingResponse is null)
        {
            _log?.Invoke("Handshake cancelled or failed to get PairingResponse.");
            return null;
        }

        return response.PairingResponse;
    }

    public async Task<bool> CompletePairingAsync(string pin, PairingResponse pairingResponse, CancellationToken ct)
    {
        if (_clientEcdh == null)
        {
            _log?.Invoke("No client keypair - must call StartPairingAsync first.");
            return false;
        }

        try
        {
            // Agree + KDF on receive
            using var hostPeer = ECDiffieHellman.Create();
            hostPeer.ImportSubjectPublicKeyInfo(Convert.FromBase64String(pairingResponse.HostPublicKeyBase64), out _);

            byte[] ss = _clientEcdh.DeriveRawSecretAgreement(hostPeer.PublicKey);

            // Derive session key via HKDF-SHA256(sharedSecret, salt=certSpkiHash, info="remex-pair-v1")
            var certSpkiHash = Convert.FromBase64String(pairingResponse.CertificateSpkiHashBase64);
            var info = Encoding.UTF8.GetBytes("remex-pair-v1");

            _sessionKey = HKDF.DeriveKey(HashAlgorithmName.SHA256, ss, outputLength: 32, salt: certSpkiHash, info: info);
            CryptographicOperations.ZeroMemory(ss);

            LastFailure = PairingClientFailure.None;
            LastBlockSeconds = 0;
            var isV2Host = pairingResponse.PairingVersion == PairingProtocol.CurrentVersion;

            if (!isV2Host)
            {
                // Legacy host (no pairingVersion): it proves the PIN first, and an unproven host
                // never sees our proof. Forging this needs the PIN, so it is no downgrade path.
                var expectedHostHmac = HMACSHA256.HashData(_sessionKey, Encoding.UTF8.GetBytes(pin));

                if (pairingResponse.PinHmacBase64 is null)
                {
                    _log?.Invoke("Host response carried no PIN HMAC; refusing to send a proof.");
                    LastFailure = PairingClientFailure.PinRejected;
                    return false;
                }

                var receivedHostHmac = Convert.FromBase64String(pairingResponse.PinHmacBase64);
                if (!CryptographicOperations.FixedTimeEquals(expectedHostHmac, receivedHostHmac))
                {
                    _log?.Invoke("PIN verification failed - computed HMAC does not match host's HMAC.");
                    LastFailure = PairingClientFailure.PinRejected;
                    return false;
                }

                _log?.Invoke("PIN verified successfully.");
            }

            // Compute client acknowledgment HMAC
            var ackMessage = "ack:" + pin;
            var clientAckHmac = HMACSHA256.HashData(_sessionKey, Encoding.UTF8.GetBytes(ackMessage));
            var clientAckHmacBase64 = Convert.ToBase64String(clientAckHmac);

            var comp = new RemexMessage
            {
                Type = MessageTypes.PairingComplete,
                ProtocolVersion = 2,
                ClientId = ClientId,
                PairingComplete = new PairingComplete
                {
                    ClientPinHmacBase64 = clientAckHmacBase64,
                    ClientId = ClientId
                }
            };
            await MessageSerializer.SendAsync(_webSocket, comp);
            _log?.Invoke("Sent PairingComplete with client ack HMAC. Waiting for host confirmation...");

            RemexMessage? confirm = null;
            while (!ct.IsCancellationRequested)
            {
                confirm = await ReceiveMessageAsync(ct);
                if (IsClosed(confirm))
                {
                    _log?.Invoke("Pairing socket closed before the host confirmed PairingComplete.");
                    return false;
                }

                if (confirm?.Type == MessageTypes.PairingComplete || confirm?.Type == MessageTypes.PairingError)
                    break;

                _log?.Invoke($"Ignoring non-pairing message during confirmation: {confirm?.Type}");
            }

            if (confirm != null && confirm.Type == MessageTypes.PairingComplete && confirm.CommandSuccess == true)
            {
                // v2: nothing is kept until the host has proved the PIN too, so a device that merely
                // answered on the PC's address cannot become trusted.
                if (isV2Host && !HostProofMatches(confirm.PairingResult?.HostProofBase64, pin))
                {
                    _log?.Invoke("Host proof missing or wrong; nothing saved.");
                    LastFailure = PairingClientFailure.HostProofInvalid;
                    return false;
                }

                // Capture the reconnect secret (session key) for the caller to persist BEFORE the
                // finally block zeroes the field. This is the proof-of-possession material (PAIR-1).
                if (_sessionKey is not null)
                {
                    LastReconnectSecretBase64 = Convert.ToBase64String(_sessionKey);
                }
                _log?.Invoke("Pairing successful.");
                return true;
            }

            _log?.Invoke($"Host rejected PairingComplete: {confirm?.ErrorText ?? confirm?.CommandMessage}");
            LastFailure = RecordBlock(confirm) ? PairingClientFailure.Blocked : PairingClientFailure.PinRejected;
            return false;
        }
        finally
        {
            // Clean up ephemeral key material
            _clientEcdh?.Dispose();
            _clientEcdh = null;
            if (_sessionKey != null)
            {
                CryptographicOperations.ZeroMemory(_sessionKey);
                _sessionKey = null;
            }
        }
    }

    /// <summary>
    /// Requests that the host relay the currently-active pairing PIN over this pairing socket
    /// (<see cref="MessageTypes.PairingPinRequest"/>) — the ASI-compliant replacement for the old
    /// trust-all HTTP auto-fetch. The response arrives on the same socket, is consumed here, and is
    /// returned synchronously; it is never routed through the native inbound callback, so it cannot
    /// be silently dropped as the RemEx-y6x6 file-transfer types were. Reuses the existing
    /// ignore-until-match receive loop, so a stray non-pin frame is skipped, not mis-handled.
    /// </summary>
    /// <returns>
    /// The PIN payload, or <c>null</c> when the host declines (untrusted transport OR no active
    /// session — deliberately indistinguishable) or the socket closes. Never mutates pairing state.
    /// </returns>
    public async Task<PairingPinInfo?> RequestPinAsync(CancellationToken ct)
    {
        var req = new RemexMessage
        {
            Type = MessageTypes.PairingPinRequest,
            ProtocolVersion = 2,
            ClientId = ClientId,
            CorrelationId = Guid.NewGuid().ToString("N")
        };

        await MessageSerializer.SendAsync(_webSocket, req);
        _log?.Invoke("Sent pairing_pin_request over the pairing socket.");

        while (!ct.IsCancellationRequested)
        {
            var response = await ReceiveMessageAsync(ct);
            if (response is null)
            {
                // Socket closed / receive failed — don't spin on a dead connection.
                _log?.Invoke("Pairing socket closed before a pairing_pin_response arrived.");
                return null;
            }

            if (response.Type == MessageTypes.PairingPinResponse)
                return response.PairingPin; // may be null: host declined or no active PIN

            _log?.Invoke($"Ignoring non-pin message during PIN fetch: {response.Type}");
        }

        return null;
    }

    private bool HostProofMatches(string? hostProofBase64, string pin)
    {
        if (hostProofBase64 is null || _sessionKey is null)
            return false;

        byte[] received;
        try
        {
            received = Convert.FromBase64String(hostProofBase64);
        }
        catch (FormatException)
        {
            return false;
        }

        var expected = HMACSHA256.HashData(
            _sessionKey, Encoding.UTF8.GetBytes(PairingProtocol.HostProofLabel + pin));
        return CryptographicOperations.FixedTimeEquals(expected, received);
    }

    // Only pairing_error with code "blocked" and at least 1 s counts; anything else is handled as before.
    private bool RecordBlock(RemexMessage? reply)
    {
        var info = reply?.PairingErrorInfo;
        if (reply?.Type != MessageTypes.PairingError
            || info is null
            || !string.Equals(info.Code, PairingProtocol.ErrorCodeBlocked, StringComparison.Ordinal)
            || info.RetryAfterSeconds < 1)
        {
            return false;
        }

        LastBlockSeconds = Math.Min(info.RetryAfterSeconds, MaxBlockSeconds);
        return true;
    }

    private async Task<RemexMessage?> ReceiveMessageAsync(CancellationToken ct)
    {
        return await MessageSerializer.ReceiveAsync(_webSocket, ct);
    }

    // ReceiveAsync yields null for a Close frame and for a malformed frame alike; only the former ends a handshake.
    private bool IsClosed(RemexMessage? message) => message is null && _webSocket.State != WebSocketState.Open;
}

public enum PairingClientFailure
{
    None,
    /// <summary>The host answered the pairing request with pairing_error.</summary>
    Refused,
    /// <summary>The PIN did not check out: the legacy host's HMAC, or the host's error reply.</summary>
    PinRejected,
    /// <summary>The host accepted our proof but its own was missing or wrong.</summary>
    HostProofInvalid,
    /// <summary>The host said wrong PINs have blocked pairing from a phone; see <see cref="PairingClient.LastBlockSeconds"/>.</summary>
    Blocked,
}

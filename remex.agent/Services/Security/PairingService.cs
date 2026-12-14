using System.Security.Cryptography;
using System.Text;
using Microsoft.Extensions.Logging;
using Remex.Core.Guards;
using Remex.Core.Models;
using Remex.Core.Services.Security;

namespace Remex.Agent.Services.Security;

/// <summary>
/// Implements pairing protocol v2 (RemEx-i9r99) with ECDH P-256:
/// 1. Client sends PairingRequest with its ECDH public key.
/// 2. Host derives the session key, HKDF(ECDH secret, salt = SPKI hash, info "remex-pair-v1"),
///    and answers with its own public key and certificate hash. Nothing in that reply depends on the PIN.
/// 3. The user types the PIN on the phone; the phone sends HMAC(sessionKey, "ack:" + PIN).
/// 4. Only when that proof is correct does the host return its own proof,
///    HMAC(sessionKey, <see cref="PairingProtocol.HostProofLabel"/> + PIN), which the phone checks
///    before it keeps anything. The different labels keep either proof from standing in for the other.
/// </summary>
public sealed class PairingService : IPairingService
{
    private readonly ILogger<PairingService> _logger;
    private readonly ICertificateService _certificateService;
    private readonly TimeProvider _timeProvider;
    private readonly SemaphoreSlim _lock = new(1, 1);

    // Pairing session state (only one active session at a time).
    // Design note: PairingService is registered as a singleton. To avoid concurrent
    // sessions corrupting each other's ECDH material, we enforce a single-active-session
    // constraint via a semaphore that rejects (rather than queues) concurrent StartPairingAsync
    // calls. This is simpler than a per-connection ConcurrentDictionary because RemEx is a
    // single-host / single-client product — simultaneous pairing from two clients is always a
    // misuse and should be surfaced as an error, not silently interleaved.
    private byte[]? _sharedSecret; // ECDH-derived shared secret
    private byte[]? _sessionKey;   // HKDF-derived session key
    private string? _activePin;
    private long _expiresAtUnixMs;
    private ECDiffieHellman? _hostEcdh; // P-256 private key
    private string? _hostPublicKeyBase64;
    private string? _clientPublicKeyBase64;

    // PIN guessing throttle (RemEx-i9r99). The count, strikes and block are host-wide and survive
    // CancelPairingCore and StartPairingCore: when they reset with every session, a peer could
    // disconnect after four guesses and start again at once. Every 5th wrong proof cancels the
    // session (it makes no new PIN) and blocks phone-opened pairing for 30 s, doubling per strike
    // to 15 min. The phone app closes its socket after every wrong PIN, so every wrong PIN ends the
    // session and only the count carries over. Only a correct proof or the PC user CREATING a
    // session resets them (K4): a PC click that joins a phone-opened session resets nothing, or a
    // peer's four guesses on a live PIN would be forgiven.
    private int _failedProofCount;
    private int _strikes;
    // UTC ticks, 0 for none: a long so the UI can read it without the lock and without tearing.
    private long _networkBlockedUntilTicks;
    private const int MaxFailedHmacAttempts = 5;
    private static readonly TimeSpan FirstBlock = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan MaxBlock = TimeSpan.FromMinutes(15);

    // Short session lifetime limits the window for online brute-force. A legitimate user
    // receiving the PIN out-of-band and entering it on Android comfortably fits in ~2 minutes;
    // the session can always be restarted. Previously 600s, which left a 10-minute grinding window.
    private const int PairingTimeoutSeconds = 120;

    public event Action<string, long>? PinDisplayed;
    public event Action? PinCleared;
    public event Action<DateTimeOffset?>? PhonePairingBlockChanged;

    public PairingService(
        ILogger<PairingService> logger,
        ICertificateService certificateService,
        TimeProvider? timeProvider = null)
    {
        _logger = Guard.NotNull(logger);
        _certificateService = Guard.NotNull(certificateService);
        _timeProvider = timeProvider ?? TimeProvider.System;
    }

    public bool IsPairingActive =>
        _activePin is not null && _timeProvider.GetUtcNow().ToUnixTimeMilliseconds() < _expiresAtUnixMs;

    public DateTimeOffset? PhonePairingBlockedUntil
    {
        get
        {
            var until = NetworkBlockedUntil;
            return until.UtcTicks != 0 && _timeProvider.GetUtcNow() < until ? until : null;
        }
    }

    /// <summary>
    /// Whole seconds until phone-opened pairing is accepted again (rounded up, 1 to 900), or 0 when
    /// there is no block. Lock-free; reads the same deadline as <see cref="PhonePairingBlockedUntil"/>.
    /// </summary>
    public int GetPhonePairingBlockRemainingSeconds()
    {
        var until = NetworkBlockedUntil;
        var now = _timeProvider.GetUtcNow();
        if (until.UtcTicks == 0 || now >= until)
            return 0;

        var seconds = (long)Math.Ceiling((until - now).TotalSeconds);
        return (int)Math.Clamp(seconds, 1, (long)MaxBlock.TotalSeconds);
    }

    public async Task<PairingState> StartPairingAsync(CancellationToken ct)
    {
        // Acquire the lock, allowing up to 1000ms to resolve any transient background operations
        // (like a cancellation from a previously disconnected socket) without throwing false errors.
        if (!await _lock.WaitAsync(1000, ct))
        {
            throw new InvalidOperationException(
                "A pairing session is already in progress. " +
                "Only one pairing session is permitted at a time.");
        }
        try
        {
            if (IsPairingActive)
            {
                throw new InvalidOperationException(
                    "A pairing session is already active. " +
                    "Wait for the current session to complete or expire before starting a new one.");
            }

            return StartPairingCore(PairingSessionOrigin.Pc);
        }
        finally
        {
            _lock.Release();
        }
    }

    // PC side only (Show PIN / QR). Never consults the block, so the PC user cannot be locked out.
    public async Task<PairingState> GetOrStartPairingAsync(CancellationToken ct)
    {
        if (!await _lock.WaitAsync(1000, ct))
        {
            throw new InvalidOperationException(
                "A pairing session is already in progress. " +
                "Only one pairing session is permitted at a time.");
        }

        try
        {
            return IsPairingActive ? GetActiveStateCore() : StartPairingCore(PairingSessionOrigin.Pc);
        }
        finally
        {
            _lock.Release();
        }
    }

    /// <summary>
    /// Joins the active session, or opens one for a phone's <c>pairing_request</c>. Returns null,
    /// and creates nothing, while too many wrong PINs keep phone-opened pairing blocked.
    /// </summary>
    public async Task<PairingSessionAcquisition?> AcquireNetworkPairingSessionAsync(CancellationToken ct)
    {
        if (!await _lock.WaitAsync(1000, ct))
        {
            throw new InvalidOperationException(
                "A pairing session is already in progress. " +
                "Only one pairing session is permitted at a time.");
        }

        try
        {
            if (IsPairingActive)
            {
                return new PairingSessionAcquisition(GetActiveStateCore(), StartedNewSession: false);
            }

            if (_timeProvider.GetUtcNow() < NetworkBlockedUntil)
            {
                _logger.LogWarning(
                    "Pairing request refused: phone-opened pairing is blocked until {Until} after repeated wrong PINs.",
                    NetworkBlockedUntil);
                return null;
            }

            return new PairingSessionAcquisition(StartPairingCore(PairingSessionOrigin.Network), StartedNewSession: true);
        }
        finally
        {
            _lock.Release();
        }
    }

    public string GetActivePin()
    {
        if (_activePin is null || !IsPairingActive)
            throw new InvalidOperationException("No active pairing session.");
        return _activePin;
    }

    public bool TryGetActivePinInfo(out string pin, out long expiresAtUnixMs)
    {
        if (!_lock.Wait(0))
        {
            pin = string.Empty;
            expiresAtUnixMs = 0;
            return false;
        }

        try
        {
            if (_activePin is not null && IsPairingActive)
            {
                pin = _activePin;
                expiresAtUnixMs = _expiresAtUnixMs;
                return true;
            }

            pin = string.Empty;
            expiresAtUnixMs = 0;
            return false;
        }
        finally
        {
            _lock.Release();
        }
    }

    // Delegates so failure accounting lives in one place.
    public async Task<bool> VerifyClientHmacAsync(string clientHmacBase64, CancellationToken ct)
    {
        var result = await VerifyClientHmacAndCaptureSecretAsync(clientHmacBase64, ct);
        CryptographicOperations.ZeroMemory(result.ReconnectSecret);
        return result.Verified;
    }

    // Constant-time comparison of the client-supplied acknowledgement HMAC against the expected
    // value. The client sends its HMAC base64-encoded; we decode to RAW bytes and compare those
    // (PAIR-6 / RemEx-29e). Comparing the base64 TEXT instead would compare encoding artifacts,
    // and malformed base64 must fail closed (return false) rather than throw out of the verify
    // path. Mirrors the client side in PairingClient. expectedHmac is always 32 bytes; FixedTimeEquals
    // returns false on any length mismatch without leaking timing.
    private bool HmacMatches(byte[] expectedHmac, string clientHmacBase64)
    {
        byte[] clientHmac;
        try
        {
            clientHmac = Convert.FromBase64String(clientHmacBase64);
        }
        catch (FormatException)
        {
            _logger.LogWarning("Pairing verification failed: client acknowledgement HMAC was not valid base64.");
            return false;
        }

        return CryptographicOperations.FixedTimeEquals(expectedHmac, clientHmac);
    }

    public Task<PairingVerificationResult> VerifyClientHmacAndCaptureSecretAsync(
        string clientHmacBase64, CancellationToken ct) =>
        VerifyClientHmacAndCaptureSecretAsync(clientHmacBase64, expectedHostPublicKeyBase64: null, ct);

    /// <summary>
    /// As above, but when <paramref name="expectedHostPublicKeyBase64"/> is set the proof is checked
    /// only if it names the active session; a proof from a connection answered for an older session
    /// is refused and not counted (K2).
    /// </summary>
    public async Task<PairingVerificationResult> VerifyClientHmacAndCaptureSecretAsync(
        string clientHmacBase64, string? expectedHostPublicKeyBase64, CancellationToken ct)
    {
        await _lock.WaitAsync(ct);
        try
        {
            if (_activePin is null || !IsPairingActive)
            {
                _logger.LogWarning("Pairing verification attempted but no active session or session expired.");
                return new PairingVerificationResult(false, []);
            }

            if (expectedHostPublicKeyBase64 is not null
                && !string.Equals(expectedHostPublicKeyBase64, _hostPublicKeyBase64, StringComparison.Ordinal))
            {
                _logger.LogWarning("Pairing verification refused: the proof came from a connection answered for another session.");
                return new PairingVerificationResult(false, []);
            }

            if (_sessionKey is null)
            {
                _logger.LogWarning("Pairing verification attempted but session key not yet derived (client public key not received).");
                return new PairingVerificationResult(false, []);
            }

            // Compute expected HMAC: HMAC-SHA256(sessionKey, "ack:" + PIN)
            var ackMessage = Encoding.UTF8.GetBytes("ack:" + _activePin);
            var expectedHmac = HMACSHA256.HashData(_sessionKey, ackMessage);
            var match = HmacMatches(expectedHmac, clientHmacBase64);

            if (match)
            {
                // Capture a copy of the session key BEFORE CancelPairingCore zeroes it. This becomes
                // the per-client reconnect secret persisted by the registry — the client derives the
                // identical key during pairing, so no secret is ever transmitted over the wire.
                var reconnectSecret = (byte[])_sessionKey.Clone();
                var hostProof = Convert.ToBase64String(HMACSHA256.HashData(
                    _sessionKey, Encoding.UTF8.GetBytes(PairingProtocol.HostProofLabel + _activePin)));
                _logger.LogInformation("Pairing verification successful; reconnect secret captured.");
                ResetThrottleCore();
                CancelPairingCore(); // Consume the session.
                return new PairingVerificationResult(true, reconnectSecret, hostProof);
            }

            _failedProofCount++;
            _logger.LogWarning(
                "Pairing verification failed — HMAC mismatch ({Attempts}/{Max}).",
                _failedProofCount,
                MaxFailedHmacAttempts);

            var blockSeconds = 0;
            if (_failedProofCount >= MaxFailedHmacAttempts)
            {
                _failedProofCount = 0;
                _strikes++;
                var block = BlockFor(_strikes);
                blockSeconds = (int)block.TotalSeconds;
                SetNetworkBlockCore(_timeProvider.GetUtcNow() + block);
                _logger.LogWarning(
                    "Maximum failed PIN attempts reached — burning the pairing session and blocking phone-opened pairing for {Seconds} s (strike {Strike}). Opening pairing on the PC still works.",
                    (int)block.TotalSeconds,
                    _strikes);
                CancelPairingCore();
            }

            return new PairingVerificationResult(false, [], BlockSeconds: blockSeconds);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error during pairing verification.");
            return new PairingVerificationResult(false, []);
        }
        finally
        {
            _lock.Release();
        }
    }

    public void CancelPairing()
    {
        _lock.Wait();
        try
        {
            CancelPairingCore();
        }
        finally
        {
            _lock.Release();
        }
    }

    /// <summary>Cancels the active session only if it is the one with this host key.</summary>
    public void CancelPairingIfCurrent(string hostPublicKeyBase64)
    {
        _lock.Wait();
        try
        {
            if (string.Equals(_hostPublicKeyBase64, hostPublicKeyBase64, StringComparison.Ordinal))
                CancelPairingCore();
        }
        finally
        {
            _lock.Release();
        }
    }

    private static TimeSpan BlockFor(int strikes)
    {
        var seconds = FirstBlock.TotalSeconds * (1L << Math.Clamp(strikes - 1, 0, 30));
        return TimeSpan.FromSeconds(Math.Min(seconds, MaxBlock.TotalSeconds));
    }

    private void ResetThrottleCore()
    {
        _failedProofCount = 0;
        _strikes = 0;
        SetNetworkBlockCore(DateTimeOffset.MinValue);
    }

    private DateTimeOffset NetworkBlockedUntil => new(Volatile.Read(ref _networkBlockedUntilTicks), TimeSpan.Zero);

    // The only writer of the block deadline; MinValue clears it.
    private void SetNetworkBlockCore(DateTimeOffset until)
    {
        var ticks = until.UtcTicks;
        if (Interlocked.Exchange(ref _networkBlockedUntilTicks, ticks) == ticks)
            return;

        try { PhonePairingBlockChanged?.Invoke(ticks == 0 ? null : new DateTimeOffset(ticks, TimeSpan.Zero)); }
        catch (Exception ex) { _logger.LogWarning(ex, "PhonePairingBlockChanged handler threw."); }
    }

    // Does not touch the throttle: a burned or abandoned session must not forgive its guesses.
    private void CancelPairingCore()
    {
        _activePin = null;
        if (_sharedSecret != null)
        {
            CryptographicOperations.ZeroMemory(_sharedSecret);
            _sharedSecret = null;
        }
        if (_sessionKey != null)
        {
            CryptographicOperations.ZeroMemory(_sessionKey);
            _sessionKey = null;
        }
        _hostPublicKeyBase64 = null;
        _clientPublicKeyBase64 = null;
        _hostEcdh?.Dispose();
        _hostEcdh = null;
        _expiresAtUnixMs = 0;
        _logger.LogInformation("Pairing session cancelled/consumed.");

        try { PinCleared?.Invoke(); }
        catch (Exception ex) { _logger.LogWarning(ex, "PinCleared handler threw."); }
    }

    /// <summary>
    /// Derives the session key from the client's public key and the host's private key.
    /// Must be called after receiving the client's PairingRequest and before sending PairingResponse.
    /// Returns nothing: under v2 the response carries no PIN-derived value.
    /// </summary>
    public async Task DeriveSessionKeyAsync(string clientPublicKeyBase64, CancellationToken ct)
    {
        await _lock.WaitAsync(ct);
        try
        {
            if (_hostEcdh is null || _activePin is null)
                throw new InvalidOperationException("No active pairing session.");

            if (_clientPublicKeyBase64 is not null)
            {
                if (string.Equals(_clientPublicKeyBase64, clientPublicKeyBase64, StringComparison.Ordinal))
                {
                    if (_sessionKey is not null)
                    {
                        _logger.LogInformation("Pairing request reused the active client binding.");
                        return;
                    }
                }
                else
                {
                    throw new InvalidOperationException(
                        "The active pairing session is already bound to a different client. " +
                        "Wait for it to complete, expire, or cancel before retrying.");
                }
            }

            // Import client public key
            using var clientPeer = ECDiffieHellman.Create();
            clientPeer.ImportSubjectPublicKeyInfo(Convert.FromBase64String(clientPublicKeyBase64), out _);

            if (_sharedSecret != null)
            {
                CryptographicOperations.ZeroMemory(_sharedSecret);
                _sharedSecret = null;
            }

            // Perform P-256 key agreement
            var sharedSecret = _hostEcdh.DeriveRawSecretAgreement(clientPeer.PublicKey);

            // Derive session key via HKDF-SHA256
            // Salt = certificate SPKI hash (binds to the TLS cert)
            // Info = "remex-pair-v1" (domain separation)
            var certSpkiHash = Convert.FromBase64String(_certificateService.GetSpkiSha256Base64());
            var sessionKeyBytes = HKDF.DeriveKey(
                HashAlgorithmName.SHA256,
                sharedSecret,
                outputLength: 32,
                salt: certSpkiHash,
                info: Encoding.UTF8.GetBytes("remex-pair-v1"));
            _sharedSecret = sharedSecret;
            _clientPublicKeyBase64 = clientPublicKeyBase64;
            _sessionKey = sessionKeyBytes;

            _logger.LogInformation("Session key derived from ECDH P-256.");
        }
        finally
        {
            _lock.Release();
        }
    }

    private static string GeneratePin()
    {
        // Generates a cryptographically secure 6-digit PIN
        var pin = RandomNumberGenerator.GetInt32(0, 1_000_000);
        return pin.ToString("D6");
    }

    // The origin is not stored: it only decides whether creating the session resets the throttle (K12).
    // A PC click that joins an active session resets nothing, because nothing is created.
    private PairingState StartPairingCore(PairingSessionOrigin origin)
    {
        if (origin == PairingSessionOrigin.Pc)
            ResetThrottleCore();

        if (_sharedSecret != null)
        {
            CryptographicOperations.ZeroMemory(_sharedSecret);
            _sharedSecret = null;
        }

        if (_sessionKey != null)
        {
            CryptographicOperations.ZeroMemory(_sessionKey);
            _sessionKey = null;
        }

        _hostEcdh?.Dispose();
        _hostEcdh = ECDiffieHellman.Create(ECCurve.NamedCurves.nistP256);

        var hostPubDer = _hostEcdh.PublicKey.ExportSubjectPublicKeyInfo();
        _hostPublicKeyBase64 = Convert.ToBase64String(hostPubDer);

        _activePin = GeneratePin();
        _expiresAtUnixMs = _timeProvider.GetUtcNow().AddSeconds(PairingTimeoutSeconds).ToUnixTimeMilliseconds();

        _clientPublicKeyBase64 = null;

        // Never log the PIN value: the retained in-memory log buffer is a disclosure surface
        // (VULN-1, RemEx-s032.1). The PIN is surfaced to the user via the PinDisplayed event below.
        _logger.LogInformation("Pairing session started. PIN is displayed on the host screen (not logged). Expires at: {Expiry}.",
            DateTimeOffset.FromUnixTimeMilliseconds(_expiresAtUnixMs));

        try { PinDisplayed?.Invoke(_activePin, _expiresAtUnixMs); }
        catch (Exception ex) { _logger.LogWarning(ex, "PinDisplayed handler threw."); }

        return new PairingState(_hostPublicKeyBase64, _activePin, _expiresAtUnixMs);
    }

    private PairingState GetActiveStateCore()
    {
        if (_activePin is null || _hostPublicKeyBase64 is null || !IsPairingActive)
        {
            throw new InvalidOperationException("No active pairing session.");
        }

        return new PairingState(_hostPublicKeyBase64, _activePin, _expiresAtUnixMs);
    }
}

public sealed record PairingSessionAcquisition(PairingState State, bool StartedNewSession);

/// <summary>Who created a pairing session: the PC user (Show PIN, QR) or a phone's pairing_request.</summary>
public enum PairingSessionOrigin
{
    Pc,
    Network,
}

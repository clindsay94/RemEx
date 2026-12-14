namespace Remex.Core.Services.Security;

public interface IPairingService
{
    Task<PairingState> StartPairingAsync(CancellationToken ct);
    Task<PairingState> GetOrStartPairingAsync(CancellationToken ct);
    Task DeriveSessionKeyAsync(string clientPublicKeyBase64, CancellationToken ct);
    string GetActivePin();
    bool TryGetActivePinInfo(out string pin, out long expiresAtUnixMs);
    bool IsPairingActive { get; }
    Task<bool> VerifyClientHmacAsync(string clientHmacBase64, CancellationToken ct);
    void CancelPairing();

    /// <summary>
    /// Raised when a new pairing PIN becomes active. The desktop UI subscribes to this
    /// to show the PIN to the user so they can enter it on their phone.
    /// Args: (pin, expiresAtUnixMs).
    /// </summary>
    event Action<string, long>? PinDisplayed;

    /// <summary>
    /// Raised when an active PIN session ends (consumed, expired, or cancelled).
    /// </summary>
    event Action? PinCleared;

    /// <summary>
    /// The instant until which pairing opened from a phone is refused after too many wrong PINs, or
    /// null when there is no block or it has passed. Only the deadline is exposed, never the count.
    /// </summary>
    DateTimeOffset? PhonePairingBlockedUntil { get; }

    /// <summary>
    /// Raised under the service lock when a block starts or grows (the new instant) or a reset clears
    /// it (null, possibly for a deadline that had already passed). Not raised when a block runs out.
    /// Handlers must post elsewhere and never call back into the service.
    /// </summary>
    event Action<DateTimeOffset?>? PhonePairingBlockChanged;
}

public sealed record PairingState(string HostPublicKeyBase64, string Pin, long ExpiresAtUnixMs);

/// <summary>
/// Result of a PIN-HMAC verification that also captures the reconnect secret on success.
/// <see cref="ReconnectSecret"/> is the ECDH/HKDF-derived session key (32 bytes) bound to the
/// paired client; it is empty when <see cref="Verified"/> is false. <see cref="HostProofBase64"/> is
/// the host's v2 proof, HMAC(sessionKey, host label + PIN), and is set only when the client's proof
/// was correct. <see cref="BlockSeconds"/> is the full block length in whole seconds when this wrong
/// proof started a block, and 0 for every other result.
/// </summary>
public sealed record PairingVerificationResult(
    bool Verified, byte[] ReconnectSecret, string? HostProofBase64 = null, int BlockSeconds = 0);

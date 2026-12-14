using System.Text.Json.Serialization;

namespace Remex.Core.Models;

/// <summary>
/// Pairing protocol v2 (RemEx-i9r99): the phone proves the PIN first, and the PC sends its own proof
/// only in the success reply, so nothing an unpaired peer receives lets it test PIN guesses offline.
/// </summary>
public static class PairingProtocol
{
    public const int CurrentVersion = 2;

    /// <summary>
    /// Prefix of the PC's proof, HMAC(sessionKey, label + PIN). The phone's proof uses "ack:", so
    /// neither can be replayed as the other.
    /// </summary>
    public const string HostProofLabel = "remex-pair-v2-host:";

    /// <summary><see cref="PairingErrorInfo.Code"/> for a refusal while phone-opened pairing is blocked.</summary>
    public const string ErrorCodeBlocked = "blocked";
}

public sealed record PairingRequest
{
    [JsonPropertyName("clientPublicKey")] public required string ClientPublicKeyBase64 { get; init; }
    [JsonPropertyName("clientName")] public required string ClientName { get; init; }
    [JsonPropertyName("clientVersion")] public required string ClientVersion { get; init; }
    [JsonPropertyName("clientId")] public string? ClientId { get; init; }

    // No initializer on purpose: an older client omits the field and must read as 0, never as 2.
    [JsonPropertyName("pairingVersion")] public int PairingVersion { get; init; }
}

public sealed record PairingResponse
{
    [JsonPropertyName("hostPublicKey")] public required string HostPublicKeyBase64 { get; init; }
    [JsonPropertyName("hostId")] public required string HostId { get; init; }
    [JsonPropertyName("hostName")] public required string HostName { get; init; }
    [JsonPropertyName("certificateSpkiHash")] public required string CertificateSpkiHashBase64 { get; init; }

    /// <summary>
    /// v1 only: HMAC(sessionKey, PIN), which let any peer test PIN guesses offline. A v2 host never
    /// sends it; the client still reads it from an older host that answers in the v1 shape.
    /// </summary>
    [JsonPropertyName("pinHmac")] public string? PinHmacBase64 { get; init; }

    // Absent (0) means a v1 host. No initializer, for the same reason as on PairingRequest.
    [JsonPropertyName("pairingVersion")] public int PairingVersion { get; init; }

    /// <summary>
    /// True when this host can relay the active pairing PIN over the pairing <c>/ws</c> socket via
    /// <c>pairing_pin_request</c>/<c>pairing_pin_response</c>. New optional handshake field; it does
    /// not bump <c>protocolVersion</c> — an absent/false value means an older host, and the client
    /// simply falls back to manual PIN entry (or, for legacy apps, the retained HTTP auto-fetch).
    /// </summary>
    [JsonPropertyName("supportsPinAutoFetch")] public bool SupportsPinAutoFetch { get; init; }
}

public sealed record PairingComplete
{
    [JsonPropertyName("clientPinHmac")] public required string ClientPinHmacBase64 { get; init; }
    [JsonPropertyName("clientId")] public string? ClientId { get; init; }
}

/// <summary>
/// v2 success payload, carried on the host's <c>pairing_complete</c> reply only after the phone's proof
/// checked out. The phone must verify it before it keeps any trust, secret or certificate pin.
/// </summary>
public sealed record PairingResult
{
    /// <summary>Base64 HMAC-SHA256(sessionKey, <see cref="PairingProtocol.HostProofLabel"/> + PIN).</summary>
    [JsonPropertyName("hostProof")] public string? HostProofBase64 { get; init; }
}

/// <summary>
/// Optional detail on a <c>pairing_error</c> (RemEx-ctcxv.27). Sent only while wrong PINs have blocked
/// phone-opened pairing; it reveals that a block is active and its remaining whole seconds, nothing else.
/// A client that gets a <c>pairing_error</c> without it treats the reply as before.
/// </summary>
public sealed record PairingErrorInfo
{
    /// <summary>Only <see cref="PairingProtocol.ErrorCodeBlocked"/> today; an unknown code means "no detail".</summary>
    [JsonPropertyName("code")] public string? Code { get; init; }

    // No initializer: an absent value must read as 0, which a client treats as "no block".
    [JsonPropertyName("retryAfterSeconds")] public int RetryAfterSeconds { get; init; }
}

/// <summary>
/// Host → client reconnect challenge (proof-of-possession). Sent when an already-paired client
/// reconnects. The client must answer with a <see cref="ReconnectProof"/> computed as
/// HMAC-SHA256(reconnectSecret, nonce). New optional handshake message in RemEx 2.0; it does not
/// bump <c>protocolVersion</c> — clients that do not understand it simply never authenticate via
/// the registry path and must re-pair.
/// </summary>
public sealed record ReconnectChallenge
{
    /// <summary>Base64-encoded random nonce the client must sign with its reconnect secret.</summary>
    [JsonPropertyName("nonce")] public required string NonceBase64 { get; init; }
}

/// <summary>
/// Client → host reconnect proof. Carries HMAC-SHA256(reconnectSecret, nonce) over the nonce from
/// the matching <see cref="ReconnectChallenge"/>, proving possession of the secret established at
/// pairing time without ever transmitting the secret itself.
/// </summary>
public sealed record ReconnectProof
{
    /// <summary>Base64-encoded HMAC-SHA256(reconnectSecret, nonce).</summary>
    [JsonPropertyName("proofHmac")] public required string ProofHmacBase64 { get; init; }
    [JsonPropertyName("clientId")] public string? ClientId { get; init; }
}

/// <summary>
/// Host → client acknowledgement of a verified <see cref="ReconnectProof"/>. The host sends it only
/// when the proof checks out, so <see cref="Success"/> is always <c>true</c> on the wire today; the
/// field exists so a future host can say "no" explicitly instead of staying silent.
/// </summary>
public sealed record ReconnectResult([property: JsonPropertyName("success")] bool Success)
{
    /// <summary>Parameterless for the source-generated deserializer; <see cref="Success"/> is <c>init</c>.</summary>
    public ReconnectResult() : this(false) { }
}

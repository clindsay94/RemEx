using System.Buffers.Text;
using System.Security.Cryptography;
using System.Text;
using Remex.Core.Guards;
using Remex.Core.Validation;

namespace Remex.Agent.Services.PhoneScreen;

/// <summary>
/// The admission tokens for <c>/ws/phone-screen</c> (RemEx-lycq5, spec §3.1 step 4): one pending token per
/// phone, minted by the PC when it asks, spent once by that phone's uplink.
/// </summary>
/// <remarks>
/// The token travels to the phone inside <c>phone_screen_request</c> on its proven <c>/ws</c> session, so
/// presenting it on the uplink proves the uplink belongs to the request the PC actually sent. It is checked
/// AFTER the proof-of-possession challenge, never instead of it.
/// </remarks>
public sealed class PhoneScreenOfferRegistry
{
    internal const long TokenLifetimeMs = 90_000;
    private const int TokenBytes = 32;

    private readonly Func<long> _nowMs;
    private readonly Lock _gate = new();
    private readonly Dictionary<string, Pending> _pending = new(StringComparer.Ordinal);

    public PhoneScreenOfferRegistry()
        : this(static () => Environment.TickCount64)
    {
    }

    /// <summary>Test seam for the clock.</summary>
    internal PhoneScreenOfferRegistry(Func<long> nowMs)
    {
        _nowMs = Guard.NotNull(nowMs);
    }

    /// <summary>
    /// A fresh token for <paramref name="clientId"/>'s uplink to <paramref name="requestId"/>. Replaces any
    /// token that phone still holds.
    /// </summary>
    public string Mint(string clientId, string requestId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(clientId);
        if (!PhoneScreenValidation.IsWellFormedId(requestId))
            throw new ArgumentException("The request id is not a well-formed id.", nameof(requestId));

        Span<byte> random = stackalloc byte[TokenBytes];
        RandomNumberGenerator.Fill(random);
        var token = Base64Url.EncodeToString(random);

        lock (_gate)
        {
            _pending[clientId] = new Pending(Encoding.ASCII.GetBytes(token), requestId, _nowMs() + TokenLifetimeMs);
        }

        return token;
    }

    /// <summary>
    /// Spends <paramref name="clientId"/>'s token if <paramref name="token"/> is it and it has not expired.
    /// A wrong token leaves the right one pending.
    /// </summary>
    public bool TryRedeem(string clientId, string token, out string requestId)
    {
        requestId = string.Empty;
        if (string.IsNullOrWhiteSpace(clientId) || !PhoneScreenValidation.IsWellFormedToken(token))
            return false;

        var presented = Encoding.ASCII.GetBytes(token);
        lock (_gate)
        {
            // Looked up by the presenting phone's own id: a token minted for another phone is not found.
            if (!_pending.TryGetValue(clientId, out var pending))
                return false;

            if (_nowMs() >= pending.ExpiresAtMs)
            {
                _pending.Remove(clientId);
                return false;
            }

            if (!CryptographicOperations.FixedTimeEquals(pending.Token, presented))
                return false;

            _pending.Remove(clientId);
            requestId = pending.RequestId;
            return true;
        }
    }

    /// <summary>Drops whatever token <paramref name="clientId"/> holds.</summary>
    public void Revoke(string clientId)
    {
        if (string.IsNullOrWhiteSpace(clientId))
            return;

        lock (_gate)
        {
            _pending.Remove(clientId);
        }
    }

    private sealed record Pending(byte[] Token, string RequestId, long ExpiresAtMs);
}

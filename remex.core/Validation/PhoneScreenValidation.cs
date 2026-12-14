using System.Diagnostics.CodeAnalysis;
using Remex.Core.Messages.PhoneScreen;

namespace Remex.Core.Validation;

/// <summary>
/// What the PC accepts from a phone about its screen stream (RemEx-lycq5, spec §3.3).
/// </summary>
/// <remarks>
/// Each <c>TryValidate*</c> returns a short English error for the log when it refuses; none of it is
/// shown to the user. NativeAOT-safe: no reflection, no regex.
/// </remarks>
public static class PhoneScreenValidation
{
    public const int MaxDimension = 8192;
    public const int MaxFps = 120;

    /// <summary>100 Mbps: far above anything a phone encoder produces, low enough to reject nonsense.</summary>
    public const int MaxBitrateKbps = 100_000;

    public const int MaxIdLength = 64;
    public const int MaxEncoderNameLength = 128;
    public const int MaxReasonLength = 32;

    /// <summary>32 random bytes in unpadded base64url.</summary>
    public const int TokenLength = 43;

    /// <summary>The <c>EndReason</c> for a reason that is absent or not a machine code.</summary>
    public const string UnknownReason = "unknown";

    public static bool TryValidateMeta(PhoneScreenMetaPayload? meta, [NotNullWhen(false)] out string? error)
    {
        error = meta switch
        {
            null => "missing payload",
            _ when !IsWellFormedId(meta.SessionId) => "malformed sessionId",
            _ when meta.StreamSerial < 0 => "negative streamSerial",
            _ when meta.Width is < 1 or > MaxDimension || meta.Height is < 1 or > MaxDimension =>
                $"dimensions {meta.Width}x{meta.Height} outside 1..{MaxDimension}",
            _ when meta.Rotation is not (0 or 90 or 180 or 270) => $"rotation {meta.Rotation} is not a quarter turn",
            _ when meta.Fps is < 1 or > MaxFps => $"fps {meta.Fps} outside 1..{MaxFps}",
            _ when meta.BitrateKbps is < 1 or > MaxBitrateKbps => $"bitrateKbps {meta.BitrateKbps} outside 1..{MaxBitrateKbps}",
            _ when meta.EncoderName is { } name && !IsPlainText(name, MaxEncoderNameLength) => "malformed encoderName",
            _ when meta.CapturedScope is not (PhoneScreenCapturedScopes.Screen or PhoneScreenCapturedScopes.App) =>
                "unknown capturedScope",
            _ => null,
        };
        return error is null;
    }

    /// <remarks>The reason is not judged here; read it through <see cref="NormalizeReason"/>.</remarks>
    public static bool TryValidateResponse(PhoneScreenResponsePayload? response, [NotNullWhen(false)] out string? error)
    {
        error = response switch
        {
            null => "missing payload",
            _ when !IsWellFormedId(response.RequestId) => "malformed requestId",
            _ => null,
        };
        return error is null;
    }

    /// <remarks>The reason is not judged here; read it through <see cref="NormalizeReason"/>.</remarks>
    public static bool TryValidateState(PhoneScreenStatePayload? state, [NotNullWhen(false)] out string? error)
    {
        error = state switch
        {
            null => "missing payload",
            _ when !IsWellFormedId(state.SessionId) => "malformed sessionId",
            _ when state.State is not (PhoneScreenStates.Started or PhoneScreenStates.Stopped) => "unknown state",
            _ => null,
        };
        return error is null;
    }

    public static bool TryValidateOffer(PhoneScreenOfferPayload? offer, [NotNullWhen(false)] out string? error)
    {
        error = offer switch
        {
            null => "missing payload",
            _ when !IsWellFormedId(offer.OfferId) => "malformed offerId",
            _ => null,
        };
        return error is null;
    }

    /// <summary>Exactly <see cref="TokenLength"/> base64url characters, no padding.</summary>
    public static bool IsWellFormedToken([NotNullWhen(true)] string? token)
    {
        if (token is null || token.Length != TokenLength)
        {
            return false;
        }

        foreach (var c in token)
        {
            if (!IsIdChar(c))
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>1 to <see cref="MaxIdLength"/> ASCII letters, digits, '-' or '_'.</summary>
    public static bool IsWellFormedId([NotNullWhen(true)] string? id)
    {
        if (string.IsNullOrEmpty(id) || id.Length > MaxIdLength)
        {
            return false;
        }

        foreach (var c in id)
        {
            if (!IsIdChar(c))
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>
    /// The phone's reason as a machine code: kept if it is 1 to <see cref="MaxReasonLength"/> characters
    /// of <c>[a-z_]</c>, otherwise <see cref="UnknownReason"/>. Never display text.
    /// </summary>
    public static string NormalizeReason(string? reason)
    {
        if (string.IsNullOrEmpty(reason) || reason.Length > MaxReasonLength)
        {
            return UnknownReason;
        }

        foreach (var c in reason)
        {
            if (c is not ((>= 'a' and <= 'z') or '_'))
            {
                return UnknownReason;
            }
        }

        return reason;
    }

    private static bool IsIdChar(char c) =>
        c is (>= 'A' and <= 'Z') or (>= 'a' and <= 'z') or (>= '0' and <= '9') or '-' or '_';

    private static bool IsPlainText(string value, int maxLength)
    {
        if (value.Length > maxLength)
        {
            return false;
        }

        foreach (var c in value)
        {
            if (char.IsControl(c))
            {
                return false;
            }
        }

        return true;
    }
}

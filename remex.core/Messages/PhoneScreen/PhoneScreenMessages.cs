namespace Remex.Core.Messages.PhoneScreen;

// The phone's screen on the PC (RemEx-lycq5, docs/SPEC-PHONE-MIRROR.md §3.3). Field names are the spec's,
// camelCased by the context, and the Kotlin side builds and parses them by hand, so a rename here is a
// wire break. Every slot is read through the lenient converter: a wrong-typed field nulls its own slot,
// never the envelope (a null envelope drops the phone's whole session).

/// <summary><c>phone_screen_request</c>, PC → phone on <c>/ws</c>: share your screen.</summary>
public sealed record PhoneScreenRequestPayload
{
    /// <summary>Minted by the PC; also the session id for everything that follows.</summary>
    public string RequestId { get; init; } = string.Empty;

    /// <summary>The phone's <c>offerId</c> when this answers a phone-started offer; otherwise absent.</summary>
    public string? InReplyTo { get; init; }

    /// <summary>Single-use admission token for <c>/ws/phone-screen</c>, 43 base64url characters.</summary>
    public string StreamToken { get; init; } = string.Empty;

    /// <summary>The PC's name, for the phone's consent prompt.</summary>
    public string PcName { get; init; } = string.Empty;

    /// <summary>Always false in phase 1 (view only).</summary>
    public bool WantsControl { get; init; }

    public int MaxFps { get; init; }

    public int MaxLongEdge { get; init; }

    public int BitrateKbps { get; init; }
}

/// <summary><c>phone_screen_stop</c>, PC → phone on <c>/ws</c>.</summary>
public sealed record PhoneScreenStopPayload
{
    public string SessionId { get; init; } = string.Empty;
}

/// <summary><c>phone_screen_offer</c>, phone → PC on <c>/ws</c>: the owner started sharing from the phone.</summary>
public sealed record PhoneScreenOfferPayload
{
    public string OfferId { get; init; } = string.Empty;
}

/// <summary>What the phone could do beyond showing its screen. All false in phase 1.</summary>
public sealed record PhoneScreenCapabilities
{
    public bool Control { get; init; }

    public bool Typing { get; init; }

    public bool Apps { get; init; }

    public bool Copy { get; init; }
}

/// <summary><c>phone_screen_response</c>, phone → PC on <c>/ws</c>: the answer to a request.</summary>
public sealed record PhoneScreenResponsePayload
{
    public string RequestId { get; init; } = string.Empty;

    public bool Accepted { get; init; }

    /// <summary>Why not, when <see cref="Accepted"/> is false: one of <see cref="PhoneScreenResponseReasons"/>.</summary>
    public string? Reason { get; init; }

    public PhoneScreenCapabilities? Capabilities { get; init; }
}

/// <summary><c>phone_screen_state</c>, phone → PC on <c>/ws</c>: the session started or stopped.</summary>
public sealed record PhoneScreenStatePayload
{
    public string SessionId { get; init; } = string.Empty;

    /// <summary><see cref="PhoneScreenStates.Started"/> or <see cref="PhoneScreenStates.Stopped"/>.</summary>
    public string State { get; init; } = string.Empty;

    /// <summary>Why it stopped: one of <see cref="PhoneScreenStopReasons"/>.</summary>
    public string? Reason { get; init; }
}

/// <summary>
/// <c>phone_screen_meta</c>, phone → PC on <c>/ws/phone-screen</c>, before the first frame and on every
/// change. A new <see cref="StreamSerial"/> restarts the PC's decoder at the new size.
/// </summary>
public sealed record PhoneScreenMetaPayload
{
    public string SessionId { get; init; } = string.Empty;

    public long StreamSerial { get; init; }

    public int Width { get; init; }

    public int Height { get; init; }

    /// <summary>Informational: frames arrive upright, already captured at the rotated size.</summary>
    public int Rotation { get; init; }

    public int Fps { get; init; }

    public int BitrateKbps { get; init; }

    public string? EncoderName { get; init; }

    /// <summary><see cref="PhoneScreenCapturedScopes.Screen"/> or <see cref="PhoneScreenCapturedScopes.App"/>.</summary>
    public string CapturedScope { get; init; } = string.Empty;
}

/// <summary><c>phone_screen_keyframe</c>, PC → phone on <c>/ws/phone-screen</c>.</summary>
public sealed record PhoneScreenKeyframePayload
{
    public string SessionId { get; init; } = string.Empty;
}

/// <summary><c>phone_screen_tune</c>, PC → phone on <c>/ws/phone-screen</c> (glance mode, spec §6.4).</summary>
public sealed record PhoneScreenTunePayload
{
    public string SessionId { get; init; } = string.Empty;

    public int Fps { get; init; }

    public int BitrateKbps { get; init; }
}

/// <summary>Values of <see cref="PhoneScreenStatePayload.State"/>.</summary>
public static class PhoneScreenStates
{
    public const string Started = "started";
    public const string Stopped = "stopped";
}

/// <summary>Values of <see cref="PhoneScreenMetaPayload.CapturedScope"/>.</summary>
public static class PhoneScreenCapturedScopes
{
    public const string Screen = "screen";
    public const string App = "app";
}

/// <summary>Why a phone turned a request down (<see cref="PhoneScreenResponsePayload.Reason"/>).</summary>
public static class PhoneScreenResponseReasons
{
    public const string Declined = "declined";
    public const string Busy = "busy";
    public const string Unsupported = "unsupported";
    public const string Locked = "locked";
    public const string Battery = "battery";
    public const string Thermal = "thermal";

    /// <summary>The 85 s consent budget ran out (an addition to the spec's list).</summary>
    public const string Expired = "expired";
}

/// <summary>Why a phone stopped sharing (<see cref="PhoneScreenStatePayload.Reason"/>).</summary>
public static class PhoneScreenStopReasons
{
    public const string User = "user";
    public const string Pc = "pc";
    public const string System = "system";
    public const string Locked = "locked";
    public const string Thermal = "thermal";
    public const string Battery = "battery";
    public const string Disconnected = "disconnected";
    public const string Uplink = "uplink";
    public const string Expired = "expired";
    public const string Error = "error";
}

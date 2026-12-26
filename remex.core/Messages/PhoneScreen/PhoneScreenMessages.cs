namespace Remex.Core.Messages.PhoneScreen;

// The phone's screen on the PC (RemEx-lycq5, docs/specs/SPEC-PHONE-MIRROR.md §3.3). Field names are the spec's,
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

    /// <summary>The PC would like to control the phone; the phone's answer is in its capabilities.</summary>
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

/// <summary>What the phone can do beyond showing its screen. <c>Apps</c> and <c>Copy</c> are always false so far.</summary>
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

    /// <summary>Only <c>control</c> and <c>typing</c> are sent here. Absent means unchanged; the latest report wins.</summary>
    public PhoneScreenCapabilities? Capabilities { get; init; }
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

/// <summary>
/// <c>phone_screen_input</c>, PC → phone on <c>/ws/phone-screen</c> (phase 2). Only the fields its
/// <see cref="Kind"/> uses are set; the phone refuses any other. Check it with
/// <c>PhoneScreenInputValidation.TryNormalize</c> before sending.
/// </summary>
public sealed record PhoneScreenInputPayload
{
    public string SessionId { get; init; } = string.Empty;

    /// <summary>From 1, +1 per message sent in the session; the phone drops <c>seq &lt;= last</c>.</summary>
    public long Seq { get; init; }

    /// <summary>The serial of the latest meta the PC received; the phone drops a mismatch.</summary>
    public long StreamSerial { get; init; }

    /// <summary>One of <see cref="PhoneScreenInputKinds"/>.</summary>
    public string Kind { get; init; } = string.Empty;

    /// <summary>0..1 of the meta width, origin top-left.</summary>
    public float? X { get; init; }

    /// <summary>0..1 of the meta height, origin top-left.</summary>
    public float? Y { get; init; }

    public float? X2 { get; init; }

    public float? Y2 { get; init; }

    public int? DurationMs { get; init; }

    /// <summary>Wheel detents, positive = wheel up.</summary>
    public float? Dy { get; init; }

    /// <summary>End span / start span.</summary>
    public float? Scale { get; init; }

    /// <summary>One of <see cref="PhoneScreenGlobalKeys"/> or <see cref="PhoneScreenKeyNames"/>, by kind.</summary>
    public string? KeyName { get; init; }

    /// <summary>Bitmask: 1 Shift, 2 Ctrl, 4 Alt.</summary>
    public int? Meta { get; init; }

    public string? Text { get; init; }

    /// <summary>One of <see cref="PhoneScreenTouchPhases"/>; set only on <see cref="PhoneScreenInputKinds.Touch"/>.</summary>
    public string? Phase { get; init; }
}

/// <summary>Values of <see cref="PhoneScreenInputPayload.Kind"/>.</summary>
public static class PhoneScreenInputKinds
{
    /// <summary>One step of a held touch the phone follows live (RemEx-lycq5.18); see <see cref="PhoneScreenTouchPhases"/>.</summary>
    public const string Touch = "touch";

    public const string Tap = "tap";
    public const string LongPress = "longPress";
    public const string Swipe = "swipe";
    public const string Scroll = "scroll";
    public const string Pinch = "pinch";
    public const string Global = "global";
    public const string Key = "key";
    public const string Text = "text";
}

/// <summary>
/// <see cref="PhoneScreenInputPayload.Phase"/> for <see cref="PhoneScreenInputKinds.Touch"/>. The phone lifts a
/// held touch that hears nothing for 1500 ms, so the PC repeats <see cref="Move"/> while the button is held still.
/// </summary>
public static class PhoneScreenTouchPhases
{
    public const string Down = "down";
    public const string Move = "move";
    public const string Up = "up";

    /// <summary>Lift wherever the touch is; the phone ignores the x,y it carries.</summary>
    public const string Cancel = "cancel";
}

/// <summary><see cref="PhoneScreenInputPayload.KeyName"/> for <see cref="PhoneScreenInputKinds.Global"/>.</summary>
public static class PhoneScreenGlobalKeys
{
    public const string Back = "back";
    public const string Home = "home";
    public const string Recents = "recents";
    public const string Notifications = "notifications";
    public const string Lock = "lock";

    /// <summary>The phone's app search (Android's all-apps action). A phone older than this key refuses it.</summary>
    public const string AllApps = "allApps";
}

/// <summary><see cref="PhoneScreenInputPayload.KeyName"/> for <see cref="PhoneScreenInputKinds.Key"/>.</summary>
public static class PhoneScreenKeyNames
{
    public const string Enter = "Enter";
    public const string Backspace = "Backspace";
    public const string Delete = "Delete";
    public const string ArrowLeft = "ArrowLeft";
    public const string ArrowRight = "ArrowRight";
    public const string ArrowUp = "ArrowUp";
    public const string ArrowDown = "ArrowDown";
    public const string Tab = "Tab";
    public const string Escape = "Escape";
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

using Remex.Core.Models;

namespace Remex.Core.Validation;

/// <summary>
/// The limits both ends of a live peek apply (RemEx-xxz5f). NativeAOT-safe: constants and plain
/// comparisons only.
/// </summary>
public static class DesktopPeekValidation
{
    /// <summary>Narrowest image a phone may ask for, in pixels.</summary>
    public const int MinWidth = 160;

    /// <summary>Widest image a phone may ask for, in pixels.</summary>
    public const int MaxWidth = 480;

    /// <summary>Fewest milliseconds between two answered peeks from one phone.</summary>
    public const int MinRequestIntervalMs = 1000;

    /// <summary>Largest JPEG the host sends, in bytes before base64. A bigger encode is answered <c>unavailable</c>.</summary>
    public const int MaxJpegBytes = 256 * 1024;

    /// <summary>A picture is attached.</summary>
    public const string StateOk = "ok";

    /// <summary>The PC is locked; nothing was captured.</summary>
    public const string StateLocked = "locked";

    /// <summary>The person at the PC pressed Stop, or the stream is on hold; nothing was captured.</summary>
    public const string StateHeld = "held";

    /// <summary>A remote-desktop stream is live; nothing was captured.</summary>
    public const string StateBusy = "busy";

    /// <summary>The display is off or the capture failed.</summary>
    public const string StateUnavailable = "unavailable";

    /// <summary>The state words the wire carries.</summary>
    public static readonly IReadOnlyList<string> States =
        [StateOk, StateLocked, StateHeld, StateBusy, StateUnavailable];

    /// <summary>Whether a peek request may be served: not null, width from <see cref="MinWidth"/> to <see cref="MaxWidth"/>.</summary>
    public static bool IsValidRequest(DesktopPeekRequest? request) =>
        request is not null && request.MaxWidth is >= MinWidth and <= MaxWidth;

    /// <summary>Whether a response state is one the phone knows how to draw (case-sensitive).</summary>
    public static bool IsValidState(string? state) =>
        state is StateOk or StateLocked or StateHeld or StateBusy or StateUnavailable;
}

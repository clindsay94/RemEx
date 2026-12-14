namespace Remex.Core.Services.PhoneScreen;

// The PC side of the phone window (RemEx-lycq5, docs/SPEC-PHONE-MIRROR.md and the cross-unit contract in
// docs/PLAN-PHONE-WINDOW-PHASE-1.md). Unit A implements it in remex.agent; Unit C's window consumes it.

public enum PhoneScreenPhase { Idle, Requesting, WaitingForPhone, Live, Ended }

public sealed record PhoneScreenPhone(string ClientId, string DisplayName);

public sealed record PhoneScreenOffer(PhoneScreenPhone Phone, string OfferId);

/// <param name="EndReason">A machine code, never display text; the PC UI maps it to its own words.</param>
/// <param name="ControlAvailable">Live, control asked for, the whole screen shared, and the phone's latest report says <c>control</c>.</param>
/// <param name="ControlBlockedReason">
/// Why a live session has no control: one of <see cref="PhoneScreenControlBlockedReasons"/>; null when it has
/// control or is not live.
/// </param>
public sealed record PhoneScreenSessionState(PhoneScreenPhase Phase, string? ClientId, string? PhoneName, string? SessionId, string? EndReason, int Width, int Height, int Rotation, string CapturedScope, bool DecoderAvailable, bool ControlAvailable = false, bool TypingAvailable = false, string? ControlBlockedReason = null);

public sealed record PhoneScreenPreset(int MaxLongEdge, int Fps, int BitrateKbps, bool WantsControl = false);

/// <summary>Values of <see cref="PhoneScreenSessionState.ControlBlockedReason"/>: machine codes the PC UI maps to its own words.</summary>
public static class PhoneScreenControlBlockedReasons
{
    public const string NotRequested = "not_requested";
    public const string Off = "off";
    public const string AppScope = "app_scope";
}

/// <summary>
/// One input from the phone window, in the wire's units (<c>docs/PLAN-PHONE-WINDOW-PHASE-2.md</c>, cross-unit
/// contract). Kind and key names come from <c>Remex.Core.Messages.PhoneScreen</c>; the service stamps the
/// session, sequence and stream serial.
/// </summary>
public sealed record PhoneScreenInput(string Kind, float? X = null, float? Y = null, float? X2 = null, float? Y2 = null, int? DurationMs = null, float? Dy = null, float? Scale = null, string? KeyName = null, int Meta = 0, string? Text = null, string? Phase = null);

public enum PhoneScreenInputResult { Queued, NotLive, ControlOff, AppScoped, TypingOff, Invalid, Busy, Throttled }

public readonly record struct PhoneScreenFrame(int Width, int Height, int Stride, ReadOnlyMemory<byte> Bgra, long Sequence);

/// <remarks><see cref="StateChanged"/>, <see cref="FrameReady"/> and <see cref="OfferReceived"/> fire on background threads.</remarks>
public interface IPhoneScreenService
{
    /// <summary>Paired phones that are connected now and report <c>supportsPhoneScreen</c>.</summary>
    IReadOnlyList<PhoneScreenPhone> AvailablePhones();
    PhoneScreenSessionState State { get; }
    event EventHandler<PhoneScreenSessionState>? StateChanged;
    event EventHandler<PhoneScreenFrame>? FrameReady;   // Bgra is valid only until the handler returns
    event EventHandler<PhoneScreenOffer>? OfferReceived;
    Task RequestAsync(string clientId, PhoneScreenPreset preset, string? inReplyToOfferId, CancellationToken cancellationToken);

    /// <summary>Always ends in <see cref="PhoneScreenPhase.Ended"/> with <paramref name="reason"/> as the end reason.</summary>
    Task StopAsync(string reason);
    void Tune(int fps, int bitrateKbps);
    void RequestKeyframe();

    /// <summary>
    /// Queues one input for the phone, only while <see cref="PhoneScreenSessionState.ControlAvailable"/> (and, for
    /// <c>key</c> and <c>text</c>, <see cref="PhoneScreenSessionState.TypingAvailable"/>). Synchronous, never blocks,
    /// never throws; anything but <see cref="PhoneScreenInputResult.Queued"/> means nothing will be sent.
    /// </summary>
    PhoneScreenInputResult SendInput(PhoneScreenInput input);
}

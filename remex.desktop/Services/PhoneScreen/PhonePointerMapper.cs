using Remex.Core.Messages.PhoneScreen;
using Remex.Core.Services.PhoneScreen;
using Remex.Core.Validation;

namespace Remex.Desktop.Services.PhoneScreen;

/// <summary>A mouse button over the picture. XButton1 is the mouse's back button and XButton2 its forward button.</summary>
public enum PhonePointerButton { Left, Right, Middle, XButton1, XButton2 }

/// <summary>
/// Turns mouse input over the phone picture into <see cref="PhoneScreenInput"/> (the pointer thresholds in
/// <c>docs/PLAN-PHONE-WINDOW-PHASE-2.md</c>, cross-unit contract). Pure and single-threaded: the caller passes
/// the clock, and arms a timer for <see cref="DueMs"/> that calls <see cref="Elapsed"/> until it returns null.
/// </summary>
/// <remarks>
/// <para>
/// The left button is a live touch (RemEx-lycq5.18): <see cref="Press"/> gives <c>down</c>, moves give at most one
/// <c>move</c> per <see cref="TouchMoveIntervalMs"/>, a pointer held still repeats its <c>move</c> every
/// <see cref="TouchKeepAliveMs"/> so the phone's 1500 ms watchdog keeps the finger down, and <see cref="Release"/>
/// gives <c>up</c>. A pointer outside the picture is clamped to its edge.
/// </para>
/// <para>
/// One press is tracked at a time; a second button pressed while one is held is ignored, so the caller
/// should only report the release of the button that started the press.
/// </para>
/// </remarks>
public sealed class PhonePointerMapper
{
    public const long WheelCoalesceMs = 50;
    public const double MinScrollNotches = 0.25;
    public const long ScrollCarryIdleMs = 250;
    public const long ActivationGuardMs = 200;
    public const double PinchPerNotch = 1.25;

    /// <summary>About 30 moves a second.</summary>
    public const long TouchMoveIntervalMs = 33;

    public const long TouchKeepAliveMs = 400;

    private long? _activatedMs;

    private bool _pressed;
    private bool _swallowed;
    private PhonePointerButton _button;
    private bool _onPicture;
    private double _startNx;
    private double _startNy;

    private bool _touching;
    private double _touchNx;
    private double _touchNy;
    private long _touchSentMs;
    private (double Nx, double Ny)? _pendingMove;

    private Burst? _scroll;
    private Burst? _pinch;
    private Burst? _scrollCarry;

    /// <summary>What the buttons other than left do; read when the press ends.</summary>
    public PhoneMouseButtons Buttons { get; set; } = new();

    /// <summary>A left press has sent <c>down</c> and not yet ended.</summary>
    public bool IsTouching => _touching;

    public void WindowActivated(long nowMs) => _activatedMs = nowMs;

    /// <summary>Starts a press; for the left button on the picture, returns the touch <c>down</c> to send.</summary>
    public PhoneScreenInput? Press(PhonePointerButton b, double px, double py, in PhonePicture p, long nowMs)
    {
        if (_pressed)
            return null;

        _pressed = true;
        _button = b;
        _swallowed = _activatedMs is { } activated && nowMs - activated <= ActivationGuardMs;
        _onPicture = PhonePictureLayout.TryNormalise(p, px, py, clamp: false, out _startNx, out _startNy);

        if (_swallowed || !_onPicture || b != PhonePointerButton.Left)
            return null;

        _touching = true;
        _pendingMove = null;
        return Touch(PhoneScreenTouchPhases.Down, _startNx, _startNy, nowMs);
    }

    /// <summary>The touch <c>move</c> to send now, or null when it waits for the interval (see <see cref="DueMs"/>).</summary>
    public PhoneScreenInput? Move(double px, double py, in PhonePicture p, long nowMs)
    {
        if (!_touching || !PhonePictureLayout.TryNormalise(p, px, py, clamp: true, out var nx, out var ny))
            return null;

        _pendingMove = _pendingMove is null && nx == _touchNx && ny == _touchNy ? null : (nx, ny);
        return _pendingMove is { } target && nowMs - _touchSentMs >= TouchMoveIntervalMs
            ? Touch(PhoneScreenTouchPhases.Move, target.Nx, target.Ny, nowMs)
            : null;
    }

    public PhoneScreenInput? Release(double px, double py, in PhonePicture p, long nowMs)
    {
        if (!_pressed)
            return null;

        var button = _button;
        var swallowed = _swallowed;
        var onPicture = _onPicture;
        var touching = _touching;
        var (nx, ny) = PhonePictureLayout.TryNormalise(p, px, py, clamp: true, out var endNx, out var endNy)
            ? (endNx, endNy)
            : (_touchNx, _touchNy);
        ResetPress();

        if (touching)
            return Touch(PhoneScreenTouchPhases.Up, nx, ny, nowMs);

        if (swallowed || !onPicture || button == PhonePointerButton.Left)
            return null;

        return PhoneMouseButtons.ToInput(Buttons.For(button), (float)_startNx, (float)_startNy);
    }

    /// <summary>
    /// The last <c>move</c> given out was not sent. Its point stays pending, so it goes again one interval later
    /// rather than waiting for the keep-alive.
    /// </summary>
    public void MoveRefused()
    {
        if (_touching)
            _pendingMove ??= (_touchNx, _touchNy);
    }

    /// <summary>Drops the press without a word to the phone: its <c>down</c> was refused, so nothing is held there.</summary>
    public void ForgetPress() => ResetPress();

    public void Wheel(double px, double py, double deltaY, bool ctrl, in PhonePicture p, long nowMs)
    {
        if (!double.IsFinite(deltaY) || deltaY == 0)
            return;

        if (!PhonePictureLayout.TryNormalise(p, px, py, clamp: false, out var nx, out var ny))
        {
            _scrollCarry = null;
            return;
        }

        if (ctrl)
        {
            _pinch = _pinch is { } openPinch
                ? openPinch with { Nx = nx, Ny = ny, Notches = openPinch.Notches + deltaY, LastMs = nowMs }
                : new Burst(nx, ny, deltaY, nowMs + WheelCoalesceMs, nowMs);
            return;
        }

        if (_scroll is { } open)
        {
            _scroll = open with { Nx = nx, Ny = ny, Notches = open.Notches + deltaY, LastMs = nowMs };
            return;
        }

        var notches = deltaY;
        if (_scrollCarry is { } carry && Math.Sign(carry.Notches) == Math.Sign(deltaY) && nowMs - carry.LastMs <= ScrollCarryIdleMs)
            notches += carry.Notches;

        _scrollCarry = null;
        _scroll = new Burst(nx, ny, notches, nowMs + WheelCoalesceMs, nowMs);
    }

    /// <summary>When <see cref="Elapsed"/> next has something to say, or null when nothing is pending.</summary>
    public long? DueMs => Min(TouchDueMs, Min(_scroll?.DueMs, _pinch?.DueMs));

    private long? TouchDueMs => !_touching
        ? null
        : _touchSentMs + (_pendingMove is null ? TouchKeepAliveMs : TouchMoveIntervalMs);

    /// <summary>The earliest input due by <paramref name="nowMs"/>, or null. Call again until it returns null.</summary>
    public PhoneScreenInput? Elapsed(long nowMs)
    {
        while (DueMs is { } due && due <= nowMs)
        {
            if (TouchDueMs == due)
            {
                var (nx, ny) = _pendingMove ?? (_touchNx, _touchNy);
                return Touch(PhoneScreenTouchPhases.Move, nx, ny, nowMs);
            }

            PhoneScreenInput? input;
            if (_pinch is { } pinch && pinch.DueMs == due)
            {
                _pinch = null;
                input = ToPinch(pinch);
            }
            else
            {
                input = ToScroll(_scroll!.Value);
                _scroll = null;
            }

            if (input is not null)
                return input;
        }

        return null;
    }

    /// <summary>
    /// Forgets the press and every pending wheel; nothing already forgotten is ever sent. Returns the touch
    /// <c>cancel</c> to send when a touch was held.
    /// </summary>
    public PhoneScreenInput? Cancel()
    {
        var cancel = _touching ? Touch(PhoneScreenTouchPhases.Cancel, _touchNx, _touchNy, _touchSentMs) : null;
        ResetPress();
        _scroll = null;
        _pinch = null;
        _scrollCarry = null;
        return cancel;
    }

    private PhoneScreenInput Touch(string phase, double nx, double ny, long nowMs)
    {
        _touchNx = nx;
        _touchNy = ny;
        _touchSentMs = nowMs;
        _pendingMove = null;
        return new PhoneScreenInput(PhoneScreenInputKinds.Touch, (float)nx, (float)ny, Phase: phase);
    }

    private PhoneScreenInput? ToScroll(Burst burst)
    {
        // The phone can only replay a sliver of a notch as a tap, so it waits for the next step in the same direction.
        if (Math.Abs(burst.Notches) < MinScrollNotches)
        {
            _scrollCarry = burst.Notches == 0 ? null : burst;
            return null;
        }

        var dy = (float)Math.Clamp(burst.Notches, -PhoneScreenInputValidation.MaxScrollDetents, PhoneScreenInputValidation.MaxScrollDetents);
        return new PhoneScreenInput(PhoneScreenInputKinds.Scroll, (float)burst.Nx, (float)burst.Ny, Dy: dy);
    }

    private static PhoneScreenInput? ToPinch(Burst burst)
    {
        // 0.8 per notch down is 1.25 to the minus one, so one power covers both directions.
        var scale = (float)Math.Clamp(Math.Pow(PinchPerNotch, burst.Notches), PhoneScreenInputValidation.MinPinchScale, PhoneScreenInputValidation.MaxPinchScale);
        return Math.Abs(scale - 1f) < PhoneScreenInputValidation.MinPinchChange
            ? null
            : new PhoneScreenInput(PhoneScreenInputKinds.Pinch, (float)burst.Nx, (float)burst.Ny, Scale: scale);
    }

    private static long? Min(long? a, long? b) => a is null ? b : b is null ? a : Math.Min(a.Value, b.Value);

    private void ResetPress()
    {
        _pressed = false;
        _swallowed = false;
        _onPicture = false;
        _touching = false;
        _pendingMove = null;
    }

    private readonly record struct Burst(double Nx, double Ny, double Notches, long DueMs, long LastMs);
}

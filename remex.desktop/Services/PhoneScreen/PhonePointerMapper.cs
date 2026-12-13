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
/// One press is tracked at a time; a second button pressed while one is held is ignored, so the caller
/// should only report the release of the button that started the press.
/// </remarks>
public sealed class PhonePointerMapper
{
    public const double DragThresholdDip = 8;
    public const long LongPressAfterMs = 500;
    public const long WheelCoalesceMs = 50;
    public const double MinScrollNotches = 0.25;
    public const long ScrollCarryIdleMs = 250;
    public const long ActivationGuardMs = 200;
    public const double PinchPerNotch = 1.25;
    public const int MinSwipeMs = 50;
    public const int MaxSwipeMs = PhoneScreenInputValidation.MaxSwipeMs;

    private long? _activatedMs;

    private bool _pressed;
    private bool _swallowed;
    private PhonePointerButton _button;
    private bool _onPicture;
    private double _startX;
    private double _startY;
    private double _startNx;
    private double _startNy;
    private long _startMs;
    private bool _dragging;
    private long? _longPressDueMs;
    private bool _longPressSent;

    private Burst? _scroll;
    private Burst? _pinch;
    private Burst? _scrollCarry;

    /// <summary>What the buttons other than left do; read when the press ends.</summary>
    public PhoneMouseButtons Buttons { get; set; } = new();

    public void WindowActivated(long nowMs) => _activatedMs = nowMs;

    public void Press(PhonePointerButton b, double px, double py, in PhonePicture p, long nowMs)
    {
        if (_pressed)
            return;

        _pressed = true;
        _button = b;
        _dragging = false;
        _longPressDueMs = null;
        _longPressSent = false;
        _startX = px;
        _startY = py;
        _startMs = nowMs;
        _swallowed = _activatedMs is { } activated && nowMs - activated <= ActivationGuardMs;
        _onPicture = PhonePictureLayout.TryNormalise(p, px, py, clamp: false, out _startNx, out _startNy);

        if (!_swallowed && _onPicture && b == PhonePointerButton.Left)
            _longPressDueMs = nowMs + LongPressAfterMs;
    }

    public void Move(double px, double py)
    {
        if (!_pressed || _dragging || _longPressSent || !PastDragThreshold(px, py))
            return;

        _dragging = true;
        _longPressDueMs = null;
    }

    public PhoneScreenInput? Release(double px, double py, in PhonePicture p, long nowMs)
    {
        if (!_pressed)
            return null;

        Move(px, py);
        var button = _button;
        var swallowed = _swallowed;
        var onPicture = _onPicture;
        var longPressSent = _longPressSent;
        var dragging = _dragging;
        ResetPress();

        if (swallowed || !onPicture)
            return null;

        if (button != PhonePointerButton.Left)
            return PhoneMouseButtons.ToInput(Buttons.For(button), (float)_startNx, (float)_startNy);

        if (longPressSent)
            return null;

        if (!dragging)
            return new PhoneScreenInput(PhoneScreenInputKinds.Tap, (float)_startNx, (float)_startNy);

        if (!PhonePictureLayout.TryNormalise(p, px, py, clamp: true, out var endNx, out var endNy))
            return null;

        var duration = (int)Math.Clamp(nowMs - _startMs, MinSwipeMs, MaxSwipeMs);
        return new PhoneScreenInput(
            PhoneScreenInputKinds.Swipe, (float)_startNx, (float)_startNy, (float)endNx, (float)endNy, duration);
    }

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
    public long? DueMs => Min(_longPressDueMs, Min(_scroll?.DueMs, _pinch?.DueMs));

    /// <summary>The earliest input due by <paramref name="nowMs"/>, or null. Call again until it returns null.</summary>
    public PhoneScreenInput? Elapsed(long nowMs)
    {
        while (DueMs is { } due && due <= nowMs)
        {
            if (_longPressDueMs == due)
            {
                _longPressDueMs = null;
                _longPressSent = true;
                return new PhoneScreenInput(PhoneScreenInputKinds.LongPress, (float)_startNx, (float)_startNy);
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

    /// <summary>Forgets the press and every pending wheel; nothing already forgotten is ever sent.</summary>
    public void Cancel()
    {
        ResetPress();
        _scroll = null;
        _pinch = null;
        _scrollCarry = null;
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

    private bool PastDragThreshold(double px, double py)
    {
        var dx = px - _startX;
        var dy = py - _startY;
        return (dx * dx) + (dy * dy) > DragThresholdDip * DragThresholdDip;
    }

    private void ResetPress()
    {
        _pressed = false;
        _swallowed = false;
        _onPicture = false;
        _dragging = false;
        _longPressDueMs = null;
        _longPressSent = false;
    }

    private readonly record struct Burst(double Nx, double Ny, double Notches, long DueMs, long LastMs);
}

using FluentAssertions;
using Remex.Core.Messages.PhoneScreen;
using Remex.Core.Services.PhoneScreen;
using Remex.Desktop.Services.PhoneScreen;

namespace Remex.Desktop.Tests.Services.PhoneScreen;

public class PhonePointerMapperTests
{
    // A 400x400 control: a portrait picture sits in x 100..300, a landscape one in y 100..300.
    private static readonly PhonePicture Pillarbox = new(400, 400, 1080, 2160);
    private static readonly PhonePicture Letterbox = new(400, 400, 2160, 1080);

    private static PhoneScreenInput AssertTouch(PhoneScreenInput? input, string phase, float x, float y)
    {
        var touch = PhoneInputAssert.Valid(input);
        touch.Kind.Should().Be(PhoneScreenInputKinds.Touch);
        touch.Phase.Should().Be(phase);
        touch.X.Should().BeApproximately(x, 0.0001f);
        touch.Y.Should().BeApproximately(y, 0.0001f);
        return touch;
    }

    [Fact]
    public void AClickIsDownThenUpAtThePictureFraction()
    {
        var mapper = new PhonePointerMapper();

        AssertTouch(mapper.Press(PhonePointerButton.Left, 150, 100, Pillarbox, 1000), PhoneScreenTouchPhases.Down, 0.25f, 0.25f);
        mapper.IsTouching.Should().BeTrue();
        AssertTouch(mapper.Release(150, 100, Pillarbox, 1080), PhoneScreenTouchPhases.Up, 0.25f, 0.25f);
        mapper.IsTouching.Should().BeFalse();
        mapper.DueMs.Should().BeNull("nothing is held once the button is up");

        AssertTouch(mapper.Press(PhonePointerButton.Left, 100, 150, Letterbox, 2000), PhoneScreenTouchPhases.Down, 0.25f, 0.25f);
        AssertTouch(mapper.Release(100, 150, Letterbox, 2080), PhoneScreenTouchPhases.Up, 0.25f, 0.25f);
    }

    [Fact]
    public void TheLayoutIsTheRectangleThatIsPainted()
    {
        PhonePictureLayout.TryGetRect(Pillarbox, out var x, out var y, out var width, out var height).Should().BeTrue();
        (x, y, width, height).Should().Be((100d, 0d, 200d, 400d));

        PhonePictureLayout.TryGetRect(new PhonePicture(0, 400, 1080, 2160), out _, out _, out _, out _).Should().BeFalse();
        PhonePictureLayout.TryGetRect(new PhonePicture(400, 400, 0, 2160), out _, out _, out _, out _).Should().BeFalse();
        PhonePictureLayout.TryNormalise(Pillarbox, double.NaN, 10, clamp: true, out _, out _).Should().BeFalse();
    }

    [Fact]
    public void APressInTheBarsIsNothing()
    {
        var mapper = new PhonePointerMapper();

        mapper.Press(PhonePointerButton.Left, 50, 200, Pillarbox, 1000).Should().BeNull();
        mapper.IsTouching.Should().BeFalse();
        mapper.DueMs.Should().BeNull("no keep-alive runs for a press in the bars");
        mapper.Elapsed(2000).Should().BeNull();
        mapper.Release(50, 200, Pillarbox, 2100).Should().BeNull();

        mapper.Press(PhonePointerButton.Left, 200, 50, Letterbox, 3000).Should().BeNull();
        mapper.Move(200, 250, Letterbox, 3100).Should().BeNull("a drag that starts in the bars is no touch");
        mapper.Release(200, 250, Letterbox, 3200).Should().BeNull();
    }

    [Fact]
    public void MovesFollowThePointerAtMostOncePerInterval()
    {
        var mapper = new PhonePointerMapper();
        mapper.Press(PhonePointerButton.Left, 200, 200, Pillarbox, 1000);

        // Inside the interval: held back, and only the latest position is kept.
        mapper.Move(200, 210, Pillarbox, 1010).Should().BeNull();
        mapper.Move(200, 220, Pillarbox, 1020).Should().BeNull();
        mapper.DueMs.Should().Be(1000 + PhonePointerMapper.TouchMoveIntervalMs);
        mapper.Elapsed(1032).Should().BeNull();
        AssertTouch(mapper.Elapsed(1033), PhoneScreenTouchPhases.Move, 0.5f, 0.55f);
        mapper.Elapsed(1033).Should().BeNull();

        // Past the interval: sent at once.
        AssertTouch(mapper.Move(200, 300, Pillarbox, 1066), PhoneScreenTouchPhases.Move, 0.5f, 0.75f);
        mapper.Move(200, 300, Pillarbox, 1200).Should().BeNull("a pointer that has not moved sends nothing new");

        AssertTouch(mapper.Release(200, 320, Pillarbox, 1210), PhoneScreenTouchPhases.Up, 0.5f, 0.8f);
        mapper.Elapsed(5000).Should().BeNull("the up drops the pending move");
    }

    [Fact]
    public void AHeldStillTouchRepeatsItsMoveAsAKeepAlive()
    {
        var mapper = new PhonePointerMapper();
        mapper.Press(PhonePointerButton.Left, 150, 100, Pillarbox, 1000);

        mapper.DueMs.Should().Be(1000 + PhonePointerMapper.TouchKeepAliveMs);
        mapper.Elapsed(1399).Should().BeNull();
        AssertTouch(mapper.Elapsed(1400), PhoneScreenTouchPhases.Move, 0.25f, 0.25f);
        mapper.DueMs.Should().Be(1800);

        // A real move restarts the count.
        AssertTouch(mapper.Move(200, 200, Pillarbox, 1500), PhoneScreenTouchPhases.Move, 0.5f, 0.5f);
        mapper.DueMs.Should().Be(1900);
        mapper.Elapsed(1899).Should().BeNull();
        AssertTouch(mapper.Elapsed(1900), PhoneScreenTouchPhases.Move, 0.5f, 0.5f);

        // Long after the timer should have fired, one keep-alive still covers it.
        AssertTouch(mapper.Elapsed(9000), PhoneScreenTouchPhases.Move, 0.5f, 0.5f);
        mapper.Elapsed(9000).Should().BeNull();
    }

    [Fact]
    public void ARefusedMoveIsTriedAgainOneIntervalLater()
    {
        var mapper = new PhonePointerMapper();
        mapper.Press(PhonePointerButton.Left, 200, 200, Pillarbox, 1000);

        AssertTouch(mapper.Move(200, 300, Pillarbox, 1100), PhoneScreenTouchPhases.Move, 0.5f, 0.75f);
        mapper.MoveRefused();

        mapper.DueMs.Should().Be(1100 + PhonePointerMapper.TouchMoveIntervalMs, "not the 400 ms keep-alive");
        AssertTouch(mapper.Elapsed(1133), PhoneScreenTouchPhases.Move, 0.5f, 0.75f);
        mapper.DueMs.Should().Be(1533, "sent, so the keep-alive takes over");

        // A newer point already pending wins over the refused one.
        AssertTouch(mapper.Move(200, 320, Pillarbox, 1200), PhoneScreenTouchPhases.Move, 0.5f, 0.8f);
        mapper.Move(200, 340, Pillarbox, 1210).Should().BeNull();
        mapper.MoveRefused();
        AssertTouch(mapper.Elapsed(1233), PhoneScreenTouchPhases.Move, 0.5f, 0.85f);

        mapper.Release(200, 340, Pillarbox, 1300);
        mapper.MoveRefused();
        mapper.DueMs.Should().BeNull("nothing is held");
    }

    [Fact]
    public void ATouchDraggedOutOfThePictureFollowsItsEdge()
    {
        var mapper = new PhonePointerMapper();

        mapper.Press(PhonePointerButton.Left, 200, 200, Pillarbox, 1000);
        AssertTouch(mapper.Move(20, 200, Pillarbox, 1100), PhoneScreenTouchPhases.Move, 0f, 0.5f);
        AssertTouch(mapper.Release(20, 200, Pillarbox, 1200), PhoneScreenTouchPhases.Up, 0f, 0.5f);

        mapper.Press(PhonePointerButton.Left, 200, 200, Letterbox, 2000);
        AssertTouch(mapper.Move(390, 520, Letterbox, 2100), PhoneScreenTouchPhases.Move, 0.975f, 1f);
        AssertTouch(mapper.Release(390, 520, Letterbox, 2200), PhoneScreenTouchPhases.Up, 0.975f, 1f);
    }

    [Fact]
    public void CancelLiftsAHeldTouchWhereItLastWas()
    {
        var mapper = new PhonePointerMapper();

        mapper.Press(PhonePointerButton.Left, 200, 200, Pillarbox, 1000);
        mapper.Move(200, 300, Pillarbox, 1100);
        mapper.Move(200, 350, Pillarbox, 1110);
        AssertTouch(mapper.Cancel(), PhoneScreenTouchPhases.Cancel, 0.5f, 0.75f);

        mapper.IsTouching.Should().BeFalse();
        mapper.DueMs.Should().BeNull();
        mapper.Cancel().Should().BeNull("nothing is held any more");
        mapper.Release(200, 300, Pillarbox, 1200).Should().BeNull();
    }

    [Fact]
    public void AForgottenPressSendsNothingMore()
    {
        var mapper = new PhonePointerMapper();

        mapper.Press(PhonePointerButton.Left, 200, 200, Pillarbox, 1000).Should().NotBeNull();
        mapper.ForgetPress();

        mapper.IsTouching.Should().BeFalse();
        mapper.DueMs.Should().BeNull();
        mapper.Move(200, 300, Pillarbox, 1100).Should().BeNull();
        mapper.Elapsed(5000).Should().BeNull();
        mapper.Cancel().Should().BeNull();
        mapper.Release(200, 300, Pillarbox, 1200).Should().BeNull();
    }

    [Fact]
    public void LeftNeverSendsATapLongPressOrSwipe()
    {
        var mapper = new PhonePointerMapper();
        var sent = new List<PhoneScreenInput?>
        {
            mapper.Press(PhonePointerButton.Left, 200, 200, Pillarbox, 1000),
        };
        for (var t = 1000; t <= 4000; t++)
        {
            sent.Add(mapper.Move(200, 200 + ((t - 1000) / 30.0), Pillarbox, t));
            sent.Add(mapper.Elapsed(t));
        }

        sent.Add(mapper.Release(200, 300, Pillarbox, 4010));
        var inputs = sent.OfType<PhoneScreenInput>().ToList();

        inputs.Should().OnlyContain(i => i.Kind == PhoneScreenInputKinds.Touch);
        inputs[0].Phase.Should().Be(PhoneScreenTouchPhases.Down);
        inputs[^1].Phase.Should().Be(PhoneScreenTouchPhases.Up);
        inputs.Skip(1).SkipLast(1).Should().OnlyContain(i => i.Phase == PhoneScreenTouchPhases.Move);
        inputs.Count.Should().BeInRange(85, 95, "three seconds of moving at about 30 a second");
        foreach (var input in inputs)
            PhoneInputAssert.Valid(input);
    }

    [Fact]
    public void RightIsALongPressWhereItWasPressed()
    {
        var mapper = new PhonePointerMapper();

        mapper.Press(PhonePointerButton.Right, 200, 150, Pillarbox, 1000).Should().BeNull("only the left button touches");
        mapper.DueMs.Should().BeNull("the phone times the hold, not the PC");
        mapper.Move(250, 300, Pillarbox, 1050).Should().BeNull();
        var hold = PhoneInputAssert.Valid(mapper.Release(250, 300, Pillarbox, 1100));

        hold.Kind.Should().Be(PhoneScreenInputKinds.LongPress);
        hold.X.Should().BeApproximately(0.5f, 0.0001f);
        hold.Y.Should().BeApproximately(0.375f, 0.0001f);
        hold.DurationMs.Should().BeNull("the phone's own 600 ms default");
    }

    [Fact]
    public void ASecondButtonWhileTouchingIsIgnored()
    {
        var mapper = new PhonePointerMapper();

        mapper.Press(PhonePointerButton.Left, 200, 200, Pillarbox, 1000);
        mapper.Press(PhonePointerButton.Right, 200, 200, Pillarbox, 1100).Should().BeNull();
        mapper.Press(PhonePointerButton.Left, 250, 250, Pillarbox, 1150).Should().BeNull("one finger at a time");
        mapper.IsTouching.Should().BeTrue();
        AssertTouch(mapper.Release(200, 200, Pillarbox, 1200), PhoneScreenTouchPhases.Up, 0.5f, 0.5f);
    }

    [Theory]
    [InlineData(PhonePointerButton.Middle, PhoneScreenGlobalKeys.Home)]
    [InlineData(PhonePointerButton.XButton1, PhoneScreenGlobalKeys.Back)]
    [InlineData(PhonePointerButton.XButton2, PhoneScreenGlobalKeys.Recents)]
    public void TheOtherButtonsDefaultToTheNavigationKeys(PhonePointerButton button, string key)
    {
        var mapper = new PhonePointerMapper();

        mapper.Press(button, 200, 200, Pillarbox, 1000);
        mapper.Move(200, 300, Pillarbox, 1050);
        var global = PhoneInputAssert.Valid(mapper.Release(200, 300, Pillarbox, 1100));

        global.Should().Be(new PhoneScreenInput(PhoneScreenInputKinds.Global, KeyName: key));
    }

    [Fact]
    public void ARemappedButtonSendsWhatItWasSetTo()
    {
        var mapper = new PhonePointerMapper
        {
            Buttons = new PhoneMouseButtons
            {
                Right = PhoneMouseAction.Notifications,
                Middle = PhoneMouseAction.Search,
                XButton1 = PhoneMouseAction.Nothing,
                XButton2 = PhoneMouseAction.LongPress,
            },
        };

        mapper.Press(PhonePointerButton.Right, 200, 200, Pillarbox, 1000);
        PhoneInputAssert.Valid(mapper.Release(200, 200, Pillarbox, 1100)).KeyName.Should().Be(PhoneScreenGlobalKeys.Notifications);
        mapper.Press(PhonePointerButton.Middle, 200, 200, Pillarbox, 2000);
        PhoneInputAssert.Valid(mapper.Release(200, 200, Pillarbox, 2100)).KeyName.Should().Be(PhoneScreenGlobalKeys.AllApps);
        mapper.Press(PhonePointerButton.XButton1, 200, 200, Pillarbox, 3000);
        mapper.Release(200, 200, Pillarbox, 3100).Should().BeNull();
        mapper.Press(PhonePointerButton.XButton2, 200, 200, Pillarbox, 4000);
        PhoneInputAssert.Valid(mapper.Release(200, 200, Pillarbox, 4100)).Kind.Should().Be(PhoneScreenInputKinds.LongPress);
    }

    [Fact]
    public void EveryActionIsAValidInputOrNothing()
    {
        foreach (var action in Enum.GetValues<PhoneMouseAction>())
        {
            var input = PhoneMouseButtons.ToInput(action, 0.5f, 0.5f);
            if (action == PhoneMouseAction.Nothing)
                input.Should().BeNull();
            else
                PhoneInputAssert.Valid(input);
        }
    }

    [Fact]
    public void AnUndefinedActionFallsBackToThatButtonsDefault()
    {
        var broken = new PhoneMouseButtons
        {
            Right = (PhoneMouseAction)(-1),
            Middle = (PhoneMouseAction)99,
            XButton1 = PhoneMouseAction.Home,
        }.Normalise();

        broken.Should().Be(new PhoneMouseButtons { XButton1 = PhoneMouseAction.Home });
    }

    [Fact]
    public void AWheelBurstBecomesOneScroll()
    {
        var mapper = new PhonePointerMapper();

        mapper.Wheel(200, 200, 1, ctrl: false, Pillarbox, 1000);
        mapper.Wheel(200, 200, 1, ctrl: false, Pillarbox, 1010);
        mapper.Wheel(200, 200, 0.5, ctrl: false, Pillarbox, 1040);
        mapper.DueMs.Should().Be(1050);
        mapper.Elapsed(1049).Should().BeNull();

        var scroll = PhoneInputAssert.Valid(mapper.Elapsed(1050));
        scroll.Kind.Should().Be(PhoneScreenInputKinds.Scroll);
        scroll.X.Should().BeApproximately(0.5f, 0.0001f);
        scroll.Y.Should().BeApproximately(0.5f, 0.0001f);
        scroll.Dy.Should().BeApproximately(2.5f, 0.0001f);
        mapper.DueMs.Should().BeNull();
        mapper.Elapsed(2000).Should().BeNull();

        for (var i = 0; i < 40; i++)
            mapper.Wheel(200, 200, -1, ctrl: false, Pillarbox, 3000 + i);
        PhoneInputAssert.Valid(mapper.Elapsed(3050)).Dy.Should().Be(-10f, "a flood is capped at the wire's 10 detents");

        mapper.Wheel(200, 200, 1, ctrl: false, Pillarbox, 4000);
        mapper.Wheel(200, 200, -1, ctrl: false, Pillarbox, 4010);
        mapper.Elapsed(4050).Should().BeNull("up and down cancel out");

        mapper.Wheel(50, 200, 1, ctrl: false, Pillarbox, 5000);
        mapper.DueMs.Should().BeNull("a wheel over the bars is nothing");
    }

    [Fact]
    public void SmallWheelStepsAddUpBeforeAnythingIsSent()
    {
        var mapper = new PhonePointerMapper();

        // A touchpad's tenth-of-a-notch steps, each its own burst: a lone tiny scroll lands on the phone as a tap.
        mapper.Wheel(200, 200, 0.1, ctrl: false, Pillarbox, 1000);
        mapper.Elapsed(1050).Should().BeNull();
        mapper.Wheel(200, 200, 0.1, ctrl: false, Pillarbox, 1100);
        mapper.Elapsed(1150).Should().BeNull();
        mapper.Wheel(200, 200, 0.1, ctrl: false, Pillarbox, 1200);
        PhoneInputAssert.Valid(mapper.Elapsed(1250)).Dy.Should().BeApproximately(0.3f, 0.0001f);

        mapper.Wheel(200, 200, 0.1, ctrl: false, Pillarbox, 1300);
        mapper.Elapsed(1350).Should().BeNull("the count starts again after a send");
        mapper.DueMs.Should().BeNull();
    }

    [Fact]
    public void ASmallWheelRemainderIsDroppedWhenItCannotBelong()
    {
        var mapper = new PhonePointerMapper();

        mapper.Wheel(200, 200, 0.2, ctrl: false, Pillarbox, 1000);
        mapper.Elapsed(1050).Should().BeNull();
        mapper.Wheel(200, 200, -0.2, ctrl: false, Pillarbox, 1100);
        mapper.Elapsed(1150).Should().BeNull("a reversal discards what was carried, so -0.2 stands alone");
        mapper.Wheel(200, 200, -0.1, ctrl: false, Pillarbox, 1200);
        PhoneInputAssert.Valid(mapper.Elapsed(1250)).Dy.Should().BeApproximately(-0.3f, 0.0001f);

        mapper.Wheel(200, 200, 0.2, ctrl: false, Pillarbox, 2000);
        mapper.Elapsed(2050).Should().BeNull();
        mapper.Wheel(200, 200, 0.2, ctrl: false, Pillarbox, 2400);
        mapper.Elapsed(2450).Should().BeNull("an idle gap discards the remainder");

        mapper.Wheel(200, 200, 0.2, ctrl: false, Pillarbox, 3000);
        mapper.Elapsed(3050).Should().BeNull();
        mapper.Wheel(50, 200, 0.2, ctrl: false, Pillarbox, 3060);
        mapper.Wheel(200, 200, 0.2, ctrl: false, Pillarbox, 3100);
        mapper.Elapsed(3150).Should().BeNull("leaving the picture discards the remainder");

        mapper.Wheel(200, 200, 0.2, ctrl: false, Pillarbox, 4000);
        mapper.Elapsed(4050).Should().BeNull();
        mapper.Cancel();
        mapper.Wheel(200, 200, 0.2, ctrl: false, Pillarbox, 4100);
        mapper.Elapsed(4150).Should().BeNull("a reset discards the remainder");
    }

    [Fact]
    public void AWholeNotchIsSentAsItIs()
    {
        var mapper = new PhonePointerMapper();

        mapper.Wheel(200, 200, 0.2, ctrl: false, Pillarbox, 1000);
        mapper.Elapsed(1050).Should().BeNull();
        mapper.Wheel(200, 200, -1, ctrl: false, Pillarbox, 1100);
        PhoneInputAssert.Valid(mapper.Elapsed(1150)).Dy.Should().Be(-1f);
        mapper.Wheel(200, 200, 1, ctrl: false, Pillarbox, 1200);
        PhoneInputAssert.Valid(mapper.Elapsed(1250)).Dy.Should().Be(1f);
    }

    [Fact]
    public void CtrlWheelIsAPinchAtThePointer()
    {
        var mapper = new PhonePointerMapper();

        mapper.Wheel(150, 100, 1, ctrl: true, Pillarbox, 1000);
        var pinch = PhoneInputAssert.Valid(mapper.Elapsed(1050));
        pinch.Kind.Should().Be(PhoneScreenInputKinds.Pinch);
        pinch.X.Should().BeApproximately(0.25f, 0.0001f);
        pinch.Y.Should().BeApproximately(0.25f, 0.0001f);
        pinch.Scale.Should().BeApproximately(1.25f, 0.0001f);
        pinch.DurationMs.Should().BeNull();

        mapper.Wheel(150, 100, -1, ctrl: true, Pillarbox, 2000);
        mapper.Wheel(150, 100, -1, ctrl: true, Pillarbox, 2010);
        PhoneInputAssert.Valid(mapper.Elapsed(2050)).Scale.Should().BeApproximately(0.64f, 0.0001f);

        mapper.Wheel(150, 100, 1, ctrl: true, Pillarbox, 3000);
        mapper.Wheel(150, 100, 1, ctrl: false, Pillarbox, 3020);
        var first = PhoneInputAssert.Valid(mapper.Elapsed(3070));
        var second = PhoneInputAssert.Valid(mapper.Elapsed(3070));
        first.Kind.Should().Be(PhoneScreenInputKinds.Pinch, "the pinch began first");
        second.Kind.Should().Be(PhoneScreenInputKinds.Scroll, "switching Ctrl mid-burst loses neither");
        mapper.Elapsed(3070).Should().BeNull();
    }

    [Fact]
    public void AWheelWhileTouchingKeepsBothTimers()
    {
        var mapper = new PhonePointerMapper();

        mapper.Press(PhonePointerButton.Left, 200, 200, Pillarbox, 1000);
        mapper.Wheel(200, 200, 1, ctrl: false, Pillarbox, 1010);
        mapper.DueMs.Should().Be(1060, "the scroll is due before the keep-alive");
        PhoneInputAssert.Valid(mapper.Elapsed(1060)).Kind.Should().Be(PhoneScreenInputKinds.Scroll);
        mapper.DueMs.Should().Be(1400);
        AssertTouch(mapper.Elapsed(1400), PhoneScreenTouchPhases.Move, 0.5f, 0.5f);
    }

    [Fact]
    public void TheActivatingClickIsSwallowed()
    {
        var mapper = new PhonePointerMapper();

        mapper.WindowActivated(1000);
        mapper.Press(PhonePointerButton.Left, 200, 200, Pillarbox, 1150).Should().BeNull();
        mapper.DueMs.Should().BeNull();
        mapper.Elapsed(1800).Should().BeNull();
        mapper.Move(200, 300, Pillarbox, 1850).Should().BeNull();
        mapper.Release(200, 300, Pillarbox, 1900).Should().BeNull();

        mapper.WindowActivated(5000);
        mapper.Press(PhonePointerButton.Right, 200, 200, Pillarbox, 5190);
        mapper.Release(200, 200, Pillarbox, 5195).Should().BeNull();

        mapper.Press(PhonePointerButton.Left, 200, 200, Pillarbox, 5200).Should().BeNull("200 ms is still within 200 ms of Activated");
        mapper.Release(200, 200, Pillarbox, 5210).Should().BeNull();

        AssertTouch(mapper.Press(PhonePointerButton.Left, 200, 200, Pillarbox, 5201), PhoneScreenTouchPhases.Down, 0.5f, 0.5f);
        AssertTouch(mapper.Release(200, 200, Pillarbox, 5250), PhoneScreenTouchPhases.Up, 0.5f, 0.5f);
    }

    [Fact]
    public void CancelDropsEveryPendingWheel()
    {
        var mapper = new PhonePointerMapper();

        mapper.Press(PhonePointerButton.Right, 200, 200, Pillarbox, 1000);
        mapper.Wheel(200, 200, 1, ctrl: false, Pillarbox, 1010);
        mapper.Wheel(200, 200, 1, ctrl: true, Pillarbox, 1010);
        mapper.Cancel().Should().BeNull("a right press holds nothing on the phone");

        mapper.DueMs.Should().BeNull();
        mapper.Elapsed(5000).Should().BeNull();
        mapper.Release(200, 300, Pillarbox, 1200).Should().BeNull();
        mapper.Release(200, 300, Pillarbox, 1300).Should().BeNull("a release with no press is nothing");
    }
}

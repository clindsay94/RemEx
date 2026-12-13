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

    [Fact]
    public void AClickIsATapAtThePictureFraction()
    {
        var mapper = new PhonePointerMapper();

        mapper.Press(PhonePointerButton.Left, 150, 100, Pillarbox, 1000);
        var tap = PhoneInputAssert.Valid(mapper.Release(150, 100, Pillarbox, 1080));

        tap.Kind.Should().Be(PhoneScreenInputKinds.Tap);
        tap.X.Should().BeApproximately(0.25f, 0.0001f);
        tap.Y.Should().BeApproximately(0.25f, 0.0001f);

        mapper.Press(PhonePointerButton.Left, 100, 150, Letterbox, 2000);
        tap = PhoneInputAssert.Valid(mapper.Release(100, 150, Letterbox, 2080));

        tap.Kind.Should().Be(PhoneScreenInputKinds.Tap);
        tap.X.Should().BeApproximately(0.25f, 0.0001f);
        tap.Y.Should().BeApproximately(0.25f, 0.0001f);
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

        mapper.Press(PhonePointerButton.Left, 50, 200, Pillarbox, 1000);
        mapper.DueMs.Should().BeNull("no long press is armed for a press in the bars");
        mapper.Elapsed(2000).Should().BeNull();
        mapper.Release(50, 200, Pillarbox, 2100).Should().BeNull();

        mapper.Press(PhonePointerButton.Left, 200, 50, Letterbox, 3000);
        mapper.Move(200, 250);
        mapper.Release(200, 250, Letterbox, 3200).Should().BeNull("a drag that starts in the bars is not a swipe");
    }

    [Fact]
    public void ADragPastEightDipIsASwipeWithItsDuration()
    {
        var mapper = new PhonePointerMapper();

        mapper.Press(PhonePointerButton.Left, 200, 200, Pillarbox, 1000);
        mapper.Move(200, 207);
        var tap = PhoneInputAssert.Valid(mapper.Release(200, 207, Pillarbox, 1100));
        tap.Kind.Should().Be(PhoneScreenInputKinds.Tap, "7 DIP is still a click");

        mapper.Press(PhonePointerButton.Left, 200, 200, Pillarbox, 2000);
        mapper.Move(200, 205);
        mapper.Move(200, 300);
        mapper.DueMs.Should().BeNull("a drag is not a long press");
        mapper.Elapsed(2600).Should().BeNull();
        var swipe = PhoneInputAssert.Valid(mapper.Release(200, 300, Pillarbox, 2250));

        swipe.Kind.Should().Be(PhoneScreenInputKinds.Swipe);
        swipe.X.Should().BeApproximately(0.5f, 0.0001f);
        swipe.Y.Should().BeApproximately(0.5f, 0.0001f);
        swipe.X2.Should().BeApproximately(0.5f, 0.0001f);
        swipe.Y2.Should().BeApproximately(0.75f, 0.0001f);
        swipe.DurationMs.Should().Be(250);

        mapper.Press(PhonePointerButton.Left, 200, 200, Pillarbox, 3000);
        PhoneInputAssert.Valid(mapper.Release(200, 300, Pillarbox, 3010)).DurationMs.Should().Be(50, "a flick is clamped up to 50 ms");

        mapper.Press(PhonePointerButton.Left, 200, 200, Pillarbox, 4000);
        mapper.Move(250, 200);
        PhoneInputAssert.Valid(mapper.Release(250, 200, Pillarbox, 9000)).DurationMs.Should().Be(3000, "a slow drag is clamped down to 3000 ms");
    }

    [Fact]
    public void ASwipeReleasedInTheBarsEndsAtThePictureEdge()
    {
        var mapper = new PhonePointerMapper();

        mapper.Press(PhonePointerButton.Left, 200, 200, Pillarbox, 1000);
        mapper.Move(20, 200);
        var swipe = PhoneInputAssert.Valid(mapper.Release(20, 200, Pillarbox, 1200));

        swipe.Kind.Should().Be(PhoneScreenInputKinds.Swipe);
        swipe.X2.Should().Be(0f);
        swipe.Y2.Should().BeApproximately(0.5f, 0.0001f);

        mapper.Press(PhonePointerButton.Left, 200, 200, Letterbox, 2000);
        swipe = PhoneInputAssert.Valid(mapper.Release(390, 520, Letterbox, 2200));

        swipe.X2.Should().BeApproximately(0.975f, 0.0001f);
        swipe.Y2.Should().Be(1f, "a pointer captured below the control still ends on the picture's bottom edge");
    }

    [Fact]
    public void HoldingIsOneLongPressAndReleaseAddsNothing()
    {
        var mapper = new PhonePointerMapper();

        mapper.Press(PhonePointerButton.Left, 150, 100, Pillarbox, 1000);
        mapper.DueMs.Should().Be(1500);
        mapper.Elapsed(1499).Should().BeNull();

        var longPress = PhoneInputAssert.Valid(mapper.Elapsed(1500));
        longPress.Kind.Should().Be(PhoneScreenInputKinds.LongPress);
        longPress.X.Should().BeApproximately(0.25f, 0.0001f);
        longPress.Y.Should().BeApproximately(0.25f, 0.0001f);
        longPress.DurationMs.Should().BeNull("the phone's default hold applies");

        mapper.DueMs.Should().BeNull();
        mapper.Elapsed(5000).Should().BeNull();
        mapper.Move(300, 300);
        mapper.Release(300, 300, Pillarbox, 5000).Should().BeNull();
    }

    [Fact]
    public void RightIsALongPressWhereItWasPressed()
    {
        var mapper = new PhonePointerMapper();

        mapper.Press(PhonePointerButton.Right, 200, 150, Pillarbox, 1000);
        mapper.DueMs.Should().BeNull("the phone times the hold, not the PC");
        mapper.Move(250, 300);
        var hold = PhoneInputAssert.Valid(mapper.Release(250, 300, Pillarbox, 1100));

        hold.Kind.Should().Be(PhoneScreenInputKinds.LongPress);
        hold.X.Should().BeApproximately(0.5f, 0.0001f);
        hold.Y.Should().BeApproximately(0.375f, 0.0001f);
        hold.DurationMs.Should().BeNull("the phone's own 600 ms default");
    }

    [Theory]
    [InlineData(PhonePointerButton.Middle, PhoneScreenGlobalKeys.Home)]
    [InlineData(PhonePointerButton.XButton1, PhoneScreenGlobalKeys.Back)]
    [InlineData(PhonePointerButton.XButton2, PhoneScreenGlobalKeys.Recents)]
    public void TheOtherButtonsDefaultToTheNavigationKeys(PhonePointerButton button, string key)
    {
        var mapper = new PhonePointerMapper();

        mapper.Press(button, 200, 200, Pillarbox, 1000);
        mapper.Move(200, 300);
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
    public void TheActivatingClickIsSwallowed()
    {
        var mapper = new PhonePointerMapper();

        mapper.WindowActivated(1000);
        mapper.Press(PhonePointerButton.Left, 200, 200, Pillarbox, 1150);
        mapper.DueMs.Should().BeNull();
        mapper.Elapsed(1800).Should().BeNull();
        mapper.Move(200, 300);
        mapper.Release(200, 300, Pillarbox, 1900).Should().BeNull();

        mapper.WindowActivated(5000);
        mapper.Press(PhonePointerButton.Right, 200, 200, Pillarbox, 5190);
        mapper.Release(200, 200, Pillarbox, 5195).Should().BeNull();

        mapper.Press(PhonePointerButton.Left, 200, 200, Pillarbox, 5200);
        mapper.Release(200, 200, Pillarbox, 5210).Should().BeNull("200 ms is still within 200 ms of Activated");

        mapper.Press(PhonePointerButton.Left, 200, 200, Pillarbox, 5201);
        PhoneInputAssert.Valid(mapper.Release(200, 200, Pillarbox, 5250)).Kind.Should().Be(PhoneScreenInputKinds.Tap);
    }

    [Fact]
    public void CancelSendsNothing()
    {
        var mapper = new PhonePointerMapper();

        mapper.Press(PhonePointerButton.Left, 200, 200, Pillarbox, 1000);
        mapper.Wheel(200, 200, 1, ctrl: false, Pillarbox, 1010);
        mapper.Wheel(200, 200, 1, ctrl: true, Pillarbox, 1010);
        mapper.Cancel();

        mapper.DueMs.Should().BeNull();
        mapper.Elapsed(5000).Should().BeNull();
        mapper.Release(200, 300, Pillarbox, 1200).Should().BeNull();
        mapper.Release(200, 300, Pillarbox, 1300).Should().BeNull("a release with no press is nothing");
    }
}

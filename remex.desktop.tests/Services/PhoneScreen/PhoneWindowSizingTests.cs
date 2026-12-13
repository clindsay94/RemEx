using Avalonia;
using FluentAssertions;
using Remex.Desktop.Services.PhoneScreen;

namespace Remex.Desktop.Tests.Services.PhoneScreen;

public class PhoneWindowSizingTests
{
    private static readonly Size Min = new(200, 300);
    private static readonly Size Max = new(1920, 1040);

    [Fact]
    public void TheWidthDragSetsTheHeightFromTheAspect()
    {
        // A portrait phone: 9 wide by 18 tall.
        var fitted = PhoneWindowSizing.Fit(new Size(450, 123), 9.0 / 18.0, widthLed: true, chromeHeight: 0, Min, Max);

        fitted.Width.Should().BeApproximately(450, 0.01);
        fitted.Height.Should().BeApproximately(900, 0.01);
    }

    [Fact]
    public void AHeightDragSetsTheWidthFromTheAspect()
    {
        var fitted = PhoneWindowSizing.Fit(new Size(999, 900), 0.5, widthLed: false, chromeHeight: 0, Min, Max);

        fitted.Width.Should().BeApproximately(450, 0.01);
        fitted.Height.Should().BeApproximately(900, 0.01);
    }

    [Fact]
    public void ChromeHeightIsNotScaled()
    {
        const double chrome = 40;

        var byWidth = PhoneWindowSizing.Fit(new Size(400, 1), 0.5, widthLed: true, chrome, Min, Max);
        var byHeight = PhoneWindowSizing.Fit(new Size(1, 840), 0.5, widthLed: false, chrome, Min, Max);

        byWidth.Height.Should().BeApproximately(800 + chrome, 0.01, "the video is 400/0.5 tall and the toolbar sits on top");
        byHeight.Width.Should().BeApproximately(400, 0.01, "only the video part of the height follows the aspect");
    }

    [Fact]
    public void AFlippedAspectStaysInsideTheWorkingArea()
    {
        // Mid-drag the phone rotates: the window was portrait and nearly full height, now the frames are landscape.
        const double chrome = 40;
        var landscape = 19.5 / 9.0;

        var fitted = PhoneWindowSizing.Fit(new Size(480, 1000), landscape, widthLed: false, chrome, Min, Max);

        fitted.Width.Should().BeLessThanOrEqualTo(Max.Width);
        fitted.Height.Should().BeLessThanOrEqualTo(Max.Height);
        ((fitted.Height - chrome) * landscape).Should().BeApproximately(fitted.Width, 0.01, "the aspect still holds");
    }

    [Fact]
    public void ARequestBelowTheMinimumGrows()
    {
        var fitted = PhoneWindowSizing.Fit(new Size(50, 50), 0.5, widthLed: true, chromeHeight: 0, Min, Max);

        fitted.Width.Should().BeGreaterThanOrEqualTo(Min.Width);
        fitted.Height.Should().BeGreaterThanOrEqualTo(Min.Height);
    }

    // The bezel adds width that does not follow the aspect either (RemEx-lycq5.17).
    [Fact]
    public void ChromeWidthIsNotScaled()
    {
        var chrome = new Size(30, 100);

        var byWidth = PhoneWindowSizing.Fit(new Size(430, 1), 0.5, widthLed: true, chrome, Min, Max);
        var byHeight = PhoneWindowSizing.Fit(new Size(1, 900), 0.5, widthLed: false, chrome, Min, Max);

        byWidth.Should().Be(new Size(430, 900));
        byHeight.Should().Be(new Size(430, 900));
    }

    private static readonly Size Chrome = new(30, 100);
    private static readonly Size Frame = new(0, 0);

    [Theory]
    [InlineData(PhoneSizingEdge.Right)]
    [InlineData(PhoneSizingEdge.Left)]
    public void ASideDragKeepsTheWidthAndTheOppositeEdge(PhoneSizingEdge edge)
    {
        // At 150 % a 430x900 window is 645x1350 px; the drag widens it to 690 px.
        var proposed = edge == PhoneSizingEdge.Right ? new PixelRect(100, 50, 690, 1350) : new PixelRect(55, 50, 690, 1350);

        var sized = PhoneWindowSizing.Sizing(proposed, edge, 1.5, 0.5, Frame, Chrome, Min, Max);

        sized.Width.Should().Be(690);
        sized.Height.Should().Be((int)Math.Round(((460 - 30) / 0.5 + 100) * 1.5));
        sized.Y.Should().Be(50, "the top edge stays where it was");
        sized.Right.Should().Be(proposed.Right);
        sized.X.Should().Be(proposed.X);
    }

    [Theory]
    [InlineData(PhoneSizingEdge.Bottom)]
    [InlineData(PhoneSizingEdge.Top)]
    public void AnEndDragKeepsTheHeightAndTheOppositeEdge(PhoneSizingEdge edge)
    {
        var proposed = new PixelRect(100, 50, 430, 1000);

        var sized = PhoneWindowSizing.Sizing(proposed, edge, 1, 0.5, Frame, Chrome, Min, Max);

        sized.Should().Be(new PixelRect(100, 50, 480, 1000), "the picture is 900 tall, so 450 wide, plus the bezel");
    }

    // Unclamped, a side drag keeps the size it asked for, so only a clamped one shows which edge stayed put.
    [Fact]
    public void AClampedDragStillKeepsTheOppositeEdge()
    {
        var left = PhoneWindowSizing.Sizing(new PixelRect(-1000, 50, 2000, 900), PhoneSizingEdge.Left, 1, 0.5, Frame, Chrome, Min, Max);
        var top = PhoneWindowSizing.Sizing(new PixelRect(100, -2000, 480, 3000), PhoneSizingEdge.Top, 1, 0.5, Frame, Chrome, Min, Max);

        left.Width.Should().BeLessThan(2000, "the work area caps it");
        left.Right.Should().Be(1000);
        top.Height.Should().BeLessThan(3000);
        top.Bottom.Should().Be(1000);
    }

    [Fact]
    public void ACornerDragAnchorsTheOppositeCorner()
    {
        var proposed = new PixelRect(100, 50, 430, 1000);
        var bottomRight = PhoneWindowSizing.Sizing(proposed, PhoneSizingEdge.BottomRight, 1, 0.5, Frame, Chrome, Min, Max);
        var topLeft = PhoneWindowSizing.Sizing(proposed, PhoneSizingEdge.TopLeft, 1, 0.5, Frame, Chrome, Min, Max);
        var topRight = PhoneWindowSizing.Sizing(proposed, PhoneSizingEdge.TopRight, 1, 0.5, Frame, Chrome, Min, Max);
        var bottomLeft = PhoneWindowSizing.Sizing(proposed, PhoneSizingEdge.BottomLeft, 1, 0.5, Frame, Chrome, Min, Max);

        foreach (var sized in new[] { bottomRight, topLeft, topRight, bottomLeft })
        {
            ((sized.Height - Chrome.Height) * 0.5).Should().BeApproximately(sized.Width - Chrome.Width, 1, "the picture holds its aspect");
            sized.Size.Should().Be(bottomRight.Size);
        }

        bottomRight.Size.Should().Be(new PixelSize(470, 980),
            "the nearest point on the aspect line: between width-led 430x900 and height-led 480x1000");
        (bottomRight.X, bottomRight.Y).Should().Be((100, 50));
        (topLeft.Right, topLeft.Bottom).Should().Be((proposed.Right, proposed.Bottom));
        (topRight.X, topRight.Bottom).Should().Be((100, proposed.Bottom));
        (bottomLeft.Right, bottomLeft.Y).Should().Be((proposed.Right, 50));
    }

    // The jitter this replaced: each step's correction was the next step's input, so a still pointer moved the window.
    [Fact]
    public void ACornerAlreadyOnTheAspectStaysPut()
    {
        var onAspect = new PixelRect(100, 50, 430, 900);

        var once = PhoneWindowSizing.Sizing(onAspect, PhoneSizingEdge.BottomRight, 1, 0.5, Frame, Chrome, Min, Max);
        var twice = PhoneWindowSizing.Sizing(once, PhoneSizingEdge.BottomRight, 1, 0.5, Frame, Chrome, Min, Max);

        once.Should().Be(onAspect);
        twice.Should().Be(once);
    }

    [Fact]
    public void TheFrameAndScalingRoundTrip()
    {
        // A system frame of 16x39 logical at 125 %: the client is what follows the aspect, never the outer rect.
        var frame = new Size(16, 39);
        var proposed = new PixelRect(0, 0, 560, 10);

        var sized = PhoneWindowSizing.Sizing(proposed, PhoneSizingEdge.Right, 1.25, 0.5, frame, Chrome, Min, Max);

        // 560 px is 448 logical, 432 of it client and 402 of that picture.
        sized.Width.Should().Be(560);
        sized.Height.Should().Be((int)Math.Round(((402 / 0.5) + 100 + 39) * 1.25));
    }

    [Fact]
    public void TheDragStopsAtTheLimits()
    {
        var huge = PhoneWindowSizing.Sizing(new PixelRect(0, 0, 5000, 5000), PhoneSizingEdge.BottomRight, 1, 0.5, Frame, Chrome, Min, Max);
        var tiny = PhoneWindowSizing.Sizing(new PixelRect(400, 400, 10, 10), PhoneSizingEdge.TopLeft, 1, 0.5, Frame, Chrome, Min, Max);

        huge.Height.Should().BeLessThanOrEqualTo((int)Max.Height);
        huge.Width.Should().BeLessThanOrEqualTo((int)Max.Width);
        tiny.Width.Should().BeGreaterThanOrEqualTo((int)Min.Width);
        tiny.Height.Should().BeGreaterThanOrEqualTo((int)Min.Height);
        (tiny.Right, tiny.Bottom).Should().Be((410, 410), "even clamped, the opposite corner stays put");
    }
}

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
}

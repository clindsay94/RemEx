using Avalonia;
using FluentAssertions;
using Remex.Desktop.Services;
using Remex.Desktop.Services.PhoneScreen;

namespace Remex.Desktop.Tests.Services.PhoneScreen;

public class PhoneWindowPlacementTests
{
    private static readonly PixelRect Primary = new(0, 0, 1920, 1040);
    private static readonly PixelRect LeftOfPrimary = new(-1920, 0, 1920, 1040);
    private const double PortraitAspect = 9.0 / 19.5;

    [Fact]
    public void ASavedPositionOffEveryScreenFallsBackToThePrimary()
    {
        var saved = new PhoneWindowBounds(5000, 3000, 400, 860, IsPinned: true);

        var resolved = PhoneWindowPlacement.Resolve(saved, [Primary], Primary, 1.0, PortraitAspect);

        resolved.Should().NotBe(saved);
        resolved.Height.Should().BeApproximately(1040 * 0.7, 0.5, "the fallback is 70% of the primary's height");
        resolved.Width.Should().BeApproximately(resolved.Height * PortraitAspect, 0.5);
        resolved.X.Should().BeInRange(Primary.X, Primary.Right - resolved.Width);
        resolved.Y.Should().BeInRange(Primary.Y, Primary.Bottom - resolved.Height);
        resolved.IsPinned.Should().BeTrue("the fallback moves the window, it does not forget Keep on top");
    }

    [Fact]
    public void AScreenLeftOfThePrimaryIsStillOnScreen()
    {
        var saved = new PhoneWindowBounds(-1500, 100, 400, 860, IsPinned: false);

        var resolved = PhoneWindowPlacement.Resolve(saved, [Primary, LeftOfPrimary], Primary, 1.0, PortraitAspect);

        resolved.Should().Be(saved);
    }

    [Fact]
    public void NothingSavedCentresOnThePrimary()
    {
        var resolved = PhoneWindowPlacement.Resolve(null, [Primary], Primary, 1.5, PortraitAspect);

        // Size is logical, position physical: 70% of 1040 physical px at 150% is 485.33 logical.
        resolved.Height.Should().BeApproximately(1040 * 0.7 / 1.5, 0.5);
        var expected = TrayPlacement.Center(Primary, resolved.Width, resolved.Height, 1.5);
        resolved.X.Should().Be(expected.X);
        resolved.Y.Should().Be(expected.Y);
        resolved.IsPinned.Should().BeFalse();
    }

    [Theory]
    [InlineData(double.NaN, 100, 400, 860)]
    [InlineData(100, double.PositiveInfinity, 400, 860)]
    [InlineData(100, 100, double.NaN, 860)]
    [InlineData(100, 100, 400, double.NegativeInfinity)]
    [InlineData(100, 100, 0, 860)]
    public void NonFiniteValuesFallBack(double x, double y, double width, double height)
    {
        var saved = new PhoneWindowBounds(x, y, width, height, IsPinned: true);

        var resolved = PhoneWindowPlacement.Resolve(saved, [Primary], Primary, 1.0, PortraitAspect);

        resolved.Height.Should().BeApproximately(1040 * 0.7, 0.5);
        double.IsFinite(resolved.X).Should().BeTrue();
        double.IsFinite(resolved.Y).Should().BeTrue();
        double.IsFinite(resolved.Width).Should().BeTrue();
        resolved.IsPinned.Should().BeTrue();
    }

    [Fact]
    public void ANonsenseAspectStillGivesAFiniteWindow()
    {
        var resolved = PhoneWindowPlacement.Resolve(null, [Primary], Primary, 1.0, double.NaN);

        double.IsFinite(resolved.Width).Should().BeTrue();
        resolved.Width.Should().BePositive();
    }
}

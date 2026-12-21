using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using FluentAssertions;
using Remex.Core.Models;
using Remex.Desktop.Services;
using Xunit;

namespace Remex.Desktop.Tests.Services;

/// <summary>RemEx-pp4cm.6: the main window's saved bounds against whatever screens exist at launch.</summary>
public class WindowPlacementRulesTests
{
    private static readonly Size Minimum = new(720, 560);
    private static readonly ScreenArea Primary = new(new PixelRect(0, 0, 1920, 1040), 1.0);
    private static readonly ScreenArea LeftOfPrimary = new(new PixelRect(-1920, 0, 1920, 1040), 1.0);

    private static WindowPlacement Saved(int x, int y, int width, int height, bool maximized = false) =>
        new() { X = x, Y = y, Width = width, Height = height, IsMaximized = maximized };

    [Fact]
    public void OnScreenBoundsAreKeptExactly()
    {
        var result = WindowPlacementRules.Resolve(Saved(200, 100, 1000, 700), [Primary], Minimum);

        result.Should().NotBeNull();
        result!.Value.Bounds.Should().Be(new PixelRect(200, 100, 1000, 700));
        result.Value.IsMaximized.Should().BeFalse();
        result.Value.SizeInDips.Should().Be(new Size(1000, 700));
    }

    [Fact]
    public void NothingSavedFallsBackToTheDefault()
    {
        WindowPlacementRules.Resolve(null, [Primary], Minimum).Should().BeNull();
    }

    [Fact]
    public void NoScreensFallsBackToTheDefault()
    {
        WindowPlacementRules.Resolve(Saved(200, 100, 1000, 700), [], Minimum).Should().BeNull();
    }

    [Theory]
    [InlineData(0, 700)]
    [InlineData(1000, 0)]
    [InlineData(-5, 700)]
    public void DegenerateSizeFallsBackToTheDefault(int width, int height)
    {
        WindowPlacementRules.Resolve(Saved(200, 100, width, height), [Primary], Minimum).Should().BeNull();
    }

    [Fact]
    public void FullyOffScreenFallsBackToTheDefault()
    {
        WindowPlacementRules.Resolve(Saved(5000, 3000, 1000, 700), [Primary], Minimum).Should().BeNull();
    }

    [Fact]
    public void BoundsOnAMonitorThatIsGoneFallBackToTheDefault()
    {
        var saved = Saved(-1500, 100, 1200, 800);

        WindowPlacementRules.Resolve(saved, [Primary, LeftOfPrimary], Minimum).Should().NotBeNull(
            "the same bounds are fine while the left monitor is attached");
        WindowPlacementRules.Resolve(saved, [Primary], Minimum).Should().BeNull();
    }

    [Fact]
    public void ANegativeOriginSecondMonitorKeepsItsBounds()
    {
        var result = WindowPlacementRules.Resolve(Saved(-1500, 100, 1200, 800), [Primary, LeftOfPrimary], Minimum);

        result!.Value.Bounds.Should().Be(new PixelRect(-1500, 100, 1200, 800));
    }

    [Fact]
    public void MostlyOffScreenFallsBackToTheDefault()
    {
        // 1000 wide, only 300 of it left on the screen.
        WindowPlacementRules.Resolve(Saved(1620, 100, 1000, 700), [Primary], Minimum).Should().BeNull();
    }

    [Fact]
    public void PartiallyVisibleIsMovedFullyOntoTheScreen()
    {
        // 700 of 1000 visible: kept, and pulled back so the right edge and title bar are on the screen.
        var result = WindowPlacementRules.Resolve(Saved(1220, -50, 1000, 700), [Primary], Minimum);

        result!.Value.Bounds.Should().Be(new PixelRect(920, 0, 1000, 700));
    }

    [Fact]
    public void OversizedBoundsAreClampedToTheWorkingArea()
    {
        var result = WindowPlacementRules.Resolve(Saved(-100, -100, 3000, 2000), [Primary], Minimum);

        result!.Value.Bounds.Should().Be(new PixelRect(0, 0, 1920, 1040));
    }

    [Fact]
    public void TheMinimumWinsOverATinyScreen()
    {
        var tiny = new ScreenArea(new PixelRect(0, 0, 640, 480), 1.0);

        var result = WindowPlacementRules.Resolve(Saved(0, 0, 640, 480), [tiny], Minimum);

        result!.Value.Bounds.Should().Be(new PixelRect(0, 0, 720, 560));
    }

    [Fact]
    public void MaximizedKeepsItsNormalBounds()
    {
        var result = WindowPlacementRules.Resolve(Saved(300, 200, 1100, 750, maximized: true), [Primary], Minimum);

        result!.Value.IsMaximized.Should().BeTrue();
        result.Value.Bounds.Should().Be(new PixelRect(300, 200, 1100, 750),
            "un-maximizing must land on the bounds the window had before it was maximized");
    }

    [Fact]
    public void AScaledMonitorConvertsPixelsToDipsAtItsOwnScaling()
    {
        var scaled = new ScreenArea(new PixelRect(1920, 0, 3840, 2100), 1.5);

        var result = WindowPlacementRules.Resolve(Saved(2100, 150, 1800, 1200), [Primary, scaled], Minimum);

        result!.Value.Bounds.Should().Be(new PixelRect(2100, 150, 1800, 1200));
        result.Value.Scaling.Should().Be(1.5);
        result.Value.SizeInDips.Should().Be(new Size(1200, 800));
    }

    [Fact]
    public void TheMinimumIsScaledToPixelsOnAScaledMonitor()
    {
        var scaled = new ScreenArea(new PixelRect(0, 0, 2560, 1400), 2.0);

        var result = WindowPlacementRules.Resolve(Saved(0, 0, 800, 600), [scaled], Minimum);

        result!.Value.Bounds.Should().Be(new PixelRect(0, 0, 1440, 1120));
    }

    [Fact]
    public void CaptureStoresTheClientSizeInPixels()
    {
        var captured = WindowPlacementRules.Capture(new PixelPoint(-1700, 40), new Size(1200, 800), 1.25, isMaximized: true);

        captured.Should().Be(new WindowPlacement { X = -1700, Y = 40, Width = 1500, Height = 1000, IsMaximized = true });
    }

    [Fact]
    public void CaptureThenResolveRoundTripsOnAScaledMonitor()
    {
        var scaled = new ScreenArea(new PixelRect(0, 0, 2880, 1800), 1.5);
        var captured = WindowPlacementRules.Capture(new PixelPoint(120, 90), new Size(1200, 800), 1.5, isMaximized: false);

        var result = WindowPlacementRules.Resolve(captured, [scaled], Minimum);

        result!.Value.SizeInDips.Should().Be(new Size(1200, 800));
        result.Value.Bounds.Position.Should().Be(new PixelPoint(120, 90));
    }

    [Fact]
    public void ThePlacementSurvivesTheProfileJsonRoundTrip()
    {
        var profile = new DashboardProfile { MainWindowPlacement = Saved(-1500, 100, 1200, 800, maximized: true) };

        var json = JsonSerializer.Serialize(profile, DashboardLayoutService.JsonOptions);
        var read = JsonSerializer.Deserialize<DashboardProfile>(json, DashboardLayoutService.JsonOptions);

        json.Should().Contain("\"mainWindowPlacement\"", "ui-palette-sweep.ps1 removes the placement by this exact key");
        read!.MainWindowPlacement.Should().Be(profile.MainWindowPlacement);
    }

    [Fact]
    public void AProfileWithoutAPlacementReadsAsNothingSaved()
    {
        var read = JsonSerializer.Deserialize<DashboardProfile>("{\"profileName\":\"Default\"}", DashboardLayoutService.JsonOptions);

        read!.MainWindowPlacement.Should().BeNull();
    }

    // RemEx-a17sh.6: the tray used to force Normal, so reopening a maximized window un-maximized it.
    [Theory]
    [InlineData(WindowState.Minimized, true, WindowState.Maximized)]
    [InlineData(WindowState.Minimized, false, WindowState.Normal)]
    [InlineData(WindowState.Maximized, true, WindowState.Maximized)]
    [InlineData(WindowState.Normal, true, WindowState.Normal)]
    [InlineData(WindowState.Normal, false, WindowState.Normal)]
    public void ReopeningFromTheTray_OnlyLeavesMinimized(WindowState current, bool wasMaximized, WindowState expected)
    {
        WindowPlacementRules.Reopened(current, wasMaximized).Should().Be(expected);
    }
}

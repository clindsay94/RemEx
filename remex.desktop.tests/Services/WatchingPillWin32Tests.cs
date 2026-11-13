using FluentAssertions;
using Remex.Desktop.Services;

namespace Remex.Desktop.Tests.Services;

/// <summary>
/// The flags the pill's HWND gets (RemEx-vvzv5), as pure computations: this test process has no
/// window to inspect, so the live <c>Apply</c> is left to the manual acceptance check.
/// </summary>
public class WatchingPillWin32Tests
{
    private const long WsExTopmost = 0x00000008;
    private const long WsExLayered = 0x00080000;

    [Theory]
    [InlineData(0L)]
    [InlineData(WsExTopmost)]
    [InlineData(WsExTopmost | WsExLayered)]
    public void ThePillIsNonActivatingAndAToolWindowWhateverItStartedWith(long created)
    {
        var style = WatchingPillWin32.PillExStyle(created);

        (style & 0x08000000).Should().Be(0x08000000, "WS_EX_NOACTIVATE keeps a click on the pill from taking the foreground");
        (style & 0x00000080).Should().Be(0x00000080, "WS_EX_TOOLWINDOW keeps the pill out of Alt+Tab and the taskbar");
        (style & created).Should().Be(created, "Avalonia's own extended styles (topmost, layered) must survive");
    }

    [Fact]
    public void ApplyingTheStyleTwiceChangesNothing()
    {
        var once = WatchingPillWin32.PillExStyle(WsExTopmost);

        WatchingPillWin32.PillExStyle(once).Should().Be(once,
            "Apply skips SetWindowLongPtr when the style already matches, which needs a stable result");
    }

    [Fact]
    public void TheCaptureExclusionIsExcludeFromCaptureNeverMonitor()
    {
        WatchingPillWin32.WDA_EXCLUDEFROMCAPTURE.Should().Be(0x11u,
            "WDA_MONITOR (0x1) paints a black bar into the phone's stream instead of leaving the pill out");
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("0")]
    [InlineData("true")]
    [InlineData("yes")]
    public void ThePillIsKeptOutOfTheStreamUnlessTheSwitchIsOne(string? value)
    {
        WatchingPillWin32.ShouldExcludeFromCapture(value).Should().BeTrue(
            "only REMEX_WATCHING_PILL_CAPTURABLE=1 may put the pill into the phone's stream");
    }

    [Theory]
    [InlineData("1")]
    [InlineData(" 1 ")]
    public void TheCapturableSwitchTurnsTheExclusionOff(string value)
    {
        WatchingPillWin32.ShouldExcludeFromCapture(value).Should().BeFalse("ui-verify needs to photograph the pill");
    }

    [Fact]
    public void TheSwitchIsTheDocumentedEnvironmentVariable()
    {
        WatchingPillWin32.CapturableEnvironmentVariable.Should().Be("REMEX_WATCHING_PILL_CAPTURABLE");
    }
}

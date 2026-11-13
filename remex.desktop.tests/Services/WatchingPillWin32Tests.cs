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

    // ── The border strips (RemEx-ntn1d) ─────────────────────────────────────

    private const long WsExTransparent = 0x00000020;

    [Theory]
    [InlineData(0L)]
    [InlineData(WsExTopmost)]
    [InlineData(WsExTopmost | WsExLayered)]
    public void BorderStripsAreClickThroughNonActivatingToolWindows(long created)
    {
        var style = WatchingPillWin32.BorderExStyle(created);

        (style & WsExLayered).Should().Be(WsExLayered, "WS_EX_TRANSPARENT only passes clicks through a layered window");
        (style & WsExTransparent).Should().Be(WsExTransparent,
            "the strips lie over scrollbars, hot corners and resize grips, so every click must reach the app beneath");
        (style & 0x08000000).Should().Be(0x08000000, "WS_EX_NOACTIVATE");
        (style & 0x00000080).Should().Be(0x00000080, "WS_EX_TOOLWINDOW");
        (style & created).Should().Be(created, "Avalonia's own extended styles must survive");
        WatchingPillWin32.BorderExStyle(style).Should().Be(style, "Apply relies on a stable result");
    }

    [Fact]
    public void ThePillItselfStaysClickable()
    {
        (WatchingPillWin32.PillExStyle(0) & WsExTransparent).Should().Be(0, "the pill carries Stop, which must take a click");
    }

    [Fact]
    public void OnlyAWindowWeMadeLayeredGetsItsAlphaSet()
    {
        WatchingPillWin32.NeedsLayeredAlpha(0, WatchingPillWin32.BorderExStyle(0)).Should().BeTrue(
            "a window that just became layered paints nothing until its alpha is set");
        WatchingPillWin32.NeedsLayeredAlpha(WsExLayered, WatchingPillWin32.BorderExStyle(WsExLayered)).Should().BeFalse(
            "one Avalonia made layered draws itself; setting its alpha would stop its own updates");
        WatchingPillWin32.NeedsLayeredAlpha(0, WatchingPillWin32.PillExStyle(0)).Should().BeFalse();
    }

    [Theory]
    [InlineData(2, true)]  // QUNS_BUSY: a full-screen app
    [InlineData(3, true)]  // QUNS_RUNNING_D3D_FULL_SCREEN: a full-screen game
    [InlineData(4, true)]  // QUNS_PRESENTATION_MODE
    [InlineData(1, false)] // QUNS_NOT_PRESENT: locked or screensaver
    [InlineData(5, false)] // QUNS_ACCEPTS_NOTIFICATIONS: the ordinary desktop
    [InlineData(6, false)] // QUNS_QUIET_TIME
    [InlineData(7, false)] // QUNS_APP: a Store app, not necessarily full screen
    [InlineData(0, false)]
    public void TheBorderHidesOnlyForFullScreenAppsGamesAndPresentations(int state, bool hides)
    {
        WatchingPillWin32.HidesBorder(state).Should().Be(hides);
    }

    [Fact]
    public void TheSwitchIsTheDocumentedEnvironmentVariable()
    {
        WatchingPillWin32.CapturableEnvironmentVariable.Should().Be("REMEX_WATCHING_PILL_CAPTURABLE");
    }
}

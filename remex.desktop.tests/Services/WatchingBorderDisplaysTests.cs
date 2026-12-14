using System.Linq;
using FluentAssertions;
using Remex.Core.Models;
using Remex.Desktop.Services;

namespace Remex.Desktop.Tests.Services;

/// <summary>
/// Which border windows <see cref="WatchingPillPresenter"/> keeps open (RemEx-ntn1d), through the same pure
/// seam the pill uses: <see cref="DesktopViewing.DisplaysToShow"/> feeding <see cref="DesktopViewing.BorderDisplays"/>.
/// </summary>
public class WatchingBorderDisplaysTests
{
    private static readonly DesktopDisplayInfo Primary = new()
    {
        DisplayId = "D1", IsPrimary = true, Left = 0, Top = 0, Width = 1920, Height = 1080,
    };

    private static readonly DesktopDisplayInfo Side = new()
    {
        DisplayId = "D2", Left = 1920, Top = 0, Width = 2560, Height = 1440,
    };

    private static DesktopViewer Viewer(params DesktopDisplayInfo[] displays)
        => new("phone-1", "Pixel 9",
            displays.Length == 1 ? DesktopCaptureMode.Monitor : DesktopCaptureMode.VirtualDesktop, displays);

    private static IReadOnlyDictionary<string, DesktopDisplayInfo> Borders(
        DesktopViewer[] viewers, bool trayOnly = false, bool platformSupportsBorder = true, bool fullScreen = false)
        => DesktopViewing.BorderDisplays(DesktopViewing.DisplaysToShow(viewers, trayOnly, platformSupportsBorder), fullScreen);

    [Fact]
    public void EachStreamedDisplayGetsOneBorder()
    {
        Borders([Viewer(Primary, Side)]).Values.Should().BeEquivalentTo([Primary, Side]);
    }

    [Fact]
    public void TrayOnlyShowsNoBorder()
    {
        Borders([Viewer(Primary, Side)], trayOnly: true).Should().BeEmpty("tray-only hides the border along with the pill");
    }

    [Fact]
    public void APlatformWithoutClickThroughShowsNoBorder()
    {
        Borders([Viewer(Primary)], platformSupportsBorder: false).Should().BeEmpty();
    }

    [Fact]
    public void AFullScreenAppHidesTheBorderButNotThePill()
    {
        var viewers = new[] { Viewer(Primary) };

        Borders(viewers, fullScreen: true).Should().BeEmpty("a topmost overlay over a full-screen game can cost it frames");
        DesktopViewing.DisplaysToShow(viewers, trayOnly: false, platformSupportsPill: true)
            .Should().ContainSingle("the pill is not affected by full screen");
    }

    [Fact]
    public void ADisplayThatStopsBeingStreamedLosesExactlyItsBorder()
    {
        var before = Borders([Viewer(Primary, Side)]);
        before.Should().HaveCount(2, "the scan must start from two bordered displays or it proves nothing");

        var after = Borders([Viewer(Primary)]);

        before.Keys.Except(after.Keys).Select(k => before[k]).Should().Equal(Side);
        after.Keys.Should().BeSubsetOf(before.Keys, "the display still streamed keeps its border instead of having it rebuilt");
    }

    [Fact]
    public void TwoPhonesOnOneDisplayDrawOneBorder()
    {
        var second = new DesktopViewer("phone-2", "Galaxy", DesktopCaptureMode.Monitor, [Primary]);

        Borders([Viewer(Primary), second]).Should().ContainSingle();
    }
}

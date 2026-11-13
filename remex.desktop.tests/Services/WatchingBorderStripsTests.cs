using System.Linq;
using FluentAssertions;
using Remex.Core.Models;
using Remex.Desktop.Services;

namespace Remex.Desktop.Tests.Services;

/// <summary>
/// Which border strips <see cref="WatchingPillPresenter"/> keeps open (RemEx-ntn1d), through the same pure
/// seam the pill uses: <see cref="DesktopViewing.DisplaysToShow"/> feeding <see cref="DesktopViewing.BorderStrips"/>.
/// The presenter adds and removes strip windows by exactly these keys.
/// </summary>
public class WatchingBorderStripsTests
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

    private static IReadOnlyDictionary<string, (DesktopDisplayInfo Display, BorderEdge Edge)> Strips(
        DesktopViewer[] viewers, bool trayOnly = false, bool platformSupportsBorder = true, bool fullScreen = false)
        => DesktopViewing.BorderStrips(DesktopViewing.DisplaysToShow(viewers, trayOnly, platformSupportsBorder), fullScreen);

    [Fact]
    public void EachStreamedDisplayGetsOneStripPerEdge()
    {
        var strips = Strips([Viewer(Primary, Side)]);

        strips.Should().HaveCount(8);
        foreach (var display in new[] { Primary, Side })
        {
            strips.Values.Where(s => s.Display == display).Select(s => s.Edge)
                .Should().BeEquivalentTo(Enum.GetValues<BorderEdge>(), "each display needs all four edges");
        }
    }

    [Fact]
    public void TrayOnlyShowsNoBorder()
    {
        Strips([Viewer(Primary, Side)], trayOnly: true).Should().BeEmpty("tray-only hides the border along with the pill");
    }

    [Fact]
    public void APlatformWithoutClickThroughShowsNoBorder()
    {
        Strips([Viewer(Primary)], platformSupportsBorder: false).Should().BeEmpty();
    }

    [Fact]
    public void AFullScreenAppHidesTheBorderButNotThePill()
    {
        var viewers = new[] { Viewer(Primary) };

        Strips(viewers, fullScreen: true).Should().BeEmpty("a topmost strip over a full-screen game can cost it frames");
        DesktopViewing.DisplaysToShow(viewers, trayOnly: false, platformSupportsPill: true)
            .Should().ContainSingle("the pill is not affected by full screen");
    }

    [Fact]
    public void ADisplayThatStopsBeingStreamedLosesExactlyItsFourStrips()
    {
        var before = Strips([Viewer(Primary, Side)]);
        before.Should().HaveCount(8, "the scan must start from two bordered displays or it proves nothing");

        var after = Strips([Viewer(Primary)]);

        var removed = before.Keys.Except(after.Keys).ToList();
        removed.Should().HaveCount(4);
        removed.Select(k => before[k].Display).Should().AllSatisfy(d => d.Should().Be(Side));
        after.Keys.Should().BeSubsetOf(before.Keys, "the display still streamed keeps its strips instead of having them rebuilt");
    }

    [Fact]
    public void TwoPhonesOnOneDisplayDrawOneBorder()
    {
        var second = new DesktopViewer("phone-2", "Galaxy", DesktopCaptureMode.Monitor, [Primary]);

        Strips([Viewer(Primary), second]).Should().HaveCount(4);
    }
}

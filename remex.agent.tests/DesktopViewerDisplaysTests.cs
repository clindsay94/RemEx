using Remex.Agent.Services.RemoteDesktop;
using Remex.Core.Models;

namespace Remex.Agent.Tests;

/// <summary>
/// Which displays the watching indicator marks for a capture target (RemEx-vvzv5). One monitor gets
/// one pill; "both screens", no target or a target that no longer resolves mark every display. A start
/// that names no target reaches here as the last reported one (see <c>DesktopStopHoldTests</c>), so null
/// means only "never set".
/// </summary>
public sealed class DesktopViewerDisplaysTests
{
    private static readonly DesktopDisplayCatalog Catalog = new()
    {
        DisplayListVersion = 3,
        SupportedCaptureModes = [DesktopCaptureMode.VirtualDesktop, DesktopCaptureMode.Monitor],
        Displays =
        [
            new DesktopDisplayInfo { DisplayId = "D1", IsPrimary = true, Width = 1920, Height = 1080 },
            new DesktopDisplayInfo { DisplayId = "D2", Left = -1280, Width = 1280, Height = 1024 },
            new DesktopDisplayInfo { DisplayId = "D3", Left = 1920, Width = 2560, Height = 1440 },
        ],
    };

    private static string[] Ids(IReadOnlyList<DesktopDisplayInfo> displays) =>
        displays.Select(d => d.DisplayId).OrderBy(id => id, StringComparer.Ordinal).ToArray();

    [Fact]
    public void AMonitorTargetWithAKnownId_ReturnsThatDisplayOnly()
    {
        var (mode, displays) = DesktopViewerDisplays.Resolve(
            new DesktopCaptureTarget { CaptureMode = DesktopCaptureMode.Monitor, DisplayId = "D2" }, Catalog);

        Assert.Equal(DesktopCaptureMode.Monitor, mode);
        Assert.Equal("D2", Assert.Single(displays).DisplayId);
    }

    [Fact]
    public void VirtualDesktop_ReturnsEveryDisplay_NotJustThePrimary()
    {
        var (mode, displays) = DesktopViewerDisplays.Resolve(
            new DesktopCaptureTarget { CaptureMode = DesktopCaptureMode.VirtualDesktop }, Catalog);

        Assert.Equal(DesktopCaptureMode.VirtualDesktop, mode);
        Assert.Equal(new[] { "D1", "D2", "D3" }, Ids(displays));
    }

    [Fact]
    public void ANullTarget_IsTheDefaultWholeDesktop_AndReturnsEveryDisplay()
    {
        var (mode, displays) = DesktopViewerDisplays.Resolve(null, Catalog);

        Assert.Equal(DesktopCaptureMode.VirtualDesktop, mode);
        Assert.Equal(new[] { "D1", "D2", "D3" }, Ids(displays));
    }

    [Theory]
    [InlineData("GHOST")]
    [InlineData(null)]
    public void AMonitorTargetWithAnUnknownId_ReturnsEveryDisplay(string? displayId)
    {
        var (_, displays) = DesktopViewerDisplays.Resolve(
            new DesktopCaptureTarget { CaptureMode = DesktopCaptureMode.Monitor, DisplayId = displayId }, Catalog);

        Assert.Equal(new[] { "D1", "D2", "D3" }, Ids(displays));
    }

    [Fact]
    public void AnEmptyCatalog_ReturnsNoDisplays_RatherThanThrowing()
    {
        var (_, displays) = DesktopViewerDisplays.Resolve(null, new DesktopDisplayCatalog());

        Assert.Empty(displays);
    }
}

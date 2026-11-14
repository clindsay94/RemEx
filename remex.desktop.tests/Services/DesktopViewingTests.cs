using Avalonia;
using Remex.Core.Models;
using Remex.Desktop.Services;

namespace Remex.Desktop.Tests.Services;

/// <summary>
/// The pure rules behind the PC watching indicator (RemEx-vvzv5): what the line says, which displays
/// get a pill, and which Avalonia screen a host display lands on.
/// </summary>
public class DesktopViewingTests
{
    private static readonly DesktopDisplayInfo Primary = new()
    {
        DisplayId = "D1", IsPrimary = true, Left = 0, Top = 0, Width = 1920, Height = 1080,
    };

    private static readonly DesktopDisplayInfo Side = new()
    {
        DisplayId = "D2", Left = 1920, Top = 0, Width = 2560, Height = 1440,
    };

    private static DesktopViewer Viewer(string clientId, string? name, params DesktopDisplayInfo[] displays)
        => new(clientId, name, displays.Length == 1 ? DesktopCaptureMode.Monitor : DesktopCaptureMode.VirtualDesktop, displays);

    private static void AssertLine((string Key, string? Argument)? line, string key, string? argument)
    {
        Assert.True(line.HasValue, $"Describe returned nothing; expected {key}");
        Assert.Equal(key, line!.Value.Key);
        Assert.Equal(argument, line!.Value.Argument);
    }

    // ── Tray indicator (RemEx-xxz5f) ────────────────────────────────────────

    [Theory]
    [InlineData(false, false, TrayIndicator.Idle)]
    [InlineData(false, true, TrayIndicator.Peeking)]
    [InlineData(true, false, TrayIndicator.Viewing)]
    [InlineData(true, true, TrayIndicator.Viewing)]
    public void TheTrayShowsViewingOverPeekingOverIdle(bool viewing, bool peeking, TrayIndicator expected) =>
        Assert.Equal(expected, DesktopViewing.ChooseTrayIndicator(viewing, peeking));

    [Fact]
    public void EachIndicatorHasItsOwnIcon()
    {
        var uris = Enum.GetValues<TrayIndicator>().Select(DesktopViewing.TrayIconUri).ToList();

        Assert.Equal(uris.Count, uris.Distinct(StringComparer.Ordinal).Count());
        Assert.Equal("avares://Remex.Desktop/Assets/icon-peeking.png", DesktopViewing.TrayIconUri(TrayIndicator.Peeking));
        Assert.Equal("avares://Remex.Desktop/Assets/icon-viewing.png", DesktopViewing.TrayIconUri(TrayIndicator.Viewing));
        Assert.Equal("avares://Remex.Desktop/Assets/icon.png", DesktopViewing.TrayIconUri(TrayIndicator.Idle));
    }

    [Fact]
    public void ThePeekingIconShipsAsAnAsset() =>
        Assert.True(System.IO.File.Exists(System.IO.Path.Combine(RepoRoot(), "remex.desktop", "Assets", "icon-peeking.png")));

    private static string RepoRoot([System.Runtime.CompilerServices.CallerFilePath] string thisFile = "") =>
        System.IO.Path.GetFullPath(System.IO.Path.Combine(System.IO.Path.GetDirectoryName(thisFile)!, "..", ".."));

    [Fact]
    public void TheTooltipCarriesOneStatusLine_ViewingFirst()
    {
        Assert.Equal("Viewing\nRemEx", TrayTooltip.WithViewing("RemEx", "Viewing", "Peeking"));
        Assert.Equal("Peeking\nRemEx", TrayTooltip.WithViewing("RemEx", "", "Peeking"));
        Assert.Equal("RemEx", TrayTooltip.WithViewing("RemEx", "", ""));
    }

    // ── Describe ────────────────────────────────────────────────────────────

    [Fact]
    public void NobodyViewing_SaysNothing()
    {
        Assert.Null(DesktopViewing.Describe([]));
    }

    [Fact]
    public void OneNamedViewer_IsNamed()
    {
        var line = DesktopViewing.Describe([Viewer("phone-a", "Pixel 9", Primary)]);

        AssertLine(line, "Watching_PillSingle", "Pixel 9");
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void OneUnnamedViewer_GetsItsOwnString_RatherThanAHoleInTheNamedOne(string? name)
    {
        var line = DesktopViewing.Describe([Viewer("phone-a", name, Primary)]);

        AssertLine(line, "Watching_PillUnnamed", null);
    }

    [Fact]
    public void SeveralViewers_AreCounted()
    {
        var line = DesktopViewing.Describe(
        [
            Viewer("phone-a", "Pixel 9", Primary),
            Viewer("phone-b", "Galaxy", Primary),
        ]);

        AssertLine(line, "Watching_PillMultiple", "2");
    }

    // ── DisplaysToShow ──────────────────────────────────────────────────────

    [Fact]
    public void TrayOnly_GivesNoDisplays_ButTheLineIsStillThereForTheTray()
    {
        IReadOnlyList<DesktopViewer> viewers = [Viewer("phone-a", "Pixel 9", Primary)];

        Assert.Empty(DesktopViewing.DisplaysToShow(viewers, trayOnly: true, platformSupportsPill: true));
        Assert.NotNull(DesktopViewing.Describe(viewers));
    }

    [Fact]
    public void APlatformWithoutThePill_GivesNoDisplays()
    {
        Assert.Empty(DesktopViewing.DisplaysToShow(
            [Viewer("phone-a", "Pixel 9", Primary)], trayOnly: false, platformSupportsPill: false));
    }

    [Fact]
    public void OneMonitorViewer_GetsOnePill_OnThatMonitor()
    {
        var displays = DesktopViewing.DisplaysToShow(
            [Viewer("phone-a", "Pixel 9", Side)], trayOnly: false, platformSupportsPill: true);

        Assert.Equal("D2", Assert.Single(displays).DisplayId);
    }

    [Fact]
    public void BothScreens_GetAPillEach_AndTwoViewersOfTheSameScreensDoNotDoubleThem()
    {
        var displays = DesktopViewing.DisplaysToShow(
        [
            Viewer("phone-a", "Pixel 9", Primary, Side),
            Viewer("phone-b", "Galaxy", Primary, Side),
        ], trayOnly: false, platformSupportsPill: true);

        Assert.Equal(new[] { "D1", "D2" }, displays.Select(d => d.DisplayId).OrderBy(id => id, StringComparer.Ordinal));
    }

    [Fact]
    public void NobodyViewing_GivesNoDisplays()
    {
        Assert.Empty(DesktopViewing.DisplaysToShow([], trayOnly: false, platformSupportsPill: true));
    }

    // ── MatchScreen ─────────────────────────────────────────────────────────

    [Fact]
    public void ExactBounds_WinOverAScreenThatMerelyContainsTheCentre()
    {
        var display = new DesktopDisplayInfo { DisplayId = "D", Left = 100, Top = 100, Width = 200, Height = 200 };
        IReadOnlyList<PixelRect> screens =
        [
            new PixelRect(0, 0, 4000, 4000),
            new PixelRect(100, 100, 200, 200),
        ];

        Assert.Equal(1, DesktopViewing.MatchScreen(display, screens, primaryIndex: 0));
    }

    [Fact]
    public void WithoutAnExactMatch_TheScreenContainingTheCentreIsUsed()
    {
        // Mixed DPI: the host reports the right monitor at 4K while Avalonia reports it at 1440p.
        var display = new DesktopDisplayInfo { DisplayId = "D2", Left = 1920, Top = 0, Width = 3840, Height = 2160 };
        IReadOnlyList<PixelRect> screens =
        [
            new PixelRect(0, 0, 1920, 1080),
            new PixelRect(1920, 0, 2560, 1440),
        ];

        Assert.Equal(1, DesktopViewing.MatchScreen(display, screens, primaryIndex: 0));
    }

    [Fact]
    public void WithNoMatchAtAll_ThePrimaryIsUsed()
    {
        var display = new DesktopDisplayInfo { DisplayId = "GONE", Left = 9000, Top = 9000, Width = 100, Height = 100 };
        IReadOnlyList<PixelRect> screens =
        [
            new PixelRect(0, 0, 1920, 1080),
            new PixelRect(1920, 0, 2560, 1440),
        ];

        Assert.Equal(1, DesktopViewing.MatchScreen(display, screens, primaryIndex: 1));
    }
}

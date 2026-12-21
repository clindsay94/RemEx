using System.IO;
using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using FluentAssertions;
using Xunit;

namespace Remex.Desktop.Tests.Views;

/// <summary>
/// Audit RemEx-4kv0g.5.2: <c>GlassBaseDarkBrush</c> is the WINDOW's glass base (tone ≈ 6 Dark /
/// 98 Light). Painted on a plate INSIDE a card it read as a black hole in Dark and a white slab in
/// Light. The in-content plates below must use <c>CardPlateNeutralBrush</c> instead — the
/// container-tier plate the sensor cards already use. Window/dialog/backdrop/drawer/app-bar uses of
/// <c>GlassBaseDarkBrush</c> are explicitly out of scope and must remain untouched. Source-level,
/// matching the other surface tests in this folder: there is no headless render, so a regression
/// here paints wrong silently rather than throwing.
/// </summary>
public class PlateSurfaceTests
{
    [Theory]
    [InlineData("RemoteView.axaml", @"<Border Background=""\{DynamicResource CardPlateNeutralBrush\}"" CornerRadius=""\{DynamicResource CornerRadiusSmall\}"" Padding=""\{DynamicResource Thickness12\}""")]
    public void RemoteViewMacPlateUsesTheContainerTierBrush(string file, string pattern)
        => Markup(file).Should().MatchRegex(pattern, "the MAC-address plate must use the container-tier plate brush");

    [Theory]
    [InlineData(
        @"<Border Background=""\{DynamicResource CardPlateNeutralBrush\}"" CornerRadius=""12"" Padding=""\{DynamicResource Thickness16\}"" BorderBrush=""\{DynamicResource CardBorderBrush\}"" BorderThickness=""1"">\s*<StackPanel Spacing=""\{DynamicResource Spacing8\}"">",
        "the connection status plate")]
    [InlineData(
        @"<Border Background=""\{DynamicResource CardPlateNeutralBrush\}"" CornerRadius=""12"" Padding=""\{DynamicResource Thickness16\}"" BorderBrush=""\{DynamicResource CardBorderBrush\}"" BorderThickness=""1"" Margin=""0,0,0,12"">\s*<Grid ColumnDefinitions=""\*,Auto,Auto"">",
        "the shared-root item plate")]
    [InlineData(
        @"<Border Background=""\{DynamicResource CardPlateNeutralBrush\}"" CornerRadius=""12"" Padding=""\{DynamicResource Thickness16\}"" BorderBrush=""\{DynamicResource CardBorderBrush\}"" BorderThickness=""1"" Margin=""0,0,0,12"">\s*<Grid ColumnDefinitions=""Auto,\*"">",
        "the paired-device item plate")]
    [InlineData(
        @"<Border Background=""\{DynamicResource CardPlateNeutralBrush\}"" CornerRadius=""12"" Padding=""\{DynamicResource Thickness16\}"" BorderBrush=""\{DynamicResource CardBorderBrush\}"" BorderThickness=""1"" Margin=""0,0,0,12"">\s*<StackPanel Spacing=""\{DynamicResource Spacing12\}"">",
        "the trust-device item plate")]
    public void SettingsViewItemPlatesUseTheContainerTierBrush(string pattern, string because)
        => Markup("SettingsView.axaml").Should().MatchRegex(pattern, because);

    [Fact]
    public void SettingsViewAlertsEmptyStateUsesTheSecondaryTextBrushNotOutline()
    {
        // RemEx-8wpvr.12: TextMutedBrush is the palette's Outline - a border tone, ~3:1 - and the
        // alerts card's empty-state line vanished in it against the wallpaper. As the card's only
        // content it is supporting text, which is OnSurfaceVariant (TextSecondaryBrush).
        // Since RemEx-a17sh.5 the line is a compact StateMessage, whose title style owns the brush.
        Markup("SettingsView.axaml").Should().MatchRegex(
            @"<controls:StateMessage x:Name=""AlertsEmptyState""[^>]*IsCompact=""True""[^>]*Title=""\{local:Localize Settings_Alerts_Empty\}""",
            "the alerts empty state is a compact StateMessage");
        Markup(Path.Combine("..", "Controls", "StateMessage.axaml")).Should().MatchRegex(
            @"<Style Selector=""controls\|StateMessage\.compact /template/ TextBlock#PART_Title"">\s*(<Setter[^>]*/>\s*)*<Setter Property=""Foreground"" Value=""\{DynamicResource TextSecondaryBrush\}""/>",
            "the alerts empty-state line must use the supporting-text brush, not the Outline tone");
    }

    [Fact]
    public void SettingsViewQrAndPinBoxesStillUseTheWindowGlassBrush()
    {
        // These two are the window-glass boxes behind a QR code and a PIN — explicitly out of
        // scope (RemEx-4kv0g.5.2 brief). Exactly two survivors, both GlassBaseDarkBrush.
        Count(Markup("SettingsView.axaml"), @"Background=""\{DynamicResource GlassBaseDarkBrush\}""")
            .Should().Be(2, "only the QR and PIN display panels keep the window glass brush");
    }

    [Theory]
    [InlineData(
        @"<Border Grid\.Column=""2"" Classes=""kbd""",
        "the command-palette search plate")]
    [InlineData(
        @"<Border Classes=""kbd"">\s*<TextBlock Text=""Ctrl\+1–9""",
        "the first keyboard-hint pill")]
    [InlineData(
        @"<Border Classes=""kbd"">\s*<TextBlock Text=""Ctrl\+,""",
        "the second keyboard-hint pill")]
    [InlineData(
        @"<Border Classes=""kbd"">\s*<TextBlock Text=""Esc""",
        "the third keyboard-hint pill")]
    [InlineData(
        @"<Border Grid\.Column=""0"" Width=""34"" Height=""34"" CornerRadius=""\{DynamicResource CornerRadiusSmall\}"" Background=""\{DynamicResource CardPlateNeutralBrush\}""",
        "the recent-activity phone card's inner plate")]
    public void HomeViewPlatesUseTheContainerTierBrush(string pattern, string because)
        => Markup("HomeView.axaml").Should().MatchRegex(pattern, because);

    [Fact]
    public void TheKeycapStyleUsesTheContainerTierBrush()
    {
        // The Home keycap plates moved onto Border.kbd (RemEx-a17sh.3), so the brush is pinned there.
        var app = File.ReadAllText(Path.Combine(RepoRoot(), "remex.desktop", "App.axaml"));
        app.Should().MatchRegex(
            @"<Style Selector=""Border\.kbd"">\s*<Setter Property=""Background"" Value=""\{DynamicResource CardPlateNeutralBrush\}""/>",
            "a keycap is an in-content plate and must use the container-tier plate brush");
    }

    [Fact]
    public void HomeViewHasNoRemainingGlassBaseDarkBrushPlate()
    {
        // The one survivor is the Play card's QR flyout (RemEx-2p7um). A flyout is a floating
        // surface over the window, the same out-of-scope shape as the About and Shell flyouts, not a
        // plate inside a card. Pinned the CanvasView way: an exact count plus where the one use is,
        // so a swept plate that regresses still fails here.
        Markup("HomeView.axaml").Should().MatchRegex(
            @"<Flyout Placement=""Top"">\s*<Border Background=""\{DynamicResource GlassBaseDarkBrush\}""",
            "the Play card's QR flyout is a floating surface and keeps the window glass brush");

        // The second is the docked footer band (L-006), a window-level bar like the app bar it copies.
        Markup("HomeView.axaml").Should().MatchRegex(
            @"<Border Grid\.Row=""1"" Name=""FooterBand"" IsHitTestVisible=""False""\s*Background=""\{DynamicResource GlassBaseDarkBrush\}""",
            "the footer band is window chrome, the app bar's surface, not a plate inside a card");

        Count(Markup("HomeView.axaml"), @"\{DynamicResource GlassBaseDarkBrush\}").Should().Be(2,
            "every in-content plate in HomeView was swept — only the Play card's flyout surface and the "
            + "docked footer band should still reference the window glass brush");
    }

    [Fact]
    public void RemoteViewHasNoRemainingGlassBaseDarkBrushPlate()
    {
        Count(Markup("RemoteView.axaml"), @"\{DynamicResource GlassBaseDarkBrush\}").Should().Be(0,
            "the MAC-address plate was the only GlassBaseDarkBrush use in RemoteView, and it is swept");
    }

    [Fact]
    public void CanvasViewLatencySparklinePlateUsesTheContainerTierBrush()
    {
        // The small CornerRadius=6 plate under the latency numbers, inside the card - an
        // in-content plate, confirmed distinct from the toolbar strip below. It is a chart TRACK, so
        // since RemEx-pp4cm.23 it takes the M3 track role, SurfaceContainerHighest: the value-plate
        // brush (SurfaceContainerHigh at 0.85) drew an empty white slab in Light.
        Markup("CanvasView.axaml").Should().MatchRegex(
            @"<Border Background=""\{DynamicResource PaletteSurfaceContainerHighestBrush\}"" CornerRadius=""\{DynamicResource CornerRadiusExtraSmall\}"" Margin=""0,8,0,0"" Padding=""\{DynamicResource Thickness4\}"" Height=""60"">",
            "the latency sparkline track sits inside the card and must use a container-tier role");
    }

    [Fact]
    public void CanvasViewToolbarStripStillUsesTheWindowGlassBrush()
    {
        // The toolbar strip (Grid.Row="0") is the window/app-bar surface, explicitly out of scope.
        Markup("CanvasView.axaml").Should().MatchRegex(
            @"<Border Grid\.Row=""0"" Background=""\{DynamicResource GlassBaseDarkBrush\}"" Padding=""12 8"">",
            "the toolbar is not an in-content plate and must keep the window glass brush");

        // Plus the Grid button's pop-up (RemEx-172ba): a floating flyout surface, the same brush the
        // Home and About flyouts use, not an in-content plate.
        Count(Markup("CanvasView.axaml"), @"\{DynamicResource GlassBaseDarkBrush\}").Should().Be(2,
            "only the toolbar strip and the Grid flyout should reference the window glass brush in CanvasView");
        Markup("CanvasView.axaml").Should().MatchRegex(
            @"<Flyout Placement=""Bottom"">\s*<Border Background=""\{DynamicResource GlassBaseDarkBrush\}""",
            "the second use is the flyout's own surface");
    }

    private static int Count(string text, string pattern) => Regex.Matches(text, pattern).Count;

    private static string Markup(string fileName)
        => File.ReadAllText(Path.Combine(RepoRoot(), "remex.desktop", "Views", fileName));

    private static string RepoRoot([CallerFilePath] string thisSourceFile = "")
        => Path.GetFullPath(Path.Combine(Path.GetDirectoryName(thisSourceFile)!, "..", ".."));
}

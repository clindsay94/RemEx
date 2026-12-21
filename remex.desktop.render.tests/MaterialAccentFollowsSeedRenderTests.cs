using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Media;
using Avalonia.Threading;
using FluentAssertions;
using Material.Styles.Controls;
using Material.Styles.Themes;
using Remex.Core.Models;
using Remex.Desktop.Services;

namespace Remex.Desktop.Render.Tests;

/// <summary>
/// L-023 (RemEx-a17sh.2): Material-drawn accents (the About hero ColorZone, tab underlines, slider
/// tracks) stayed on App.axaml's placeholder magenta on every palette, because MaterialTheme
/// re-applied its own swatches over the pushed seed on each light/dark flip.
/// </summary>
public sealed class MaterialAccentFollowsSeedRenderTests
{
    // App.axaml's placeholder primary.
    private static readonly Color Placeholder = Color.Parse("#9C27B0");

    private static void Pump(int milliseconds)
    {
        var until = DateTime.UtcNow.AddMilliseconds(milliseconds);
        while (DateTime.UtcNow < until)
        {
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
            Dispatcher.UIThread.RunJobs();
            Thread.Sleep(20);
        }
    }

    private static bool Near(Color a, Color b, int tolerance = 12) =>
        Math.Abs(a.R - b.R) <= tolerance && Math.Abs(a.G - b.G) <= tolerance && Math.Abs(a.B - b.B) <= tolerance;

    [AvaloniaTheory]
    [InlineData("Dark", "Light")]
    [InlineData("Light", "Dark")]
    public void APrimaryMidColorZone_FollowsTheSeed_AcrossALightDarkFlip(string first, string second)
    {
        var theme = new ThemeService();
        theme.ApplyCustomization(new CustomizationSettings { AccentColor = "#00897B", ThemeMode = first });
        Pump(300);
        theme.ApplyCustomization(new CustomizationSettings { AccentColor = "#00897B", ThemeMode = second });
        Pump(300);

        var zone = new ColorZone { Mode = ColorZoneMode.PrimaryMid, Width = 80, Height = 80 };
        var window = new Window { Width = 120, Height = 120, Content = zone };
        window.Show();
        try
        {
            Pump(600);
            Application.Current!.TryFindResource("AccentPrimaryBrush", out var accentBrush).Should().BeTrue();
            var accent = ((ISolidColorBrush)accentBrush!).Color;
            Near(accent, Placeholder).Should().BeFalse("a teal seed must not produce a magenta accent, or this checks nothing");

            var material = Application.Current!.LocateMaterialTheme<MaterialThemeBase>();
            material.CurrentTheme.PrimaryMid.Color
                .Should().Be(accent, "Material's primary is the palette's primary after the flip, not App.axaml's placeholder");
            material.Should().BeOfType<CustomMaterialTheme>().Which.PrimaryColor.Should().Be(accent,
                "the colour property is what the theme re-applies on the next light/dark flip; a CurrentTheme write alone is lost");

            var frame = window.CaptureRenderedFrame();
            frame.Should().NotBeNull("the headless window never produced a frame");
            var centre = FramePixels.From(frame!).ColorAt(60, 60);
            Near(centre, accent).Should().BeTrue(
                $"the About hero's PrimaryMid zone must paint the palette's primary (expected ~{accent}, read {centre})");
        }
        finally
        {
            window.Close();
        }
    }
}

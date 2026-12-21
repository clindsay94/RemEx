using Avalonia.Media;
using FluentAssertions;
using Remex.Desktop.Services;

namespace Remex.Desktop.Tests.Services;

/// <summary>
/// L-041 (RemEx-a17sh.6): at contrast 1 a family card's container flips to the far side of the page, so the
/// translucent body over the page renders mid-tone and the container's own ink measured 2.0-3.5:1 on it.
/// </summary>
public sealed class FamilyCardInkTests
{
    private static readonly string[] Seeds = ["#6C4CFF", "#F5F5F5", "#0B0B0F", "#00FF00"];
    private static readonly double[] Contrasts = [0.0, 0.5, 1.0];
    private static readonly double[] Opacities = [0.0, 0.1, 0.25, 0.46, 0.75, 1.0];

    public static TheoryData<bool> Modes() => new() { false, true };

    [Theory]
    [MemberData(nameof(Modes))]
    public void TitleAndChipText_Read_OnTheRenderedBody_AtEveryContrastAndOpacity(bool isDark)
    {
        var failures = new List<string>();
        var measured = 0;
        foreach (var seed in Seeds)
        foreach (var contrast in Contrasts)
        {
            var palette = DynamicColorGenerator.Generate(Color.Parse(seed), "TonalSpot", isDark, contrast);
            var r = palette.Roles;
            var families = new (string Name, uint Container, uint OnContainer)[]
            {
                ("primary", r.PrimaryContainer, r.OnPrimaryContainer),
                ("secondary", r.SecondaryContainer, r.OnSecondaryContainer),
                ("tertiary", r.TertiaryContainer, r.OnTertiaryContainer),
                ("neutral", r.SurfaceContainerHigh, r.OnSurface),
            };
            foreach (var (name, container, onContainer) in families)
            foreach (var opacity in Opacities)
            {
                var alpha = (byte)Math.Round(opacity * 255);
                var (ink, fill) = CardSurface.FamilyColors(
                    Color.FromUInt32(container), Color.FromUInt32(onContainer), palette.Surface, alpha);
                var body = Over(fill, alpha / 255.0, palette.Surface);
                var chip = Over(fill, CardSurface.PlateAlpha, body);
                var label = $"{seed} {(isDark ? "dark" : "light")} c{contrast} {name} glass {opacity}";
                if (Ratio(ink, body) < 4.5) failures.Add($"{label}: title {Ratio(ink, body):F2}:1");
                if (Ratio(ink, chip) < 4.5) failures.Add($"{label}: chip {Ratio(ink, chip):F2}:1");
                // The headroom is for the card's shadow and glow, which show through the glass and are not modelled here.
                if (ink != Color.FromUInt32(onContainer) && Ratio(ink, body) < 6.9)
                    failures.Add($"{label}: turned-round title only {Ratio(ink, body):F2}:1");
                measured++;
            }
        }

        measured.Should().BeGreaterThan(0);
        failures.Should().BeEmpty();
    }

    [Fact]
    public void AnInkThatAlreadyReads_KeepsTheContainerPair()
    {
        var palette = DynamicColorGenerator.Generate(Color.Parse("#F5F5F5"), "TonalSpot", isDark: false, contrast: 0.0);
        var container = Color.FromUInt32(palette.Roles.PrimaryContainer);
        var onContainer = Color.FromUInt32(palette.Roles.OnPrimaryContainer);

        CardSurface.FamilyColors(container, onContainer, palette.Surface, 117).Should().Be((onContainer, container));
    }

    private static Color Over(Color top, double alpha, Color under) => Color.FromRgb(
        (byte)Math.Round(top.R * alpha + under.R * (1 - alpha)),
        (byte)Math.Round(top.G * alpha + under.G * (1 - alpha)),
        (byte)Math.Round(top.B * alpha + under.B * (1 - alpha)));

    private static double Ratio(Color a, Color b)
    {
        var (x, y) = (Luminance(a), Luminance(b));
        return (Math.Max(x, y) + 0.05) / (Math.Min(x, y) + 0.05);
    }

    private static double Luminance(Color c)
    {
        static double Channel(byte v)
        {
            var s = v / 255.0;
            return s <= 0.03928 ? s / 12.92 : Math.Pow((s + 0.055) / 1.055, 2.4);
        }

        return 0.2126 * Channel(c.R) + 0.7152 * Channel(c.G) + 0.0722 * Channel(c.B);
    }
}

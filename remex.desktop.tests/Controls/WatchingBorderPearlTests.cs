using FluentAssertions;
using Remex.Core.Theming.Mcu;
using Remex.Desktop.Controls.WatchingBorder;
using SkiaSharp;

namespace Remex.Desktop.Tests.Controls;

/// <summary>
/// The Aura's pearl palette (RemEx-ntn1d): seven pale colours round the whole hue wheel, starting from the
/// accent, light and soft enough to read as mother-of-pearl rather than neon.
/// </summary>
public class WatchingBorderPearlTests
{
    public static TheoryData<uint> Accents => new()
    {
        0xFF3B82F6, // blue
        0xFFE11D48, // rose
        0xFF16A34A, // green
        0xFFF59E0B, // amber
        0xFF7C3AED, // violet
        0xFF808080, // grey: no hue of its own
    };

    [Theory]
    [MemberData(nameof(Accents))]
    public void SevenDistinctPaleColours_TheFirstOnTheAccentsHue(uint accent)
    {
        var pearl = WatchingBorderPearl.FromAccent(new SKColor(accent));

        pearl.Should().HaveCount(7);
        pearl.Distinct().Should().HaveCount(7);

        var seed = Hct.FromInt(accent);
        var first = Hct.FromInt((uint)pearl[0]);
        if (seed.Chroma > 5)
            HueGap(first.Hue, seed.Hue).Should().BeLessThan(8, "the theme must still be recognisable");

        foreach (var colour in pearl)
        {
            var hct = Hct.FromInt((uint)colour);
            hct.Tone.Should().BeInRange(70, 86, "pearl is light");
            hct.Chroma.Should().BeLessThanOrEqualTo(WatchingBorderPearl.AccentChromaMax + 1, "pearl is soft, not neon");
        }

        var others = pearl.Skip(1).Select(c => Hct.FromInt((uint)c)).ToList();
        others.Should().OnlyContain(h => h.Chroma > 12, "each still has a colour of its own");
        first.Chroma.Should().BeGreaterThan(others.Max(h => h.Chroma), "the accent is a little stronger than the rest");
    }

    [Fact]
    public void TheColoursWalkTheWholeWheel()
    {
        var pearl = WatchingBorderPearl.FromAccent(new SKColor(0xFF3B82F6));
        var hues = pearl.Select(c => Hct.FromInt((uint)c).Hue).ToList();

        for (var i = 1; i < hues.Count; i++)
            HueGap(hues[i], hues[i - 1]).Should().BeInRange(40, 63, "steps of about 51 degrees");
    }

    private static double HueGap(double a, double b)
    {
        var d = Math.Abs(a - b) % 360;
        return d > 180 ? 360 - d : d;
    }
}

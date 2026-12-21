using System.Globalization;
using Avalonia.Media;
using FluentAssertions;
using Remex.Core.Models;
using Remex.Core.Theming.Mcu;
using Remex.Desktop.Converters;

namespace Remex.Desktop.Tests.Converters;

/// <summary>
/// L-009/L-010 (RemEx-a17sh.2): a recoloured sensor card's presets were tuned for a dark card, so on a light palette
/// the cyan "Total CPU Usage" title measured 1.9:1 and the green ones were under 3.5:1 on dark palettes too.
/// </summary>
public sealed class CardInkContrastConverterTests
{
    // A light and a dark palette's card surface, as the Chalk light and Chroma dark seeds paint them.
    private static readonly Color LightSurface = Color.Parse("#E7F2F5");
    private static readonly Color DarkSurface = Color.Parse("#1B201C");

    public static TheoryData<string, string, bool> PresetInks()
    {
        var data = new TheoryData<string, string, bool>();
        foreach (var preset in SensorCardTheme.Presets)
            foreach (var ink in new[] { preset.LabelColor, preset.ValueColor, preset.UnitColor })
                foreach (var light in new[] { true, false })
                    data.Add(preset.Name, ink, light);
        return data;
    }

    [Theory]
    [MemberData(nameof(PresetInks))]
    public void EveryPresetInk_ReadsOnBothSurfaces_AndKeepsItsHue(string preset, string inkHex, bool light)
    {
        var surface = light ? LightSurface : DarkSurface;
        var ink = Color.Parse(inkHex);

        var result = CardInkContrastConverter.EnsureContrast(ink, surface, CardInkContrastConverter.MinimumRatio);

        Ratio(result, surface).Should().BeGreaterThanOrEqualTo(4.5, $"{preset}'s {inkHex} has to read on {surface}");
        var before = Hct.FromInt(ink.ToUInt32());
        var after = Hct.FromInt(result.ToUInt32());
        if (before.Chroma > 16 && after.Chroma > 16)
            HueDistance(before.Hue, after.Hue).Should().BeLessThan(12, "only the tone moves; the preset's colour stays its colour");
    }

    [Fact]
    public void AnInkThatAlreadyReads_IsLeftExactlyAsItIs()
    {
        var ink = Color.Parse("#FF4081");

        CardInkContrastConverter.EnsureContrast(ink, Color.Parse("#0D0D1A"), 4.5).Should().Be(ink);
    }

    [Fact]
    public void BeforeAnyPaletteIsApplied_ThePresetColourPassesThrough()
    {
        var brush = (ISolidColorBrush)CardInkContrastConverter.Instance.Convert(
            ["#00BCD4", default(Color)], typeof(IBrush), null, CultureInfo.InvariantCulture)!;

        brush.Color.Should().Be(Color.Parse("#00BCD4"));
    }

    [Fact]
    public void TextOnThePresetsPlate_IsTonedAgainstThePlate_AndInBigValueAgainstTheCard()
    {
        // Monochrome's grey unit on its own dark plate, over a light card.
        var onPlate = Convert("#9E9E9E", LightSurface, "#121212", bigValue: false);
        var offPlate = Convert("#9E9E9E", LightSurface, "#121212", bigValue: true);

        var plate = Color.FromRgb(
            (byte)Math.Round(0x12 * 0.8 + LightSurface.R * 0.2),
            (byte)Math.Round(0x12 * 0.8 + LightSurface.G * 0.2),
            (byte)Math.Round(0x12 * 0.8 + LightSurface.B * 0.2));
        Ratio(onPlate, plate).Should().BeGreaterThanOrEqualTo(4.5);
        Ratio(offPlate, LightSurface).Should().BeGreaterThanOrEqualTo(4.5);
        onPlate.Should().NotBe(offPlate, "the same grey needs a light tone on the dark plate and a dark one on the light card");
    }

    private static Color Convert(string ink, Color surface, string plate, bool bigValue) =>
        ((ISolidColorBrush)CardInkContrastConverter.Instance.Convert(
            [ink, surface, plate, bigValue], typeof(IBrush), null, CultureInfo.InvariantCulture)!).Color;

    private static double HueDistance(double a, double b)
    {
        var d = Math.Abs(a - b) % 360;
        return d > 180 ? 360 - d : d;
    }

    private static double Ratio(Color a, Color b)
    {
        var la = Luminance(a);
        var lb = Luminance(b);
        return (Math.Max(la, lb) + 0.05) / (Math.Min(la, lb) + 0.05);
    }

    private static double Luminance(Color c)
    {
        static double Channel(byte v)
        {
            var s = v / 255.0;
            return s <= 0.04045 ? s / 12.92 : Math.Pow((s + 0.055) / 1.055, 2.4);
        }
        return 0.2126 * Channel(c.R) + 0.7152 * Channel(c.G) + 0.0722 * Channel(c.B);
    }
}

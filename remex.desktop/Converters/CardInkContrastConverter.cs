using System.Globalization;
using Avalonia.Data.Converters;
using Avalonia.Media;
using Remex.Core.Theming.Mcu;
using Remex.Desktop.Services;

namespace Remex.Desktop.Converters;

/// <summary>
/// Paints a recoloured sensor card's text (L-009/L-010, RemEx-a17sh.2). The preset's hex keeps its hue and chroma,
/// but its tone moves as little as it must to reach 4.5:1 against what the text actually sits on, so a preset tuned
/// for a dark card still reads on a light palette and the other way round.
/// </summary>
/// <remarks>
/// Values: [0] the ink hex; [1] <see cref="CardSurface.Color"/>; optionally [2] the preset's plate hex, laid over
/// the surface at the plate's 0.8 alpha, and [3] a bool that, when true, says the text is NOT on that plate
/// (the Big value view draws the number straight on the card).
/// </remarks>
public sealed class CardInkContrastConverter : IMultiValueConverter
{
    public static readonly CardInkContrastConverter Instance = new();

    internal const double MinimumRatio = 4.5;
    private const double PlateAlpha = 0.8;

    public object? Convert(IList<object?> values, Type targetType, object? parameter, CultureInfo culture)
    {
        if (values.Count < 2 || values[0] is not string inkHex || !Color.TryParse(inkHex, out var ink))
            return ThemeResources.Brush("TextPrimaryBrush", new SolidColorBrush(Colors.White));

        if (values[1] is not Color surface || surface.A == 0)
            return new SolidColorBrush(ink);

        var offPlate = values.Count > 3 && values[3] is true;
        if (!offPlate && values.Count > 2 && values[2] is string plateHex && Color.TryParse(plateHex, out var plate))
            surface = Over(plate, PlateAlpha, surface);

        return new SolidColorBrush(EnsureContrast(ink, surface, MinimumRatio));
    }

    /// <summary>The ink at the nearest tone, same hue and chroma, that keeps <paramref name="minRatio"/> against the surface.</summary>
    internal static Color EnsureContrast(Color ink, Color surface, double minRatio)
    {
        var inkHct = Hct.FromInt(ink.ToUInt32() | 0xFF000000);
        var surfaceTone = Hct.FromInt(surface.ToUInt32() | 0xFF000000).Tone;
        if (Contrast.RatioOfTones(inkHct.Tone, surfaceTone) >= minRatio)
            return ink;

        // A hair over the bar, so rounding back to 8-bit channels cannot land just under it.
        var target = minRatio + 0.1;
        var lighter = Contrast.Lighter(surfaceTone, target);
        var darker = Contrast.Darker(surfaceTone, target);
        var tone = (lighter >= 0, darker >= 0) switch
        {
            (true, true) => Math.Abs(lighter - inkHct.Tone) <= Math.Abs(darker - inkHct.Tone) ? lighter : darker,
            (true, false) => lighter,
            (false, true) => darker,
            _ => surfaceTone >= 50 ? 0 : 100,
        };
        var fixedColor = Color.FromUInt32(Hct.From(inkHct.Hue, inkHct.Chroma, tone).ToInt());
        return Color.FromArgb(ink.A, fixedColor.R, fixedColor.G, fixedColor.B);
    }

    internal static Color Over(Color top, double alpha, Color under) => Color.FromRgb(
        (byte)Math.Round(top.R * alpha + under.R * (1 - alpha)),
        (byte)Math.Round(top.G * alpha + under.G * (1 - alpha)),
        (byte)Math.Round(top.B * alpha + under.B * (1 - alpha)));
}

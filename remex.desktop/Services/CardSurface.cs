using Avalonia.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using Remex.Core.Theming.Mcu;
using Remex.Desktop.Converters;

namespace Remex.Desktop.Services;

/// <summary>
/// The card surface colour the current palette paints, published so a recoloured sensor card can keep the hue
/// its preset chose while taking a tone that reads on that surface (L-009/L-010, RemEx-a17sh.2).
/// <see cref="ThemeService"/> sets it on every palette change; until then it is transparent, which tells
/// <see cref="Converters.CardInkContrastConverter"/> to leave a preset's colour as it is.
/// </summary>
public sealed partial class CardSurface : ObservableObject
{
    public static CardSurface Instance { get; } = new();

    [ObservableProperty]
    private Color _color;

    internal const double PlateAlpha = 217 / 255.0;

    /// <summary>How far a turned-round fill sits from its ink: the card's shadow and glow show through the glass.</summary>
    internal const double TurnedFillRatio = 7.0;

    /// <summary>
    /// A family card's ink and its fill, the colour its body and value plates are painted in (L-041).
    /// </summary>
    /// <remarks>
    /// The body renders as the fill at the card's glass alpha over the page. From contrast 0.5 up the container sits
    /// on the far side of the page's tone, so that blend landed mid-tone and onContainer measured 2.0-3.5:1 on it.
    /// The pair is then turned round the way contrast 0 has it: black or white ink away from the page, and the
    /// container's hue at a tone <see cref="TurnedFillRatio"/> from that ink on the page's side, so every blend of
    /// fill and page reads at any glass. A pair that already reads on its body is left as it is.
    /// </remarks>
    internal static (Color Ink, Color Fill) FamilyColors(Color container, Color onContainer, Color surface, byte bodyAlpha)
    {
        var body = CardInkContrastConverter.Over(container, bodyAlpha / 255.0, surface);
        if (CardInkContrastConverter.EnsureContrast(onContainer, body, CardInkContrastConverter.MinimumRatio) == onContainer)
            return (onContainer, container);

        var ink = Hct.FromInt(surface.ToUInt32() | 0xFF000000).Tone >= 50 ? Colors.Black : Colors.White;
        return (ink, CardInkContrastConverter.EnsureContrast(container, ink, TurnedFillRatio));
    }
}

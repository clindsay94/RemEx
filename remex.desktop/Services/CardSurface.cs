using Avalonia.Media;
using CommunityToolkit.Mvvm.ComponentModel;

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
}

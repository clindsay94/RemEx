using System;
using Remex.Core.Theming.Mcu;
using SkiaSharp;

namespace Remex.Desktop.Controls.WatchingBorder;

/// <summary>
/// The Aura's mother-of-pearl palette (RemEx-ntn1d): seven pale colours walking the whole hue wheel from the
/// live accent, in HCT so every step looks equally light. Pale pinks, lilacs, aquas, mints and golds, with
/// the accent first and a little stronger so the theme still shows through.
/// </summary>
public static class WatchingBorderPearl
{
    public const int Count = 7;

    /// <summary>
    /// Tone (HCT lightness) of the pearl colours. Neighbours sit <see cref="PearlToneSwing"/> either side of it,
    /// so the bands read as light and shade the way foil does. The accent sits lower so it reads stronger.
    /// </summary>
    public const double PearlTone = 80;
    public const double PearlToneSwing = 4;
    public const double AccentTone = 72;

    /// <summary>Chroma of the pearl colours, and the accent's floor and ceiling.</summary>
    public const double PearlChroma = 48;
    public const double AccentChromaMin = 54;
    public const double AccentChromaMax = 66;

    /// <summary>Seven colours, the accent's hue first, then steps of 360 / 7 (about 51) degrees.</summary>
    public static SKColor[] FromAccent(SKColor accent)
    {
        var seed = Hct.FromInt((uint)accent | 0xFF000000u);
        var colours = new SKColor[Count];
        var accentChroma = Math.Clamp(seed.Chroma, AccentChromaMin, AccentChromaMax);
        colours[0] = ToColour(Hct.From(seed.Hue, accentChroma, AccentTone));

        // Some hues (rose, for one) cannot reach the asked-for chroma this light, so the rest step down
        // to stay under what the accent actually got.
        var pearlChroma = Math.Min(PearlChroma, Hct.FromInt((uint)colours[0]).Chroma - 4);
        for (var i = 1; i < Count; i++)
        {
            var hue = (seed.Hue + (i * 360.0 / Count)) % 360.0;
            var tone = PearlTone + (i % 2 == 0 ? -PearlToneSwing : PearlToneSwing);
            colours[i] = ToColour(Hct.From(hue, pearlChroma, tone));
        }
        return colours;
    }

    /// <summary>The pale highlight a colour throws when the light catches it.</summary>
    public static SKColor Glint(SKColor colour) => Mix(SKColors.White, colour, 0.6f);

    /// <summary>A straight mix of two colours, alpha left opaque.</summary>
    public static SKColor Mix(SKColor a, SKColor b, float amount)
    {
        var t = Math.Clamp(amount, 0f, 1f);
        return new SKColor(
            (byte)(a.Red + ((b.Red - a.Red) * t)),
            (byte)(a.Green + ((b.Green - a.Green) * t)),
            (byte)(a.Blue + ((b.Blue - a.Blue) * t)));
    }

    private static SKColor ToColour(Hct hct) => new(hct.ToInt() | 0xFF000000u);
}

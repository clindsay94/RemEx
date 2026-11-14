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

    /// <summary>Tone (HCT lightness) of the pearl colours; the accent sits a little lower so it reads stronger.</summary>
    public const double PearlTone = 88;
    public const double AccentTone = 80;

    /// <summary>Chroma of the pearl colours, and the accent's floor and ceiling.</summary>
    public const double PearlChroma = 24;
    public const double AccentChromaMin = 34;
    public const double AccentChromaMax = 48;

    /// <summary>Seven colours, the accent's hue first, then steps of 360 / 7 (about 51) degrees.</summary>
    public static SKColor[] FromAccent(SKColor accent)
    {
        var seed = Hct.FromInt((uint)accent | 0xFF000000u);
        var colours = new SKColor[Count];
        var accentChroma = Math.Clamp(seed.Chroma, AccentChromaMin, AccentChromaMax);
        colours[0] = ToColour(Hct.From(seed.Hue, accentChroma, AccentTone));
        for (var i = 1; i < Count; i++)
        {
            var hue = (seed.Hue + (i * 360.0 / Count)) % 360.0;
            colours[i] = ToColour(Hct.From(hue, PearlChroma, PearlTone));
        }
        return colours;
    }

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

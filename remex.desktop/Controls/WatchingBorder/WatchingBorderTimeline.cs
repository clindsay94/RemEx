using System;
using Remex.Core.Models;

namespace Remex.Desktop.Controls.WatchingBorder;

/// <summary>The two animated looks of the watching border (RemEx-ntn1d). Reduced motion overrides both.</summary>
public enum WatchingBorderStyle
{
    /// <summary>Default: a blob-and-dot bloom that settles to a breathing line with a travelling gradient.</summary>
    Aura,

    /// <summary>Lighter: a line that draws itself on and breathes. Never draws in the monitor's interior.</summary>
    Glow,
}

/// <summary>Where the border's animation is.</summary>
public enum WatchingBorderPhase
{
    Intro,
    Settle,
    Resting,
}

/// <summary>Everything one frame of the border needs, as numbers. See <see cref="WatchingBorderTimeline"/>.</summary>
/// <param name="Bloom">How far the aura reaches into the monitor, as a fraction of its peak (0..1).</param>
/// <param name="BloomAlpha">The aura's opacity.</param>
/// <param name="DotAlpha">The intro's dots and shapes.</param>
/// <param name="DrawOn">How much of the perimeter the line covers (0..1), drawn from the top centre both ways.</param>
/// <param name="LineAlpha">The line's opacity before breathing.</param>
/// <param name="GlowAlpha">The line's glow before breathing.</param>
/// <param name="Breath">The slow pulse applied to line and glow.</param>
/// <param name="MoteAlpha">The resting motes along the line (Aura only).</param>
/// <param name="GradientDegrees">Rotation of the line's colour gradient.</param>
/// <param name="Presence">Overall opacity (the reduced-motion fade-in).</param>
public readonly record struct WatchingBorderFrame(
    WatchingBorderPhase Phase,
    float Bloom,
    float BloomAlpha,
    float DotAlpha,
    float DrawOn,
    float LineAlpha,
    float GlowAlpha,
    float Breath,
    float MoteAlpha,
    float GradientDegrees,
    float Presence);

/// <summary>
/// The border's animation as a pure function of elapsed time (RemEx-ntn1d), so it can be tested without a
/// window. <see cref="WatchingBorderControl"/> only feeds it a clock and draws what it returns.
/// </summary>
public static class WatchingBorderTimeline
{
    public const double AuraIntroSeconds = 2.4;
    public const double AuraSettleSeconds = 0.8;
    public const double GlowIntroSeconds = 1.2;
    public const double BreathPeriodSeconds = 5.0;
    public const double GradientLapSeconds = 40.0;
    public const double OutroSeconds = 0.3;
    public const double ReducedFadeSeconds = 0.2;

    /// <summary>
    /// How far the resting Aura swells on each breath, as a fraction of the intro's peak (Connor, 2026-11-15:
    /// it should keep growing and shrinking while you are watched, but not as big as when it first appears).
    /// </summary>
    public const float AuraRestBloom = 0.65f;
    public const float AuraRestBloomAlpha = 1f;

    public const float AuraBreathLow = 0.55f;
    public const float GlowBreathLow = 0.60f;
    public const float ReducedLineAlpha = 0.8f;

    /// <summary>Aura renders at the display's rate, capped here (Connor, 2026-11-13: it is the look for strong hardware).</summary>
    public static readonly TimeSpan AuraFrameInterval = TimeSpan.FromMilliseconds(1000.0 / 60.0);

    /// <summary>Glow's cap at rest: 10 frames per second.</summary>
    public static readonly TimeSpan GlowRestingFrameInterval = TimeSpan.FromMilliseconds(100);

    /// <summary>Maps the stored profile value to a style. Anything unknown, including a missing value, is Aura.</summary>
    public static WatchingBorderStyle ParseStyle(string? stored) =>
        string.Equals(stored, WatchingBorderStyles.Glow, StringComparison.Ordinal)
            ? WatchingBorderStyle.Glow
            : WatchingBorderStyle.Aura;

    /// <summary>The value written to the profile for <paramref name="style"/>.</summary>
    public static string ToStored(WatchingBorderStyle style) =>
        style == WatchingBorderStyle.Glow ? WatchingBorderStyles.Glow : WatchingBorderStyles.Aura;

    /// <summary>When the resting phase starts; a border re-shown after a full-screen app starts here.</summary>
    public static double RestingStart(WatchingBorderStyle style) =>
        style == WatchingBorderStyle.Glow ? GlowIntroSeconds : AuraIntroSeconds + AuraSettleSeconds;

    /// <summary>The frame at <paramref name="seconds"/> after the border was shown.</summary>
    public static WatchingBorderFrame Evaluate(double seconds, WatchingBorderStyle style, bool reducedMotion)
    {
        var t = double.IsNaN(seconds) || seconds < 0 ? 0 : seconds;
        if (reducedMotion) return Reduced(t);
        return style == WatchingBorderStyle.Glow ? Glow(t) : Aura(t);
    }

    /// <summary>Overall opacity <paramref name="seconds"/> into the fade-out on a stream end or Stop.</summary>
    public static float Outro(double seconds, bool reducedMotion)
    {
        var length = reducedMotion ? ReducedFadeSeconds : OutroSeconds;
        return 1f - (float)Math.Clamp(seconds / length, 0, 1);
    }

    /// <summary>Opacity of a border resumed straight into its resting phase (after a full-screen app).</summary>
    public static float ResumeFade(double seconds) => (float)Math.Clamp(seconds / OutroSeconds, 0, 1);

    /// <summary>
    /// How long until the next frame, or null when nothing moves and the timer can stop.
    /// </summary>
    public static TimeSpan? FrameInterval(double seconds, WatchingBorderStyle style, bool reducedMotion)
    {
        if (reducedMotion)
            return seconds < ReducedFadeSeconds ? AuraFrameInterval : null;
        if (style == WatchingBorderStyle.Aura) return AuraFrameInterval;
        return seconds < GlowIntroSeconds ? AuraFrameInterval : GlowRestingFrameInterval;
    }

    private static WatchingBorderFrame Aura(double t)
    {
        var degrees = (float)((t / GradientLapSeconds * 360.0) % 360.0);

        if (t < AuraIntroSeconds)
        {
            return new WatchingBorderFrame(
                WatchingBorderPhase.Intro,
                Bloom: EaseOutCubic(t / 1.6),
                BloomAlpha: Smooth(0, 0.7, t),
                DotAlpha: Smooth(0.35, 1.1, t),
                DrawOn: 1, LineAlpha: 0, GlowAlpha: 0, Breath: 1, MoteAlpha: 0,
                degrees, Presence: 1);
        }

        var settle = AuraIntroSeconds + AuraSettleSeconds;
        if (t < settle)
        {
            var u = (t - AuraIntroSeconds) / AuraSettleSeconds;
            var e = Smooth(0, 1, u);
            return new WatchingBorderFrame(
                WatchingBorderPhase.Settle,
                Bloom: 1 - e,
                BloomAlpha: 1 - e,
                DotAlpha: 1 - Smooth(0, 0.7, u),
                DrawOn: 1, LineAlpha: e, GlowAlpha: e, Breath: 1,
                MoteAlpha: Smooth(0.4, 1, u),
                degrees, Presence: 1);
        }

        // The aura breathes out into the monitor as the line dims and gathers back as it brightens. It starts
        // from nothing, where the settle left it.
        var swell = (float)((1 - Math.Cos(2 * Math.PI * (t - settle) / BreathPeriodSeconds)) / 2);
        return new WatchingBorderFrame(
            WatchingBorderPhase.Resting,
            Bloom: AuraRestBloom * swell,
            BloomAlpha: AuraRestBloomAlpha * Smooth(0, 0.35, swell),
            DotAlpha: 0,
            DrawOn: 1, LineAlpha: 1, GlowAlpha: 1,
            Breath: Breathe(t - settle, AuraBreathLow),
            MoteAlpha: 1,
            degrees, Presence: 1);
    }

    private static WatchingBorderFrame Glow(double t)
    {
        if (t < GlowIntroSeconds)
        {
            return new WatchingBorderFrame(
                WatchingBorderPhase.Intro,
                Bloom: 0, BloomAlpha: 0, DotAlpha: 0,
                DrawOn: EaseInOutCubic(t / GlowIntroSeconds),
                LineAlpha: 1,
                GlowAlpha: Smooth(0.2, GlowIntroSeconds, t),
                Breath: 1, MoteAlpha: 0, GradientDegrees: 0, Presence: 1);
        }

        return new WatchingBorderFrame(
            WatchingBorderPhase.Resting,
            Bloom: 0, BloomAlpha: 0, DotAlpha: 0,
            DrawOn: 1, LineAlpha: 1, GlowAlpha: 1,
            Breath: Breathe(t - GlowIntroSeconds, GlowBreathLow),
            MoteAlpha: 0, GradientDegrees: 0, Presence: 1);
    }

    private static WatchingBorderFrame Reduced(double t) =>
        new(
            WatchingBorderPhase.Resting,
            Bloom: 0, BloomAlpha: 0, DotAlpha: 0,
            DrawOn: 1, LineAlpha: ReducedLineAlpha, GlowAlpha: ReducedLineAlpha,
            Breath: 1, MoteAlpha: 0, GradientDegrees: 0,
            Presence: (float)Math.Clamp(t / ReducedFadeSeconds, 0, 1));

    // Starts at full brightness so the settle hands over without a jump.
    private static float Breathe(double sinceRest, float low)
    {
        var mid = (1f + low) / 2f;
        var amplitude = (1f - low) / 2f;
        return mid + (amplitude * (float)Math.Cos(2 * Math.PI * sinceRest / BreathPeriodSeconds));
    }

    private static float Smooth(double from, double to, double x)
    {
        var u = Math.Clamp((x - from) / (to - from), 0, 1);
        return (float)(u * u * (3 - (2 * u)));
    }

    private static float EaseOutCubic(double x)
    {
        var u = 1 - Math.Clamp(x, 0, 1);
        return (float)(1 - (u * u * u));
    }

    private static float EaseInOutCubic(double x)
    {
        var u = Math.Clamp(x, 0, 1);
        return (float)(u < 0.5 ? 4 * u * u * u : 1 - (Math.Pow((-2 * u) + 2, 3) / 2));
    }
}

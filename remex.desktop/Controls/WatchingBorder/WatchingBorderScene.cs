using System;

namespace Remex.Desktop.Controls.WatchingBorder;

/// <summary>The soft shapes the Aura intro scatters over its bloom.</summary>
public enum WatchingBorderShape
{
    Circle,
    RoundedSquare,
    Sparkle,
}

/// <summary>A large blurred colour blob that drifts along the edges during the Aura intro.</summary>
/// <param name="Perimeter">Start position around the edge, 0..1 clockwise from the top-left corner.</param>
/// <param name="Speed">Laps per second (signed).</param>
/// <param name="Radius">Radius as a fraction of the bloom's peak reach.</param>
/// <param name="Colour">Index into the pearl palette; never the same as the blob before or after it.</param>
/// <param name="NextColour">The colour it slowly cross-fades toward: its neighbour's.</param>
/// <param name="BlendRate">Radians per second of that cross-fade.</param>
public readonly record struct AuraBlob(
    float Perimeter, float Speed, float Radius, int Colour, int NextColour, float Alpha, float PulsePhase, float BlendRate);

/// <summary>A dot or shape over the Aura intro's bloom: a near-white core in a pearl-coloured halo.</summary>
/// <param name="Depth">Distance in from the edge, as a fraction of the bloom's reach.</param>
/// <param name="Size">Core diameter in logical units.</param>
/// <param name="Delay">Seconds before it starts to fade in.</param>
/// <param name="DriftX">Drift in logical units per second.</param>
/// <param name="TwinklePeriod">Seconds per twinkle of alpha and scale.</param>
/// <param name="Spin">Degrees per second (sparkles).</param>
/// <param name="FlareAt">Seconds into the intro when it flares once, or a negative number for never.</param>
public readonly record struct AuraMote(
    WatchingBorderShape Shape, float Perimeter, float Depth, float Size, int Colour, float Delay,
    float DriftX, float DriftY, float TwinklePeriod, float TwinklePhase, float Spin, float FlareAt);

/// <summary>A small bright mote drifting along the Aura's resting line.</summary>
/// <param name="Offset">Logical units across the line (signed), small enough to stay in the band.</param>
/// <param name="Size">Core diameter in logical units.</param>
public readonly record struct LineMote(
    float Perimeter, float Speed, float Offset, float Size, int Colour, float TwinklePeriod, float TwinklePhase);

/// <summary>
/// The Aura's blobs and motes, from a seeded generator so a frame is the same on every run and in tests.
/// </summary>
public sealed class WatchingBorderScene
{
    public const int BlobCount = 12;
    public const int MoteCount = 72;
    public const int FlareCount = 5;
    public const int LineMoteCount = 30;

    /// <summary>The largest blob's radius, as a multiple of the bloom's reach.</summary>
    public const float BlobMaxRadius = 1.8f;

    public const float MoteMinSize = 4f;
    public const float MoteMaxSize = 14f;
    public const float MinTwinklePeriod = 0.8f;
    public const float MaxTwinklePeriod = 2.2f;

    /// <summary>A halo's diameter as a multiple of its core's.</summary>
    public const float HaloScale = 2.2f;

    /// <summary>A resting mote never sits further than this from the line, in logical units.</summary>
    public const float LineMoteMaxOffset = 6f;

    /// <summary>The largest resting mote core, in logical units.</summary>
    public const float LineMoteMaxSize = 6f;

    private WatchingBorderScene(AuraBlob[] blobs, AuraMote[] motes, LineMote[] lineMotes)
    {
        Blobs = blobs;
        Motes = motes;
        LineMotes = lineMotes;
    }

    public AuraBlob[] Blobs { get; }

    public AuraMote[] Motes { get; }

    public LineMote[] LineMotes { get; }

    public static WatchingBorderScene Generate(uint seed)
    {
        var rng = new SplitMix(seed);
        const int colours = WatchingBorderPearl.Count;

        // Neighbours differ, including the last and the first, which meet around the corner.
        var blobColours = new int[BlobCount];
        for (var i = 0; i < BlobCount; i++)
        {
            int pick;
            do
            {
                pick = rng.Index(colours);
            }
            while ((i > 0 && pick == blobColours[i - 1]) || (i == BlobCount - 1 && pick == blobColours[0]));
            blobColours[i] = pick;
        }

        var blobs = new AuraBlob[BlobCount];
        for (var i = 0; i < blobs.Length; i++)
        {
            blobs[i] = new AuraBlob(
                Perimeter: (i + rng.Next(-0.3f, 0.3f)) / BlobCount,
                Speed: rng.Next(0.003f, 0.02f) * (rng.Next(0f, 1f) < 0.5f ? -1 : 1),
                Radius: rng.Next(0.6f, BlobMaxRadius),
                Colour: blobColours[i],
                NextColour: blobColours[(i + 1) % BlobCount],
                Alpha: rng.Next(0.4f, 0.65f),
                PulsePhase: rng.Next(0f, MathF.Tau),
                BlendRate: rng.Next(0.8f, 2.0f));
        }

        var motes = new AuraMote[MoteCount];
        for (var i = 0; i < motes.Length; i++)
        {
            var flare = i < FlareCount;
            motes[i] = new AuraMote(
                Shape: flare ? WatchingBorderShape.Sparkle : (WatchingBorderShape)(i % 3),
                Perimeter: rng.Next(0f, 1f),
                Depth: rng.Next(0.1f, 0.9f),
                Size: flare ? rng.Next(11f, MoteMaxSize) : rng.Next(MoteMinSize, MoteMaxSize),
                Colour: rng.Index(colours),
                Delay: rng.Next(0f, 0.9f),
                DriftX: rng.Next(-8f, 8f),
                DriftY: rng.Next(-8f, 8f),
                TwinklePeriod: rng.Next(MinTwinklePeriod, MaxTwinklePeriod),
                TwinklePhase: rng.Next(0f, MathF.Tau),
                Spin: rng.Next(-40f, 40f),
                FlareAt: flare ? rng.Next(0.7f, 2.0f) : -1f);
        }

        var lineMotes = new LineMote[LineMoteCount];
        for (var i = 0; i < lineMotes.Length; i++)
        {
            lineMotes[i] = new LineMote(
                Perimeter: (i + rng.Next(0f, 0.8f)) / LineMoteCount,
                Speed: rng.Next(0.002f, 0.007f) * (rng.Next(0f, 1f) < 0.5f ? -1 : 1),
                Offset: rng.Next(-LineMoteMaxOffset, LineMoteMaxOffset),
                Size: rng.Next(3f, LineMoteMaxSize),
                Colour: rng.Index(colours),
                TwinklePeriod: rng.Next(MinTwinklePeriod, MaxTwinklePeriod),
                TwinklePhase: rng.Next(0f, MathF.Tau));
        }

        return new WatchingBorderScene(blobs, motes, lineMotes);
    }

    /// <summary>
    /// A point on the rectangle <paramref name="inset"/> in from a <paramref name="width"/> × <paramref name="height"/>
    /// area, <paramref name="perimeter"/> of the way round clockwise from its top-left corner (wraps), with the
    /// unit normal pointing into the area.
    /// </summary>
    public static (float X, float Y, float NormalX, float NormalY) PerimeterPoint(
        float perimeter, float width, float height, float inset)
    {
        var w = MathF.Max(0, width - (2 * inset));
        var h = MathF.Max(0, height - (2 * inset));
        var length = 2 * (w + h);
        if (length <= 0) return (width / 2, height / 2, 0, 1);

        var p = perimeter - MathF.Floor(perimeter);
        var d = p * length;
        if (d < w) return (inset + d, inset, 0, 1);
        d -= w;
        if (d < h) return (inset + w, inset + d, -1, 0);
        d -= h;
        if (d < w) return (inset + w - d, inset + h, 0, -1);
        d -= w;
        return (inset, inset + h - d, 1, 0);
    }

    // Deterministic on every runtime, unlike System.Random's seeded sequence, which is only stable by convention.
    private struct SplitMix(uint seed)
    {
        private ulong _state = seed;

        public float Next(float min, float max)
        {
            _state += 0x9E3779B97F4A7C15UL;
            var z = _state;
            z = (z ^ (z >> 30)) * 0xBF58476D1CE4E5B9UL;
            z = (z ^ (z >> 27)) * 0x94D049BB133111EBUL;
            z ^= z >> 31;
            var unit = (z >> 40) / (float)(1UL << 24);
            return min + ((max - min) * unit);
        }

        public int Index(int count) => Math.Min(count - 1, (int)Next(0f, count));
    }
}

using System;
using SkiaSharp;

namespace Remex.Desktop.Controls.WatchingBorder;

/// <summary>
/// The theme colours the border starts from, read from the live role brushes. Glow uses both; Aura derives its
/// pearl palette from the accent (<see cref="WatchingBorderPearl"/>).
/// </summary>
public readonly record struct WatchingBorderPalette(SKColor Accent, SKColor Secondary);

/// <summary>
/// Paints one frame of the watching border (RemEx-ntn1d) onto a canvas in PHYSICAL pixels.
/// </summary>
/// <remarks>
/// <para>
/// EVERYTHING SOFT IS BAKED ONCE PER SIZE, NOTHING IS BLURRED PER FRAME. The line and its glow are two
/// small alpha-only nine-patch tiles (corners as-is, edges stretched from their middle row or column), the
/// bloom is four alpha-only falloff strips, and the blobs and shapes are small alpha-only sprites. An
/// alpha-only image is coloured by the paint's shader or colour, so a frame only varies alpha and which
/// cached gradient is bound. The centre of the monitor is never drawn: the nine-patch skips its middle.
/// </para>
/// <para>
/// Used only from the render thread. Rebuilding disposes the old assets on that same thread.
/// </para>
/// </remarks>
public sealed class WatchingBorderRenderer
{
    public const float InsetLogical = 5f;
    public const float RadiusLogical = 22f;
    public const float LineLogical = 3f;
    public const float AuraGlowLogical = 24f;
    public const float GlowGlowLogical = 8f;

    /// <summary>How far the Aura bloom reaches at its peak, as a fraction of the monitor's shorter side.</summary>
    public const float PeakBloomFraction = 0.11f;

    /// <summary>The widest the line and its glow can paint, in logical units from the monitor edge.</summary>
    public static float BandLogical(WatchingBorderStyle style) =>
        InsetLogical + RadiusLogical + (style == WatchingBorderStyle.Glow ? GlowGlowLogical : AuraGlowLogical) + 2f;

    /// <summary>
    /// The furthest the Aura's bloom can paint in from the edge of a monitor whose shorter side is
    /// <paramref name="shorterSide"/>, at <paramref name="bloom"/> (0..1 of its peak). The largest blob sets it:
    /// its centre sits a fifth of its radius inside the edge.
    /// </summary>
    public static float BloomReach(float shorterSide, float bloom) =>
        PeakBloomFraction * shorterSide * bloom * WatchingBorderScene.BlobMaxRadius * 1.2f;

    // Aura's holographic layers. The two gradients go round a different number of times so their bands
    // drift in and out of step.
    private const int SweepTurns = 2;
    private const int SheenTurns = 3;
    private const float SheenMix = 0.8f;
    private const float HaloLeadDegrees = 20f;
    private const float FoilPeriod = 0.7f;
    private const float FoilAngleDegrees = 35f;
    private const float FoilGlow = 0.25f;
    private const float FoilCore = 0.4f;

    private const int SweepSteps = 720;
    private const int FalloffLength = 128;
    private const int SpriteSize = 48;

    private readonly SKPaint _paint = new() { IsAntialias = true };
    private readonly SKPath _clip = new();
    private readonly SKSamplingOptions _sampling = new(SKFilterMode.Linear, SKMipmapMode.None);
    private readonly SKShader?[] _sweep = new SKShader?[SweepSteps];
    private readonly SKShader?[] _sheen = new SKShader?[SweepSteps];
    private readonly SKShader?[] _foil = new SKShader?[SweepSteps];
    private SKColor[] _pearl = [];

    private int _width;
    private int _height;
    private float _scale;
    private WatchingBorderPalette _palette;
    private WatchingBorderStyle _style;
    private bool _built;

    private int _corner;
    private SKImage? _coreTile;
    private SKImage? _glowTile;
    private SKShader? _linear;
    private SKImage? _falloffTop, _falloffBottom, _falloffLeft, _falloffRight;
    private SKImage? _blob, _circle, _square, _sparkle;

    /// <summary>Paints <paramref name="frame"/>. <paramref name="width"/> and <paramref name="height"/> are physical pixels.</summary>
    public void Render(
        SKCanvas canvas, int width, int height, float scale, WatchingBorderStyle style,
        WatchingBorderPalette palette, in WatchingBorderFrame frame, float seconds, WatchingBorderScene scene)
    {
        ArgumentNullException.ThrowIfNull(canvas);
        ArgumentNullException.ThrowIfNull(scene);
        if (width <= 0 || height <= 0 || frame.Presence <= 0) return;
        if (scale <= 0) scale = 1;

        EnsureAssets(width, height, scale, style, palette);

        if (style == WatchingBorderStyle.Aura)
        {
            if (frame.Bloom > 0 && frame.BloomAlpha > 0) DrawBloom(canvas, frame, seconds, scene);
            if (frame.DotAlpha > 0) DrawIntroMotes(canvas, frame, seconds, scene);
        }

        DrawRing(canvas, frame);

        if (style == WatchingBorderStyle.Aura && frame.MoteAlpha > 0) DrawLineMotes(canvas, frame, seconds, scene);
    }

    private void DrawRing(SKCanvas canvas, in WatchingBorderFrame frame)
    {
        var glow = frame.GlowAlpha * frame.Breath * frame.Presence;
        var core = frame.LineAlpha * frame.Breath * frame.Presence;
        if ((glow <= 0 && core <= 0) || frame.DrawOn <= 0) return;
        if (_width < (2 * _corner) + 1 || _height < (2 * _corner) + 1) return;

        var clipped = frame.DrawOn < 1;
        if (clipped)
        {
            canvas.Save();
            BuildDrawOnClip(frame.DrawOn);
            canvas.ClipPath(_clip, SKClipOperation.Intersect, antialias: true);
        }

        var aura = _style == WatchingBorderStyle.Aura;
        if (aura)
        {
            // The halo runs a little ahead of the line, so the line has a fringe of its neighbour's colour.
            _paint.Shader = Sweep(frame.GradientDegrees + HaloLeadDegrees);
            if (glow > 0) NinePatch(canvas, _glowTile!, glow);
            _paint.Shader = Sweep(frame.GradientDegrees);
            if (core > 0) NinePatch(canvas, _coreTile!, core);

            // Holographic: a second gradient with a different number of bands turns the other way over the
            // first, so the colours run into each other and never repeat the same pairing in one place.
            _paint.Shader = Sheen(frame.GradientDegrees);
            if (glow > 0) NinePatch(canvas, _glowTile!, glow * SheenMix);
            if (core > 0) NinePatch(canvas, _coreTile!, core * SheenMix);

            // Then pale streaks of light slide diagonally across both.
            _paint.Shader = Foil(frame.GradientDegrees);
            _paint.BlendMode = SKBlendMode.Screen;
            if (glow > 0) NinePatch(canvas, _glowTile!, glow * FoilGlow);
            if (core > 0) NinePatch(canvas, _coreTile!, core * FoilCore);
            _paint.BlendMode = SKBlendMode.SrcOver;
        }
        else
        {
            _paint.Shader = _linear;
            if (glow > 0) NinePatch(canvas, _glowTile!, glow);
            if (core > 0) NinePatch(canvas, _coreTile!, core);
        }

        _paint.Shader = null;

        if (clipped) canvas.Restore();
    }

    private void NinePatch(SKCanvas canvas, SKImage tile, float alpha)
    {
        _paint.Color = SKColors.White.WithAlpha(ToByte(alpha));
        float c = _corner, w = _width, h = _height, s = tile.Width;
        Piece(canvas, tile, new SKRect(0, 0, c, c), new SKRect(0, 0, c, c));
        Piece(canvas, tile, new SKRect(c + 1, 0, s, c), new SKRect(w - c, 0, w, c));
        Piece(canvas, tile, new SKRect(0, c + 1, c, s), new SKRect(0, h - c, c, h));
        Piece(canvas, tile, new SKRect(c + 1, c + 1, s, s), new SKRect(w - c, h - c, w, h));
        Piece(canvas, tile, new SKRect(c, 0, c + 1, c), new SKRect(c, 0, w - c, c));
        Piece(canvas, tile, new SKRect(c, c + 1, c + 1, s), new SKRect(c, h - c, w - c, h));
        Piece(canvas, tile, new SKRect(0, c, c, c + 1), new SKRect(0, c, c, h - c));
        Piece(canvas, tile, new SKRect(c + 1, c, s, c + 1), new SKRect(w - c, c, w, h - c));
    }

    private void Piece(SKCanvas canvas, SKImage image, SKRect source, SKRect dest) =>
        canvas.DrawImage(image, source, dest, _sampling, _paint);

    // A fan from the centre through the revealed stretch of the perimeter, which starts at the top centre and
    // grows both ways. Rewound, not reallocated.
    private void BuildDrawOnClip(float progress)
    {
        float w = _width, h = _height;
        var length = 2 * (w + h);
        var top = w / 2;
        var half = progress * length / 2;
        var start = top - half;
        var end = top + half;

        _clip.Rewind();
        _clip.MoveTo(w / 2, h / 2);
        LineToPerimeter(start, w, h, length);
        for (var k = -1; k <= 1; k++)
        {
            CornerIfInside(0 + (k * length), start, end, 0, 0);
            CornerIfInside(w + (k * length), start, end, w, 0);
            CornerIfInside(w + h + (k * length), start, end, w, h);
            CornerIfInside((2 * w) + h + (k * length), start, end, 0, h);
        }
        LineToPerimeter(end, w, h, length);
        _clip.Close();
    }

    // Corners are added in perimeter order: k = -1 covers a start before the top-left corner.
    private void CornerIfInside(float at, float start, float end, float x, float y)
    {
        if (at > start && at < end) _clip.LineTo(x, y);
    }

    private void LineToPerimeter(float distance, float w, float h, float length)
    {
        var (x, y, _, _) = WatchingBorderScene.PerimeterPoint(distance / length, w, h, 0);
        _clip.LineTo(x, y);
    }

    private void DrawBloom(SKCanvas canvas, in WatchingBorderFrame frame, float t, WatchingBorderScene scene)
    {
        float w = _width, h = _height;
        var peak = PeakBloomFraction * MathF.Min(w, h);
        var reach = peak * frame.Bloom;
        var alpha = frame.BloomAlpha * frame.Presence;

        _paint.Shader = Sweep(frame.GradientDegrees);
        Falloffs(canvas, reach, alpha * 0.55f);
        _paint.Shader = Sheen(frame.GradientDegrees);
        Falloffs(canvas, reach, alpha * 0.55f * SheenMix);
        _paint.Shader = Foil(frame.GradientDegrees);
        _paint.BlendMode = SKBlendMode.Screen;
        Falloffs(canvas, reach, alpha * FoilGlow);
        _paint.BlendMode = SKBlendMode.SrcOver;
        _paint.Shader = null;

        foreach (ref readonly var blob in scene.Blobs.AsSpan())
        {
            var (x, y, nx, ny) = WatchingBorderScene.PerimeterPoint(blob.Perimeter + (blob.Speed * t), w, h, 0);
            var radius = peak * blob.Radius * frame.Bloom;
            if (radius < 1) continue;
            var cx = x - (nx * radius * 0.2f);
            var cy = y - (ny * radius * 0.2f);
            var pulse = 0.85f + (0.15f * MathF.Sin((t * 1.3f) + blob.PulsePhase));
            var blend = 0.5f + (0.5f * MathF.Sin((blob.BlendRate * t) + blob.PulsePhase));
            var colour = WatchingBorderPearl.Mix(_pearl[blob.Colour], _pearl[blob.NextColour], blend);
            _paint.Color = colour.WithAlpha(ToByte(alpha * blob.Alpha * pulse));
            canvas.DrawImage(_blob!, new SKRect(cx - radius, cy - radius, cx + radius, cy + radius), _sampling, _paint);
        }
    }

    private void Falloffs(SKCanvas canvas, float reach, float alpha)
    {
        float w = _width, h = _height;
        _paint.Color = SKColors.White.WithAlpha(ToByte(alpha));
        canvas.DrawImage(_falloffTop!, new SKRect(0, 0, w, reach), _sampling, _paint);
        canvas.DrawImage(_falloffBottom!, new SKRect(0, h - reach, w, h), _sampling, _paint);
        canvas.DrawImage(_falloffLeft!, new SKRect(0, 0, reach, h), _sampling, _paint);
        canvas.DrawImage(_falloffRight!, new SKRect(w - reach, 0, w, h), _sampling, _paint);
    }

    private void DrawIntroMotes(SKCanvas canvas, in WatchingBorderFrame frame, float t, WatchingBorderScene scene)
    {
        float w = _width, h = _height;
        var peak = PeakBloomFraction * MathF.Min(w, h);

        foreach (ref readonly var mote in scene.Motes.AsSpan())
        {
            var appear = Math.Clamp((t - mote.Delay) / 0.4f, 0f, 1f);
            if (appear <= 0) continue;
            var wave = MathF.Sin((MathF.Tau * t / mote.TwinklePeriod) + mote.TwinklePhase);
            var flare = mote.FlareAt < 0 ? 0f : MathF.Exp(-MathF.Pow((t - mote.FlareAt) / 0.18f, 2));
            var alpha = Math.Clamp(frame.DotAlpha * appear * (0.6f + (0.4f * wave) + flare), 0f, 1f) * frame.Presence;
            if (alpha <= 0) continue;

            var (x, y, nx, ny) = WatchingBorderScene.PerimeterPoint(mote.Perimeter, w, h, 0);
            var depth = mote.Depth * peak * MathF.Max(frame.Bloom, 0.25f);
            var cx = x + (nx * depth) + (mote.DriftX * _scale * t);
            var cy = y + (ny * depth) + (mote.DriftY * _scale * t);
            var radius = mote.Size * _scale * 0.5f * (0.85f + (0.2f * wave) + (1.6f * flare));

            var sprite = mote.Shape switch
            {
                WatchingBorderShape.RoundedSquare => _square!,
                WatchingBorderShape.Sparkle => _sparkle!,
                _ => _circle!,
            };

            Sparkle(canvas, sprite, cx, cy, radius, _pearl[mote.Colour], alpha, mote.Spin * t);
        }
    }

    private void DrawLineMotes(SKCanvas canvas, in WatchingBorderFrame frame, float t, WatchingBorderScene scene)
    {
        float w = _width, h = _height;
        var inset = InsetLogical * _scale;

        foreach (ref readonly var mote in scene.LineMotes.AsSpan())
        {
            var wave = MathF.Sin((MathF.Tau * t / mote.TwinklePeriod) + mote.TwinklePhase);
            var alpha = frame.MoteAlpha * (0.6f + (0.4f * wave)) * (0.7f + (0.3f * frame.Breath)) * frame.Presence;
            if (alpha <= 0) continue;

            var (x, y, nx, ny) = WatchingBorderScene.PerimeterPoint(mote.Perimeter + (mote.Speed * t), w, h, inset);
            var cx = x + (nx * mote.Offset * _scale);
            var cy = y + (ny * mote.Offset * _scale);
            var radius = mote.Size * _scale * 0.5f * (0.85f + (0.15f * wave));

            Sparkle(canvas, _circle!, cx, cy, radius, _pearl[mote.Colour], alpha, 0);
        }
    }

    // A pearl-coloured halo with a near-white core of the given shape on top.
    private void Sparkle(SKCanvas canvas, SKImage core, float cx, float cy, float radius, SKColor colour, float alpha, float degrees)
    {
        var halo = radius * WatchingBorderScene.HaloScale;
        _paint.Color = colour.WithAlpha(ToByte(alpha * 0.75f));
        canvas.DrawImage(_blob!, new SKRect(cx - halo, cy - halo, cx + halo, cy + halo), _sampling, _paint);

        _paint.Color = WatchingBorderPearl.Mix(SKColors.White, colour, 0.15f).WithAlpha(ToByte(alpha));
        if (degrees != 0)
        {
            canvas.Save();
            canvas.RotateDegrees(degrees, cx, cy);
        }

        canvas.DrawImage(core, new SKRect(cx - radius, cy - radius, cx + radius, cy + radius), _sampling, _paint);
        if (degrees != 0) canvas.Restore();
    }

    private SKShader Sweep(float degrees)
    {
        var index = StepOf(degrees);
        return _sweep[index] ??= CreateSweep(index * (360f / SweepSteps), reversed: false, SweepTurns);
    }

    // Turns the other way at twice the speed. The multipliers here and in Foil are whole numbers because
    // the timeline's angle wraps at 360: a fractional one would jump on every wrap.
    private SKShader Sheen(float degrees)
    {
        var index = StepOf(-degrees * 2f);
        return _sheen[index] ??= CreateSweep(index * (360f / SweepSteps), reversed: true, SheenTurns);
    }

    private SKShader Foil(float degrees)
    {
        var index = StepOf(degrees * 2f);
        return _foil[index] ??= CreateFoil(index / (float)SweepSteps);
    }

    private static int StepOf(float degrees)
    {
        var index = (int)(degrees * (SweepSteps / 360f)) % SweepSteps;
        return index < 0 ? index + SweepSteps : index;
    }

    // The palette goes round `turns` times, so a stretch of edge shows several colours running into each other.
    // The reversed one (the sheen) fades to clear between its colours: laid over the first it swaps colours
    // in and out. Averaging two full gradients instead turns opposite hues grey.
    private SKShader CreateSweep(float degrees, bool reversed, int turns)
    {
        var cx = _width / 2f;
        var cy = _height / 2f;
        var bands = _pearl.Length * turns;
        var count = reversed ? bands * 2 : bands;
        var colours = new SKColor[count + 1];
        var stops = new float[count + 1];
        for (var i = 0; i <= count; i++)
        {
            var at = (reversed ? i / 2 : i) % _pearl.Length;
            var colour = _pearl[reversed ? (_pearl.Length - at) % _pearl.Length : at];
            colours[i] = reversed && i % 2 == 0 ? colour.WithAlpha(0) : colour;
            stops[i] = i / (float)count;
        }

        return SKShader.CreateSweepGradient(
            new SKPoint(cx, cy), colours, stops, SKMatrix.CreateRotationDegrees(degrees, cx, cy));
    }

    // Diagonal streaks of pale light with clear gaps between them, repeating every FoilPeriod of the shorter
    // side. Neighbouring streaks take colours far apart on the wheel (every third), like foil tilting.
    private SKShader CreateFoil(float phase)
    {
        var period = FoilPeriod * MathF.Min(_width, _height);
        var (sin, cos) = MathF.SinCos(FoilAngleDegrees * MathF.PI / 180f);
        var colours = new SKColor[(_pearl.Length * 2) + 1];
        var stops = new float[colours.Length];
        for (var i = 0; i < colours.Length; i++)
        {
            var glint = WatchingBorderPearl.Glint(_pearl[i / 2 * 3 % _pearl.Length]);
            colours[i] = i % 2 == 1 ? glint : glint.WithAlpha(0);
            stops[i] = i / (float)(colours.Length - 1);
        }

        var shift = phase * period;
        return SKShader.CreateLinearGradient(
            new SKPoint(0, 0), new SKPoint(cos * period, sin * period), colours, stops, SKShaderTileMode.Repeat,
            SKMatrix.CreateTranslation(cos * shift, sin * shift));
    }

    private void EnsureAssets(int width, int height, float scale, WatchingBorderStyle style, WatchingBorderPalette palette)
    {
        if (_built && width == _width && height == _height && scale == _scale && style == _style && palette == _palette)
            return;

        ReleaseAssets();
        _width = width;
        _height = height;
        _scale = scale;
        _style = style;
        _palette = palette;

        _pearl = WatchingBorderPearl.FromAccent(palette.Accent);
        var glowReach = style == WatchingBorderStyle.Glow ? GlowGlowLogical : AuraGlowLogical;
        _corner = (int)MathF.Ceiling(BandLogical(style) * scale);
        _coreTile = BakeRingTile(_corner, scale, glowReach, glow: false);
        _glowTile = BakeRingTile(_corner, scale, glowReach, glow: true);
        _linear = SKShader.CreateLinearGradient(
            new SKPoint(0, 0), new SKPoint(width, height),
            [palette.Accent, palette.Secondary], [0f, 1f], SKShaderTileMode.Clamp);

        if (style == WatchingBorderStyle.Aura)
        {
            _falloffTop = BakeFalloff(horizontal: false, flipped: false);
            _falloffBottom = BakeFalloff(horizontal: false, flipped: true);
            _falloffLeft = BakeFalloff(horizontal: true, flipped: false);
            _falloffRight = BakeFalloff(horizontal: true, flipped: true);
            _blob = BakeSprite(96, static (x, y) => Soft(1f - ((x * x) + (y * y)), 2f));
            _circle = BakeSprite(SpriteSize, static (x, y) => Edge(0.5f - MathF.Sqrt((x * x) + (y * y)), 0.35f));
            _square = BakeSprite(SpriteSize, static (x, y) => Edge(-RoundedBox(x, y, 0.38f, 0.14f), 0.3f));
            _sparkle = BakeSprite(SpriteSize, static (x, y) =>
            {
                var star = MathF.Sqrt(MathF.Abs(x)) + MathF.Sqrt(MathF.Abs(y));
                return MathF.Max(Edge(0.85f - star, 0.18f), 0.6f * Soft(1f - (((x * x) + (y * y)) * 9f), 2f));
            });
        }

        _built = true;
    }

    private void ReleaseAssets()
    {
        for (var i = 0; i < _sweep.Length; i++)
        {
            _sweep[i]?.Dispose();
            _sweep[i] = null;
            _sheen[i]?.Dispose();
            _sheen[i] = null;
            _foil[i]?.Dispose();
            _foil[i] = null;
        }

        _coreTile?.Dispose();
        _glowTile?.Dispose();
        _linear?.Dispose();
        _falloffTop?.Dispose();
        _falloffBottom?.Dispose();
        _falloffLeft?.Dispose();
        _falloffRight?.Dispose();
        _blob?.Dispose();
        _circle?.Dispose();
        _square?.Dispose();
        _sparkle?.Dispose();
        _coreTile = _glowTile = _falloffTop = _falloffBottom = _falloffLeft = _falloffRight = null;
        _blob = _circle = _square = _sparkle = null;
        _linear = null;
        _built = false;
    }

    // The rounded rectangle of a monitor shrunk to its four corners: the outline sits InsetLogical in from the
    // tile's edges, so the corners and the middle row/column map straight onto the real screen.
    private static SKImage BakeRingTile(int corner, float scale, float glowReach, bool glow)
    {
        var size = (2 * corner) + 1;
        var pixels = new byte[size * size];
        var centre = size / 2f;
        var inset = InsetLogical * scale;
        var radius = RadiusLogical * scale;
        var halfExtent = centre - inset - radius;
        var halfLine = LineLogical * scale / 2f;
        var reach = glowReach * scale;

        for (var y = 0; y < size; y++)
        {
            for (var x = 0; x < size; x++)
            {
                var qx = MathF.Abs(x + 0.5f - centre) - halfExtent;
                var qy = MathF.Abs(y + 0.5f - centre) - halfExtent;
                var outside = MathF.Sqrt((MathF.Max(qx, 0) * MathF.Max(qx, 0)) + (MathF.Max(qy, 0) * MathF.Max(qy, 0)));
                var distance = MathF.Abs(outside + MathF.Min(MathF.Max(qx, qy), 0) - radius);

                float alpha;
                if (glow)
                {
                    var u = Math.Clamp((distance - halfLine) / reach, 0f, 1f);
                    alpha = 0.7f * MathF.Pow(1f - u, 2.2f);
                }
                else
                {
                    alpha = Math.Clamp(halfLine - distance + 0.5f, 0f, 1f);
                }

                pixels[(y * size) + x] = ToByte(alpha);
            }
        }

        return FromAlpha(size, size, pixels);
    }

    private static SKImage BakeFalloff(bool horizontal, bool flipped)
    {
        var pixels = new byte[FalloffLength];
        for (var i = 0; i < FalloffLength; i++)
        {
            var u = (i + 0.5f) / FalloffLength;
            var from = flipped ? 1f - u : u;
            pixels[i] = ToByte(Soft(1f - from, 2.2f));
        }

        return horizontal ? FromAlpha(FalloffLength, 1, pixels) : FromAlpha(1, FalloffLength, pixels);
    }

    // Coordinates handed to the shape run from -1 to 1 across the sprite.
    private static SKImage BakeSprite(int size, Func<float, float, float> shape)
    {
        var pixels = new byte[size * size];
        for (var y = 0; y < size; y++)
        {
            for (var x = 0; x < size; x++)
            {
                var u = ((x + 0.5f) / size * 2f) - 1f;
                var v = ((y + 0.5f) / size * 2f) - 1f;
                pixels[(y * size) + x] = ToByte(shape(u, v));
            }
        }

        return FromAlpha(size, size, pixels);
    }

    private static SKImage FromAlpha(int width, int height, byte[] pixels) =>
        SKImage.FromPixelCopy(new SKImageInfo(width, height, SKColorType.Alpha8, SKAlphaType.Premul), pixels, width);

    private static float Soft(float x, float power) => MathF.Pow(Math.Clamp(x, 0f, 1f), power);

    private static float Edge(float signedDistance, float softness)
    {
        var u = Math.Clamp((signedDistance / softness) + 0.5f, 0f, 1f);
        return u * u * (3 - (2 * u));
    }

    private static float RoundedBox(float x, float y, float half, float radius)
    {
        var qx = MathF.Abs(x) - half + radius;
        var qy = MathF.Abs(y) - half + radius;
        return MathF.Sqrt((MathF.Max(qx, 0) * MathF.Max(qx, 0)) + (MathF.Max(qy, 0) * MathF.Max(qy, 0)))
            + MathF.Min(MathF.Max(qx, qy), 0) - radius;
    }

    private static byte ToByte(float alpha) => (byte)Math.Clamp((int)MathF.Round(alpha * 255f), 0, 255);
}

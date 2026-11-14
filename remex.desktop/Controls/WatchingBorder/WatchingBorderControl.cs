using System;
using System.Diagnostics;
using System.Threading;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Platform;
using Avalonia.Rendering.SceneGraph;
using Avalonia.Skia;
using Avalonia.Threading;
using Microsoft.Extensions.Logging;
using Remex.Core.Logging;
using SkiaSharp;

namespace Remex.Desktop.Controls.WatchingBorder;

/// <summary>
/// Draws the watching border (RemEx-ntn1d) over a whole monitor with SkiaSharp, driven by
/// <see cref="WatchingBorderTimeline"/>. Hosted by <c>WatchingBorderWindow</c>.
/// </summary>
/// <remarks>
/// The frame timer runs only while something moves: it follows <see cref="WatchingBorderTimeline.FrameInterval"/>
/// (Aura at up to 60 fps, Glow at 10 fps at rest, reduced motion not at all once faded in) and stops when the
/// control leaves the visual tree, which is what closing the window over a full-screen app does.
/// </remarks>
public sealed class WatchingBorderControl : Control
{
    // A stall (first GPU frame, a GC) slows the animation rather than jumping it.
    private const double MaxStepSeconds = 0.25;

    private readonly DispatcherTimer _timer;
    private readonly Stopwatch _stopwatch = new();
    private readonly WatchingBorderRenderer _renderer = new();
    private readonly WatchingBorderScene _scene = WatchingBorderScene.Generate(0x5EEDu);

    private WatchingBorderStyle _style;
    private bool _reducedMotion;
    private WatchingBorderPalette _palette = new(SKColors.White, SKColors.White, SKColors.White);
    private double _elapsed;
    private double _resumeElapsed = double.PositiveInfinity;
    private double? _outroElapsed;
    private Action? _outroDone;
    private bool _playing;
    private bool _frozen;
    private int _firstFrameRendered;

    public WatchingBorderControl()
    {
        Focusable = false;
        IsHitTestVisible = false;
        _timer = new DispatcherTimer(DispatcherPriority.Render) { Interval = WatchingBorderTimeline.AuraFrameInterval };
        _timer.Tick += OnTick;
    }

    /// <summary>The style playing now.</summary>
    public WatchingBorderStyle Style => _style;

    /// <summary>Whether reduced motion is in force.</summary>
    public bool ReducedMotion => _reducedMotion;

    /// <summary>
    /// Starts the border from its intro, or straight at rest with a short fade when <paramref name="skipIntro"/>
    /// (a border coming back after a full-screen app has already been introduced).
    /// </summary>
    public void Play(WatchingBorderStyle style, bool reducedMotion, WatchingBorderPalette palette, bool skipIntro)
    {
        _style = style;
        _reducedMotion = reducedMotion;
        _palette = palette;
        _elapsed = skipIntro && !reducedMotion ? WatchingBorderTimeline.RestingStart(style) : 0;
        _resumeElapsed = skipIntro && !reducedMotion ? 0 : double.PositiveInfinity;
        _outroElapsed = null;
        _outroDone = null;
        _playing = true;
        _frozen = false;
        Volatile.Write(ref _firstFrameRendered, 0);
        Schedule();
        InvalidateVisual();
    }

    /// <summary>Fades out, then calls <paramref name="done"/> once.</summary>
    public void FadeOut(Action done)
    {
        ArgumentNullException.ThrowIfNull(done);
        if (_outroElapsed is not null) return;
        _outroElapsed = 0;
        _outroDone = done;
        if (_frozen || !_playing)
        {
            FinishOutro();
            return;
        }
        Schedule();
    }

    /// <summary>Stops drawing and the frame timer; the host window is closing.</summary>
    public void Stop()
    {
        _timer.Stop();
        _stopwatch.Stop();
        _playing = false;
        _outroDone = null;
    }

    /// <summary>Holds the animation at <paramref name="seconds"/> and stops the timer. For render tests.</summary>
    internal void Freeze(double seconds)
    {
        _elapsed = seconds;
        _resumeElapsed = double.PositiveInfinity;
        _frozen = true;
        _timer.Stop();
        InvalidateVisual();
    }

    /// <summary>The frame that would be drawn now, with outro and resume fades applied.</summary>
    internal WatchingBorderFrame CurrentFrame()
    {
        var frame = WatchingBorderTimeline.Evaluate(_elapsed, _style, _reducedMotion);
        var presence = frame.Presence;
        if (!double.IsPositiveInfinity(_resumeElapsed)) presence *= WatchingBorderTimeline.ResumeFade(_resumeElapsed);
        if (_outroElapsed is { } outro) presence *= WatchingBorderTimeline.Outro(outro, _reducedMotion);
        return frame with { Presence = presence };
    }

    /// <summary>Whether the frame timer is running; for tests.</summary>
    internal bool IsTicking => _timer.IsEnabled;

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        if (_playing && !_frozen) Schedule();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        _timer.Stop();
        _stopwatch.Stop();
    }

    private void Schedule()
    {
        if (_frozen || !_playing) return;

        TimeSpan? interval = _outroElapsed is not null
            ? WatchingBorderTimeline.AuraFrameInterval
            : WatchingBorderTimeline.FrameInterval(_elapsed, _style, _reducedMotion);
        if (!double.IsPositiveInfinity(_resumeElapsed) && _resumeElapsed < WatchingBorderTimeline.OutroSeconds)
            interval = WatchingBorderTimeline.AuraFrameInterval;

        if (interval is not { } next)
        {
            _timer.Stop();
            _stopwatch.Stop();
            return;
        }

        if (_timer.Interval != next) _timer.Interval = next;
        if (!_timer.IsEnabled)
        {
            _stopwatch.Restart();
            _timer.Start();
        }
    }

    private void OnTick(object? sender, EventArgs e)
    {
        var dt = Math.Min(_stopwatch.Elapsed.TotalSeconds, MaxStepSeconds);
        _stopwatch.Restart();

        // The clock waits for the first composed frame, so a slow window creation does not eat the intro.
        var rendered = Volatile.Read(ref _firstFrameRendered) != 0;
        if (rendered)
        {
            _elapsed += dt;
            if (!double.IsPositiveInfinity(_resumeElapsed)) _resumeElapsed += dt;
        }

        if (_outroElapsed is { } outro)
        {
            _outroElapsed = outro + dt;
            // Nothing was ever on screen to fade, so there is nothing to wait for.
            if (!rendered || WatchingBorderTimeline.Outro(_outroElapsed.Value, _reducedMotion) <= 0)
            {
                FinishOutro();
                return;
            }
        }

        InvalidateVisual();
        Schedule();
    }

    private void FinishOutro()
    {
        _timer.Stop();
        _stopwatch.Stop();
        _playing = false;
        var done = _outroDone;
        _outroDone = null;
        done?.Invoke();
    }

    public override void Render(DrawingContext context)
    {
        var bounds = new Rect(Bounds.Size);
        if (bounds.Width <= 0 || bounds.Height <= 0 || !_playing) return;
        context.Custom(new BorderDrawOp(this, bounds, CurrentFrame(), (float)_elapsed, _style, _palette));
    }

    // Everything the UI thread can change is copied in here; the render thread reads only these.
    private sealed class BorderDrawOp(
        WatchingBorderControl owner, Rect bounds, WatchingBorderFrame frame, float seconds,
        WatchingBorderStyle style, WatchingBorderPalette palette)
        : ICustomDrawOperation
    {
        private static int _renderFailureLogged;

        public Rect Bounds => bounds;
        public bool HitTest(Point p) => false;
        public bool Equals(ICustomDrawOperation? other) => false;
        public void Dispose() { }

        public void Render(ImmediateDrawingContext context)
        {
            Volatile.Write(ref owner._firstFrameRendered, 1);

            var leaseFeature = context.TryGetFeature<ISkiaSharpApiLeaseFeature>();
            if (leaseFeature is null) return;
            using var lease = leaseFeature.Lease();
            var canvas = lease.SkCanvas;

            // Drawn in physical pixels so the baked tiles land 1:1 and the line is exactly 3 logical px at any DPI.
            var scale = canvas.TotalMatrix.ScaleX;
            if (scale <= 0) scale = 1;
            var width = (int)Math.Floor((bounds.Width * scale) + 0.01);
            var height = (int)Math.Floor((bounds.Height * scale) + 0.01);

            var saveCount = canvas.Save();
            try
            {
                canvas.ClipRect(new SKRect(0, 0, (float)bounds.Width, (float)bounds.Height));
                canvas.Scale(1f / scale);
                owner._renderer.Render(canvas, width, height, scale, style, palette, frame, seconds, owner._scene);
            }
            catch (Exception ex)
            {
                if (Interlocked.Exchange(ref _renderFailureLogged, 1) == 0)
                    InMemoryLogSink.Append(LogLevel.Warning, "Watching", "Drawing the viewing border failed", ex);
            }
            finally
            {
                canvas.RestoreToCount(saveCount);
            }
        }
    }
}

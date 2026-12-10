using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Threading;
using Remex.Desktop.Services.PhoneScreen;

namespace Remex.Desktop.Controls;

/// <summary>
/// Paints the latest frame from a <see cref="FrameMailbox"/>, uniform and letterboxed (the phone window).
/// </summary>
/// <remarks>
/// <para>
/// A wake from the decoder thread posts one <see cref="TopLevel.RequestAnimationFrame"/>; on that frame the
/// control takes the mailbox's frame, copies it into the BACK bitmap, swaps back and front and invalidates
/// once. The bitmap on screen is never written, so nothing tears.
/// </para>
/// <para>
/// A frame of another size disposes and reallocates the back bitmap at take time. <see cref="Clear"/> and
/// leaving the visual tree reset the mailbox and dispose both bitmaps, so a wake already in flight finds
/// nothing to draw.
/// </para>
/// </remarks>
public sealed class VideoSurface : Control
{
    public static readonly StyledProperty<FrameMailbox?> MailboxProperty =
        AvaloniaProperty.Register<VideoSurface, FrameMailbox?>(nameof(Mailbox));

    private readonly Action _wakeFromDecoder;
    private readonly Action<TimeSpan> _onAnimationFrame;
    private WriteableBitmap? _front;
    private WriteableBitmap? _back;
    private bool _framePending;

    public VideoSurface()
    {
        // Cached so a wake at 60 fps allocates nothing.
        _wakeFromDecoder = () => Dispatcher.UIThread.Post(RequestPresent);
        _onAnimationFrame = OnAnimationFrame;
    }

    public FrameMailbox? Mailbox
    {
        get => GetValue(MailboxProperty);
        set => SetValue(MailboxProperty, value);
    }

    /// <summary>The size of the frame on screen, or null when nothing is drawn.</summary>
    internal PixelSize? PresentedSize => _front?.PixelSize;

    /// <summary>Forgets the pending frame and every bitmap. UI thread only.</summary>
    public void Clear()
    {
        Dispatcher.UIThread.VerifyAccess();
        Mailbox?.Reset();

        // A request made on a TopLevel that is going away may never be answered; a spare one is harmless.
        _framePending = false;
        _front?.Dispose();
        _back?.Dispose();
        _front = null;
        _back = null;
        InvalidateVisual();
    }

    public override void Render(DrawingContext context)
    {
        base.Render(context);

        var front = _front;
        if (front is null)
            return;

        var source = new Rect(0, 0, front.PixelSize.Width, front.PixelSize.Height);
        var bounds = Bounds.Size;
        var scale = Math.Min(bounds.Width / source.Width, bounds.Height / source.Height);
        if (!double.IsFinite(scale) || scale <= 0)
            return;

        var size = new Size(source.Width * scale, source.Height * scale);
        var destination = new Rect(
            new Point((bounds.Width - size.Width) / 2, (bounds.Height - size.Height) / 2), size);
        context.DrawImage(front, source, destination);
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);

        if (change.Property == MailboxProperty)
        {
            if (change.OldValue is FrameMailbox old)
                old.FrameAvailable -= _wakeFromDecoder;

            if (change.NewValue is FrameMailbox current)
            {
                current.FrameAvailable += _wakeFromDecoder;
                RequestPresent();
            }
        }
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);

        // A frame offered before the surface had a TopLevel left its wake unanswered.
        RequestPresent();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        Clear();
        base.OnDetachedFromVisualTree(e);
    }

    private void RequestPresent()
    {
        if (_framePending || Mailbox is null || TopLevel.GetTopLevel(this) is not { } topLevel)
            return;

        _framePending = true;
        topLevel.RequestAnimationFrame(_onAnimationFrame);
    }

    private void OnAnimationFrame(TimeSpan elapsed)
    {
        _framePending = false;
        if (Mailbox is not { } mailbox || !mailbox.TryTake(out var frame))
            return;

        Present(frame);
    }

    private void Present(MailboxFrame frame)
    {
        var size = new PixelSize(frame.Width, frame.Height);
        if (_back is null || _back.PixelSize != size)
        {
            _back?.Dispose();
            _back = new WriteableBitmap(size, new Vector(96, 96), PixelFormat.Bgra8888, AlphaFormat.Opaque);
        }

        using (var locked = _back.Lock())
        {
            var rowBytes = frame.Stride;
            if (locked.RowBytes == rowBytes)
            {
                Marshal.Copy(frame.Pixels, 0, locked.Address, rowBytes * frame.Height);
            }
            else
            {
                for (var y = 0; y < frame.Height; y++)
                    Marshal.Copy(frame.Pixels, y * rowBytes, locked.Address + (y * locked.RowBytes), rowBytes);
            }
        }

        (_front, _back) = (_back, _front);
        InvalidateVisual();
    }
}

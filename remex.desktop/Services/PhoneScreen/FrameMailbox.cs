namespace Remex.Desktop.Services.PhoneScreen;

/// <summary>One decoded frame handed to the UI: tightly packed BGRA rows, <see cref="Stride"/> bytes each.</summary>
/// <remarks><see cref="Pixels"/> can be longer than a frame; only the first <c>Stride × Height</c> bytes are this one.</remarks>
public readonly record struct MailboxFrame(int Width, int Height, byte[] Pixels, long Sequence)
{
    public int Stride => Width * 4;
}

/// <summary>
/// A single slot between the decoder thread and the UI thread. A newer frame overwrites one the UI has not
/// taken yet, so a slow UI shows the latest frame instead of falling behind.
/// </summary>
/// <remarks>
/// <para>
/// <see cref="Offer"/> runs inside the decoder's <c>FrameReady</c> handler and makes the only copy taken while
/// the decoder's buffer is valid. <see cref="TryTake"/> swaps the write and read buffers, so the frame it hands
/// out is never written again until the next take on the same (UI) thread.
/// </para>
/// <para>
/// <see cref="FrameAvailable"/> fires only on the empty-to-full edge, so at most one wake is ever outstanding.
/// It is raised on the offering thread, outside the lock.
/// </para>
/// </remarks>
public sealed class FrameMailbox
{
    /// <summary>The largest width or height accepted, well past any phone's screen.</summary>
    public const int MaxDimension = 8192;

    private readonly object _gate = new();
    private byte[] _write = [];
    private byte[] _read = [];
    private int _width;
    private int _height;
    private long _sequence;
    private bool _full;
    private bool _hasSize;
    private long _dropped;

    /// <summary>Frames that were overwritten before being taken, or refused as malformed.</summary>
    public long Dropped => Interlocked.Read(ref _dropped);

    public event Action? FrameAvailable;

    /// <summary>The size of the newest frame offered since the last <see cref="Reset"/>, or null.</summary>
    public (int Width, int Height)? LastSize
    {
        get
        {
            lock (_gate)
            {
                return _hasSize ? (_width, _height) : null;
            }
        }
    }

    /// <summary>Copies a frame into the slot. False, without throwing, when the frame is malformed.</summary>
    public bool Offer(int width, int height, int stride, ReadOnlySpan<byte> bgra, long sequence)
    {
        if (width is < 1 or > MaxDimension || height is < 1 or > MaxDimension
            || stride < width * 4
            || bgra.Length < ((long)stride * (height - 1)) + (width * 4))
        {
            Interlocked.Increment(ref _dropped);
            return false;
        }

        bool wake;
        lock (_gate)
        {
            var rowBytes = width * 4;
            var needed = rowBytes * height;
            if (_write.Length < needed)
                _write = new byte[needed];

            if (stride == rowBytes)
            {
                bgra[..needed].CopyTo(_write);
            }
            else
            {
                for (var y = 0; y < height; y++)
                    bgra.Slice(y * stride, rowBytes).CopyTo(_write.AsSpan(y * rowBytes));
            }

            if (_full)
                Interlocked.Increment(ref _dropped);

            wake = !_full;
            _full = true;
            _hasSize = true;
            _width = width;
            _height = height;
            _sequence = sequence;
        }

        if (wake)
            FrameAvailable?.Invoke();

        return true;
    }

    /// <summary>Takes the pending frame. Its buffer stays untouched until the next <see cref="TryTake"/>.</summary>
    public bool TryTake(out MailboxFrame frame)
    {
        lock (_gate)
        {
            if (!_full)
            {
                frame = default;
                return false;
            }

            (_write, _read) = (_read, _write);
            _full = false;
            frame = new MailboxFrame(_width, _height, _read, _sequence);
            return true;
        }
    }

    /// <summary>Drops any pending frame, so an already-posted wake finds nothing.</summary>
    public void Reset()
    {
        lock (_gate)
        {
            _full = false;
            _hasSize = false;
        }
    }
}

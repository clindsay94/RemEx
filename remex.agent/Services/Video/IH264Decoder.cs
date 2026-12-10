namespace Remex.Agent.Services.Video;

/// <summary>One decoded picture. <see cref="Bgra"/> is valid only until the handler returns.</summary>
public readonly record struct H264DecodedFrame(int Width, int Height, int Stride, ReadOnlyMemory<byte> Bgra, long Sequence);

/// <summary>
/// Decodes an Annex B H.264 stream to BGRA at a size the caller states (RemEx-lycq5, spec §7). Shared with
/// PC-to-PC remote desktop (RemEx-dffoc). Events fire on background threads.
/// </summary>
public interface IH264Decoder : IAsyncDisposable
{
    /// <summary>Whether a decoder (ffmpeg) was found on this machine. False means <see cref="Start"/> always fails.</summary>
    bool IsAvailable { get; }

    /// <summary>
    /// Starts decoding pictures of <paramref name="width"/> x <paramref name="height"/>, ending any earlier
    /// run. The stream must open with a keyframe: non-key units before one are held.
    /// </summary>
    bool Start(int width, int height);

    /// <summary>
    /// Queues one access unit. False when it was not taken: not started, finished, failed, or held until a
    /// keyframe after the backlog overflowed.
    /// </summary>
    bool TrySubmit(ReadOnlyMemory<byte> accessUnit, bool isKeyFrame);

    /// <summary>Decodes what is queued, then ends the run once every picture has been raised.</summary>
    Task CompleteAsync();

    event EventHandler<H264DecodedFrame>? FrameDecoded;

    /// <summary>Units were dropped or held; the sender should send a keyframe.</summary>
    event EventHandler? KeyframeNeeded;

    /// <summary>The decoder stopped on its own (ffmpeg exited or its pipes broke).</summary>
    event EventHandler? Failed;
}

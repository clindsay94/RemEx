using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using Microsoft.Extensions.Logging;
using Remex.Agent.Services.RemoteDesktop;
using Remex.Core.Guards;

namespace Remex.Agent.Services.Video;

/// <summary>
/// H.264 to BGRA through an ffmpeg child process (RemEx-lycq5, spec §7): Annex B in on stdin, raw BGRA out on
/// stdout at the size given to <see cref="Start"/>.
/// </summary>
/// <remarks>
/// <para>
/// THE OUTPUT SIZE IS FORCED (<c>-s WxH</c>), not read from the stream. Raw video carries no dimensions, so
/// frames are sliced by the caller's size; a stream whose SPS disagreed with it would otherwise desynchronise
/// every frame after the first.
/// </para>
/// <para>
/// THE BACKLOG IS SIX UNITS, the phone decoder's <c>MAX_INPUT_BACKLOG</c>. A non-key unit that would overflow
/// it is refused, a keyframe is asked for, and non-key units are refused until one arrives; what is queued stays
/// contiguous, so it still decodes cleanly. That keyframe, or a keyframe that overflows the backlog, supersedes
/// whatever was still queued before it.
/// </para>
/// </remarks>
public sealed class FFmpegH264Decoder : IH264Decoder
{
    internal const int MaxBacklog = 6;
    private const int MaxDimension = 8192;

    // Written after every unit: ffmpeg's h264 parser closes an access unit only when it sees the start of the
    // next one, so without this each picture would wait for the following frame to arrive.
    private static readonly byte[] AccessUnitDelimiter = [0x00, 0x00, 0x00, 0x01, 0x09, 0xF0];

    /// <summary>The decoder's lookup: the copy beside the exe first, then PATH (spec §7).</summary>
    internal static readonly FFmpegH264Encoder.FFmpegDetector SharedDetector =
        new(FFmpegH264Encoder.FindExecutable, bundledPath: static () => BundledFFmpegPath(AppContext.BaseDirectory));

    private readonly ILogger _logger;
    private readonly string? _ffmpegPath;
    private readonly Lock _gate = new();
    private Run? _run;
    private bool _disposed;
    private TaskCompletionSource? _writerGate;

    public FFmpegH264Decoder(ILogger logger)
        : this(logger, SharedDetector)
    {
    }

    internal FFmpegH264Decoder(ILogger logger, FFmpegH264Encoder.FFmpegDetector detector)
    {
        _logger = Guard.NotNull(logger);
        var detection = Guard.NotNull(detector).GetResult();
        if (detection.Error is not null)
            _logger.LogDebug(detection.Error, "Failed to detect FFmpeg for decoding.");
        _ffmpegPath = detection.Path;
    }

    public event EventHandler<H264DecodedFrame>? FrameDecoded;

    public event EventHandler? KeyframeNeeded;

    public event EventHandler? Failed;

    public bool IsAvailable => _ffmpegPath is not null;

    /// <summary>ffmpeg in <paramref name="directory"/>, or null when there is none.</summary>
    internal static string? BundledFFmpegPath(string directory)
    {
        var candidate = Path.Combine(directory, OperatingSystem.IsWindows() ? "ffmpeg.exe" : "ffmpeg");
        return File.Exists(candidate) ? candidate : null;
    }

    // NO -fflags nobuffer, though spec §7 lists it: it discards the packets read while probing, which is the
    // opening IDR, so nothing after it decodes (measured: 9 packets read, 0 frames). The tiny probesize already
    // keeps the probe to the first unit.
    // OUTPUT-SIDE -threads 1: the rawvideo encoder is frame-threaded and otherwise holds each picture until the
    // next one arrives (measured on ffmpeg 9.0: frame 0 left only after unit 1 was written).
    internal static string BuildArgs(int width, int height) =>
        "-hide_banner -loglevel error "
        + "-f h264 -flags low_delay -probesize 32 -analyzeduration 0 -i pipe:0 "
        + "-an -fps_mode passthrough -threads 1 "
        + $"-s {Arg(width)}x{Arg(height)} -pix_fmt bgra -flush_packets 1 -f rawvideo pipe:1";

    private static string Arg(int value) => value.ToString(CultureInfo.InvariantCulture);

    public bool Start(int width, int height)
    {
        if (width is < 1 or > MaxDimension || height is < 1 or > MaxDimension)
            return false;

        Run? previous;
        lock (_gate)
        {
            if (_disposed || _ffmpegPath is null)
                return false;
            previous = _run;
            _run = null;
        }

        previous?.Dispose();

        Process process;
        try
        {
            process = Process.Start(new ProcessStartInfo(_ffmpegPath, BuildArgs(width, height))
            {
                RedirectStandardInput = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true,
            }) ?? throw new InvalidOperationException("ffmpeg did not start.");
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException or IOException)
        {
            _logger.LogWarning(ex, "Could not start the FFmpeg H.264 decoder.");
            return false;
        }

        var run = new Run(this, process, width, height);
        lock (_gate)
        {
            if (_disposed)
            {
                run.Dispose();
                return false;
            }

            _run = run;
        }

        run.Begin();
        return true;
    }

    public bool TrySubmit(ReadOnlyMemory<byte> accessUnit, bool isKeyFrame)
    {
        Run? run;
        lock (_gate)
            run = _run;
        if (run is null)
            return false;

        var taken = run.TrySubmit(accessUnit, isKeyFrame, out var askForKeyframe);
        if (askForKeyframe)
            Raise(KeyframeNeeded);
        return taken;
    }

    public async Task CompleteAsync()
    {
        Run? run;
        lock (_gate)
            run = _run;
        if (run is null)
            return;

        await run.CompleteAsync();

        lock (_gate)
        {
            if (ReferenceEquals(_run, run))
                _run = null;
        }

        run.Dispose();
    }

    public ValueTask DisposeAsync()
    {
        Run? run;
        lock (_gate)
        {
            _disposed = true;
            run = _run;
            _run = null;
        }

        run?.Dispose();
        _writerGate?.TrySetResult();
        return ValueTask.CompletedTask;
    }

    /// <summary>Test seam: units queue up but none reaches ffmpeg until <see cref="ResumeWriterForTest"/>.</summary>
    internal void PauseWriterForTest() =>
        Volatile.Write(ref _writerGate, new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously));

    internal void ResumeWriterForTest() => Interlocked.Exchange(ref _writerGate, null)?.TrySetResult();

    internal byte[][] QueuedForTest()
    {
        Run? run;
        lock (_gate)
            run = _run;
        return run?.QueuedForTest() ?? [];
    }

    private void RaiseFrame(Run run, in H264DecodedFrame frame)
    {
        if (!IsCurrent(run))
            return;
        try
        {
            FrameDecoded?.Invoke(this, frame);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "A decoded-frame subscriber threw.");
        }
    }

    private void RaiseFailed(Run run)
    {
        if (IsCurrent(run))
            Raise(Failed);
    }

    private bool IsCurrent(Run run)
    {
        lock (_gate)
            return ReferenceEquals(_run, run);
    }

    private void Raise(EventHandler? handler)
    {
        try
        {
            handler?.Invoke(this, EventArgs.Empty);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "A decoder subscriber threw.");
        }
    }

    /// <summary>One ffmpeg process at one size.</summary>
    private sealed class Run(FFmpegH264Decoder owner, Process process, int width, int height) : IDisposable
    {
        private readonly Lock _lock = new();
        private readonly Queue<byte[]> _queue = new();
        private readonly SemaphoreSlim _signal = new(0);
        private readonly CancellationTokenSource _cts = new();
        private bool _holdForKeyframe = true;
        private bool _askedThisHold;
        private bool _completing;
        private int _stopping;
        private int _failed;
        private Task _writer = Task.CompletedTask;
        private Task _reader = Task.CompletedTask;

        public void Begin()
        {
            process.ErrorDataReceived += (_, e) =>
            {
                if (!string.IsNullOrWhiteSpace(e.Data))
                    owner._logger.LogDebug("ffmpeg decoder: {Line}", e.Data);
            };
            process.BeginErrorReadLine();
            _writer = Task.Run(WriteLoopAsync);
            _reader = Task.Run(ReadLoopAsync);
        }

        public bool TrySubmit(ReadOnlyMemory<byte> accessUnit, bool isKeyFrame, out bool askForKeyframe)
        {
            askForKeyframe = false;
            lock (_lock)
            {
                if (_completing || Volatile.Read(ref _stopping) != 0 || Volatile.Read(ref _failed) != 0)
                    return false;

                if (!isKeyFrame && _holdForKeyframe)
                {
                    askForKeyframe = !_askedThisHold;
                    _askedThisHold = true;
                    return false;
                }

                if (isKeyFrame && _holdForKeyframe)
                {
                    // Everything still queued predates this keyframe and leads to a broken reference.
                    _queue.Clear();
                    _holdForKeyframe = false;
                    _askedThisHold = false;
                }

                if (_queue.Count >= MaxBacklog)
                {
                    // The head is the next unit ffmpeg needs, so dropping it would break every unit behind it.
                    if (!isKeyFrame)
                    {
                        _holdForKeyframe = true;
                        _askedThisHold = true;
                        askForKeyframe = true;
                        return false;
                    }
                    _queue.Clear();
                }

                // Copied: the caller's receive buffer is reused for the next message.
                _queue.Enqueue(accessUnit.ToArray());
            }

            _signal.Release();
            return true;
        }

        public byte[][] QueuedForTest()
        {
            lock (_lock)
                return [.. _queue];
        }

        public async Task CompleteAsync()
        {
            lock (_lock)
            {
                if (_completing)
                    return;
                _completing = true;
            }

            _signal.Release();
            try
            {
                await _writer;
                await _reader.WaitAsync(TimeSpan.FromSeconds(10));
            }
            catch (TimeoutException)
            {
                owner._logger.LogWarning("The FFmpeg H.264 decoder did not finish within 10 s; stopping it.");
            }
        }

        private async Task WriteLoopAsync()
        {
            var ct = _cts.Token;
            try
            {
                var stdin = process.StandardInput.BaseStream;
                while (true)
                {
                    await _signal.WaitAsync(ct);
                    if (Volatile.Read(ref owner._writerGate) is { } gate)
                        await gate.Task.WaitAsync(ct);

                    byte[]? unit;
                    lock (_lock)
                    {
                        unit = _queue.Count > 0 ? _queue.Dequeue() : null;
                        if (unit is null && _completing)
                            break;
                    }

                    if (unit is null)
                        continue;

                    await stdin.WriteAsync(unit, ct);
                    await stdin.WriteAsync(AccessUnitDelimiter, ct);
                    await stdin.FlushAsync(ct);
                }

                // EOF on stdin is what makes ffmpeg flush its last picture and exit.
                process.StandardInput.Close();
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
            }
            catch (Exception ex) when (ex is IOException or ObjectDisposedException or InvalidOperationException)
            {
                Fail(ex);
            }
        }

        private async Task ReadLoopAsync()
        {
            var ct = _cts.Token;
            var frameBytes = width * height * 4;
            var buffer = new byte[frameBytes];
            long sequence = 0;
            try
            {
                var stdout = process.StandardOutput.BaseStream;
                while (true)
                {
                    var read = await stdout.ReadAtLeastAsync(buffer, frameBytes, throwOnEndOfStream: false, ct);
                    if (read < frameBytes)
                        break;
                    owner.RaiseFrame(this, new H264DecodedFrame(width, height, width * 4, buffer, sequence++));
                }
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                return;
            }
            catch (Exception ex) when (ex is IOException or ObjectDisposedException or InvalidOperationException)
            {
                Fail(ex);
                return;
            }

            bool completing;
            lock (_lock)
                completing = _completing;
            if (!completing)
                Fail(null);
        }

        private void Fail(Exception? ex)
        {
            if (Volatile.Read(ref _stopping) != 0 || Interlocked.Exchange(ref _failed, 1) != 0)
                return;

            owner._logger.LogWarning(ex, "The FFmpeg H.264 decoder stopped on its own.");
            try
            {
                _cts.Cancel();
            }
            catch (ObjectDisposedException)
            {
            }

            owner.RaiseFailed(this);
        }

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _stopping, 1) != 0)
                return;

            _cts.Cancel();
            try
            {
                if (!process.HasExited)
                    process.Kill(entireProcessTree: true);
                process.WaitForExit(2000);
            }
            catch (Exception ex) when (ex is InvalidOperationException or Win32Exception or NotSupportedException)
            {
                // Already gone.
            }

            process.Dispose();
            _cts.Dispose();
            _signal.Dispose();
        }
    }
}

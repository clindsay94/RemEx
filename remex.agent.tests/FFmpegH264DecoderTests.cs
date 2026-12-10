using System.Runtime.CompilerServices;
using Microsoft.Extensions.Logging.Abstractions;
using Remex.Agent.Services.Video;

namespace Remex.Agent.Tests;

/// <summary>
/// The PC's H.264 decoder for the phone window (RemEx-lycq5, spec §7): an ffmpeg child reading Annex B on
/// stdin and writing BGRA at the caller's size on stdout.
/// </summary>
public sealed class FFmpegH264DecoderTests
{
    private const int Width = 320;
    private const int Height = 240;
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(15);

    [FFmpegInstalledFact]
    public async Task DecodesTheFixtureToTheExpectedSize()
    {
        var units = FixtureAccessUnits();
        Assert.Equal(10, units.Count);
        Assert.True(units[0].IsKeyFrame);

        await using var decoder = new FFmpegH264Decoder(NullLogger.Instance);
        var frames = new List<(int Width, int Height, int Stride, int Length, long Sequence)>();
        decoder.FrameDecoded += (_, f) => { lock (frames) frames.Add((f.Width, f.Height, f.Stride, f.Bgra.Length, f.Sequence)); };
        var failed = false;
        decoder.Failed += (_, _) => failed = true;

        Assert.True(decoder.Start(Width, Height));

        // Paced one picture at a time, like a phone at its frame rate: ten units in a tight loop would
        // overflow the six-unit backlog, which is the overflow test's business, not this one's.
        for (var i = 0; i < units.Count; i++)
        {
            Assert.True(decoder.TrySubmit(units[i].Data, units[i].IsKeyFrame));
            var expected = i + 1;
            await WaitForAsync(() => { lock (frames) return frames.Count >= expected; });
        }

        await decoder.CompleteAsync().WaitAsync(Patience);

        Assert.False(failed);
        lock (frames)
        {
            Assert.Equal(10, frames.Count);
            Assert.All(frames, f => Assert.Equal((Width, Height, Width * 4, Width * Height * 4), (f.Width, f.Height, f.Stride, f.Length)));
            Assert.Equal(Enumerable.Range(0, 10).Select(i => (long)i), frames.Select(f => f.Sequence));
        }
    }

    [FFmpegInstalledFact]
    public async Task AFrameArrivesWithoutWaitingForTheNextOne()
    {
        var units = FixtureAccessUnits();
        await using var decoder = new FFmpegH264Decoder(NullLogger.Instance);
        var first = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
        decoder.FrameDecoded += (_, f) => first.TrySetResult(f.Bgra.Length);

        Assert.True(decoder.Start(Width, Height));
        Assert.True(decoder.TrySubmit(units[0].Data, isKeyFrame: true));

        // Nothing else is sent and stdin stays open: the frame must come out on its own.
        var length = await first.Task.WaitAsync(Patience);
        Assert.Equal(Width * Height * 4, length);
    }

    [FFmpegInstalledFact]
    public async Task OverflowAsksForAKeyframeAndHoldsUntilOne()
    {
        var units = FixtureAccessUnits();
        await using var decoder = new FFmpegH264Decoder(NullLogger.Instance);
        var keyframeRequests = 0;
        decoder.KeyframeNeeded += (_, _) => Interlocked.Increment(ref keyframeRequests);
        var decoded = 0;
        decoder.FrameDecoded += (_, _) => Interlocked.Increment(ref decoded);

        Assert.True(decoder.Start(Width, Height));
        decoder.PauseWriterForTest();

        for (var i = 0; i < FFmpegH264Decoder.MaxBacklog; i++)
            Assert.True(decoder.TrySubmit(units[i].Data, units[i].IsKeyFrame));
        Assert.Equal(0, keyframeRequests);

        // The seventh overflows: the oldest goes, a keyframe is asked for, and this P-frame is held.
        Assert.False(decoder.TrySubmit(units[6].Data, isKeyFrame: false));
        Assert.Equal(1, keyframeRequests);

        // Still held, and asked only once.
        Assert.False(decoder.TrySubmit(units[7].Data, isKeyFrame: false));
        Assert.Equal(1, keyframeRequests);

        // A keyframe ends the hold, and what follows it is taken again.
        Assert.True(decoder.TrySubmit(units[0].Data, isKeyFrame: true));
        Assert.True(decoder.TrySubmit(units[1].Data, isKeyFrame: false));

        decoder.ResumeWriterForTest();
        await decoder.CompleteAsync().WaitAsync(Patience);
        Assert.True(Volatile.Read(ref decoded) >= 2, $"expected the keyframe and its follower to decode, got {decoded}");
    }

    [FFmpegInstalledFact]
    public async Task NonKeyUnitsBeforeTheFirstKeyframeAreHeld()
    {
        var units = FixtureAccessUnits();
        await using var decoder = new FFmpegH264Decoder(NullLogger.Instance);

        Assert.True(decoder.Start(Width, Height));

        Assert.False(decoder.TrySubmit(units[1].Data, isKeyFrame: false));
        Assert.True(decoder.TrySubmit(units[0].Data, isKeyFrame: true));
        Assert.True(decoder.TrySubmit(units[1].Data, isKeyFrame: false));
    }

    [Fact]
    public async Task NothingIsTakenBeforeStart()
    {
        await using var decoder = new FFmpegH264Decoder(NullLogger.Instance);

        Assert.False(decoder.TrySubmit(new byte[] { 0, 0, 0, 1, 0x65 }, isKeyFrame: true));
    }

    [Theory]
    [InlineData(0, 240)]
    [InlineData(320, 0)]
    [InlineData(8193, 240)]
    public async Task ASizeOutsideOneTo8192IsRefused(int width, int height)
    {
        await using var decoder = new FFmpegH264Decoder(NullLogger.Instance);

        Assert.False(decoder.Start(width, height));
    }

    private static async Task WaitForAsync(Func<bool> condition)
    {
        var deadline = DateTime.UtcNow + Patience;
        while (!condition())
        {
            if (DateTime.UtcNow > deadline)
                Assert.Fail("the decoder did not produce the next picture in time");
            await Task.Delay(10);
        }
    }

    /// <summary>The checked-in fixture split into access units, the way the phone sends them.</summary>
    private static List<(byte[] Data, bool IsKeyFrame)> FixtureAccessUnits([CallerFilePath] string thisFile = "")
    {
        var bytes = File.ReadAllBytes(Path.Combine(Path.GetDirectoryName(thisFile)!, "Fixtures", "phone-screen-320x240-10f.h264"));

        var starts = new List<int>();
        for (var i = 0; i + 3 <= bytes.Length; i++)
        {
            if (bytes[i] == 0 && bytes[i + 1] == 0 && bytes[i + 2] == 1)
            {
                starts.Add(i > 0 && bytes[i - 1] == 0 ? i - 1 : i);
                i += 2;
            }
        }

        var units = new List<(byte[], bool)>();
        var current = new List<byte>();
        bool hasSlice = false, isKey = false;
        for (var n = 0; n < starts.Count; n++)
        {
            var start = starts[n];
            var end = n + 1 < starts.Count ? starts[n + 1] : bytes.Length;
            var headerAt = bytes[start + 2] == 1 ? start + 3 : start + 4;
            var type = bytes[headerAt] & 0x1F;
            var isSlice = type is 1 or 5;

            if (hasSlice && (isSlice || type is 6 or 7 or 8 or 9))
            {
                units.Add(([.. current], isKey));
                current.Clear();
                hasSlice = isKey = false;
            }

            current.AddRange(bytes.AsSpan(start, end - start));
            hasSlice |= isSlice;
            isKey |= type == 5;
        }

        if (current.Count > 0)
            units.Add(([.. current], isKey));
        return units;
    }
}

/// <summary>Skips, with the reason, on a machine where the decoder cannot find ffmpeg.</summary>
public sealed class FFmpegInstalledFactAttribute : FactAttribute
{
    public FFmpegInstalledFactAttribute()
    {
        if (FFmpegH264Decoder.SharedDetector.GetResult().Path is null)
            Skip = "ffmpeg is not installed on this machine";
    }
}

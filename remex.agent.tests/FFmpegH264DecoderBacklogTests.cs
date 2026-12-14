using Microsoft.Extensions.Logging.Abstractions;
using Remex.Agent.Services.Video;

namespace Remex.Agent.Tests;

/// <summary>
/// What the phone window's decoder keeps when its backlog overflows (RemEx-lycq5.8): never a delta whose reference
/// was thrown away.
/// </summary>
public sealed class FFmpegH264DecoderBacklogTests
{
    private static byte[] Unit(byte id) => [0, 0, 0, 1, 0x41, id];

    [FFmpegInstalledFact]
    public async Task ADeltaThatOverflowsIsRefusedAndTheQueueKeepsItsHead()
    {
        await using var decoder = new FFmpegH264Decoder(NullLogger.Instance);
        var keyframeRequests = 0;
        decoder.KeyframeNeeded += (_, _) => Interlocked.Increment(ref keyframeRequests);
        Assert.True(decoder.Start(320, 240));
        decoder.PauseWriterForTest();

        for (byte i = 0; i < FFmpegH264Decoder.MaxBacklog; i++)
            Assert.True(decoder.TrySubmit(Unit(i), isKeyFrame: i == 0));
        Assert.False(decoder.TrySubmit(Unit(6), isKeyFrame: false));

        Assert.Equal(1, keyframeRequests);
        var queued = decoder.QueuedForTest();
        Assert.Equal(FFmpegH264Decoder.MaxBacklog, queued.Length);
        Assert.Equal(Unit(0), queued[0]);
    }

    [FFmpegInstalledFact]
    public async Task AKeyframeThatOverflowsSupersedesTheQueue()
    {
        await using var decoder = new FFmpegH264Decoder(NullLogger.Instance);
        Assert.True(decoder.Start(320, 240));
        decoder.PauseWriterForTest();

        for (byte i = 0; i < FFmpegH264Decoder.MaxBacklog; i++)
            Assert.True(decoder.TrySubmit(Unit(i), isKeyFrame: i == 0));
        Assert.True(decoder.TrySubmit(Unit(9), isKeyFrame: true));

        Assert.Equal(Unit(9), Assert.Single(decoder.QueuedForTest()));
    }
}

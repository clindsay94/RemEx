using Remex.Core.Messages;
using static Remex.Agent.Tests.PhoneRelayReplyDispatchTests;
using static Remex.Agent.Tests.PhoneScreenSessionServiceTests;

namespace Remex.Agent.Tests;

/// <summary>How the PC recovers the phone window's picture after a lost unit (RemEx-lycq5.8).</summary>
public sealed class PhoneScreenFrameRecoveryTests
{
    [Fact]
    public async Task DeltasAfterASequenceGapWaitForTheNextKeyframe()
    {
        using var f = new Fixture();
        var (_, _, uplink, _, _) = await f.GoLiveAsync();

        foreach (var (sequence, key) in new[] { (1L, true), (2L, false), (4L, false), (5L, false), (6L, true), (7L, false) })
            uplink.DeliverBinary(Frame(serial: 1, sequence, key));
        await WaitForAsync(() => f.Decoder.Submitted.Any(s => s.Sequence == 7), "the last frame was not decoded");

        Assert.Equal([1L, 2L, 6L, 7L], f.Decoder.Submitted.Select(s => s.Sequence));
        await WaitForAsync(() => uplink.SentOfType(MessageTypes.PhoneScreenKeyframe).Count >= 1, "no keyframe was asked for");
        Assert.Single(uplink.SentOfType(MessageTypes.PhoneScreenKeyframe));
    }

    [Fact]
    public async Task AThrottledKeyframeAskIsSentWhenTheThrottleOpens()
    {
        using var f = new Fixture();
        var (_, _, uplink, _, _) = await f.GoLiveAsync();
        f.Now = 10_000;

        f.Service.RequestKeyframe();
        await WaitForAsync(() => uplink.SentOfType(MessageTypes.PhoneScreenKeyframe).Count == 1, "the first keyframe was not asked for");
        f.Now = 10_500;
        f.Decoder.AskForKeyframe();
        Assert.Single(uplink.SentOfType(MessageTypes.PhoneScreenKeyframe));

        await WaitForAsync(() => uplink.SentOfType(MessageTypes.PhoneScreenKeyframe).Count == 2, "the throttled ask was never sent");

        // The rate holds: an ask straight after the deferred one waits its turn again.
        f.Decoder.AskForKeyframe();
        f.Decoder.AskForKeyframe();
        Assert.Equal(2, uplink.SentOfType(MessageTypes.PhoneScreenKeyframe).Count);
    }
}

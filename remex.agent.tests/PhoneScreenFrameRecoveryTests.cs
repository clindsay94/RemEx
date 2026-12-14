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

        foreach (var (sequence, key) in new[] { (1L, true), (2L, false), (4L, false) })
            uplink.DeliverBinary(Frame(serial: 1, sequence, key));
        await WaitForAsync(() => uplink.SentOfType(MessageTypes.PhoneScreenKeyframe).Count == 1, "no keyframe was asked for");

        // Past the throttle, so a second ask during the same hold would be sent and seen.
        f.Now += 1_000;
        foreach (var (sequence, key) in new[] { (5L, false), (6L, true), (7L, false) })
            uplink.DeliverBinary(Frame(serial: 1, sequence, key));
        await WaitForAsync(() => f.Decoder.Submitted.Any(s => s.Sequence == 7), "the last frame was not decoded");

        Assert.Equal([1L, 2L, 6L, 7L], f.Decoder.Submitted.Select(s => s.Sequence));
        Assert.Single(uplink.SentOfType(MessageTypes.PhoneScreenKeyframe));
    }

    [Fact]
    public async Task ANewSerialClearsTheHoldLeftByTheOldStream()
    {
        using var f = new Fixture();
        var (_, _, uplink, requestId, _) = await f.GoLiveAsync(serial: 1);

        foreach (var (sequence, key) in new[] { (1L, true), (2L, false), (4L, false) })
            uplink.DeliverBinary(Frame(serial: 1, sequence, key));
        uplink.DeliverText(Meta(requestId, 1280, 720, serial: 2));
        await WaitForAsync(() => f.Decoder.Starts.Count == 2, "the decoder was not restarted");

        uplink.DeliverBinary(Frame(serial: 2, sequence: 9, keyFrame: false));
        await WaitForAsync(() => f.Decoder.Submitted.Any(s => s.Sequence == 9), "the new stream's delta was held back");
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

        f.Now = 11_000;
        await WaitForAsync(() => uplink.SentOfType(MessageTypes.PhoneScreenKeyframe).Count == 2, "the throttled ask was never sent");

        // The deferred send restarts the throttle and clears its flag, so the next ask is deferred again, then sent.
        f.Now = 11_500;
        f.Decoder.AskForKeyframe();
        Assert.Equal(2, uplink.SentOfType(MessageTypes.PhoneScreenKeyframe).Count);
        await WaitForAsync(() => uplink.SentOfType(MessageTypes.PhoneScreenKeyframe).Count == 3, "a second deferral was never sent");
    }
}

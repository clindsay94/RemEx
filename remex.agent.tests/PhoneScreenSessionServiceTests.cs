using System.Net.WebSockets;
using System.Threading.Channels;
using Microsoft.Extensions.Logging.Abstractions;
using Remex.Agent.Services.PhoneScreen;
using Remex.Agent.Services.Video;
using Remex.Core.Messages;
using Remex.Core.Messages.PhoneScreen;
using Remex.Core.Models;
using Remex.Core.Services.PhoneScreen;
using static Remex.Agent.Tests.PhoneRelayReplyDispatchTests;

namespace Remex.Agent.Tests;

/// <summary>
/// The PC side of a phone screen session (RemEx-lycq5, plan A-T5): phases, the phone's answers, the uplink's
/// meta and frames, and every way a session ends. Real relay, offer registry and session registry; the
/// decoder and the sockets are fakes, so nothing here starts a host or ffmpeg.
/// </summary>
public sealed class PhoneScreenSessionServiceTests
{
    private const string PhoneA = "phone-a";
    private const string PhoneB = "phone-b";
    private static readonly PhoneScreenPreset Preset = new(MaxLongEdge: 1280, Fps: 30, BitrateKbps: 4000);

    internal sealed class Fixture : IDisposable
    {
        private readonly Lock _gate = new();
        private readonly List<PhoneScreenSessionState> _states = [];
        private readonly List<PhoneScreenOffer> _offers = [];
        private readonly List<PhoneScreenFrame> _frames = [];

        public Fixture(TimeSpan? uplinkTimeout = null)
        {
            Relay = new PhoneScreenRelay(NullLogger<PhoneScreenRelay>.Instance, Kit.Paired, Kit.Sessions);
            Service = new PhoneScreenSessionService(
                NullLogger<PhoneScreenSessionService>.Instance,
                Relay,
                Tokens,
                Kit.Sessions,
                Kit.Devices,
                () =>
                {
                    var decoder = new FakeDecoder(DecoderAvailable);
                    lock (_gate) Decoders.Add(decoder);
                    return decoder;
                },
                () => Interlocked.Read(ref Now))
            {
                UplinkTimeout = uplinkTimeout ?? TimeSpan.FromMinutes(5),
            };
            Service.StateChanged += (_, s) => { lock (_gate) _states.Add(s); };
            Service.OfferReceived += (_, o) => { lock (_gate) _offers.Add(o); };
            Service.FrameReady += (_, f) => { lock (_gate) _frames.Add(f); };
        }

        public long Now;
        public bool DecoderAvailable { get; set; } = true;
        public PhoneRelayTestKit Kit { get; } = new();
        public PhoneScreenOfferRegistry Tokens { get; } = new();
        public PhoneScreenRelay Relay { get; }
        public PhoneScreenSessionService Service { get; }
        public List<FakeDecoder> Decoders { get; } = [];

        public FakeDecoder Decoder
        {
            get { lock (_gate) return Decoders[^1]; }
        }

        public IReadOnlyList<PhoneScreenSessionState> States
        {
            get { lock (_gate) return [.. _states]; }
        }

        public IReadOnlyList<PhoneScreenOffer> Offers
        {
            get { lock (_gate) return [.. _offers]; }
        }

        public IReadOnlyList<PhoneScreenFrame> Frames
        {
            get { lock (_gate) return [.. _frames]; }
        }

        /// <summary>A proven phone that says it can share its screen (or not).</summary>
        public (FakePhoneSocket Socket, IDisposable Session) Connect(string clientId, bool supportsPhoneScreen = true, string? name = null)
        {
            var (socket, session) = Kit.ConnectProvenPhone(clientId, name);
            Kit.Sessions.SetSupportsPhoneScreen(session, supportsPhoneScreen);
            return (socket, session);
        }

        public static PhoneScreenRequestPayload RequestSentTo(FakePhoneSocket socket) =>
            Assert.Single(socket.MessagesOfType(MessageTypes.PhoneScreenRequest)).PhoneScreenRequest!;

        public bool Answer(string clientId, string requestId, bool accepted = true, string? reason = null) =>
            Relay.TryDeliverReply(clientId, identityProven: true, isLoopback: false, new RemexMessage
            {
                Type = MessageTypes.PhoneScreenResponse,
                PhoneScreenResponse = new PhoneScreenResponsePayload { RequestId = requestId, Accepted = accepted, Reason = reason },
            });

        /// <summary>Requests phone A, has it accept, and opens its uplink. Returns once the session is waiting for meta.</summary>
        public async Task<(FakePhoneSocket Control, IDisposable Session, FakeUplinkSocket Uplink, string RequestId, Task Run)> OpenUplinkAsync(
            PhoneScreenPreset? preset = null)
        {
            var (control, session) = Connect(PhoneA, name: "Pixel");
            await Service.RequestAsync(PhoneA, preset ?? Preset, null, CancellationToken.None);
            var request = RequestSentTo(control);
            Assert.True(Answer(PhoneA, request.RequestId));
            Assert.True(Tokens.TryRedeem(PhoneA, request.StreamToken, out var requestId));

            var uplink = new FakeUplinkSocket();
            var run = Service.RunUplinkAsync(PhoneA, requestId, uplink, CancellationToken.None);
            return (control, session, uplink, requestId, run);
        }

        public async Task<(FakePhoneSocket Control, IDisposable Session, FakeUplinkSocket Uplink, string RequestId, Task Run)> GoLiveAsync(
            int width = 1280, int height = 720, long serial = 1)
        {
            var opened = await OpenUplinkAsync();
            opened.Uplink.DeliverText(Meta(opened.RequestId, width, height, serial));
            await WaitForAsync(() => Service.State.Phase == PhoneScreenPhase.Live, "the session never went live");
            return opened;
        }

        public void Dispose()
        {
            Service.Dispose();
            Kit.Dispose();
        }
    }

    internal static RemexMessage Meta(string sessionId, int width, int height, long serial = 1, string scope = PhoneScreenCapturedScopes.Screen) => new()
    {
        Type = MessageTypes.PhoneScreenMeta,
        PhoneScreenMeta = new PhoneScreenMetaPayload
        {
            SessionId = sessionId,
            StreamSerial = serial,
            Width = width,
            Height = height,
            Rotation = 0,
            Fps = 30,
            BitrateKbps = 4000,
            EncoderName = "c2.qti.avc.encoder",
            CapturedScope = scope,
        },
    };

    internal static byte[] Frame(long serial, long sequence, bool keyFrame = false) =>
        PhoneFrameEnvelope.Wrap(
            [0, 0, 0, 1, 0x65, 0x88, (byte)sequence],
            serial,
            sequence,
            PhoneFrameCodec.H264,
            keyFrame ? PhoneFrameFlags.KeyFrame : PhoneFrameFlags.None);

    [Fact]
    public async Task ARequestMovesThroughThePhases()
    {
        using var f = new Fixture();
        var (control, _) = f.Connect(PhoneA, name: "Pixel");
        PhoneScreenPhase? phaseWhileSending = null;
        control.OnMessage = m =>
        {
            if (m.Type == MessageTypes.PhoneScreenRequest) phaseWhileSending = f.Service.State.Phase;
        };

        await f.Service.RequestAsync(PhoneA, Preset, null, CancellationToken.None);

        Assert.Equal(PhoneScreenPhase.Requesting, phaseWhileSending);
        Assert.Equal(PhoneScreenPhase.WaitingForPhone, f.Service.State.Phase);
        var request = Fixture.RequestSentTo(control);
        Assert.Equal(1280, request.MaxLongEdge);
        Assert.Equal(30, request.MaxFps);
        Assert.Equal(4000, request.BitrateKbps);
        Assert.False(request.WantsControl);
        Assert.Null(request.InReplyTo);
        Assert.Equal(request.RequestId, f.Service.State.SessionId);

        Assert.True(f.Answer(PhoneA, request.RequestId));
        Assert.Equal(PhoneScreenPhase.WaitingForPhone, f.Service.State.Phase);

        Assert.True(f.Tokens.TryRedeem(PhoneA, request.StreamToken, out var requestId));
        var uplink = new FakeUplinkSocket();
        _ = f.Service.RunUplinkAsync(PhoneA, requestId, uplink, CancellationToken.None);
        uplink.DeliverText(Meta(requestId, 720, 1280, scope: PhoneScreenCapturedScopes.App));
        await WaitForAsync(() => f.Service.State.Phase == PhoneScreenPhase.Live, "the session never went live");

        var live = f.Service.State;
        Assert.Equal((PhoneA, "Pixel", 720, 1280, PhoneScreenCapturedScopes.App, true),
            (live.ClientId, live.PhoneName, live.Width, live.Height, live.CapturedScope, live.DecoderAvailable));
        Assert.Null(live.EndReason);
        Assert.Equal(
            [PhoneScreenPhase.Requesting, PhoneScreenPhase.WaitingForPhone, PhoneScreenPhase.Live],
            f.States.Select(s => s.Phase));
    }

    [Fact]
    public async Task AnAnswerToAnOfferCarriesItsId()
    {
        using var f = new Fixture();
        var (control, _) = f.Connect(PhoneA);

        await f.Service.RequestAsync(PhoneA, Preset, "offer-1", CancellationToken.None);

        Assert.Equal("offer-1", Fixture.RequestSentTo(control).InReplyTo);
    }

    [Fact]
    public async Task ADeclineEndsWithThePhonesReason()
    {
        using var f = new Fixture();
        var (control, _) = f.Connect(PhoneA);
        await f.Service.RequestAsync(PhoneA, Preset, null, CancellationToken.None);
        var request = Fixture.RequestSentTo(control);

        Assert.True(f.Answer(PhoneA, request.RequestId, accepted: false, reason: PhoneScreenResponseReasons.Declined));

        var state = f.Service.State;
        Assert.Equal((PhoneScreenPhase.Ended, "declined"), (state.Phase, state.EndReason));
        Assert.False(f.Tokens.TryRedeem(PhoneA, request.StreamToken, out _));
        // The phone said no; telling it to stop as well would be noise.
        Assert.Empty(control.MessagesOfType(MessageTypes.PhoneScreenStop));
    }

    [Fact]
    public async Task AReasonThatIsNotAMachineCodeEndsAsUnknown()
    {
        using var f = new Fixture();
        var (control, _) = f.Connect(PhoneA);
        await f.Service.RequestAsync(PhoneA, Preset, null, CancellationToken.None);

        f.Answer(PhoneA, Fixture.RequestSentTo(control).RequestId, accepted: false, reason: "Turned down <b>by</b> you");

        Assert.Equal("unknown", f.Service.State.EndReason);
    }

    [Fact]
    public async Task ThePhoneStoppingEndsWithItsReason()
    {
        using var f = new Fixture();
        var (_, _, _, requestId, _) = await f.GoLiveAsync();

        Assert.True(f.Relay.TryDeliverReply(PhoneA, true, false, new RemexMessage
        {
            Type = MessageTypes.PhoneScreenState,
            PhoneScreenState = new PhoneScreenStatePayload { SessionId = requestId, State = PhoneScreenStates.Stopped, Reason = "thermal" },
        }));

        Assert.Equal((PhoneScreenPhase.Ended, "thermal"), (f.Service.State.Phase, f.Service.State.EndReason));
    }

    [Fact]
    public async Task AMissingDecoderEndsAtOnceWithoutAsking()
    {
        using var f = new Fixture { DecoderAvailable = false };
        var (control, _) = f.Connect(PhoneA);

        await f.Service.RequestAsync(PhoneA, Preset, null, CancellationToken.None);

        var state = f.Service.State;
        Assert.Equal((PhoneScreenPhase.Ended, "decoder_missing", false), (state.Phase, state.EndReason, state.DecoderAvailable));
        Assert.Empty(control.Messages);
    }

    [Fact]
    public async Task APhoneThatIsNotConnectedEndsWithNotConnected()
    {
        using var f = new Fixture();
        f.Kit.Paired.RegisterClient(PhoneA, new byte[32]);

        await f.Service.RequestAsync(PhoneA, Preset, null, CancellationToken.None);

        Assert.Equal((PhoneScreenPhase.Ended, "not_connected"), (f.Service.State.Phase, f.Service.State.EndReason));
    }

    [Fact]
    public async Task APhoneWithoutTheCapabilityIsNeverAsked()
    {
        using var f = new Fixture();
        var (control, _) = f.Connect(PhoneA, supportsPhoneScreen: false);

        await f.Service.RequestAsync(PhoneA, Preset, null, CancellationToken.None);

        Assert.Equal((PhoneScreenPhase.Ended, "unsupported"), (f.Service.State.Phase, f.Service.State.EndReason));
        Assert.Empty(control.Messages);
    }

    [Fact]
    public async Task AMetaLargerThanRequestedEndsTheSession()
    {
        using var f = new Fixture();
        var (control, _, uplink, requestId, run) = await f.OpenUplinkAsync();

        uplink.DeliverText(Meta(requestId, 1296, 720));
        await run;

        Assert.Equal((PhoneScreenPhase.Ended, "protocol"), (f.Service.State.Phase, f.Service.State.EndReason));
        Assert.Equal(WebSocketCloseStatus.PolicyViolation, uplink.ClosedWith);
        Assert.Empty(f.Decoder.Starts);
        Assert.Single(control.MessagesOfType(MessageTypes.PhoneScreenStop));
    }

    [Fact]
    public async Task TheLongEdgeLimitIsTheRequestRoundedUpTo16()
    {
        using var f = new Fixture();
        var (_, _, uplink, requestId, _) = await f.OpenUplinkAsync(Preset with { MaxLongEdge = 1000 });

        uplink.DeliverText(Meta(requestId, 1008, 568));
        await WaitForAsync(() => f.Service.State.Phase == PhoneScreenPhase.Live, "a 1008 long edge was refused for a 1000 request");

        Assert.Equal((1008, 568), Assert.Single(f.Decoder.Starts));
    }

    [Fact]
    public async Task AMetaForAnotherSessionEndsTheSession()
    {
        using var f = new Fixture();
        var (_, _, uplink, _, run) = await f.OpenUplinkAsync();

        uplink.DeliverText(Meta("someone-else", 1280, 720));
        await run;

        Assert.Equal("protocol", f.Service.State.EndReason);
    }

    [Fact]
    public async Task AFrameBeforeMetaIsDropped()
    {
        using var f = new Fixture();
        var (_, _, uplink, requestId, _) = await f.OpenUplinkAsync();

        uplink.DeliverBinary(Frame(serial: 1, sequence: 0, keyFrame: true));
        uplink.DeliverText(Meta(requestId, 1280, 720));
        await WaitForAsync(() => f.Service.State.Phase == PhoneScreenPhase.Live, "the session never went live");
        uplink.DeliverBinary(Frame(serial: 1, sequence: 1, keyFrame: true));
        await WaitForAsync(() => f.Decoder.Submitted.Count == 1, "the frame after meta was not decoded");

        Assert.Equal(1, Assert.Single(f.Decoder.Submitted).Sequence);
    }

    [Fact]
    public async Task AFrameWithAnOldSerialIsDropped()
    {
        using var f = new Fixture();
        var (_, _, uplink, _, _) = await f.GoLiveAsync(serial: 2);

        uplink.DeliverBinary(Frame(serial: 1, sequence: 5, keyFrame: true));
        uplink.DeliverBinary(Frame(serial: 3, sequence: 6, keyFrame: true));
        uplink.DeliverBinary(Frame(serial: 2, sequence: 7, keyFrame: true));
        await WaitForAsync(() => f.Decoder.Submitted.Count >= 1, "the current serial's frame was not decoded");

        var submitted = Assert.Single(f.Decoder.Submitted);
        Assert.Equal((7, true), (submitted.Sequence, submitted.KeyFrame));
    }

    [Fact]
    public async Task ANewSerialRestartsTheDecoderAtTheNewSize()
    {
        using var f = new Fixture();
        var (_, _, uplink, requestId, _) = await f.GoLiveAsync(1280, 720, serial: 1);

        uplink.DeliverText(Meta(requestId, 720, 1280, serial: 2));
        await WaitForAsync(() => f.Decoder.Starts.Count == 2, "the decoder was not restarted");
        uplink.DeliverText(Meta(requestId, 640, 360, serial: 1));
        uplink.DeliverBinary(Frame(serial: 2, sequence: 9, keyFrame: true));
        await WaitForAsync(() => f.Decoder.Submitted.Count == 1, "the new serial's frame was not decoded");

        Assert.Equal([(1280, 720), (720, 1280)], f.Decoder.Starts);
        Assert.Equal((720, 1280), (f.Service.State.Width, f.Service.State.Height));
    }

    [Fact]
    public async Task ADesktopFrameOnTheUplinkClosesWithProtocol()
    {
        using var f = new Fixture();
        var (_, _, uplink, _, run) = await f.GoLiveAsync();
        var desktop = Frame(serial: 1, sequence: 1, keyFrame: true);
        "RDXF"u8.CopyTo(desktop);

        uplink.DeliverBinary(desktop);
        await run;

        Assert.Equal("protocol", f.Service.State.EndReason);
        Assert.Empty(f.Decoder.Submitted);
    }

    [Fact]
    public async Task TextOver16KiBClosesWithProtocol()
    {
        using var f = new Fixture();
        var (_, _, uplink, _, run) = await f.GoLiveAsync();

        uplink.Deliver(new byte[PhoneScreenSessionService.MaxTextBytes + 1], WebSocketMessageType.Text);
        await run;

        Assert.Equal("protocol", f.Service.State.EndReason);
    }

    [Fact]
    public async Task BinaryOverTheEnvelopeCapClosesWithProtocol()
    {
        using var f = new Fixture();
        var (_, _, uplink, _, run) = await f.GoLiveAsync();

        uplink.Deliver(new byte[PhoneFrameEnvelope.HeaderSize + PhoneFrameEnvelope.MaxPayloadBytes + 1], WebSocketMessageType.Binary);
        await run;

        Assert.Equal("protocol", f.Service.State.EndReason);
        Assert.Empty(f.Decoder.Submitted);
    }

    [Fact]
    public async Task DecodedPicturesAreRaisedAsFrames()
    {
        using var f = new Fixture();
        await f.GoLiveAsync(320, 240);

        f.Decoder.Decode(new H264DecodedFrame(320, 240, 1280, new byte[320 * 240 * 4], 4));

        var frame = Assert.Single(f.Frames);
        Assert.Equal((320, 240, 1280, 4L), (frame.Width, frame.Height, frame.Stride, frame.Sequence));
    }

    [Fact]
    public async Task ADecoderFailureEndsWithDecoderFailed()
    {
        using var f = new Fixture();
        var (_, _, _, _, run) = await f.GoLiveAsync();

        f.Decoder.Fail();
        await run;

        Assert.Equal((PhoneScreenPhase.Ended, "decoder_failed"), (f.Service.State.Phase, f.Service.State.EndReason));
    }

    [Fact]
    public async Task KeyframeRequestsAreLimitedToOnePerSecond()
    {
        using var f = new Fixture();
        var (_, _, uplink, requestId, _) = await f.GoLiveAsync();
        f.Now = 10_000;

        f.Service.RequestKeyframe();
        f.Decoder.AskForKeyframe();
        f.Now += 999;
        f.Service.RequestKeyframe();
        await WaitForAsync(() => uplink.SentOfType(MessageTypes.PhoneScreenKeyframe).Count == 1, "no keyframe request was sent");
        f.Now += 1;
        f.Decoder.AskForKeyframe();
        await WaitForAsync(() => uplink.SentOfType(MessageTypes.PhoneScreenKeyframe).Count == 2, "the second second's request was not sent");

        Assert.All(uplink.SentOfType(MessageTypes.PhoneScreenKeyframe), m => Assert.Equal(requestId, m.PhoneScreenKeyframe!.SessionId));
    }

    [Fact]
    public async Task TuneGoesUpTheUplink()
    {
        using var f = new Fixture();
        var (_, _, uplink, requestId, _) = await f.GoLiveAsync();

        f.Service.Tune(5, 600);
        await WaitForAsync(() => uplink.SentOfType(MessageTypes.PhoneScreenTune).Count == 1, "tune was not sent");

        var tune = uplink.SentOfType(MessageTypes.PhoneScreenTune)[0].PhoneScreenTune!;
        Assert.Equal((requestId, 5, 600), (tune.SessionId, tune.Fps, tune.BitrateKbps));
        Assert.Throws<ArgumentOutOfRangeException>(() => f.Service.Tune(0, 600));
        Assert.Throws<ArgumentOutOfRangeException>(() => f.Service.Tune(5, 0));
    }

    [Fact]
    public async Task StopSendsStopAndRevokesTheToken()
    {
        using var f = new Fixture();
        var (control, _) = f.Connect(PhoneA);
        await f.Service.RequestAsync(PhoneA, Preset, null, CancellationToken.None);
        var request = Fixture.RequestSentTo(control);

        await f.Service.StopAsync("pc");

        var stop = Assert.Single(control.MessagesOfType(MessageTypes.PhoneScreenStop));
        Assert.Equal(request.RequestId, stop.PhoneScreenStop!.SessionId);
        Assert.False(f.Tokens.TryRedeem(PhoneA, request.StreamToken, out _));
    }

    [Fact]
    public async Task StopEndsWithTheGivenReason()
    {
        using var f = new Fixture();
        var (_, _, uplink, _, run) = await f.GoLiveAsync();

        await f.Service.StopAsync("idle");
        await run;

        Assert.Equal((PhoneScreenPhase.Ended, "idle"), (f.Service.State.Phase, f.Service.State.EndReason));
        Assert.Equal(WebSocketCloseStatus.NormalClosure, uplink.ClosedWith);
        Assert.True(f.Decoder.Disposed);
    }

    [Fact]
    public async Task StopWithNothingRunningStillEndsWithTheGivenReason()
    {
        using var f = new Fixture();

        await f.Service.StopAsync("closed");

        Assert.Equal((PhoneScreenPhase.Ended, "closed"), (f.Service.State.Phase, f.Service.State.EndReason));
    }

    [Fact]
    public async Task ASecondRequestReplacesTheFirst()
    {
        using var f = new Fixture();
        var (controlA, _) = f.Connect(PhoneA);
        var (controlB, _) = f.Connect(PhoneB);
        await f.Service.RequestAsync(PhoneA, Preset, null, CancellationToken.None);
        var first = Fixture.RequestSentTo(controlA);

        await f.Service.RequestAsync(PhoneB, Preset, null, CancellationToken.None);

        Assert.Contains(f.States, s => s.Phase == PhoneScreenPhase.Ended && s.EndReason == "replaced" && s.SessionId == first.RequestId);
        Assert.Equal(first.RequestId, Assert.Single(controlA.MessagesOfType(MessageTypes.PhoneScreenStop)).PhoneScreenStop!.SessionId);
        Assert.Equal((PhoneScreenPhase.WaitingForPhone, PhoneB), (f.Service.State.Phase, f.Service.State.ClientId));
        Assert.Single(controlB.MessagesOfType(MessageTypes.PhoneScreenRequest));
    }

    [Fact]
    public async Task LosingTheControlSessionEndsTheSession()
    {
        using var f = new Fixture();
        var (_, session, _, _, run) = await f.GoLiveAsync();

        session.Dispose();
        await run;

        Assert.Equal((PhoneScreenPhase.Ended, "disconnected"), (f.Service.State.Phase, f.Service.State.EndReason));
    }

    [Fact]
    public async Task ThePhoneClosingTheUplinkEndsTheSession()
    {
        using var f = new Fixture();
        var (_, _, uplink, _, run) = await f.GoLiveAsync();

        uplink.CloseFromPhone();
        await run;

        Assert.Equal((PhoneScreenPhase.Ended, "disconnected"), (f.Service.State.Phase, f.Service.State.EndReason));
    }

    [Fact]
    public async Task NoUplinkBeforeTheTokenExpiresEndsWithTimeout()
    {
        using var f = new Fixture(uplinkTimeout: TimeSpan.FromMilliseconds(50));
        var (control, _) = f.Connect(PhoneA);
        await f.Service.RequestAsync(PhoneA, Preset, null, CancellationToken.None);

        await WaitForAsync(() => f.Service.State.Phase == PhoneScreenPhase.Ended, "the session never timed out");

        Assert.Equal("timeout", f.Service.State.EndReason);
        Assert.Single(control.MessagesOfType(MessageTypes.PhoneScreenStop));
    }

    [Fact]
    public async Task AnUplinkForAnotherRequestIsClosedAndChangesNothing()
    {
        using var f = new Fixture();
        var (_, _, _, requestId, _) = await f.OpenUplinkAsync();
        var stranger = new FakeUplinkSocket();

        await f.Service.RunUplinkAsync(PhoneA, "not-the-request", stranger, CancellationToken.None);
        await f.Service.RunUplinkAsync(PhoneB, requestId, stranger, CancellationToken.None);

        Assert.Equal(WebSocketCloseStatus.PolicyViolation, stranger.ClosedWith);
        Assert.Equal(PhoneScreenPhase.WaitingForPhone, f.Service.State.Phase);
    }

    [Fact]
    public void AnOfferRaisesOfferReceivedWithItsId()
    {
        using var f = new Fixture();
        f.Connect(PhoneA, name: "Pixel");

        Assert.True(f.Relay.TryDeliverReply(PhoneA, true, false, new RemexMessage
        {
            Type = MessageTypes.PhoneScreenOffer,
            PhoneScreenOffer = new PhoneScreenOfferPayload { OfferId = "offer-7" },
        }));

        var offer = Assert.Single(f.Offers);
        Assert.Equal(("offer-7", PhoneA, "Pixel"), (offer.OfferId, offer.Phone.ClientId, offer.Phone.DisplayName));
    }

    [Fact]
    public async Task AnOfferWhileASessionIsRunningIsDropped()
    {
        using var f = new Fixture();
        f.Connect(PhoneB);
        await f.GoLiveAsync();

        f.Relay.TryDeliverReply(PhoneB, true, false, new RemexMessage
        {
            Type = MessageTypes.PhoneScreenOffer,
            PhoneScreenOffer = new PhoneScreenOfferPayload { OfferId = "offer-8" },
        });

        Assert.Empty(f.Offers);
    }

    [Fact]
    public void APhoneWithoutTheCapabilityIsNotListed()
    {
        using var f = new Fixture();
        f.Connect(PhoneA, name: "Pixel");
        f.Connect(PhoneB, supportsPhoneScreen: false);
        f.Kit.ConnectLoopbackClaiming("phone-c");
        f.Kit.Paired.RegisterClient("phone-c", new byte[32]);

        var phone = Assert.Single(f.Service.AvailablePhones());
        Assert.Equal((PhoneA, "Pixel"), (phone.ClientId, phone.DisplayName));
    }

    [Fact]
    public void APhoneWithNoNameIsListedByItsId()
    {
        using var f = new Fixture();
        f.Connect(PhoneA);

        Assert.Equal(PhoneA, Assert.Single(f.Service.AvailablePhones()).DisplayName);
    }

    [Fact]
    public async Task ABadPresetIsRefusedBeforeAnythingIsSent()
    {
        using var f = new Fixture();
        var (control, _) = f.Connect(PhoneA);

        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() =>
            f.Service.RequestAsync(PhoneA, Preset with { MaxLongEdge = 0 }, null, CancellationToken.None));
        await Assert.ThrowsAsync<ArgumentException>(() =>
            f.Service.RequestAsync(PhoneA, Preset, "not an id!", CancellationToken.None));

        Assert.Empty(control.Messages);
    }
}

/// <summary>A decoder that records what it was asked to do and raises what a test tells it to.</summary>
internal sealed class FakeDecoder(bool available) : IH264Decoder
{
    private readonly Lock _gate = new();
    private readonly List<(int Width, int Height)> _starts = [];
    private readonly List<(long Sequence, bool KeyFrame)> _submitted = [];

    public bool IsAvailable { get; } = available;
    public bool Disposed { get; private set; }

    public IReadOnlyList<(int Width, int Height)> Starts
    {
        get { lock (_gate) return [.. _starts]; }
    }

    /// <summary>Sequence is the last payload byte, which <see cref="PhoneScreenSessionServiceTests.Frame"/> sets.</summary>
    public IReadOnlyList<(long Sequence, bool KeyFrame)> Submitted
    {
        get { lock (_gate) return [.. _submitted]; }
    }

    public event EventHandler<H264DecodedFrame>? FrameDecoded;
    public event EventHandler? KeyframeNeeded;
    public event EventHandler? Failed;

    public bool Start(int width, int height)
    {
        if (!IsAvailable) return false;
        lock (_gate) _starts.Add((width, height));
        return true;
    }

    public bool TrySubmit(ReadOnlyMemory<byte> accessUnit, bool isKeyFrame)
    {
        lock (_gate) _submitted.Add((accessUnit.Span[^1], isKeyFrame));
        return true;
    }

    public Task CompleteAsync() => Task.CompletedTask;

    public void Decode(H264DecodedFrame frame) => FrameDecoded?.Invoke(this, frame);
    public void AskForKeyframe() => KeyframeNeeded?.Invoke(this, EventArgs.Empty);
    public void Fail() => Failed?.Invoke(this, EventArgs.Empty);

    public ValueTask DisposeAsync()
    {
        Disposed = true;
        return ValueTask.CompletedTask;
    }
}

/// <summary>
/// A phone's <c>/ws/phone-screen</c>: messages a test queues are read by the PC in pieces no larger than the
/// PC's buffer, and what the PC sends or closes with is recorded.
/// </summary>
internal sealed class FakeUplinkSocket : WebSocket
{
    private readonly Channel<(byte[] Bytes, WebSocketMessageType Type)> _inbound =
        Channel.CreateUnbounded<(byte[], WebSocketMessageType)>();
    private readonly Lock _gate = new();
    private readonly List<RemexMessage> _sent = [];
    private readonly List<byte> _pending = [];
    private (byte[] Bytes, WebSocketMessageType Type)? _current;
    private int _offset;
    private WebSocketState _state = WebSocketState.Open;

    public WebSocketCloseStatus? ClosedWith { get; private set; }

    public IReadOnlyList<RemexMessage> SentOfType(string type)
    {
        lock (_gate) return [.. _sent.Where(m => m.Type == type)];
    }

    public void Deliver(byte[] bytes, WebSocketMessageType type) => _inbound.Writer.TryWrite((bytes, type));
    public void DeliverText(RemexMessage message) => Deliver(MessageSerializer.Serialize(message), WebSocketMessageType.Text);
    public void DeliverBinary(byte[] frame) => Deliver(frame, WebSocketMessageType.Binary);

    public void CloseFromPhone()
    {
        _state = WebSocketState.CloseReceived;
        _inbound.Writer.TryComplete();
    }

    public override async ValueTask<ValueWebSocketReceiveResult> ReceiveAsync(Memory<byte> buffer, CancellationToken ct)
    {
        if (_current is null)
        {
            try
            {
                _current = await _inbound.Reader.ReadAsync(ct);
                _offset = 0;
            }
            catch (ChannelClosedException)
            {
                return new ValueWebSocketReceiveResult(0, WebSocketMessageType.Close, true);
            }
        }

        var (bytes, type) = _current.Value;
        var count = Math.Min(buffer.Length, bytes.Length - _offset);
        bytes.AsSpan(_offset, count).CopyTo(buffer.Span);
        _offset += count;
        var end = _offset == bytes.Length;
        if (end) _current = null;
        return new ValueWebSocketReceiveResult(count, type, end);
    }

    public override async Task<WebSocketReceiveResult> ReceiveAsync(ArraySegment<byte> buffer, CancellationToken ct)
    {
        var result = await ReceiveAsync(buffer.AsMemory(), ct);
        return new WebSocketReceiveResult(result.Count, result.MessageType, result.EndOfMessage);
    }

    public override Task SendAsync(ArraySegment<byte> buffer, WebSocketMessageType type, bool end, CancellationToken ct)
    {
        lock (_gate)
        {
            _pending.AddRange(buffer.AsSpan().ToArray());
            if (end)
            {
                if (MessageSerializer.Deserialize(_pending.ToArray()) is { } message) _sent.Add(message);
                _pending.Clear();
            }
        }

        return Task.CompletedTask;
    }

    public override Task CloseAsync(WebSocketCloseStatus s, string? d, CancellationToken c) => CloseOutputAsync(s, d, c);

    public override Task CloseOutputAsync(WebSocketCloseStatus s, string? d, CancellationToken c)
    {
        ClosedWith ??= s;
        _state = WebSocketState.Closed;
        _inbound.Writer.TryComplete();
        return Task.CompletedTask;
    }

    public override WebSocketState State => _state;
    public override WebSocketCloseStatus? CloseStatus => ClosedWith;
    public override string? CloseStatusDescription => null;
    public override string? SubProtocol => null;
    public override void Abort()
    {
        _state = WebSocketState.Aborted;
        _inbound.Writer.TryComplete();
    }

    public override void Dispose() { }
}

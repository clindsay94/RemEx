using System.Net.WebSockets;
using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using System.Threading.Channels;
using Microsoft.Extensions.Logging.Abstractions;
using Remex.Agent.Services.PhoneScreen;
using Remex.Agent.Services.Video;
using Remex.Core.Messages;
using Remex.Core.Messages.PhoneScreen;
using Remex.Core.Models;
using Remex.Core.Services.PhoneScreen;
using Remex.Core.Validation;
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
    private static readonly PhoneScreenPreset ControlPreset = Preset with { WantsControl = true };
    private static readonly PhoneScreenCapabilities ControlOn = new() { Control = true, Typing = true };
    private static readonly PhoneScreenCapabilities ControlOff = new() { Control = false, Typing = false };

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

        public bool Answer(string clientId, string requestId, bool accepted = true, string? reason = null, PhoneScreenCapabilities? capabilities = null) =>
            Relay.TryDeliverReply(clientId, identityProven: true, isLoopback: false, new RemexMessage
            {
                Type = MessageTypes.PhoneScreenResponse,
                PhoneScreenResponse = new PhoneScreenResponsePayload
                {
                    RequestId = requestId, Accepted = accepted, Reason = reason, Capabilities = capabilities,
                },
            });

        /// <summary>Requests phone A, has it accept, and opens its uplink. Returns once the session is waiting for meta.</summary>
        public async Task<(FakePhoneSocket Control, IDisposable Session, FakeUplinkSocket Uplink, string RequestId, Task Run)> OpenUplinkAsync(
            PhoneScreenPreset? preset = null, PhoneScreenCapabilities? capabilities = null)
        {
            var (control, session) = Connect(PhoneA, name: "Pixel");
            await Service.RequestAsync(PhoneA, preset ?? Preset, null, CancellationToken.None);
            var request = RequestSentTo(control);
            Assert.True(Answer(PhoneA, request.RequestId, capabilities: capabilities));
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

    internal static RemexMessage Meta(
        string sessionId, int width, int height, long serial = 1, string scope = PhoneScreenCapturedScopes.Screen,
        PhoneScreenCapabilities? capabilities = null) => new()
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
            Capabilities = capabilities,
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

    // ─── Control (phase 2, A2-T3) ────────────────────────────────────────────────

    private static (bool Control, bool Typing, string? Blocked) ControlOf(PhoneScreenSessionState state) =>
        (state.ControlAvailable, state.TypingAvailable, state.ControlBlockedReason);

    private static async Task LiveAsync(Fixture f, FakeUplinkSocket uplink, RemexMessage meta)
    {
        uplink.DeliverText(meta);
        await WaitForAsync(() => f.Service.State.Phase == PhoneScreenPhase.Live, "the session never went live");
    }

    [Fact]
    public async Task TheRequestCarriesWantsControlFromThePreset()
    {
        using var f = new Fixture();
        var (control, _) = f.Connect(PhoneA);

        await f.Service.RequestAsync(PhoneA, ControlPreset, null, CancellationToken.None);

        Assert.True(Fixture.RequestSentTo(control).WantsControl);
    }

    [Fact]
    public async Task ControlIsAvailableOnceThePhoneSaysSoAndTheSessionIsLive()
    {
        using var f = new Fixture();
        var (_, _, uplink, requestId, _) = await f.OpenUplinkAsync(ControlPreset, ControlOn);

        // Accepted with control, but nothing is on screen yet.
        Assert.Equal((false, false, (string?)null), ControlOf(f.Service.State));

        await LiveAsync(f, uplink, Meta(requestId, 1280, 720));

        Assert.Equal((true, true, (string?)null), ControlOf(f.Service.State));
        Assert.Equal((true, true, (string?)null), ControlOf(f.States[^1]));
    }

    [Fact]
    public async Task TheResponseArrivingAfterMetaStillEnablesControl()
    {
        using var f = new Fixture();
        var (control, _) = f.Connect(PhoneA);
        await f.Service.RequestAsync(PhoneA, ControlPreset, null, CancellationToken.None);
        var request = Fixture.RequestSentTo(control);
        Assert.True(f.Tokens.TryRedeem(PhoneA, request.StreamToken, out var requestId));
        var uplink = new FakeUplinkSocket();
        _ = f.Service.RunUplinkAsync(PhoneA, requestId, uplink, CancellationToken.None);
        await LiveAsync(f, uplink, Meta(requestId, 1280, 720));
        Assert.Equal((false, false, PhoneScreenControlBlockedReasons.Off), ControlOf(f.Service.State));

        Assert.True(f.Answer(PhoneA, request.RequestId, capabilities: ControlOn));

        Assert.Equal((true, true, (string?)null), ControlOf(f.Service.State));
        Assert.Equal((true, true, (string?)null), ControlOf(f.States[^1]));
    }

    [Fact]
    public async Task TheResponseNeverOverridesALaterMetaReport()
    {
        using var f = new Fixture();
        var (control, _) = f.Connect(PhoneA);
        await f.Service.RequestAsync(PhoneA, ControlPreset, null, CancellationToken.None);
        var request = Fixture.RequestSentTo(control);
        Assert.True(f.Tokens.TryRedeem(PhoneA, request.StreamToken, out var requestId));
        var uplink = new FakeUplinkSocket();
        _ = f.Service.RunUplinkAsync(PhoneA, requestId, uplink, CancellationToken.None);
        await LiveAsync(f, uplink, Meta(requestId, 1280, 720, capabilities: ControlOff));

        // The response is the truth at accept time; the meta that overtook it is newer.
        Assert.True(f.Answer(PhoneA, request.RequestId, capabilities: ControlOn));

        Assert.Equal((false, false, PhoneScreenControlBlockedReasons.Off), ControlOf(f.Service.State));
    }

    [Fact]
    public async Task AnAppScopedSessionReportsAppScope()
    {
        using var f = new Fixture();
        var (_, _, uplink, requestId, _) = await f.OpenUplinkAsync(ControlPreset, ControlOn);

        await LiveAsync(f, uplink, Meta(requestId, 720, 1280, scope: PhoneScreenCapturedScopes.App, capabilities: ControlOn));

        Assert.Equal((false, false, PhoneScreenControlBlockedReasons.AppScope), ControlOf(f.Service.State));
    }

    [Fact]
    public async Task ASessionThatDidNotAskForControlReportsNotRequested()
    {
        using var f = new Fixture();
        var (_, _, uplink, requestId, _) = await f.OpenUplinkAsync(Preset, ControlOn);

        await LiveAsync(f, uplink, Meta(requestId, 1280, 720, capabilities: ControlOn));

        Assert.Equal((false, false, PhoneScreenControlBlockedReasons.NotRequested), ControlOf(f.Service.State));
    }

    [Fact]
    public async Task AMetaTurningControlOffRaisesStateChanged()
    {
        using var f = new Fixture();
        var (_, _, uplink, requestId, _) = await f.OpenUplinkAsync(ControlPreset, ControlOn);
        await LiveAsync(f, uplink, Meta(requestId, 1280, 720));
        Assert.True(f.Service.State.ControlAvailable);
        var raised = f.States.Count;

        // Android unbound the service while the switch stayed on: the phone re-sends meta with control false.
        uplink.DeliverText(Meta(requestId, 1280, 720, capabilities: ControlOff));
        await WaitForAsync(() => f.States.Count > raised && !f.States[^1].ControlAvailable, "no state said control went off");

        Assert.Equal((false, false, PhoneScreenControlBlockedReasons.Off), ControlOf(f.States[^1]));
        Assert.Equal(PhoneScreenPhase.Live, f.States[^1].Phase);
    }

    [Fact]
    public async Task AMetaTurningControlOnMidSessionEnablesIt()
    {
        using var f = new Fixture();
        var (_, _, uplink, requestId, _) = await f.OpenUplinkAsync(ControlPreset, ControlOff);
        await LiveAsync(f, uplink, Meta(requestId, 1280, 720));
        Assert.Equal((false, false, PhoneScreenControlBlockedReasons.Off), ControlOf(f.Service.State));

        uplink.DeliverText(Meta(requestId, 1280, 720, capabilities: ControlOn));
        await WaitForAsync(() => f.Service.State.ControlAvailable, "control never came on");

        Assert.Equal((true, true, (string?)null), ControlOf(f.States[^1]));
    }

    [Fact]
    public async Task AMetaWithoutCapabilitiesChangesNothing()
    {
        using var f = new Fixture();
        var (_, _, uplink, requestId, _) = await f.OpenUplinkAsync(ControlPreset, ControlOn);
        await LiveAsync(f, uplink, Meta(requestId, 1280, 720));

        // A rotation: a new serial and size, no capabilities.
        uplink.DeliverText(Meta(requestId, 720, 1280, serial: 2));
        await WaitForAsync(() => f.Decoder.Starts.Count == 2, "the rotated meta was never read");

        Assert.Equal((true, true, (string?)null), ControlOf(f.Service.State));
    }

    public static TheoryData<PhoneScreenCapabilities?> PhaseOneResponses() => new()
    {
        null,
        // What a phase 1 phone actually sends: every capability false.
        new PhoneScreenCapabilities { Control = false, Typing = false, Apps = false, Copy = false },
    };

    [Theory]
    [MemberData(nameof(PhaseOneResponses))]
    public async Task APhaseOnePhoneNeverGetsControl(PhoneScreenCapabilities? response)
    {
        using var f = new Fixture();
        var (_, _, uplink, requestId, _) = await f.OpenUplinkAsync(ControlPreset, response);

        await LiveAsync(f, uplink, Meta(requestId, 1280, 720));

        Assert.Equal((false, false, PhoneScreenControlBlockedReasons.Off), ControlOf(f.Service.State));
    }

    [Fact]
    public async Task ControlWithoutTypingReportsNoTyping()
    {
        using var f = new Fixture();
        var (_, _, uplink, requestId, _) = await f.OpenUplinkAsync(ControlPreset, new PhoneScreenCapabilities { Control = true });

        await LiveAsync(f, uplink, Meta(requestId, 1280, 720));

        Assert.Equal((true, false, (string?)null), ControlOf(f.Service.State));
    }

    [Fact]
    public async Task AMetaReportingTypingWithoutControlKeepsTheSessionWithoutTyping()
    {
        using var f = new Fixture();
        var (_, _, uplink, requestId, run) = await f.OpenUplinkAsync(ControlPreset);

        await LiveAsync(f, uplink, Meta(requestId, 1280, 720, capabilities: new PhoneScreenCapabilities { Typing = true }));

        Assert.Equal((false, false, PhoneScreenControlBlockedReasons.Off), ControlOf(f.Service.State));
        Assert.False(run.IsCompleted);
        Assert.Null(uplink.ClosedWith);
    }

    [Fact]
    public async Task AMetaReportingAppsAndCopyKeepsTheSessionAndItsControl()
    {
        using var f = new Fixture();
        var (_, _, uplink, requestId, run) = await f.OpenUplinkAsync(ControlPreset);

        await LiveAsync(f, uplink, Meta(requestId, 1280, 720,
            capabilities: new PhoneScreenCapabilities { Control = true, Typing = true, Apps = true, Copy = true }));

        Assert.Equal((true, true, (string?)null), ControlOf(f.Service.State));
        Assert.False(run.IsCompleted);
        Assert.Null(uplink.ClosedWith);
    }

    [Fact]
    public async Task AnEndedSessionReportsNoControl()
    {
        using var f = new Fixture();
        var (_, _, uplink, requestId, _) = await f.OpenUplinkAsync(ControlPreset, ControlOn);
        await LiveAsync(f, uplink, Meta(requestId, 1280, 720));

        await f.Service.StopAsync("closed");

        Assert.Equal((false, false, (string?)null), ControlOf(f.Service.State));
    }

    // ─── Input: the gate and the pump (phase 2, A2-T4) ──────────────────────────

    private static PhoneScreenInput Tap(float x = 0.5f, float y = 0.5f) => new(PhoneScreenInputKinds.Tap, X: x, Y: y);

    private static PhoneScreenInput Scroll(float dy, float x = 0.5f, float y = 0.5f) => new(PhoneScreenInputKinds.Scroll, X: x, Y: y, Dy: dy);

    private static IReadOnlyList<PhoneScreenInputPayload> InputsSentOn(FakeUplinkSocket uplink) =>
        [.. uplink.SentOfType(MessageTypes.PhoneScreenInput).Select(m => m.PhoneScreenInput!)];

    /// <summary>A live, whole-screen session whose phone said <c>control</c> (and <c>typing</c>, unless told otherwise).</summary>
    private static async Task<(FakeUplinkSocket Uplink, string RequestId)> ControlledAsync(Fixture f, PhoneScreenCapabilities? capabilities = null)
    {
        var (_, _, uplink, requestId, _) = await f.OpenUplinkAsync(ControlPreset, capabilities ?? ControlOn);
        await LiveAsync(f, uplink, Meta(requestId, 1280, 720));
        return (uplink, requestId);
    }

    [Fact]
    public async Task InputIsRefusedUntilThePhoneSaysControlTrue()
    {
        using (var f = new Fixture())
        {
            var (control, _) = f.Connect(PhoneA);
            await f.Service.RequestAsync(PhoneA, ControlPreset, null, CancellationToken.None);
            Assert.Equal(PhoneScreenPhase.WaitingForPhone, f.Service.State.Phase);
            Assert.Equal(PhoneScreenInputResult.NotLive, f.Service.SendInput(Tap()));

            // Live before the response has said anything.
            var request = Fixture.RequestSentTo(control);
            Assert.True(f.Tokens.TryRedeem(PhoneA, request.StreamToken, out var requestId));
            var uplink = new FakeUplinkSocket();
            _ = f.Service.RunUplinkAsync(PhoneA, requestId, uplink, CancellationToken.None);
            await LiveAsync(f, uplink, Meta(requestId, 1280, 720));
            Assert.Equal(PhoneScreenInputResult.ControlOff, f.Service.SendInput(Tap()));

            Assert.True(f.Answer(PhoneA, request.RequestId, capabilities: ControlOff));
            Assert.Equal(PhoneScreenInputResult.ControlOff, f.Service.SendInput(Tap()));

            uplink.DeliverText(Meta(requestId, 1280, 720, capabilities: ControlOff));
            await Task.Delay(50);
            Assert.Equal(PhoneScreenInputResult.ControlOff, f.Service.SendInput(Tap()));

            // The first input the phone allows is the first on the wire.
            uplink.DeliverText(Meta(requestId, 1280, 720, capabilities: ControlOn));
            await WaitForAsync(() => f.Service.State.ControlAvailable, "control never came on");
            Assert.Equal(PhoneScreenInputResult.Queued, f.Service.SendInput(Tap(0.25f, 0.75f)));
            await WaitForAsync(() => InputsSentOn(uplink).Count == 1, "the allowed input was not sent");
            var sent = Assert.Single(InputsSentOn(uplink));
            Assert.Equal((1L, 0.25f, 0.75f), (sent.Seq, sent.X!.Value, sent.Y!.Value));
        }

        // Accepted with no capabilities at all: a phase 1 phone.
        using (var f = new Fixture())
        {
            var (_, _, uplink, requestId, _) = await f.OpenUplinkAsync(ControlPreset, capabilities: null);
            await LiveAsync(f, uplink, Meta(requestId, 1280, 720));

            Assert.Equal(PhoneScreenInputResult.ControlOff, f.Service.SendInput(Tap()));
            f.Service.RequestKeyframe();
            await WaitForAsync(() => uplink.SentOfType(MessageTypes.PhoneScreenKeyframe).Count == 1, "the keyframe was not sent");
            Assert.Empty(InputsSentOn(uplink));
        }
    }

    [Fact]
    public async Task AnAppScopedSessionRefusesControl()
    {
        using var f = new Fixture();
        var (_, _, uplink, requestId, _) = await f.OpenUplinkAsync(ControlPreset, ControlOn);
        await LiveAsync(f, uplink, Meta(requestId, 720, 1280, scope: PhoneScreenCapturedScopes.App, capabilities: ControlOn));

        Assert.Equal(PhoneScreenInputResult.AppScoped, f.Service.SendInput(Tap()));
        Assert.Equal(PhoneScreenInputResult.AppScoped, f.Service.SendInput(new PhoneScreenInput(PhoneScreenInputKinds.Global, KeyName: PhoneScreenGlobalKeys.Home)));

        f.Service.RequestKeyframe();
        await WaitForAsync(() => uplink.SentOfType(MessageTypes.PhoneScreenKeyframe).Count == 1, "the keyframe was not sent");
        Assert.Empty(InputsSentOn(uplink));
    }

    [Fact]
    public async Task InputStopsWhenAMetaTurnsControlOff()
    {
        using var f = new Fixture();
        var (uplink, requestId) = await ControlledAsync(f);
        Assert.Equal(PhoneScreenInputResult.Queued, f.Service.SendInput(Tap()));
        await WaitForAsync(() => InputsSentOn(uplink).Count == 1, "the first input was not sent");

        uplink.DeliverText(Meta(requestId, 1280, 720, capabilities: ControlOff));
        await WaitForAsync(() => !f.Service.State.ControlAvailable, "control never went off");

        Assert.Equal(PhoneScreenInputResult.ControlOff, f.Service.SendInput(Tap()));
        await Task.Delay(50);
        Assert.Single(InputsSentOn(uplink));
    }

    /// <summary>A controlled session whose uplink is stalled with a tap at x 0.1 in flight.</summary>
    private static async Task<(FakeUplinkSocket Uplink, string RequestId)> StalledAsync(Fixture f)
    {
        var (uplink, requestId) = await ControlledAsync(f);
        uplink.HoldSends();
        Assert.Equal(PhoneScreenInputResult.Queued, f.Service.SendInput(Tap(0.1f)));
        await WaitForAsync(() => uplink.HeldSends == 1, "the first input never reached the socket");
        return (uplink, requestId);
    }

    private static async Task ReleaseAndSettleAsync(Fixture f, FakeUplinkSocket uplink, int expected)
    {
        uplink.ReleaseSends();
        await WaitForAsync(() => InputsSentOn(uplink).Count >= expected && f.Service.InputQueueDepth == 0, "the queue did not settle");
        await Task.Delay(50);
    }

    [Fact]
    public async Task QueuedInputIsDiscardedWhenAMetaTurnsControlOff()
    {
        using var f = new Fixture();
        var (uplink, requestId) = await StalledAsync(f);
        Assert.Equal(PhoneScreenInputResult.Queued, f.Service.SendInput(Tap(0.2f)));

        uplink.DeliverText(Meta(requestId, 1280, 720, capabilities: ControlOff));
        await WaitForAsync(() => !f.Service.State.ControlAvailable, "control never went off");
        await ReleaseAndSettleAsync(f, uplink, 1);

        Assert.Equal([0.1f], InputsSentOn(uplink).Select(i => i.X!.Value));
    }

    [Fact]
    public async Task QueuedKeyIsDiscardedWhenAMetaTurnsTypingOff()
    {
        using var f = new Fixture();
        var (uplink, requestId) = await StalledAsync(f);
        Assert.Equal(PhoneScreenInputResult.Queued, f.Service.SendInput(new PhoneScreenInput(PhoneScreenInputKinds.Key, KeyName: PhoneScreenKeyNames.Enter)));
        Assert.Equal(PhoneScreenInputResult.Queued, f.Service.SendInput(new PhoneScreenInput(PhoneScreenInputKinds.Text, Text: "hi")));
        Assert.Equal(PhoneScreenInputResult.Queued, f.Service.SendInput(Tap(0.2f)));

        uplink.DeliverText(Meta(requestId, 1280, 720, capabilities: new PhoneScreenCapabilities { Control = true }));
        await WaitForAsync(() => !f.Service.State.TypingAvailable, "typing never went off");
        await ReleaseAndSettleAsync(f, uplink, 2);

        Assert.Equal([PhoneScreenInputKinds.Tap, PhoneScreenInputKinds.Tap], InputsSentOn(uplink).Select(i => i.Kind));
        Assert.Equal([1L, 2L], InputsSentOn(uplink).Select(i => i.Seq));
    }

    [Fact]
    public async Task QueuedInputIsDiscardedWhenTheShareBecomesOneApp()
    {
        using var f = new Fixture();
        var (uplink, requestId) = await StalledAsync(f);
        Assert.Equal(PhoneScreenInputResult.Queued, f.Service.SendInput(Tap(0.2f)));

        uplink.DeliverText(Meta(requestId, 1280, 720, scope: PhoneScreenCapturedScopes.App, capabilities: ControlOn));
        await WaitForAsync(
            () => f.Service.State.ControlBlockedReason == PhoneScreenControlBlockedReasons.AppScope, "the scope never changed");
        await ReleaseAndSettleAsync(f, uplink, 1);

        Assert.Equal([0.1f], InputsSentOn(uplink).Select(i => i.X!.Value));
    }

    [Fact]
    public async Task QueuedInputIsDiscardedWhenTheStreamRestarts()
    {
        using var f = new Fixture();
        var (uplink, requestId) = await StalledAsync(f);
        Assert.Equal(PhoneScreenInputResult.Queued, f.Service.SendInput(Tap(0.2f)));
        Assert.Equal(PhoneScreenInputResult.Queued, f.Service.SendInput(Scroll(1)));

        // A rotation: the queued input points at the old picture.
        uplink.DeliverText(Meta(requestId, 720, 1280, serial: 2));
        await WaitForAsync(() => f.Service.State.Width == 720, "the rotated meta was never read");

        // At the same point as the stale scroll, but it must not vanish into it.
        Assert.Equal(PhoneScreenInputResult.Queued, f.Service.SendInput(Scroll(2)));
        await ReleaseAndSettleAsync(f, uplink, 2);

        var sent = InputsSentOn(uplink);
        Assert.Equal(2, sent.Count);
        Assert.Equal((0.1f, 1L), (sent[0].X!.Value, sent[0].StreamSerial));
        Assert.Equal((PhoneScreenInputKinds.Scroll, 2f, 2L), (sent[1].Kind, sent[1].Dy!.Value, sent[1].StreamSerial));
    }

    [Fact]
    public async Task ASessionThatDidNotAskForControlRefusesInput()
    {
        using var f = new Fixture();
        var (_, _, uplink, requestId, _) = await f.OpenUplinkAsync(Preset, ControlOn);
        await LiveAsync(f, uplink, Meta(requestId, 1280, 720, capabilities: ControlOn));

        Assert.Equal(PhoneScreenInputResult.ControlOff, f.Service.SendInput(Tap()));

        f.Service.RequestKeyframe();
        await WaitForAsync(() => uplink.SentOfType(MessageTypes.PhoneScreenKeyframe).Count == 1, "the keyframe was not sent");
        Assert.Empty(InputsSentOn(uplink));
    }

    [Fact]
    public async Task AnExpiredInputFreesItsPlaceInTheQueue()
    {
        using var f = new Fixture();
        var (uplink, _) = await StalledAsync(f);
        for (var i = 0; i < PhoneScreenSessionService.InputQueueCapacity; i++)
        {
            f.Now += 17;
            Assert.Equal(PhoneScreenInputResult.Queued, f.Service.SendInput(Scroll(1, x: i / 100f)));
        }

        Assert.Equal(PhoneScreenInputResult.Busy, f.Service.SendInput(Tap(0.9f)));

        f.Now += PhoneScreenSessionService.InputMaxAgeMs + 1;
        Assert.Equal(PhoneScreenInputResult.Queued, f.Service.SendInput(Scroll(1, x: 0.31f)));
        Assert.Equal(1, f.Service.InputQueueDepth);
        await ReleaseAndSettleAsync(f, uplink, 2);

        Assert.Equal([0.1f, 0.31f], InputsSentOn(uplink).Select(i => i.X!.Value));
    }

    [Fact]
    public async Task AGoodbyeThatThrowsStillEndsThePump()
    {
        using var f = new Fixture();
        var (control, _) = f.Connect(PhoneA);
        await f.Service.RequestAsync(PhoneA, ControlPreset, null, CancellationToken.None);
        var request = Fixture.RequestSentTo(control);
        Assert.True(f.Answer(PhoneA, request.RequestId, capabilities: ControlOn));
        Assert.True(f.Tokens.TryRedeem(PhoneA, request.StreamToken, out var requestId));
        var uplink = new FakeUplinkSocket();
        _ = f.Service.RunUplinkAsync(PhoneA, requestId, uplink, CancellationToken.None);
        await LiveAsync(f, uplink, Meta(requestId, 1280, 720));
        uplink.HoldSends();
        Assert.Equal(PhoneScreenInputResult.Queued, f.Service.SendInput(Tap(0.1f)));
        await WaitForAsync(() => uplink.HeldSends == 1, "the first input never reached the socket");
        Assert.Equal(PhoneScreenInputResult.Queued, f.Service.SendInput(Tap(0.2f)));
        var pump = f.Service.InputPump;
        Assert.NotNull(pump);

        control.OnMessage = m =>
        {
            if (m.Type == MessageTypes.PhoneScreenStop) throw new IOException("The /ws socket broke mid-send.");
        };
        await Record.ExceptionAsync(() => f.Service.StopAsync("closed"));

        Assert.Equal((PhoneScreenPhase.Ended, 0), (f.Service.State.Phase, f.Service.InputQueueDepth));
        await pump.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(0, uplink.HeldSends);
    }

    /// <summary>The phone drops any uplink text frame over 16 KiB (contract: "Uplink text frame size").</summary>
    private const int PhoneMaxTextFrameBytes = 16 * 1024;

    private static string Cycle(string units, int length) =>
        string.Create(length, units, static (span, units) =>
        {
            for (var i = 0; i < span.Length; i++)
                span[i] = units[i % units.Length];
        });

    public static TheoryData<string, string> WorstCaseTexts() => new()
    {
        { "cjk", new string('一', PhoneScreenInputValidation.MaxTextLength) },
        { "emoji", Cycle("\U0001F600", PhoneScreenInputValidation.MaxTextLength) },
        { "escaped", Cycle("\"\\\n<&+", PhoneScreenInputValidation.MaxTextLength) },
    };

    [Theory]
    [MemberData(nameof(WorstCaseTexts))]
    public async Task AFullTextInputFitsThePhonesFrameLimit(string name, string text)
    {
        using var f = new Fixture();
        var (uplink, _) = await ControlledAsync(f);

        foreach (var piece in PhoneScreenInputValidation.SplitText(text))
            Assert.Equal(PhoneScreenInputResult.Queued, f.Service.SendInput(new PhoneScreenInput(PhoneScreenInputKinds.Text, Text: piece)));
        await WaitForAsync(() => string.Concat(InputsSentOn(uplink).Select(i => i.Text)) == text, $"the {name} text was not sent whole");

        var sizes = uplink.SentSizes;
        Assert.All(sizes, size => Assert.InRange(size, 1, PhoneMaxTextFrameBytes));
    }

    [Fact]
    public async Task AllAppsIsAGlobalThatNeedsNoTyping()
    {
        using var f = new Fixture();
        var (uplink, _) = await ControlledAsync(f, new PhoneScreenCapabilities { Control = true });

        Assert.Equal(PhoneScreenInputResult.Queued, f.Service.SendInput(new PhoneScreenInput(PhoneScreenInputKinds.Global, KeyName: PhoneScreenGlobalKeys.AllApps)));
        await WaitForAsync(() => InputsSentOn(uplink).Count == 1, "allApps was not sent");

        var sent = Assert.Single(InputsSentOn(uplink));
        Assert.Equal((PhoneScreenInputKinds.Global, "allApps"), (sent.Kind, sent.KeyName));
    }

    [Fact]
    public async Task KeyAndTextNeedTyping()
    {
        var enter = new PhoneScreenInput(PhoneScreenInputKinds.Key, KeyName: PhoneScreenKeyNames.Enter);
        var text = new PhoneScreenInput(PhoneScreenInputKinds.Text, Text: "hi");

        using (var f = new Fixture())
        {
            var (uplink, _) = await ControlledAsync(f, new PhoneScreenCapabilities { Control = true });

            Assert.Equal(PhoneScreenInputResult.TypingOff, f.Service.SendInput(enter));
            Assert.Equal(PhoneScreenInputResult.TypingOff, f.Service.SendInput(text));
            Assert.Equal(PhoneScreenInputResult.Queued, f.Service.SendInput(new PhoneScreenInput(PhoneScreenInputKinds.Global, KeyName: PhoneScreenGlobalKeys.Back)));
            await WaitForAsync(() => InputsSentOn(uplink).Count == 1, "the global key was not sent");
            Assert.Equal(PhoneScreenInputKinds.Global, Assert.Single(InputsSentOn(uplink)).Kind);
        }

        using (var f = new Fixture())
        {
            var (uplink, _) = await ControlledAsync(f);

            Assert.Equal(PhoneScreenInputResult.Queued, f.Service.SendInput(enter with { Meta = 2 }));
            Assert.Equal(PhoneScreenInputResult.Queued, f.Service.SendInput(text));
            Assert.Equal(PhoneScreenInputResult.Queued, f.Service.SendInput(Tap() with { Meta = 1 }));
            await WaitForAsync(() => InputsSentOn(uplink).Count == 3, "the typing was not sent");

            var sent = InputsSentOn(uplink);
            Assert.Equal((PhoneScreenKeyNames.Enter, (int?)2), (sent[0].KeyName, sent[0].Meta));
            Assert.Equal(("hi", (int?)null), (sent[1].Text, sent[1].Meta));

            // meta belongs to key alone; a tap carrying it would be refused by the phone.
            Assert.Null(sent[2].Meta);
        }
    }

    [Fact]
    public async Task SeqCountsUpFromOnePerSession()
    {
        using var f = new Fixture();
        var (control, _) = f.Connect(PhoneA);

        async Task<FakeUplinkSocket> LiveSessionAsync()
        {
            await f.Service.RequestAsync(PhoneA, ControlPreset, null, CancellationToken.None);
            var request = control.MessagesOfType(MessageTypes.PhoneScreenRequest)[^1].PhoneScreenRequest!;
            Assert.True(f.Answer(PhoneA, request.RequestId, capabilities: ControlOn));
            Assert.True(f.Tokens.TryRedeem(PhoneA, request.StreamToken, out var requestId));
            var uplink = new FakeUplinkSocket();
            _ = f.Service.RunUplinkAsync(PhoneA, requestId, uplink, CancellationToken.None);
            await LiveAsync(f, uplink, Meta(requestId, 1280, 720));
            return uplink;
        }

        var first = await LiveSessionAsync();
        for (var i = 0; i < 3; i++)
            Assert.Equal(PhoneScreenInputResult.Queued, f.Service.SendInput(Tap()));
        await WaitForAsync(() => InputsSentOn(first).Count == 3, "the first session's input was not sent");
        Assert.Equal([1L, 2L, 3L], InputsSentOn(first).Select(i => i.Seq));

        await f.Service.StopAsync("closed");
        var second = await LiveSessionAsync();
        Assert.Equal(PhoneScreenInputResult.Queued, f.Service.SendInput(Tap()));
        await WaitForAsync(() => InputsSentOn(second).Count == 1, "the second session's input was not sent");

        var sent = Assert.Single(InputsSentOn(second));
        Assert.Equal((1L, f.Service.State.SessionId), (sent.Seq, (string?)sent.SessionId));
    }

    [Fact]
    public async Task InputCarriesTheLatestStreamSerial()
    {
        using var f = new Fixture();
        var (uplink, requestId) = await ControlledAsync(f);
        Assert.Equal(PhoneScreenInputResult.Queued, f.Service.SendInput(Tap()));
        await WaitForAsync(() => InputsSentOn(uplink).Count == 1, "the first input was not sent");

        uplink.DeliverText(Meta(requestId, 720, 1280, serial: 2));
        await WaitForAsync(() => f.Service.State.Width == 720, "the rotated meta was never read");
        Assert.Equal(PhoneScreenInputResult.Queued, f.Service.SendInput(Tap()));
        await WaitForAsync(() => InputsSentOn(uplink).Count == 2, "the second input was not sent");

        Assert.Equal([1L, 2L], InputsSentOn(uplink).Select(i => i.StreamSerial));
        Assert.All(InputsSentOn(uplink), i => Assert.Equal(requestId, i.SessionId));
    }

    [Fact]
    public async Task InputKeepsItsOrderAroundAKeyframe()
    {
        using var f = new Fixture();
        var (uplink, _) = await ControlledAsync(f);
        uplink.HoldSends();

        Assert.Equal(PhoneScreenInputResult.Queued, f.Service.SendInput(Tap(0.1f)));
        await WaitForAsync(() => uplink.HeldSends == 1, "the first input never reached the socket");
        f.Service.RequestKeyframe();
        Assert.Equal(PhoneScreenInputResult.Queued, f.Service.SendInput(Tap(0.2f)));
        f.Service.Tune(10, 1000);
        Assert.Equal(PhoneScreenInputResult.Queued, f.Service.SendInput(Tap(0.3f)));

        // One writer at a time: the keyframe and tune wait at the serializer's gate behind the input in flight.
        await Task.Delay(50);
        Assert.Equal(1, uplink.HeldSends);

        uplink.ReleaseSends();
        await WaitForAsync(() => InputsSentOn(uplink).Count == 3 && uplink.Sent.Count == 5, "not everything was sent");

        Assert.Equal([0.1f, 0.2f, 0.3f], InputsSentOn(uplink).Select(i => i.X!.Value));
        Assert.Equal([1L, 2L, 3L], InputsSentOn(uplink).Select(i => i.Seq));
        Assert.Single(uplink.SentOfType(MessageTypes.PhoneScreenKeyframe));
        Assert.Single(uplink.SentOfType(MessageTypes.PhoneScreenTune));
    }

    [Fact]
    public async Task AStalledUplinkNeverQueuesPastTheCap()
    {
        using var f = new Fixture();
        var (uplink, _) = await ControlledAsync(f);
        uplink.HoldSends();
        Assert.Equal(PhoneScreenInputResult.Queued, f.Service.SendInput(Tap()));
        await WaitForAsync(() => uplink.HeldSends == 1, "the first input never reached the socket");

        var results = new List<PhoneScreenInputResult>();
        for (var i = 0; i < PhoneScreenSessionService.InputQueueCapacity + 8; i++)
        {
            // Slow enough that the rate limit never refuses; only the cap may.
            f.Now += 17;
            results.Add(f.Service.SendInput(Tap()));
        }

        Assert.Equal(PhoneScreenSessionService.InputQueueCapacity, results.Count(r => r == PhoneScreenInputResult.Queued));
        Assert.Equal(Enumerable.Repeat(PhoneScreenInputResult.Busy, 8), results.Skip(PhoneScreenSessionService.InputQueueCapacity));
        Assert.Equal(PhoneScreenSessionService.InputQueueCapacity, f.Service.InputQueueDepth);

        uplink.ReleaseSends();
        await WaitForAsync(() => InputsSentOn(uplink).Count == PhoneScreenSessionService.InputQueueCapacity + 1, "the queue did not drain");
        await Task.Delay(50);
        Assert.Equal(PhoneScreenSessionService.InputQueueCapacity + 1, InputsSentOn(uplink).Count);
    }

    [Fact]
    public async Task AStaleInputIsDiscardedNotDeliveredLate()
    {
        using var f = new Fixture();
        var (uplink, _) = await ControlledAsync(f);
        uplink.HoldSends();
        Assert.Equal(PhoneScreenInputResult.Queued, f.Service.SendInput(Tap(0.1f)));
        await WaitForAsync(() => uplink.HeldSends == 1, "the first input never reached the socket");
        Assert.Equal(PhoneScreenInputResult.Queued, f.Service.SendInput(Tap(0.2f)));

        f.Now += PhoneScreenSessionService.InputMaxAgeMs + 1;
        Assert.Equal(PhoneScreenInputResult.Queued, f.Service.SendInput(Tap(0.3f)));
        uplink.ReleaseSends();
        await WaitForAsync(() => InputsSentOn(uplink).Count == 2, "the fresh input was not sent");
        await Task.Delay(50);

        var sent = InputsSentOn(uplink);
        Assert.Equal([0.1f, 0.3f], sent.Select(i => i.X!.Value));
        Assert.Equal([1L, 2L], sent.Select(i => i.Seq));
    }

    [Fact]
    public async Task AWheelFloodMergesIntoOneScroll()
    {
        using var f = new Fixture();
        var (uplink, _) = await ControlledAsync(f);

        // Stalled: everything behind the scroll in flight merges into one.
        uplink.HoldSends();
        Assert.Equal(PhoneScreenInputResult.Queued, f.Service.SendInput(Scroll(1)));
        await WaitForAsync(() => uplink.HeldSends == 1, "the first scroll never reached the socket");
        for (var i = 0; i < 9; i++)
            Assert.Equal(PhoneScreenInputResult.Queued, f.Service.SendInput(Scroll(1)));
        Assert.Equal(1, f.Service.InputQueueDepth);
        uplink.ReleaseSends();
        await WaitForAsync(() => InputsSentOn(uplink).Count == 2, "the merged scroll was not sent");
        Assert.Equal([1f, 9f], InputsSentOn(uplink).Select(i => i.Dy!.Value));

        // Healthy: a burst inside one scroll interval of the last scroll waits for it and goes as one.
        for (var i = 0; i < 5; i++)
            Assert.Equal(PhoneScreenInputResult.Queued, f.Service.SendInput(Scroll(-1)));
        await WaitForAsync(() => InputsSentOn(uplink).Count == 3, "the burst was not sent");
        await Task.Delay(PhoneScreenSessionService.ScrollIntervalMs * 2);

        Assert.Equal([1f, 9f, -5f], InputsSentOn(uplink).Select(i => i.Dy!.Value));
    }

    [Fact]
    public async Task AWheelFloodNeverMergesPastTheDetentLimitOrAcrossPoints()
    {
        using var f = new Fixture();
        var (uplink, _) = await ControlledAsync(f);
        uplink.HoldSends();
        Assert.Equal(PhoneScreenInputResult.Queued, f.Service.SendInput(Tap()));
        await WaitForAsync(() => uplink.HeldSends == 1, "the tap never reached the socket");

        for (var i = 0; i < 12; i++)
            Assert.Equal(PhoneScreenInputResult.Queued, f.Service.SendInput(Scroll(1)));
        Assert.Equal(PhoneScreenInputResult.Queued, f.Service.SendInput(Scroll(1, x: 0.25f)));
        uplink.ReleaseSends();
        await WaitForAsync(() => InputsSentOn(uplink).Count == 4, "the scrolls were not sent");

        var scrolls = InputsSentOn(uplink).Skip(1).ToList();
        Assert.Equal([10f, 2f, 1f], scrolls.Select(i => i.Dy!.Value));
        Assert.Equal([0.5f, 0.5f, 0.25f], scrolls.Select(i => i.X!.Value));
    }

    [Fact]
    public async Task TapsPastTheBurstAreThrottled()
    {
        using var f = new Fixture();
        var (uplink, _) = await ControlledAsync(f);

        var results = Enumerable.Range(0, 21).Select(_ => f.Service.SendInput(Tap())).ToList();
        Assert.Equal(Enumerable.Repeat(PhoneScreenInputResult.Queued, 20), results.Take(20));
        Assert.Equal(PhoneScreenInputResult.Throttled, results[20]);

        // 60 a second: one more token after a sixtieth of a second.
        f.Now += 17;
        Assert.Equal(PhoneScreenInputResult.Queued, f.Service.SendInput(Tap()));
        Assert.Equal(PhoneScreenInputResult.Throttled, f.Service.SendInput(Tap()));
        await WaitForAsync(() => InputsSentOn(uplink).Count == 21, "the allowed taps were not sent");
    }

    // ─── Live touch (RemEx-lycq5.18) ──────────────────────────────────────────────

    private static PhoneScreenInput Touch(string phase, float x = 0.5f, float y = 0.5f) =>
        new(PhoneScreenInputKinds.Touch, X: x, Y: y, Phase: phase);

    [Fact]
    public async Task ATouchMoveReplacesAQueuedMoveAtTheTail()
    {
        using var f = new Fixture();
        var (uplink, _) = await ControlledAsync(f);
        uplink.HoldSends();
        Assert.Equal(PhoneScreenInputResult.Queued, f.Service.SendInput(Touch(PhoneScreenTouchPhases.Down, 0.1f)));
        await WaitForAsync(() => uplink.HeldSends == 1, "the down never reached the socket");

        for (var i = 2; i <= 6; i++)
            Assert.Equal(PhoneScreenInputResult.Queued, f.Service.SendInput(Touch(PhoneScreenTouchPhases.Move, i / 10f)));
        Assert.Equal(1, f.Service.InputQueueDepth);

        Assert.Equal(PhoneScreenInputResult.Queued, f.Service.SendInput(Tap(0.9f)));
        Assert.Equal(PhoneScreenInputResult.Queued, f.Service.SendInput(Touch(PhoneScreenTouchPhases.Move, 0.7f)));
        Assert.Equal(3, f.Service.InputQueueDepth);

        uplink.ReleaseSends();
        await WaitForAsync(() => InputsSentOn(uplink).Count == 4, "the touch was not sent");
        var sent = InputsSentOn(uplink);
        Assert.Equal(
            [(PhoneScreenInputKinds.Touch, PhoneScreenTouchPhases.Down, 0.1f), (PhoneScreenInputKinds.Touch, PhoneScreenTouchPhases.Move, 0.6f),
             (PhoneScreenInputKinds.Tap, null, 0.9f), (PhoneScreenInputKinds.Touch, PhoneScreenTouchPhases.Move, 0.7f)],
            sent.Select(i => (i.Kind, i.Phase, i.X!.Value)));
        Assert.Equal([1L, 2L, 3L, 4L], sent.Select(i => i.Seq));
    }

    [Fact]
    public async Task ALiftIsNeverThrottled()
    {
        using var f = new Fixture();
        var (uplink, _) = await ControlledAsync(f);
        Assert.Equal(PhoneScreenInputResult.Queued, f.Service.SendInput(Touch(PhoneScreenTouchPhases.Down)));
        while (f.Service.SendInput(Touch(PhoneScreenTouchPhases.Move, 0.25f)) == PhoneScreenInputResult.Queued
               && f.Service.SendInput(Tap()) == PhoneScreenInputResult.Queued)
        {
        }

        Assert.Equal(PhoneScreenInputResult.Throttled, f.Service.SendInput(Touch(PhoneScreenTouchPhases.Down)));
        Assert.Equal(PhoneScreenInputResult.Queued, f.Service.SendInput(Touch(PhoneScreenTouchPhases.Up)));
        await WaitForAsync(() => InputsSentOn(uplink).LastOrDefault()?.Phase == PhoneScreenTouchPhases.Up, "the up was not sent");

        Assert.Equal(PhoneScreenInputResult.Queued, f.Service.SendInput(Touch(PhoneScreenTouchPhases.Cancel)));
        await WaitForAsync(() => InputsSentOn(uplink).LastOrDefault()?.Phase == PhoneScreenTouchPhases.Cancel, "the cancel was not sent");
    }

    [Fact]
    public async Task ALiftInAFullQueueEvictsTheOldestMove()
    {
        using var f = new Fixture();
        var (uplink, _) = await ControlledAsync(f);
        uplink.HoldSends();
        Assert.Equal(PhoneScreenInputResult.Queued, f.Service.SendInput(Touch(PhoneScreenTouchPhases.Down)));
        await WaitForAsync(() => uplink.HeldSends == 1, "the down never reached the socket");

        for (var i = 1; i < PhoneScreenSessionService.InputQueueCapacity; i++)
        {
            f.Now += 17;
            if (i == 10)
                Assert.Equal(PhoneScreenInputResult.Queued, f.Service.SendInput(Touch(PhoneScreenTouchPhases.Move, 0.2f)));
            Assert.Equal(PhoneScreenInputResult.Queued, f.Service.SendInput(Tap(i / 100f)));
        }

        f.Now += 17;
        Assert.Equal(PhoneScreenInputResult.Busy, f.Service.SendInput(Tap()));
        Assert.Equal(PhoneScreenInputResult.Busy, f.Service.SendInput(Touch(PhoneScreenTouchPhases.Down)));
        Assert.Equal(PhoneScreenInputResult.Queued, f.Service.SendInput(Touch(PhoneScreenTouchPhases.Up, 0.3f)));
        Assert.Equal(PhoneScreenSessionService.InputQueueCapacity, f.Service.InputQueueDepth);

        await ReleaseAndSettleAsync(f, uplink, PhoneScreenSessionService.InputQueueCapacity + 1);
        var sent = InputsSentOn(uplink);
        Assert.Equal(PhoneScreenSessionService.InputQueueCapacity + 1, sent.Count);
        Assert.DoesNotContain(sent, i => i.Phase == PhoneScreenTouchPhases.Move);
        Assert.Equal(PhoneScreenSessionService.InputQueueCapacity - 1, sent.Count(i => i.Kind == PhoneScreenInputKinds.Tap));
        Assert.Equal((PhoneScreenTouchPhases.Up, 0.3f), (sent[^1].Phase, sent[^1].X!.Value));
    }

    [Fact]
    public async Task ALiftInAFullQueueWithNoMoveDropsTheOldestDown()
    {
        using var f = new Fixture();
        var (uplink, _) = await StalledAsync(f);
        for (var i = 1; i < PhoneScreenSessionService.InputQueueCapacity; i++)
        {
            f.Now += 17;
            if (i == 10)
                Assert.Equal(PhoneScreenInputResult.Queued, f.Service.SendInput(Touch(PhoneScreenTouchPhases.Down, 0.2f)));
            Assert.Equal(PhoneScreenInputResult.Queued, f.Service.SendInput(Tap(0.5f)));
        }

        Assert.Equal(PhoneScreenInputResult.Queued, f.Service.SendInput(Touch(PhoneScreenTouchPhases.Cancel)));
        Assert.Equal(PhoneScreenSessionService.InputQueueCapacity, f.Service.InputQueueDepth);

        await ReleaseAndSettleAsync(f, uplink, PhoneScreenSessionService.InputQueueCapacity + 1);
        var sent = InputsSentOn(uplink);
        Assert.Equal(PhoneScreenSessionService.InputQueueCapacity + 1, sent.Count);
        Assert.Equal(PhoneScreenSessionService.InputQueueCapacity, sent.Count(i => i.Kind == PhoneScreenInputKinds.Tap));
        Assert.Equal(PhoneScreenTouchPhases.Cancel, sent[^1].Phase);
    }

    [Fact]
    public async Task ALiftNeverDropsAnInputAlreadyQueuedAndGoesOneOverTheCap()
    {
        using var f = new Fixture();
        var (uplink, _) = await StalledAsync(f);
        for (var i = 0; i < PhoneScreenSessionService.InputQueueCapacity; i++)
        {
            f.Now += 17;
            Assert.Equal(PhoneScreenInputResult.Queued, f.Service.SendInput(Tap(0.5f)));
        }

        Assert.Equal(PhoneScreenInputResult.Queued, f.Service.SendInput(Touch(PhoneScreenTouchPhases.Cancel)));
        Assert.Equal(PhoneScreenSessionService.InputQueueCapacity + 1, f.Service.InputQueueDepth);

        // Nothing can join behind it: another lift is a no-op, anything else finds the queue full.
        f.Now += 17;
        Assert.Equal(PhoneScreenInputResult.Queued, f.Service.SendInput(Touch(PhoneScreenTouchPhases.Up)));
        Assert.Equal(PhoneScreenInputResult.Busy, f.Service.SendInput(Touch(PhoneScreenTouchPhases.Down)));
        Assert.Equal(PhoneScreenInputResult.Busy, f.Service.SendInput(Tap()));
        Assert.Equal(PhoneScreenSessionService.InputQueueCapacity + 1, f.Service.InputQueueDepth);

        await ReleaseAndSettleAsync(f, uplink, PhoneScreenSessionService.InputQueueCapacity + 2);
        var sent = InputsSentOn(uplink);
        Assert.Equal(PhoneScreenSessionService.InputQueueCapacity + 2, sent.Count);
        Assert.Equal(PhoneScreenSessionService.InputQueueCapacity + 1, sent.Count(i => i.Kind == PhoneScreenInputKinds.Tap));
        Assert.Equal(PhoneScreenTouchPhases.Cancel, sent[^1].Phase);
    }

    [Fact]
    public async Task AQueuedLiftIsDiscardedWhenAMetaTurnsControlOff()
    {
        using var f = new Fixture();
        var (uplink, requestId) = await StalledAsync(f);
        Assert.Equal(PhoneScreenInputResult.Queued, f.Service.SendInput(Touch(PhoneScreenTouchPhases.Up)));

        uplink.DeliverText(Meta(requestId, 1280, 720, capabilities: ControlOff));
        await WaitForAsync(() => !f.Service.State.ControlAvailable, "control never went off");
        await ReleaseAndSettleAsync(f, uplink, 1);

        Assert.Equal([PhoneScreenInputKinds.Tap], InputsSentOn(uplink).Select(i => i.Kind));
    }

    [Fact]
    public async Task AQueuedLiftIsDiscardedWhenTheStreamRestarts()
    {
        using var f = new Fixture();
        var (uplink, requestId) = await StalledAsync(f);
        Assert.Equal(PhoneScreenInputResult.Queued, f.Service.SendInput(Touch(PhoneScreenTouchPhases.Cancel)));

        uplink.DeliverText(Meta(requestId, 720, 1280, serial: 2));
        await WaitForAsync(() => f.Service.State.Width == 720, "the rotated meta was never read");
        await ReleaseAndSettleAsync(f, uplink, 1);

        Assert.Equal([PhoneScreenInputKinds.Tap], InputsSentOn(uplink).Select(i => i.Kind));
    }

    [Fact]
    public async Task AMoveNeverMergesIntoAMoveFromAnotherStream()
    {
        using var f = new Fixture();
        var (uplink, requestId) = await StalledAsync(f);
        Assert.Equal(PhoneScreenInputResult.Queued, f.Service.SendInput(Touch(PhoneScreenTouchPhases.Move, 0.2f)));

        uplink.DeliverText(Meta(requestId, 720, 1280, serial: 2));
        await WaitForAsync(() => f.Service.State.Width == 720, "the rotated meta was never read");
        Assert.Equal(PhoneScreenInputResult.Queued, f.Service.SendInput(Touch(PhoneScreenTouchPhases.Move, 0.3f)));
        Assert.Equal(2, f.Service.InputQueueDepth);

        await ReleaseAndSettleAsync(f, uplink, 2);
        var sent = InputsSentOn(uplink);
        Assert.Equal((PhoneScreenTouchPhases.Move, 0.3f, 2L), (sent[^1].Phase, sent[^1].X!.Value, sent[^1].StreamSerial));
        Assert.Equal(2, sent.Count);
    }

    [Fact]
    public async Task AQueuedLiftIsNeverTooOldToSend()
    {
        using var f = new Fixture();
        var (uplink, _) = await ControlledAsync(f);
        uplink.HoldSends();
        Assert.Equal(PhoneScreenInputResult.Queued, f.Service.SendInput(Touch(PhoneScreenTouchPhases.Down)));
        await WaitForAsync(() => uplink.HeldSends == 1, "the down never reached the socket");
        Assert.Equal(PhoneScreenInputResult.Queued, f.Service.SendInput(Touch(PhoneScreenTouchPhases.Move, 0.25f)));
        Assert.Equal(PhoneScreenInputResult.Queued, f.Service.SendInput(Touch(PhoneScreenTouchPhases.Up, 0.25f)));

        f.Now += PhoneScreenSessionService.InputMaxAgeMs + 1;
        Assert.Equal(PhoneScreenInputResult.Queued, f.Service.SendInput(Tap(0.9f)));
        uplink.ReleaseSends();
        await WaitForAsync(() => InputsSentOn(uplink).Count == 3, "the up was not sent");
        await Task.Delay(50);

        Assert.Equal(
            [PhoneScreenTouchPhases.Down, PhoneScreenTouchPhases.Up, null],
            InputsSentOn(uplink).Select(i => i.Phase));
    }

    [Fact]
    public async Task ASecondLiftInARowIsNotQueued()
    {
        using var f = new Fixture();
        var (uplink, _) = await ControlledAsync(f);
        uplink.HoldSends();
        Assert.Equal(PhoneScreenInputResult.Queued, f.Service.SendInput(Tap()));
        await WaitForAsync(() => uplink.HeldSends == 1, "the tap never reached the socket");

        Assert.Equal(PhoneScreenInputResult.Queued, f.Service.SendInput(Touch(PhoneScreenTouchPhases.Up)));
        Assert.Equal(PhoneScreenInputResult.Queued, f.Service.SendInput(Touch(PhoneScreenTouchPhases.Cancel)));
        Assert.Equal(1, f.Service.InputQueueDepth);
    }

    [Fact]
    public async Task ATouchIsGatedLikeATap()
    {
        using var f = new Fixture();
        var (uplink, requestId) = await ControlledAsync(f, new PhoneScreenCapabilities { Control = true, Typing = false });
        Assert.Equal(PhoneScreenInputResult.Queued, f.Service.SendInput(Touch(PhoneScreenTouchPhases.Down)));
        Assert.Equal(PhoneScreenInputResult.Invalid, f.Service.SendInput(Touch("press")));
        Assert.Equal(PhoneScreenInputResult.Invalid, f.Service.SendInput(new PhoneScreenInput(PhoneScreenInputKinds.Tap, 0.5f, 0.5f, Phase: PhoneScreenTouchPhases.Down)));

        uplink.DeliverText(Meta(requestId, 1280, 720, capabilities: ControlOff));
        await WaitForAsync(() => !f.Service.State.ControlAvailable, "control never turned off");
        Assert.Equal(PhoneScreenInputResult.ControlOff, f.Service.SendInput(Touch(PhoneScreenTouchPhases.Cancel)));
    }

    [Fact]
    public async Task AnInvalidInputIsNeverSent()
    {
        using var f = new Fixture();
        var (uplink, requestId) = await ControlledAsync(f);

        PhoneScreenInput[] invalid =
        [
            null!,
            new("teleport", X: 0.5f, Y: 0.5f),
            new(PhoneScreenInputKinds.Tap, X: float.NaN, Y: 0.5f),
            new(PhoneScreenInputKinds.Tap, X: 0.5f),
            new(PhoneScreenInputKinds.Tap, X: 0.5f, Y: 0.5f, Text: "x"),
            new(PhoneScreenInputKinds.Swipe, X: 0.1f, Y: 0.1f, X2: 0.9f, Y2: 0.9f),
            new(PhoneScreenInputKinds.Scroll, X: 0.5f, Y: 0.5f, Dy: 0f),
            new(PhoneScreenInputKinds.Pinch, X: 0.5f, Y: 0.5f, Scale: 1f),
            new(PhoneScreenInputKinds.Global, KeyName: "power"),
            new(PhoneScreenInputKinds.Key, KeyName: PhoneScreenKeyNames.Enter, Meta: 8),
            new(PhoneScreenInputKinds.Text, Text: "a\u0007b"),
            new(PhoneScreenInputKinds.Text, Text: string.Empty),
        ];
        foreach (var input in invalid)
            Assert.Equal(PhoneScreenInputResult.Invalid, f.Service.SendInput(input));

        // Out of range but finite clamps to the edge.
        Assert.Equal(PhoneScreenInputResult.Queued, f.Service.SendInput(Tap(1.5f, -0.5f)));
        await WaitForAsync(() => InputsSentOn(uplink).Count == 1, "the valid input was not sent");
        await Task.Delay(50);

        var sent = Assert.Single(InputsSentOn(uplink));
        Assert.Equal((requestId, 1L, 1f, 0f), (sent.SessionId, sent.Seq, sent.X!.Value, sent.Y!.Value));
        Assert.True(PhoneScreenInputValidation.TryNormalize(sent, out _, out var error), error);
    }

    [Fact]
    public async Task EndingTheSessionEmptiesTheQueue()
    {
        using var f = new Fixture();
        var (uplink, _) = await ControlledAsync(f);
        uplink.HoldSends();
        Assert.Equal(PhoneScreenInputResult.Queued, f.Service.SendInput(Tap(0.1f)));
        await WaitForAsync(() => uplink.HeldSends == 1, "the first input never reached the socket");
        Assert.Equal(PhoneScreenInputResult.Queued, f.Service.SendInput(Tap(0.2f)));
        Assert.Equal(PhoneScreenInputResult.Queued, f.Service.SendInput(Tap(0.3f)));
        var pump = f.Service.InputPump;
        Assert.NotNull(pump);
        Assert.Equal(2, f.Service.InputQueueDepth);

        await f.Service.StopAsync("closed");

        Assert.Equal(0, f.Service.InputQueueDepth);
        await pump.WaitAsync(TimeSpan.FromSeconds(5));
        uplink.ReleaseSends();
        Assert.Equal(PhoneScreenInputResult.NotLive, f.Service.SendInput(Tap()));
        await Task.Delay(50);
        Assert.Empty(InputsSentOn(uplink));
    }

    [Fact]
    public void OnlyTheSessionServiceBuildsAnInputMessage()
    {
        var root = RepoRoot();
        var builder = new Regex(
            @"MessageTypes\.PhoneScreenInput\b|new\s+(?:Remex\.Core\.Messages\.PhoneScreen\.)?PhoneScreenInputPayload\b|\bPhoneScreenInput\s*=[^=]");
        var builders = new[] { "remex.agent", "remex.desktop" }
            .SelectMany(project => Directory.EnumerateFiles(Path.Combine(root, project), "*.cs", SearchOption.AllDirectories))
            .Where(path => !path.Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar).Any(part => part is "obj" or "bin"))
            .Where(path => builder.IsMatch(File.ReadAllText(path)))
            .Select(path => Path.GetRelativePath(root, path).Replace('\\', '/'))
            .ToList();

        // Anti-vacuity: the scan must find the one place that does build it.
        Assert.Contains("remex.agent/Services/PhoneScreen/PhoneScreenSessionService.cs", builders);
        Assert.Equal(["remex.agent/Services/PhoneScreen/PhoneScreenSessionService.cs"], builders);
    }

    private static string RepoRoot([CallerFilePath] string thisSourceFile = "")
        => Path.GetFullPath(Path.Combine(Path.GetDirectoryName(thisSourceFile)!, ".."));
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
    private readonly List<int> _sentSizes = [];
    private readonly List<byte> _pending = [];
    private (byte[] Bytes, WebSocketMessageType Type)? _current;
    private int _offset;
    private WebSocketState _state = WebSocketState.Open;
    private TaskCompletionSource? _hold;
    private int _heldSends;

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

    /// <summary>Every message the PC sent, in the order it reached the socket.</summary>
    public IReadOnlyList<RemexMessage> Sent
    {
        get { lock (_gate) return [.. _sent]; }
    }

    /// <summary>Sends the PC starts from now on wait, as on a stalled network, until <see cref="ReleaseSends"/>.</summary>
    public void HoldSends()
    {
        lock (_gate) _hold ??= new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
    }

    public void ReleaseSends()
    {
        TaskCompletionSource? hold;
        lock (_gate)
        {
            hold = _hold;
            _hold = null;
        }

        hold?.TrySetResult();
    }

    /// <summary>Sends waiting on <see cref="HoldSends"/> right now.</summary>
    public int HeldSends => Volatile.Read(ref _heldSends);

    public override async Task SendAsync(ArraySegment<byte> buffer, WebSocketMessageType type, bool end, CancellationToken ct)
    {
        Task? hold;
        lock (_gate) hold = _hold?.Task;
        if (hold is not null)
        {
            Interlocked.Increment(ref _heldSends);
            try
            {
                await hold.WaitAsync(ct);
            }
            finally
            {
                Interlocked.Decrement(ref _heldSends);
            }
        }

        lock (_gate)
        {
            _pending.AddRange(buffer.AsSpan().ToArray());
            if (end)
            {
                if (MessageSerializer.Deserialize(_pending.ToArray()) is { } message)
                {
                    _sent.Add(message);
                    _sentSizes.Add(_pending.Count);
                }

                _pending.Clear();
            }
        }
    }

    /// <summary>The UTF-8 size of each message in <see cref="Sent"/>, as it went over the socket.</summary>
    public IReadOnlyList<int> SentSizes
    {
        get { lock (_gate) return [.. _sentSizes]; }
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

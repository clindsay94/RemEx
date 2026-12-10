using Microsoft.Extensions.Logging.Abstractions;
using Remex.Agent.Services.PhoneScreen;
using Remex.Core.Messages;
using Remex.Core.Messages.PhoneScreen;

namespace Remex.Agent.Tests;

/// <summary>
/// The phone-screen messages on <c>/ws</c> (RemEx-lycq5, spec §3.3): a request goes only to a proven
/// phone, and a reply counts only from a proven, non-loopback, still-paired phone that was asked.
/// </summary>
public sealed class PhoneScreenRelayTests
{
    private const string PhoneA = "phone-a";
    private const string PhoneB = "phone-b";
    private const string Token = "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA";

    private static PhoneScreenRequestPayload Request(string requestId) => new()
    {
        RequestId = requestId,
        StreamToken = Token,
        PcName = "Desk",
        MaxFps = 30,
        MaxLongEdge = 1280,
        BitrateKbps = 4000,
    };

    private static RemexMessage Response(string requestId, bool accepted = true, string? reason = null) => new()
    {
        Type = MessageTypes.PhoneScreenResponse,
        PhoneScreenResponse = new PhoneScreenResponsePayload { RequestId = requestId, Accepted = accepted, Reason = reason },
    };

    private static RemexMessage State(string sessionId, string state = PhoneScreenStates.Started) => new()
    {
        Type = MessageTypes.PhoneScreenState,
        PhoneScreenState = new PhoneScreenStatePayload { SessionId = sessionId, State = state },
    };

    private static RemexMessage Offer(string? offerId) => new()
    {
        Type = MessageTypes.PhoneScreenOffer,
        PhoneScreenOffer = offerId is null ? null : new PhoneScreenOfferPayload { OfferId = offerId },
    };

    private sealed class Fixture : IDisposable
    {
        public long Now;

        public Fixture()
        {
            Relay = new PhoneScreenRelay(NullLogger<PhoneScreenRelay>.Instance, Kit.Paired, Kit.Sessions, () => Now);
            Relay.ResponseReceived += (id, r) => Responses.Add((id, r));
            Relay.StateReceived += (id, s) => States.Add((id, s));
            Relay.OfferReceived += (id, o) => Offers.Add((id, o));
        }

        public PhoneRelayTestKit Kit { get; } = new();
        public PhoneScreenRelay Relay { get; }
        public List<(string ClientId, PhoneScreenResponsePayload Payload)> Responses { get; } = [];
        public List<(string ClientId, PhoneScreenStatePayload Payload)> States { get; } = [];
        public List<(string ClientId, PhoneScreenOfferPayload Payload)> Offers { get; } = [];

        public void Dispose() => Kit.Dispose();
    }

    [Fact]
    public async Task ARequestReachesAProvenPhoneWithoutAClientId()
    {
        using var f = new Fixture();
        var (socket, _) = f.Kit.ConnectProvenPhone(PhoneA);

        Assert.True(await f.Relay.SendRequestAsync(PhoneA, Request("req-1"), CancellationToken.None));

        var sent = Assert.Single(socket.MessagesOfType(MessageTypes.PhoneScreenRequest));
        Assert.Equal("req-1", sent.PhoneScreenRequest!.RequestId);
        Assert.Null(sent.ClientId);
    }

    [Fact]
    public async Task ARequestIsNotSentToAnUnprovenSession()
    {
        using var f = new Fixture();
        f.Kit.Paired.RegisterClient(PhoneA, new byte[32]);
        var unproven = new FakePhoneSocket();
        using var session = f.Kit.Sessions.Register("192.168.1.50", unproven);
        f.Kit.Sessions.Identify(session, PhoneA, null);
        f.Kit.Sessions.MarkAuthenticated(session, identityProven: false);
        var loopback = f.Kit.ConnectLoopbackClaiming(PhoneA);

        Assert.False(await f.Relay.SendRequestAsync(PhoneA, Request("req-1"), CancellationToken.None));
        Assert.False(await f.Relay.SendStopAsync(PhoneA, "req-1", CancellationToken.None));

        Assert.Empty(unproven.Messages);
        Assert.Empty(loopback.Messages);
    }

    [Fact]
    public async Task ARequestIsNotSentToAnUnpairedPhone()
    {
        using var f = new Fixture();
        var (socket, _) = f.Kit.ConnectProvenPhone(PhoneA, paired: false);

        Assert.False(await f.Relay.SendRequestAsync(PhoneA, Request("req-1"), CancellationToken.None));
        Assert.Empty(socket.Messages);
    }

    [Fact]
    public async Task AMalformedRequestIsRefusedBeforeTheWire()
    {
        using var f = new Fixture();
        var (socket, _) = f.Kit.ConnectProvenPhone(PhoneA);

        await Assert.ThrowsAsync<ArgumentException>(() =>
            f.Relay.SendRequestAsync(PhoneA, Request("req-1") with { StreamToken = "short" }, CancellationToken.None));
        await Assert.ThrowsAsync<ArgumentException>(() =>
            f.Relay.SendRequestAsync(PhoneA, Request("bad id"), CancellationToken.None));
        Assert.Empty(socket.Messages);
    }

    [Fact]
    public async Task AReplyFromTheAskedPhoneIsDelivered()
    {
        using var f = new Fixture();
        f.Kit.ConnectProvenPhone(PhoneA);
        await f.Relay.SendRequestAsync(PhoneA, Request("req-1"), CancellationToken.None);

        Assert.True(f.Relay.TryDeliverReply(PhoneA, identityProven: true, isLoopback: false, Response("req-1")));
        Assert.True(f.Relay.TryDeliverReply(PhoneA, identityProven: true, isLoopback: false, State("req-1")));

        var (clientId, response) = Assert.Single(f.Responses);
        Assert.Equal(PhoneA, clientId);
        Assert.True(response.Accepted);
        Assert.Equal(PhoneA, Assert.Single(f.States).ClientId);
    }

    [Fact]
    public async Task AReplyFromAnUnprovenSessionIsDropped()
    {
        using var f = new Fixture();
        f.Kit.ConnectProvenPhone(PhoneA);
        await f.Relay.SendRequestAsync(PhoneA, Request("req-1"), CancellationToken.None);

        Assert.False(f.Relay.TryDeliverReply(PhoneA, identityProven: false, isLoopback: false, Response("req-1")));
        Assert.False(f.Relay.TryDeliverReply(PhoneA, identityProven: false, isLoopback: false, Offer("offer-1")));

        Assert.Empty(f.Responses);
        Assert.Empty(f.Offers);
    }

    [Fact]
    public async Task AReplyFromLoopbackIsDropped()
    {
        using var f = new Fixture();
        f.Kit.ConnectProvenPhone(PhoneA);
        await f.Relay.SendRequestAsync(PhoneA, Request("req-1"), CancellationToken.None);

        Assert.False(f.Relay.TryDeliverReply(PhoneA, identityProven: true, isLoopback: true, Response("req-1")));
        Assert.False(f.Relay.TryDeliverReply(PhoneA, identityProven: true, isLoopback: true, Offer("offer-1")));

        Assert.Empty(f.Responses);
        Assert.Empty(f.Offers);
    }

    [Fact]
    public async Task AReplyFromAnUnpairedPhoneIsDropped()
    {
        using var f = new Fixture();
        f.Kit.ConnectProvenPhone(PhoneA);
        await f.Relay.SendRequestAsync(PhoneA, Request("req-1"), CancellationToken.None);

        f.Kit.Paired.UnregisterClient(PhoneA);

        Assert.False(f.Relay.TryDeliverReply(PhoneA, identityProven: true, isLoopback: false, Response("req-1")));
        Assert.False(f.Relay.TryDeliverReply(PhoneA, identityProven: true, isLoopback: false, Offer("offer-1")));
        Assert.Empty(f.Responses);
        Assert.Empty(f.Offers);
    }

    [Fact]
    public async Task AReplyToAnotherPhonesRequestIsDropped()
    {
        using var f = new Fixture();
        f.Kit.ConnectProvenPhone(PhoneA);
        f.Kit.ConnectProvenPhone(PhoneB);
        await f.Relay.SendRequestAsync(PhoneA, Request("req-1"), CancellationToken.None);

        Assert.False(f.Relay.TryDeliverReply(PhoneB, identityProven: true, isLoopback: false, Response("req-1")));
        Assert.False(f.Relay.TryDeliverReply(PhoneB, identityProven: true, isLoopback: false, State("req-1")));
        Assert.Empty(f.Responses);
        Assert.Empty(f.States);

        // Phone B's attempt spent nothing: the phone that was asked can still answer.
        Assert.True(f.Relay.TryDeliverReply(PhoneA, identityProven: true, isLoopback: false, Response("req-1")));
    }

    [Fact]
    public async Task AStateForAnUnknownSessionIsDropped()
    {
        using var f = new Fixture();
        f.Kit.ConnectProvenPhone(PhoneA);
        await f.Relay.SendRequestAsync(PhoneA, Request("req-1"), CancellationToken.None);

        Assert.False(f.Relay.TryDeliverReply(PhoneA, identityProven: true, isLoopback: false, State("req-2")));
        Assert.False(f.Relay.TryDeliverReply(PhoneA, identityProven: true, isLoopback: false, Response("req-2")));
        Assert.Empty(f.States);
        Assert.Empty(f.Responses);
    }

    [Fact]
    public async Task ADeclineEndsTheRequestSoNothingFurtherCounts()
    {
        using var f = new Fixture();
        f.Kit.ConnectProvenPhone(PhoneA);
        await f.Relay.SendRequestAsync(PhoneA, Request("req-1"), CancellationToken.None);

        Assert.True(f.Relay.TryDeliverReply(PhoneA, true, false, Response("req-1", accepted: false, reason: "declined")));
        Assert.False(f.Relay.TryDeliverReply(PhoneA, true, false, Response("req-1")));
        Assert.False(f.Relay.TryDeliverReply(PhoneA, true, false, State("req-1")));
        Assert.Single(f.Responses);
    }

    [Fact]
    public async Task AStoppedStateEndsTheSession()
    {
        using var f = new Fixture();
        f.Kit.ConnectProvenPhone(PhoneA);
        await f.Relay.SendRequestAsync(PhoneA, Request("req-1"), CancellationToken.None);
        f.Relay.TryDeliverReply(PhoneA, true, false, Response("req-1"));

        Assert.True(f.Relay.TryDeliverReply(PhoneA, true, false, State("req-1", PhoneScreenStates.Stopped)));
        Assert.False(f.Relay.TryDeliverReply(PhoneA, true, false, State("req-1")));
    }

    [Fact]
    public async Task StopIsSentToTheProvenPhone()
    {
        using var f = new Fixture();
        var (socket, _) = f.Kit.ConnectProvenPhone(PhoneA);

        Assert.True(await f.Relay.SendStopAsync(PhoneA, "req-1", CancellationToken.None));

        var sent = Assert.Single(socket.MessagesOfType(MessageTypes.PhoneScreenStop));
        Assert.Equal("req-1", sent.PhoneScreenStop!.SessionId);
        Assert.Null(sent.ClientId);
    }

    [Fact]
    public void ASecondOfferWithinFiveSecondsIsDropped()
    {
        using var f = new Fixture();
        f.Kit.ConnectProvenPhone(PhoneA);
        f.Kit.ConnectProvenPhone(PhoneB);
        f.Now = 10_000;

        Assert.True(f.Relay.TryDeliverReply(PhoneA, true, false, Offer("offer-1")));
        f.Now += 4_999;
        Assert.False(f.Relay.TryDeliverReply(PhoneA, true, false, Offer("offer-2")));

        // The limit is per phone.
        Assert.True(f.Relay.TryDeliverReply(PhoneB, true, false, Offer("offer-3")));

        f.Now += 1;
        Assert.True(f.Relay.TryDeliverReply(PhoneA, true, false, Offer("offer-4")));

        Assert.Equal(["offer-1", "offer-3", "offer-4"], f.Offers.Select(o => o.Payload.OfferId));
    }

    [Fact]
    public void AMalformedOfferIsDropped()
    {
        using var f = new Fixture();
        f.Kit.ConnectProvenPhone(PhoneA);

        Assert.False(f.Relay.TryDeliverReply(PhoneA, true, false, Offer("not an id!")));
        Assert.False(f.Relay.TryDeliverReply(PhoneA, true, false, Offer(null)));
        Assert.Empty(f.Offers);

        // A refused offer does not use up the phone's five seconds.
        Assert.True(f.Relay.TryDeliverReply(PhoneA, true, false, Offer("offer-1")));
    }
}

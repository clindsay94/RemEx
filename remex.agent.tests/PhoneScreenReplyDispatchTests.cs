using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.DependencyInjection;
using Remex.Agent.Services;
using Remex.Agent.Services.PhoneScreen;
using Remex.Agent.Services.Security;
using Remex.Core.Messages;
using Remex.Core.Messages.PhoneScreen;
using static Remex.Agent.Tests.PhoneRelayReplyDispatchTests;

namespace Remex.Agent.Tests;

/// <summary>
/// A phone's phone-screen reply sent through the REAL <c>PingPongHandler.HandleAsync</c> (RemEx-lycq5): the
/// flags the case block hands <see cref="PhoneScreenRelay.TryDeliverReply"/> are what decide. See
/// <see cref="PhoneRelayReplyDispatchTests"/> for why the loopback connection PIN-pairs first.
/// </summary>
public sealed class PhoneScreenReplyDispatchTests
{
    private const string Token = "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA";

    private static PhoneScreenRequestPayload Request(string requestId) => new()
    {
        RequestId = requestId, StreamToken = Token, PcName = "Desk", MaxFps = 30, MaxLongEdge = 1280, BitrateKbps = 4000,
    };

    private static RemexMessage Response(string requestId) => new()
    {
        Type = MessageTypes.PhoneScreenResponse,
        PhoneScreenResponse = new PhoneScreenResponsePayload { RequestId = requestId, Accepted = true },
    };

    [Fact]
    public async Task AResponseFromAPinPairedLoopbackConnection_IsNotDelivered()
    {
        using var factory = new RemexHostFactory();
        var relay = factory.Services.GetRequiredService<PhoneScreenRelay>();
        var sessions = factory.Services.GetRequiredService<ClientSessionRegistry>();
        var phoneId = $"phone-{Guid.NewGuid():N}";
        var responses = new List<string>();
        var offers = new List<string>();
        relay.ResponseReceived += (id, _) => { lock (responses) responses.Add(id); };
        relay.OfferReceived += (id, _) => { lock (offers) offers.Add(id); };

        using var local = await ConnectAsync(factory);
        await PairAsync(local, factory.Services.GetRequiredService<PairingService>(), phoneId);

        var phoneSocket = new FakePhoneSocket();
        using var phoneSession = sessions.Register("192.168.1.50", phoneSocket);
        sessions.Identify(phoneSession, phoneId, null);
        sessions.MarkAuthenticated(phoneSession, identityProven: true);

        Assert.True(await relay.SendRequestAsync(phoneId, Request("req-1"), CancellationToken.None));

        await MessageSerializer.SendAsync(local, Response("req-1"), CancellationToken.None);
        await MessageSerializer.SendAsync(local, new RemexMessage
        {
            Type = MessageTypes.PhoneScreenOffer,
            PhoneScreenOffer = new PhoneScreenOfferPayload { OfferId = "offer-1" },
        }, CancellationToken.None);
        await RoundTripAsync(local);

        lock (responses) Assert.Empty(responses);
        lock (offers) Assert.Empty(offers);
        Assert.True(relay.TryDeliverReply(phoneId, identityProven: true, isLoopback: false, Response("req-1")));
    }

    [Fact]
    public async Task AResponseAndAnOfferFromAPinPairedLanPhone_AreDelivered()
    {
        using var factory = new RemexHostFactory().WithServices(
            services => services.AddSingleton<IStartupFilter, NonLoopbackStartupFilter>());
        var relay = factory.Services.GetRequiredService<PhoneScreenRelay>();
        var sessions = factory.Services.GetRequiredService<ClientSessionRegistry>();
        var phoneId = $"phone-{Guid.NewGuid():N}";
        var delivered = new List<string>();
        relay.ResponseReceived += (_, r) => { lock (delivered) delivered.Add(r.RequestId); };
        relay.StateReceived += (_, s) => { lock (delivered) delivered.Add(s.State); };
        relay.OfferReceived += (_, o) => { lock (delivered) delivered.Add(o.OfferId); };

        using var phone = await ConnectAsync(factory);
        await PairAsync(phone, factory.Services.GetRequiredService<PairingService>(), phoneId);
        await WaitForAsync(() => sessions.IsConnected(phoneId), "the paired phone never became reachable");

        Assert.True(await relay.SendRequestAsync(phoneId, Request("req-1"), CancellationToken.None));
        var asked = await ReceiveOfTypeAsync(phone, MessageTypes.PhoneScreenRequest);
        Assert.Equal("req-1", asked?.PhoneScreenRequest?.RequestId);

        await MessageSerializer.SendAsync(phone, Response("req-1"), CancellationToken.None);
        await MessageSerializer.SendAsync(phone, new RemexMessage
        {
            Type = MessageTypes.PhoneScreenState,
            PhoneScreenState = new PhoneScreenStatePayload { SessionId = "req-1", State = PhoneScreenStates.Started },
        }, CancellationToken.None);
        await MessageSerializer.SendAsync(phone, new RemexMessage
        {
            Type = MessageTypes.PhoneScreenOffer,
            PhoneScreenOffer = new PhoneScreenOfferPayload { OfferId = "offer-1" },
        }, CancellationToken.None);

        await WaitForAsync(() => { lock (delivered) return delivered.Count == 3; }, "the phone's messages were never delivered");
        lock (delivered)
            Assert.Equal(["req-1", PhoneScreenStates.Started, "offer-1"], delivered);
    }
}

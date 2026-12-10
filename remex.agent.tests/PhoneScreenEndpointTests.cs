using System.Net.WebSockets;
using System.Security.Cryptography;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.DependencyInjection;
using Remex.Agent.Services;
using Remex.Agent.Services.PhoneScreen;
using Remex.Agent.Services.Security;
using Remex.Agent.Services.Video;
using Remex.Core.Messages;
using Remex.Core.Messages.PhoneScreen;
using Remex.Core.Models;
using Remex.Core.Services.PhoneScreen;
using static Remex.Agent.Tests.PhoneRelayReplyDispatchTests;

namespace Remex.Agent.Tests;

/// <summary>
/// The REAL <c>/ws/phone-screen</c> map site (RemEx-lycq5): the admission order is what the endpoint does,
/// not only what its helpers would do. Starts a host.
/// </summary>
public sealed class PhoneScreenEndpointTests
{
    private const string Token = "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA";

    private static Uri UplinkUri(RemexHostFactory factory, string clientId, string token) =>
        new(factory.Server.BaseAddress, $"/ws/phone-screen?clientId={clientId}&token={token}");

    [Fact]
    public async Task TheMapSiteRefusesLoopbackEvenWithAPairedIdAndAToken()
    {
        // The TestServer reports no remote address, which every other endpoint treats as loopback and admits.
        using var factory = new RemexHostFactory();
        var phoneId = $"phone-{Guid.NewGuid():N}";
        factory.Services.GetRequiredService<PairedClientRegistry>().RegisterClient(phoneId, new byte[32]);
        var token = factory.Services.GetRequiredService<PhoneScreenOfferRegistry>().Mint(phoneId, "req-1");

        var refused = await Assert.ThrowsAnyAsync<Exception>(() =>
            factory.Server.CreateWebSocketClient().ConnectAsync(UplinkUri(factory, phoneId, token), CancellationToken.None));

        Assert.Contains("403", refused.Message, StringComparison.Ordinal);
        Assert.True(factory.Services.GetRequiredService<PhoneScreenOfferRegistry>().TryRedeem(phoneId, token, out _));
    }

    [Fact]
    public async Task AProvenPhoneWithItsTokenStreamsIntoTheSession()
    {
        var decoders = new List<FakeDecoder>();
        using var factory = new RemexHostFactory().WithServices(services =>
        {
            services.AddSingleton<IStartupFilter, NonLoopbackStartupFilter>();
            services.AddSingleton<Func<IH264Decoder>>(() =>
            {
                var decoder = new FakeDecoder(available: true);
                lock (decoders) decoders.Add(decoder);
                return decoder;
            });
        });
        var phoneId = $"phone-{Guid.NewGuid():N}";
        var secret = RandomNumberGenerator.GetBytes(32);
        factory.Services.GetRequiredService<PairedClientRegistry>().RegisterClient(phoneId, secret);
        var sessions = factory.Services.GetRequiredService<ClientSessionRegistry>();
        var control = new FakePhoneSocket();
        using var registration = sessions.Register("192.168.1.100", control);
        sessions.Identify(registration, phoneId, null);
        sessions.MarkAuthenticated(registration, identityProven: true);
        sessions.SetSupportsPhoneScreen(registration, true);

        var service = factory.Services.GetRequiredService<IPhoneScreenService>();
        await service.RequestAsync(phoneId, new PhoneScreenPreset(1280, 30, 4000), null, CancellationToken.None);
        var request = Assert.Single(control.MessagesOfType(MessageTypes.PhoneScreenRequest)).PhoneScreenRequest!;

        using var uplink = await factory.Server.CreateWebSocketClient()
            .ConnectAsync(UplinkUri(factory, phoneId, request.StreamToken), CancellationToken.None);
        await AnswerChallengeAsync(uplink, phoneId, secret);
        await MessageSerializer.SendAsync(uplink, PhoneScreenSessionServiceTests.Meta(request.RequestId, 1280, 720), CancellationToken.None);

        await WaitForAsync(() => service.State.Phase == PhoneScreenPhase.Live, "the uplink never brought the session live");
        Assert.Equal((1280, 720), Assert.Single(decoders[^1].Starts));
    }

    [Fact]
    public async Task AWrongTokenAfterProofIsClosedAndSpendsNothing()
    {
        using var factory = new RemexHostFactory().WithServices(
            services => services.AddSingleton<IStartupFilter, NonLoopbackStartupFilter>());
        var phoneId = $"phone-{Guid.NewGuid():N}";
        var secret = RandomNumberGenerator.GetBytes(32);
        factory.Services.GetRequiredService<PairedClientRegistry>().RegisterClient(phoneId, secret);
        var offers = factory.Services.GetRequiredService<PhoneScreenOfferRegistry>();
        var token = offers.Mint(phoneId, "req-1");

        using var uplink = await factory.Server.CreateWebSocketClient()
            .ConnectAsync(UplinkUri(factory, phoneId, Token), CancellationToken.None);
        await AnswerChallengeAsync(uplink, phoneId, secret);

        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var closed = await uplink.ReceiveAsync(new byte[256], timeout.Token);
        Assert.Equal(WebSocketMessageType.Close, closed.MessageType);
        Assert.Equal(WebSocketCloseStatus.PolicyViolation, uplink.CloseStatus);
        Assert.True(offers.TryRedeem(phoneId, token, out _));
    }

    private static async Task AnswerChallengeAsync(WebSocket uplink, string phoneId, byte[] secret)
    {
        var challenge = await ReceiveOfTypeAsync(uplink, MessageTypes.ReconnectChallenge);
        Assert.NotNull(challenge?.ReconnectChallenge);
        var nonce = Convert.FromBase64String(challenge!.ReconnectChallenge!.NonceBase64);
        await MessageSerializer.SendAsync(uplink, new RemexMessage
        {
            Type = MessageTypes.ReconnectProof,
            ReconnectProof = new ReconnectProof
            {
                ClientId = phoneId,
                ProofHmacBase64 = Convert.ToBase64String(HMACSHA256.HashData(secret, nonce)),
            },
        }, CancellationToken.None);
    }
}

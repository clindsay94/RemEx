using System.Net;
using System.Net.WebSockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Time.Testing;
using Remex.Agent.Services;
using Remex.Agent.Services.Security;
using Remex.Core.Messages;
using Remex.Core.Models;
using Remex.Core.Services.Security;

namespace Remex.Agent.Tests;

/// <summary>
/// Pairing protocol v2 (RemEx-i9r99) over the real <c>/ws</c> endpoint, played from the client side
/// with a fresh ECDH key the way an attacker on the network would.
/// </summary>
/// <remarks>
/// Everything here goes through the socket, so the same tests compile against the v1 host and go red
/// there: that is how each one was shown to test what it claims.
/// </remarks>
public sealed class PairingV2Tests
{
    private const string Lan = "192.168.1.100";
    private const string LanHost = "192.168.1.10";
    private static readonly TimeSpan Budget = TimeSpan.FromSeconds(15);

    private sealed class ConnectionAddressStartupFilter(string remote, string local) : IStartupFilter
    {
        public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) => builder =>
        {
            builder.Use((context, nextMiddleware) =>
            {
                context.Connection.RemoteIpAddress = IPAddress.Parse(remote);
                context.Connection.LocalIpAddress = IPAddress.Parse(local);
                return nextMiddleware();
            });
            next(builder);
        };
    }

    private static RemexHostFactory NewHost(string remote = Lan, string local = LanHost, TimeProvider? pairingTime = null)
    {
        var factory = new RemexHostFactory().WithServices(services =>
        {
            services.AddSingleton<IStartupFilter>(new ConnectionAddressStartupFilter(remote, local));
            if (pairingTime is not null)
            {
                services.AddSingleton(sp => new PairingService(
                    sp.GetRequiredService<ILogger<PairingService>>(),
                    sp.GetRequiredService<ICertificateService>(),
                    pairingTime));
            }
        });
        factory.Services.GetRequiredService<PairingService>().CancelPairing();
        return factory;
    }

    /// <summary>
    /// Closes from the client side and waits until the server has finished with the connection, so
    /// its disconnect cleanup has run before the caller looks at the pairing session.
    /// </summary>
    private static async Task DisconnectAndWaitAsync(WebSocket ws)
    {
        await ws.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, null, CancellationToken.None);
        using var budget = new CancellationTokenSource(Budget);
        try
        {
            while ((await ReceiveRawAsync(ws, budget.Token)).Text is not null)
            {
            }
        }
        catch (Exception ex) when (ex is WebSocketException or IOException)
        {
            // The server ended the request without a close frame of its own, which it does only
            // after HandleAsync's finally has run: also done.
        }
    }

    private static Task<WebSocket> ConnectAsync(RemexHostFactory factory) =>
        factory.Server.CreateWebSocketClient().ConnectAsync(new Uri("ws://localhost/ws"), CancellationToken.None);

    /// <summary>One frame as the wire carried it. Text is null on a Close frame.</summary>
    private sealed record Frame(string? Text, RemexMessage? Message);

    private static async Task<Frame> ReceiveRawAsync(WebSocket ws, CancellationToken ct)
    {
        var buffer = new byte[64 * 1024];
        using var stream = new MemoryStream();
        WebSocketReceiveResult result;
        do
        {
            result = await ws.ReceiveAsync(buffer, ct);
            if (result.MessageType == WebSocketMessageType.Close)
                return new Frame(null, null);
            stream.Write(buffer, 0, result.Count);
        }
        while (!result.EndOfMessage);

        var bytes = stream.ToArray();
        return new Frame(Encoding.UTF8.GetString(bytes), MessageSerializer.Deserialize(bytes));
    }

    /// <summary>Reads until a frame of one of <paramref name="types"/>, recording every frame on the way.</summary>
    private static async Task<Frame> ReceiveUntilAsync(WebSocket ws, List<Frame> seen, params string[] types)
    {
        using var budget = new CancellationTokenSource(Budget);
        while (true)
        {
            var frame = await ReceiveRawAsync(ws, budget.Token);
            seen.Add(frame);
            if (frame.Text is null || types.Contains(frame.Message?.Type))
                return frame;
        }
    }

    private static Task SendTextAsync(WebSocket ws, string json) =>
        ws.SendAsync(Encoding.UTF8.GetBytes(json), WebSocketMessageType.Text, endOfMessage: true, CancellationToken.None);

    /// <summary>
    /// A pairing_request as JSON. <paramref name="pairingVersion"/> null leaves the field out entirely,
    /// the way every released client sends it.
    /// </summary>
    private static string PairingRequestJson(ECDiffieHellman key, int? pairingVersion, string clientId = "v2-test-client")
    {
        var message = new RemexMessage
        {
            Type = MessageTypes.PairingRequest,
            ClientId = clientId,
            PairingRequest = new PairingRequest
            {
                ClientPublicKeyBase64 = Convert.ToBase64String(key.PublicKey.ExportSubjectPublicKeyInfo()),
                ClientName = "V2 Test",
                ClientVersion = "4.0.0",
                ClientId = clientId,
                PairingVersion = pairingVersion ?? 0,
            },
        };

        var node = JsonNode.Parse(MessageSerializer.Serialize(message))!;
        var request = node["pairingRequest"]!.AsObject();
        if (pairingVersion is null)
            request.Remove("pairingVersion");
        return node.ToJsonString();
    }

    private static byte[] SessionKey(ECDiffieHellman key, PairingResponse response)
    {
        using var hostPeer = ECDiffieHellman.Create();
        hostPeer.ImportSubjectPublicKeyInfo(Convert.FromBase64String(response.HostPublicKeyBase64), out _);
        return HKDF.DeriveKey(
            HashAlgorithmName.SHA256,
            key.DeriveRawSecretAgreement(hostPeer.PublicKey),
            outputLength: 32,
            salt: Convert.FromBase64String(response.CertificateSpkiHashBase64),
            info: Encoding.UTF8.GetBytes("remex-pair-v1"));
    }

    private static string Hmac(byte[] key, string text) =>
        Convert.ToBase64String(HMACSHA256.HashData(key, Encoding.UTF8.GetBytes(text)));

    private static RemexMessage Proof(string proofBase64, string clientId = "v2-test-client") => new()
    {
        Type = MessageTypes.PairingComplete,
        ClientId = clientId,
        PairingComplete = new PairingComplete { ClientPinHmacBase64 = proofBase64, ClientId = clientId },
    };

    private static string WrongProof() => Convert.ToBase64String(RandomNumberGenerator.GetBytes(32));

    [Fact]
    public async Task Attacker_NothingReceivedBeforeACorrectProof_LetsItTestPinGuesses()
    {
        using var factory = NewHost();
        var pairing = factory.Services.GetRequiredService<PairingService>();
        using var ws = await ConnectAsync(factory);
        using var attackerKey = ECDiffieHellman.Create(ECCurve.NamedCurves.nistP256);
        var beforeProof = new List<Frame>();

        // The attacker opens the session itself, as any LAN device can.
        await SendTextAsync(ws, PairingRequestJson(attackerKey, PairingProtocol.CurrentVersion));
        var responseFrame = await ReceiveUntilAsync(ws, beforeProof, MessageTypes.PairingResponse, MessageTypes.PairingError);
        Assert.Equal(MessageTypes.PairingResponse, responseFrame.Message?.Type);
        var response = responseFrame.Message!.PairingResponse!;

        // The attacker holds the session key, so any value f(key, PIN) it receives is an offline oracle.
        var key = SessionKey(attackerKey, response);
        var pin = pairing.GetActivePin();
        string[] oracles =
        [
            Hmac(key, pin),
            Hmac(key, "ack:" + pin),
            Hmac(key, PairingProtocol.HostProofLabel + pin),
        ];

        Assert.DoesNotContain("pinHmac", responseFrame.Text!, StringComparison.Ordinal);
        Assert.Null(response.PinHmacBase64);

        // Four wrong guesses (a fifth would burn the session): every reply is a bare pairing_error.
        for (var i = 0; i < 4; i++)
        {
            await MessageSerializer.SendAsync(ws, Proof(WrongProof()), CancellationToken.None);
            var reply = await ReceiveUntilAsync(ws, beforeProof, MessageTypes.PairingComplete, MessageTypes.PairingError);
            Assert.Equal(MessageTypes.PairingError, reply.Message?.Type);
            Assert.Null(reply.Message!.PairingResult);
        }

        Assert.NotEmpty(beforeProof);
        foreach (var frame in beforeProof)
        {
            Assert.NotNull(frame.Text);
            foreach (var oracle in oracles)
                Assert.DoesNotContain(oracle, frame.Text!, StringComparison.Ordinal);
        }

        // Only the correct proof gets the host's proof back, under its own label.
        var afterProof = new List<Frame>();
        await MessageSerializer.SendAsync(ws, Proof(Hmac(key, "ack:" + pin)), CancellationToken.None);
        var success = await ReceiveUntilAsync(ws, afterProof, MessageTypes.PairingComplete, MessageTypes.PairingError);
        Assert.Equal(MessageTypes.PairingComplete, success.Message?.Type);
        Assert.True(success.Message!.CommandSuccess);
        Assert.Equal(Hmac(key, PairingProtocol.HostProofLabel + pin), success.Message.PairingResult?.HostProofBase64);
        Assert.NotEqual(Hmac(key, "ack:" + pin), success.Message.PairingResult?.HostProofBase64);
    }

    [Theory]
    [InlineData(null)]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(3)]
    public async Task NonV2Request_IsRefusedWithoutOpeningASession_AndTheSocketCloses(int? version)
    {
        using var factory = NewHost();
        var pairing = factory.Services.GetRequiredService<PairingService>();
        var shown = 0;
        pairing.PinDisplayed += (_, _) => shown++;
        using var ws = await ConnectAsync(factory);
        using var key = ECDiffieHellman.Create(ECCurve.NamedCurves.nistP256);
        var seen = new List<Frame>();

        await SendTextAsync(ws, PairingRequestJson(key, version));

        var error = await ReceiveUntilAsync(ws, seen, MessageTypes.PairingResponse, MessageTypes.PairingError);
        Assert.Equal(MessageTypes.PairingError, error.Message?.Type);
        // K8: then a pairing_response with no payload, so a released client's start loop stops waiting.
        using var budget = new CancellationTokenSource(Budget);
        var bare = await ReceiveRawAsync(ws, budget.Token);
        Assert.Equal(MessageTypes.PairingResponse, bare.Message?.Type);
        Assert.Null(bare.Message!.PairingResponse);
        // Then the exchange ends.
        var close = await ReceiveRawAsync(ws, budget.Token);
        Assert.Null(close.Text);

        Assert.False(pairing.IsPairingActive);
        Assert.Equal(0, shown);
    }

    [Fact]
    public async Task K2_ProofsFromASocketThatNeverAskedToPair_AreNotCountedAndTheBoundPhoneStillPairs()
    {
        using var factory = NewHost();
        var pairing = factory.Services.GetRequiredService<PairingService>();
        var state = await pairing.StartPairingAsync(CancellationToken.None);

        using var phone = await ConnectAsync(factory);
        using var phoneKey = ECDiffieHellman.Create(ECCurve.NamedCurves.nistP256);
        var phoneFrames = new List<Frame>();
        await SendTextAsync(phone, PairingRequestJson(phoneKey, PairingProtocol.CurrentVersion, "real-phone"));
        var response = await ReceiveUntilAsync(phone, phoneFrames, MessageTypes.PairingResponse, MessageTypes.PairingError);
        Assert.Equal(MessageTypes.PairingResponse, response.Message?.Type);

        // A second socket that never sent pairing_request sprays wrong proofs.
        using var intruder = await ConnectAsync(factory);
        var intruderFrames = new List<Frame>();
        for (var i = 0; i < 5; i++)
        {
            await MessageSerializer.SendAsync(intruder, Proof(WrongProof(), "intruder"), CancellationToken.None);
            var reply = await ReceiveUntilAsync(intruder, intruderFrames, MessageTypes.PairingComplete, MessageTypes.PairingError);
            Assert.Equal(MessageTypes.PairingError, reply.Message?.Type);
        }

        Assert.True(pairing.IsPairingActive);
        Assert.Equal(state.Pin, pairing.GetActivePin());

        var key = SessionKey(phoneKey, response.Message!.PairingResponse!);
        await MessageSerializer.SendAsync(phone, Proof(Hmac(key, "ack:" + state.Pin), "real-phone"), CancellationToken.None);
        var done = await ReceiveUntilAsync(phone, phoneFrames, MessageTypes.PairingComplete, MessageTypes.PairingError);
        Assert.Equal(MessageTypes.PairingComplete, done.Message?.Type);
        Assert.True(done.Message!.CommandSuccess);
    }

    [Fact]
    public async Task K2_ASocketAnsweredForAnEarlierSession_CanNeitherCountProofsAgainstNorCancelTheNextOne()
    {
        var time = new FakeTimeProvider(new DateTimeOffset(2026, 12, 14, 12, 0, 0, TimeSpan.Zero));
        using var factory = NewHost(pairingTime: time);
        var pairing = factory.Services.GetRequiredService<PairingService>();

        // The stale socket asks to pair once, then lets that session lapse.
        using var stale = await ConnectAsync(factory);
        using var staleKey = ECDiffieHellman.Create(ECCurve.NamedCurves.nistP256);
        var staleFrames = new List<Frame>();
        await SendTextAsync(stale, PairingRequestJson(staleKey, PairingProtocol.CurrentVersion, "stale"));
        var staleResponse = await ReceiveUntilAsync(stale, staleFrames, MessageTypes.PairingResponse, MessageTypes.PairingError);
        Assert.Equal(MessageTypes.PairingResponse, staleResponse.Message?.Type);
        time.Advance(TimeSpan.FromSeconds(121));
        Assert.False(pairing.IsPairingActive);

        var state = await pairing.StartPairingAsync(CancellationToken.None);
        using var phone = await ConnectAsync(factory);
        using var phoneKey = ECDiffieHellman.Create(ECCurve.NamedCurves.nistP256);
        var phoneFrames = new List<Frame>();
        await SendTextAsync(phone, PairingRequestJson(phoneKey, PairingProtocol.CurrentVersion, "real-phone"));
        var response = await ReceiveUntilAsync(phone, phoneFrames, MessageTypes.PairingResponse, MessageTypes.PairingError);
        Assert.Equal(MessageTypes.PairingResponse, response.Message?.Type);

        for (var i = 0; i < 5; i++)
        {
            await MessageSerializer.SendAsync(stale, Proof(WrongProof(), "stale"), CancellationToken.None);
            var reply = await ReceiveUntilAsync(stale, staleFrames, MessageTypes.PairingComplete, MessageTypes.PairingError);
            Assert.Equal(MessageTypes.PairingError, reply.Message?.Type);
        }

        Assert.True(pairing.IsPairingActive);
        Assert.Equal(state.Pin, pairing.GetActivePin());

        await DisconnectAndWaitAsync(stale);
        Assert.True(pairing.IsPairingActive);
        Assert.Equal(state.Pin, pairing.GetActivePin());

        var key = SessionKey(phoneKey, response.Message!.PairingResponse!);
        await MessageSerializer.SendAsync(phone, Proof(Hmac(key, "ack:" + state.Pin), "real-phone"), CancellationToken.None);
        var done = await ReceiveUntilAsync(phone, phoneFrames, MessageTypes.PairingComplete, MessageTypes.PairingError);
        Assert.Equal(MessageTypes.PairingComplete, done.Message?.Type);
        Assert.True(done.Message!.CommandSuccess);
    }

    [Fact]
    public async Task K8_AReleasedClientIsReleasedByTheBareResponse_AndThePcOpenedSessionSurvivesIt()
    {
        using var factory = NewHost();
        var pairing = factory.Services.GetRequiredService<PairingService>();
        var state = await pairing.StartPairingAsync(CancellationToken.None);

        using (var ws = await ConnectAsync(factory))
        {
            using var key = ECDiffieHellman.Create(ECCurve.NamedCurves.nistP256);
            await SendTextAsync(ws, PairingRequestJson(key, pairingVersion: null, "old-phone"));

            // The start loop of app 2.1.0 to 3.0.0: everything but pairing_response is ignored.
            var released = await ReceiveUntilAsync(ws, [], MessageTypes.PairingResponse);
            Assert.Equal(MessageTypes.PairingResponse, released.Message?.Type);
            Assert.Null(released.Message!.PairingResponse);

            // The server sends its Close frame only after HandleAsync's pairing cleanup has run, so
            // the session is checked after it rather than racing it.
            using var budget = new CancellationTokenSource(Budget);
            while ((await ReceiveRawAsync(ws, budget.Token)).Text is not null)
            {
            }
        }

        // After the server has torn the connection down, the PC user's session is still there.
        Assert.True(pairing.IsPairingActive);
        Assert.Equal(state.Pin, pairing.GetActivePin());
    }

    [Fact]
    public async Task Tailscale_APhoneOpenedPairing_StillGetsItsPinRelayedAndPairsWithNoActionOnThePc()
    {
        // Connor's decision (2026-12-14): he re-pairs remotely over Tailscale with nobody at the PC,
        // so the PIN relay stays open for phone-opened sessions. The tailnet is the trust boundary.
        using var factory = NewHost("100.64.0.5", "100.64.0.9");
        var pairing = factory.Services.GetRequiredService<PairingService>();
        using var ws = await ConnectAsync(factory);
        using var phoneKey = ECDiffieHellman.Create(ECCurve.NamedCurves.nistP256);
        var frames = new List<Frame>();

        Assert.False(pairing.IsPairingActive);
        await SendTextAsync(ws, PairingRequestJson(phoneKey, PairingProtocol.CurrentVersion, "remote-phone"));
        var response = await ReceiveUntilAsync(ws, frames, MessageTypes.PairingResponse, MessageTypes.PairingError);
        Assert.Equal(MessageTypes.PairingResponse, response.Message?.Type);

        await MessageSerializer.SendAsync(ws, new RemexMessage
        {
            Type = MessageTypes.PairingPinRequest,
            ClientId = "remote-phone",
            CorrelationId = "remote-pin",
        }, CancellationToken.None);
        var relayed = await ReceiveUntilAsync(ws, frames, MessageTypes.PairingPinResponse);
        var pin = relayed.Message?.PairingPin?.Pin;
        Assert.NotNull(pin);

        var key = SessionKey(phoneKey, response.Message!.PairingResponse!);
        await MessageSerializer.SendAsync(ws, Proof(Hmac(key, "ack:" + pin), "remote-phone"), CancellationToken.None);
        var done = await ReceiveUntilAsync(ws, frames, MessageTypes.PairingComplete, MessageTypes.PairingError);
        Assert.Equal(MessageTypes.PairingComplete, done.Message?.Type);
        Assert.True(done.Message!.CommandSuccess);
        Assert.Equal(Hmac(key, PairingProtocol.HostProofLabel + pin), done.Message.PairingResult?.HostProofBase64);
    }

    private sealed record PhoneAttempt(Frame RequestReply, Frame? ProofReply)
    {
        public bool Answered => RequestReply.Message?.Type == MessageTypes.PairingResponse;
        public string? HostKey => RequestReply.Message?.PairingResponse?.HostPublicKeyBase64;
    }

    /// <summary>
    /// What the phone app does per PIN: a new socket and key, one pairing_request, one proof when
    /// answered, then it disposes the socket. <paramref name="whileOpen"/> runs after the request reply.
    /// </summary>
    private static async Task<PhoneAttempt> RealPhoneWrongPinAttemptAsync(
        RemexHostFactory factory, Func<WebSocket, PhoneAttempt, Task>? whileOpen = null)
    {
        var clientId = "real-phone-" + Guid.NewGuid().ToString("N");
        using var ws = await ConnectAsync(factory);
        using var key = ECDiffieHellman.Create(ECCurve.NamedCurves.nistP256);
        var frames = new List<Frame>();

        await SendTextAsync(ws, PairingRequestJson(key, PairingProtocol.CurrentVersion, clientId));
        var requestReply = await ReceiveUntilAsync(ws, frames, MessageTypes.PairingResponse, MessageTypes.PairingError);
        Assert.NotNull(requestReply.Text);
        var attempt = new PhoneAttempt(requestReply, null);
        if (whileOpen is not null)
            await whileOpen(ws, attempt);

        if (attempt.Answered)
        {
            await MessageSerializer.SendAsync(ws, Proof(WrongProof(), clientId), CancellationToken.None);
            var proofReply = await ReceiveUntilAsync(ws, frames, MessageTypes.PairingComplete, MessageTypes.PairingError);
            attempt = attempt with { ProofReply = proofReply };
        }

        await DisconnectAndWaitAsync(ws);
        return attempt;
    }

    private static async Task<List<PhoneAttempt>> WrongPinAttemptsAsync(RemexHostFactory factory, PairingService pairing, int count)
    {
        var attempts = new List<PhoneAttempt>();
        for (var i = 0; i < count; i++)
        {
            var attempt = await RealPhoneWrongPinAttemptAsync(factory);
            Assert.True(attempt.Answered, $"attempt {i + 1} was refused");
            Assert.Equal(MessageTypes.PairingError, attempt.ProofReply?.Message?.Type);
            Assert.False(pairing.IsPairingActive);
            attempts.Add(attempt);
        }

        return attempts;
    }

    private static async Task AssertRefusedAsync(RemexHostFactory factory)
    {
        var attempt = await RealPhoneWrongPinAttemptAsync(factory);
        Assert.Equal(MessageTypes.PairingError, attempt.RequestReply.Message?.Type);
        Assert.Null(attempt.ProofReply);
    }

    private static async Task AssertAnsweredAsync(RemexHostFactory factory)
    {
        var attempt = await RealPhoneWrongPinAttemptAsync(factory);
        Assert.True(attempt.Answered);
    }

    private static JsonElement? ErrorInfoOf(Frame frame)
    {
        using var doc = JsonDocument.Parse(frame.Text!);
        return doc.RootElement.TryGetProperty("pairingErrorInfo", out var info) ? info.Clone() : null;
    }

    private static void AssertBlockInfo(Frame frame, int seconds)
    {
        var info = ErrorInfoOf(frame);
        Assert.NotNull(info);
        Assert.Equal(["code", "retryAfterSeconds"], info.Value.EnumerateObject().Select(p => p.Name).Order());
        Assert.Equal(PairingProtocol.ErrorCodeBlocked, info.Value.GetProperty("code").GetString());
        Assert.Equal(seconds, info.Value.GetProperty("retryAfterSeconds").GetInt32());
    }

    private static void AssertNoBlockFields(Frame frame)
    {
        Assert.DoesNotContain("pairingErrorInfo", frame.Text!, StringComparison.Ordinal);
        Assert.DoesNotContain("retryAfterSeconds", frame.Text!, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Block_TheFifthWrongPinCarriesTheWait_AndARefusedRequestCarriesWhatIsLeft()
    {
        var time = NewTime();
        using var factory = NewHost(pairingTime: time);
        var pairing = factory.Services.GetRequiredService<PairingService>();

        var attempts = await WrongPinAttemptsAsync(factory, pairing, 5);
        foreach (var attempt in attempts.Take(4))
            AssertNoBlockFields(attempt.ProofReply!);
        AssertBlockInfo(attempts[4].ProofReply!, 30);

        time.Advance(TimeSpan.FromSeconds(10.5));
        var refused = await RealPhoneWrongPinAttemptAsync(factory);
        Assert.Equal(MessageTypes.PairingError, refused.RequestReply.Message?.Type);
        AssertBlockInfo(refused.RequestReply, 20);
        Assert.Equal(Remex.Agent.Handlers.PairingHandler.MakeRefusal(null).ErrorText, refused.RequestReply.Message!.ErrorText);

        time.Advance(TimeSpan.FromSeconds(18.7));
        AssertBlockInfo((await RealPhoneWrongPinAttemptAsync(factory)).RequestReply, 1);
    }

    [Fact]
    public async Task Block_TheSecondStrikeCarriesSixtySeconds_AndAPcClickBringsItBackToThirty()
    {
        var time = NewTime();
        using var factory = NewHost(pairingTime: time);
        var pairing = factory.Services.GetRequiredService<PairingService>();

        await WrongPinAttemptsAsync(factory, pairing, 5);
        time.Advance(TimeSpan.FromSeconds(30));
        AssertBlockInfo((await WrongPinAttemptsAsync(factory, pairing, 5))[4].ProofReply!, 60);

        await pairing.GetOrStartPairingAsync(CancellationToken.None);
        AssertBlockInfo((await WrongPinAttemptsAsync(factory, pairing, 5))[4].ProofReply!, 30);
    }

    [Fact]
    public async Task K8_ANonV2RequestDuringABlock_GetsTheOldRefusalWithNoBlockFields()
    {
        var time = NewTime();
        using var factory = NewHost(pairingTime: time);
        var pairing = factory.Services.GetRequiredService<PairingService>();
        await WrongPinAttemptsAsync(factory, pairing, 5);

        using var ws = await ConnectAsync(factory);
        using var key = ECDiffieHellman.Create(ECCurve.NamedCurves.nistP256);
        await SendTextAsync(ws, PairingRequestJson(key, pairingVersion: null, "old-phone"));

        var error = await ReceiveUntilAsync(ws, [], MessageTypes.PairingResponse, MessageTypes.PairingError);
        Assert.Equal(MessageTypes.PairingError, error.Message?.Type);
        AssertNoBlockFields(error);
        using var budget = new CancellationTokenSource(Budget);
        var bare = await ReceiveRawAsync(ws, budget.Token);
        Assert.Equal(MessageTypes.PairingResponse, bare.Message?.Type);
        Assert.Null(bare.Message!.PairingResponse);
        Assert.Null((await ReceiveRawAsync(ws, budget.Token)).Text);
    }

    [Fact]
    public async Task K2_AProofThatIsNotCounted_CarriesNoBlockFields()
    {
        var time = NewTime();
        using var factory = NewHost(pairingTime: time);
        var pairing = factory.Services.GetRequiredService<PairingService>();
        await WrongPinAttemptsAsync(factory, pairing, 5);

        using var intruder = await ConnectAsync(factory);
        await MessageSerializer.SendAsync(intruder, Proof(WrongProof(), "intruder"), CancellationToken.None);
        var reply = await ReceiveUntilAsync(intruder, [], MessageTypes.PairingComplete, MessageTypes.PairingError);

        Assert.Equal(MessageTypes.PairingError, reply.Message?.Type);
        AssertNoBlockFields(reply);
    }

    private static FakeTimeProvider NewTime() => new(new DateTimeOffset(2026, 12, 14, 12, 0, 0, TimeSpan.Zero));

    [Fact]
    public async Task RealPhone_FiveWrongPinsEachOnANewSocket_BlockTheNextRequestForThirtySeconds()
    {
        var time = NewTime();
        using var factory = NewHost(pairingTime: time);
        var pairing = factory.Services.GetRequiredService<PairingService>();
        var shown = 0;
        pairing.PinDisplayed += (_, _) => shown++;

        var attempts = await WrongPinAttemptsAsync(factory, pairing, 5);
        Assert.Equal(5, attempts.Select(a => a.HostKey).Distinct().Count());
        Assert.Equal(5, shown);

        var refused = await RealPhoneWrongPinAttemptAsync(factory, async (ws, attempt) =>
        {
            Assert.Equal(MessageTypes.PairingError, attempt.RequestReply.Message?.Type);
            // The socket is left open: it still answers a request on it.
            await MessageSerializer.SendAsync(ws, new RemexMessage
            {
                Type = MessageTypes.PairingPinRequest,
                CorrelationId = "still-open",
            }, CancellationToken.None);
            var pinReply = await ReceiveUntilAsync(ws, [], MessageTypes.PairingPinResponse);
            Assert.Equal(MessageTypes.PairingPinResponse, pinReply.Message?.Type);
            Assert.False(pairing.IsPairingActive);
        });
        Assert.False(refused.Answered);
        Assert.Null(refused.ProofReply);
        Assert.Equal(5, shown);

        // Refused requests neither count nor extend the block.
        time.Advance(TimeSpan.FromSeconds(29));
        await AssertRefusedAsync(factory);
        time.Advance(TimeSpan.FromSeconds(1));
        await AssertAnsweredAsync(factory);
    }

    [Fact]
    public async Task RealPhone_FiveMoreWrongPinsAfterTheFirstBlock_BlockForSixtySeconds()
    {
        var time = NewTime();
        using var factory = NewHost(pairingTime: time);
        var pairing = factory.Services.GetRequiredService<PairingService>();

        await WrongPinAttemptsAsync(factory, pairing, 5);
        time.Advance(TimeSpan.FromSeconds(30));
        await WrongPinAttemptsAsync(factory, pairing, 5);

        await AssertRefusedAsync(factory);
        time.Advance(TimeSpan.FromSeconds(59));
        await AssertRefusedAsync(factory);
        time.Advance(TimeSpan.FromSeconds(1));
        await AssertAnsweredAsync(factory);
    }

    [Fact]
    public async Task RealPhone_OpeningPairingOnThePc_ClearsTheBlockAndTheStrikes()
    {
        var time = NewTime();
        using var factory = NewHost(pairingTime: time);
        var pairing = factory.Services.GetRequiredService<PairingService>();

        await WrongPinAttemptsAsync(factory, pairing, 5);
        await AssertRefusedAsync(factory);

        var pc = await pairing.GetOrStartPairingAsync(CancellationToken.None);
        var joined = await RealPhoneWrongPinAttemptAsync(factory);
        Assert.True(joined.Answered);
        Assert.Equal(pc.HostPublicKeyBase64, joined.HostKey);
        Assert.Equal(MessageTypes.PairingError, joined.ProofReply?.Message?.Type);

        await WrongPinAttemptsAsync(factory, pairing, 4);
        await AssertRefusedAsync(factory);
        time.Advance(TimeSpan.FromSeconds(29));
        await AssertRefusedAsync(factory);
        time.Advance(TimeSpan.FromSeconds(1));
        await AssertAnsweredAsync(factory);
    }

    [Fact]
    public async Task RealPhone_APcClickThatJoinsAPhoneOpenedSession_ForgivesNothing()
    {
        var time = NewTime();
        using var factory = NewHost(pairingTime: time);
        var pairing = factory.Services.GetRequiredService<PairingService>();
        var shown = 0;
        pairing.PinDisplayed += (_, _) => shown++;

        await WrongPinAttemptsAsync(factory, pairing, 4);

        var fifth = await RealPhoneWrongPinAttemptAsync(factory, async (_, attempt) =>
        {
            Assert.True(attempt.Answered);
            var pin = pairing.GetActivePin();
            var shownBefore = shown;
            var pc = await pairing.GetOrStartPairingAsync(CancellationToken.None);
            Assert.Equal(pin, pc.Pin);
            Assert.Equal(attempt.HostKey, pc.HostPublicKeyBase64);
            Assert.Equal(shownBefore, shown);
        });
        Assert.Equal(MessageTypes.PairingError, fifth.ProofReply?.Message?.Type);

        await AssertRefusedAsync(factory);
    }
}

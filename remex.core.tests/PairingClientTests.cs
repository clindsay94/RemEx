using System.Net.WebSockets;
using System.Security.Cryptography;
using System.Text;
using Remex.Core.Messages;
using Remex.Core.Models;
using Remex.Core.Models.IPC;
using Remex.Core.Native;
using Xunit;

namespace Remex.Core.Tests;

/// <summary>
/// The Android pairing handshake client (<see cref="PairingClient"/>), driven against a scripted host
/// that performs the real ECDH/HKDF/HMAC maths. Pins the security contract: the client only
/// acknowledges a host that proves the PIN, key material never outlives an attempt, and a dead or
/// hostile socket can never produce a "paired" result.
/// </summary>
public sealed class PairingClientTests
{
    private const string Pin = "482913";
    private static readonly TimeSpan Budget = TimeSpan.FromSeconds(10);

    private sealed class HostSocket : WebSocket
    {
        private readonly Queue<byte[]> _inbox = new();
        private bool _closeDelivered;

        public List<RemexMessage> Sent { get; } = [];
        public Func<RemexMessage, IEnumerable<RemexMessage>> OnSend { get; set; } = _ => [];
        public bool HangWhenEmpty { get; set; }
        public Action? BeforeHang { get; set; }
        public int ReceiveCalls { get; private set; }

        public void Enqueue(RemexMessage message) => _inbox.Enqueue(MessageSerializer.Serialize(message));
        public void EnqueueRaw(string text) => _inbox.Enqueue(Encoding.UTF8.GetBytes(text));

        public override Task SendAsync(ArraySegment<byte> buffer, WebSocketMessageType t, bool end, CancellationToken ct)
        {
            var message = MessageSerializer.Deserialize(buffer.AsSpan())!;
            Sent.Add(message);
            foreach (var reply in OnSend(message))
            {
                Enqueue(reply);
            }

            return Task.CompletedTask;
        }

        public override async Task<WebSocketReceiveResult> ReceiveAsync(ArraySegment<byte> buffer, CancellationToken ct)
        {
            ReceiveCalls++;
            if (_inbox.TryDequeue(out var bytes))
            {
                bytes.AsSpan().CopyTo(buffer.AsSpan());
                return new WebSocketReceiveResult(bytes.Length, WebSocketMessageType.Text, true);
            }

            if (HangWhenEmpty)
            {
                BeforeHang?.Invoke();
                await Task.Delay(Timeout.Infinite, ct);
            }

            // A real socket reports Close once, then rejects further reads.
            if (_closeDelivered)
            {
                throw new InvalidOperationException("Socket is closed.");
            }

            _closeDelivered = true;
            return new WebSocketReceiveResult(0, WebSocketMessageType.Close, true);
        }

        public override WebSocketCloseStatus? CloseStatus => null;
        public override string? CloseStatusDescription => null;
        public override WebSocketState State => _closeDelivered ? WebSocketState.CloseReceived : WebSocketState.Open;
        public override string? SubProtocol => null;
        public override void Abort() { }
        public override Task CloseAsync(WebSocketCloseStatus s, string? d, CancellationToken ct) => Task.CompletedTask;
        public override Task CloseOutputAsync(WebSocketCloseStatus s, string? d, CancellationToken ct) => Task.CompletedTask;
        public override void Dispose() { }
    }

    /// <summary>The host half of the handshake, using the same derivation the client must match.</summary>
    private sealed class FakeHost
    {
        private readonly ECDiffieHellman _ecdh = ECDiffieHellman.Create(ECCurve.NamedCurves.nistP256);
        private readonly byte[] _spkiHash = RandomNumberGenerator.GetBytes(32);

        public byte[]? SessionKey { get; private set; }

        public PairingResponse RespondTo(PairingRequest request, string pin = Pin)
        {
            using var peer = ECDiffieHellman.Create();
            peer.ImportSubjectPublicKeyInfo(Convert.FromBase64String(request.ClientPublicKeyBase64), out _);
            var shared = _ecdh.DeriveRawSecretAgreement(peer.PublicKey);
            SessionKey = HKDF.DeriveKey(
                HashAlgorithmName.SHA256, shared, 32, _spkiHash, Encoding.UTF8.GetBytes("remex-pair-v1"));

            return new PairingResponse
            {
                HostPublicKeyBase64 = Convert.ToBase64String(_ecdh.PublicKey.ExportSubjectPublicKeyInfo()),
                HostId = "host-1",
                HostName = "Test host",
                CertificateSpkiHashBase64 = Convert.ToBase64String(_spkiHash),
                PinHmacBase64 = Convert.ToBase64String(HMACSHA256.HashData(SessionKey, Encoding.UTF8.GetBytes(pin))),
            };
        }

        // A v2 host's reply: a version, and nothing worked out from the PIN.
        public PairingResponse RespondToV2(PairingRequest request) =>
            RespondTo(request) with { PinHmacBase64 = null, PairingVersion = PairingProtocol.CurrentVersion };

        public byte[] ExpectedAck(string pin = Pin) =>
            HMACSHA256.HashData(SessionKey!, Encoding.UTF8.GetBytes("ack:" + pin));

        public string HostProof(string pin = Pin) => Convert.ToBase64String(
            HMACSHA256.HashData(SessionKey!, Encoding.UTF8.GetBytes(PairingProtocol.HostProofLabel + pin)));
    }

    private static RemexMessage Msg(string type, Action<Builder>? configure = null)
    {
        var b = new Builder();
        configure?.Invoke(b);
        return new RemexMessage
        {
            Type = type,
            PairingResponse = b.Response,
            CommandSuccess = b.Success,
            ErrorText = b.Error,
            PairingPin = b.PinInfo,
            PairingResult = b.HostResult,
        };
    }

    private sealed class Builder
    {
        public PairingResponse? Response { get; set; }
        public bool? Success { get; set; }
        public string? Error { get; set; }
        public PairingPinInfo? PinInfo { get; set; }
        public PairingResult? HostResult { get; set; }
    }

    private static Task<T> Bounded<T>(Task<T> task) => task.WaitAsync(Budget);

    /// <summary>
    /// Runs Start against a host that answers with a correct response; returns the pieces. The
    /// default host is a legacy (v1-shaped) one; <paramref name="v2"/> answers as a v2 host.
    /// </summary>
    private static async Task<(PairingClient Client, HostSocket Socket, FakeHost Host, PairingResponse Response)>
        StartedAsync(string pin = Pin, bool v2 = false)
    {
        var host = new FakeHost();
        var socket = new HostSocket();
        socket.OnSend = sent => sent.Type == MessageTypes.PairingRequest
            ? [Msg(MessageTypes.PairingResponse, b => b.Response = v2
                ? host.RespondToV2(sent.PairingRequest!)
                : host.RespondTo(sent.PairingRequest!, pin))]
            : [];
        var client = new PairingClient(socket) { ClientId = "phone-1" };

        var response = await Bounded(client.StartPairingAsync("Pixel", "1.0", CancellationToken.None));
        return (client, socket, host, response!);
    }

    // ── StartPairingAsync ────────────────────────────────────────────────

    [Fact]
    public async Task Start_SendsAV2RequestWithAFreshP256KeyAndReturnsTheHostResponse()
    {
        var (_, socket, _, response) = await StartedAsync();

        var request = Assert.Single(socket.Sent);
        Assert.Equal(MessageTypes.PairingRequest, request.Type);
        Assert.Equal(2, request.ProtocolVersion);
        Assert.Equal("phone-1", request.ClientId);
        Assert.Equal("Pixel", request.PairingRequest!.ClientName);
        Assert.Equal("phone-1", request.PairingRequest.ClientId);
        Assert.Equal(PairingProtocol.CurrentVersion, request.PairingRequest.PairingVersion);
        using var key = ECDiffieHellman.Create();
        key.ImportSubjectPublicKeyInfo(Convert.FromBase64String(request.PairingRequest.ClientPublicKeyBase64), out _);
        Assert.Equal(256, key.KeySize);
        Assert.Equal("host-1", response.HostId);
    }

    [Fact]
    public async Task Start_UsesADifferentEphemeralKeyEveryAttempt()
    {
        var first = new HostSocket();
        var second = new HostSocket();
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        await new PairingClient(first).StartPairingAsync("a", "1", cts.Token);
        await new PairingClient(second).StartPairingAsync("a", "1", cts.Token);

        Assert.NotEqual(
            first.Sent[0].PairingRequest!.ClientPublicKeyBase64,
            second.Sent[0].PairingRequest!.ClientPublicKeyBase64);
    }

    [Fact]
    public async Task Start_SkipsUnrelatedAndMalformedFramesUntilThePairingResponseArrives()
    {
        var host = new FakeHost();
        var socket = new HostSocket();
        socket.OnSend = sent =>
        {
            socket.EnqueueRaw("{ not json");
            socket.Enqueue(Msg(MessageTypes.HostInfo));
            return [Msg(MessageTypes.PairingResponse, b => b.Response = host.RespondTo(sent.PairingRequest!))];
        };
        var client = new PairingClient(socket);

        var response = await Bounded(client.StartPairingAsync("Pixel", "1.0", CancellationToken.None));

        Assert.NotNull(response);
        Assert.Equal("host-1", response!.HostId);
    }

    [Fact]
    public async Task Start_AlreadyCancelled_ReturnsNullWithoutWaitingOnTheSocket()
    {
        var socket = new HostSocket();
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        var response = await Bounded(new PairingClient(socket).StartPairingAsync("Pixel", "1.0", cts.Token));

        Assert.Null(response);
        Assert.Equal(0, socket.ReceiveCalls);
    }

    [Fact]
    public async Task Start_CancelledWhileWaitingForTheHost_Throws()
    {
        var socket = new HostSocket { HangWhenEmpty = true };
        using var cts = new CancellationTokenSource();
        socket.BeforeHang = cts.Cancel;

        var act = () => Bounded(new PairingClient(socket).StartPairingAsync("Pixel", "1.0", cts.Token));

        await Assert.ThrowsAnyAsync<OperationCanceledException>(act);
    }

    [Fact]
    public async Task Start_HostClosesBeforeResponding_ReturnsNullOnTheCloseFrameWithoutReadingAgain()
    {
        var socket = new HostSocket();

        var response = await Bounded(new PairingClient(socket).StartPairingAsync("Pixel", "1.0", CancellationToken.None));

        Assert.Null(response);
        Assert.Equal(1, socket.ReceiveCalls);
    }

    [Fact]
    public async Task Start_StrayFramesThenClose_ReturnsNullOnTheCloseFrame()
    {
        var socket = new HostSocket();
        socket.OnSend = _ =>
        {
            socket.EnqueueRaw("{ not json");
            return [Msg(MessageTypes.HostInfo)];
        };

        var response = await Bounded(new PairingClient(socket).StartPairingAsync("Pixel", "1.0", CancellationToken.None));

        Assert.Null(response);
        Assert.Equal(3, socket.ReceiveCalls);
    }

    [Fact]
    public async Task Start_HostAnswersWithPairingError_ReportsARefusalWithoutWaitingForCancellation()
    {
        // A v2 host keeps the socket open after refusing, so the client must stop on the error itself.
        var socket = new HostSocket { HangWhenEmpty = true };
        socket.OnSend = _ => [Msg(MessageTypes.PairingError, b => b.Error = "not accepting pairing")];
        var client = new PairingClient(socket);

        var response = await Bounded(client.StartPairingAsync("Pixel", "1.0", CancellationToken.None));

        Assert.Null(response);
        Assert.Equal(PairingClientFailure.Refused, client.LastFailure);
        Assert.Equal(1, socket.ReceiveCalls);
    }

    // ── CompletePairingAsync ─────────────────────────────────────────────

    [Fact]
    public async Task Complete_BeforeStart_ReturnsFalseAndSendsNothing()
    {
        var socket = new HostSocket();
        var response = new PairingResponse
        {
            HostPublicKeyBase64 = "x", HostId = "h", HostName = "h", CertificateSpkiHashBase64 = "x", PinHmacBase64 = "x",
        };

        var ok = await Bounded(new PairingClient(socket).CompletePairingAsync(Pin, response, CancellationToken.None));

        Assert.False(ok);
        Assert.Empty(socket.Sent);
    }

    [Fact]
    public async Task Complete_CorrectPinAndHostConfirmation_PairsAndExposesTheSharedSecret()
    {
        var (client, socket, host, response) = await StartedAsync();
        socket.OnSend = sent => sent.Type == MessageTypes.PairingComplete
            ? [Msg(MessageTypes.PairingComplete, b => b.Success = true)]
            : [];

        var ok = await Bounded(client.CompletePairingAsync(Pin, response, CancellationToken.None));

        Assert.True(ok);
        Assert.Equal(Convert.ToBase64String(host.SessionKey!), client.LastReconnectSecretBase64);
        var ack = socket.Sent.Last();
        Assert.Equal(MessageTypes.PairingComplete, ack.Type);
        Assert.Equal(2, ack.ProtocolVersion);
        Assert.Equal("phone-1", ack.PairingComplete!.ClientId);
        Assert.Equal(host.ExpectedAck(), Convert.FromBase64String(ack.PairingComplete.ClientPinHmacBase64));
    }

    [Fact]
    public async Task Complete_WrongPin_RejectsWithoutSendingAnAckOrKeepingASecret()
    {
        var (client, socket, _, response) = await StartedAsync();
        var sentBefore = socket.Sent.Count;

        var ok = await Bounded(client.CompletePairingAsync("000000", response, CancellationToken.None));

        Assert.False(ok);
        Assert.Equal(sentBefore, socket.Sent.Count);
        Assert.Null(client.LastReconnectSecretBase64);
    }

    [Fact]
    public async Task Complete_HostPinHmacTampered_RejectsWithoutSendingAnAck()
    {
        var (client, socket, _, response) = await StartedAsync();
        var forged = Convert.FromBase64String(response.PinHmacBase64!);
        forged[0] ^= 0xFF;
        var sentBefore = socket.Sent.Count;

        var ok = await Bounded(client.CompletePairingAsync(
            Pin, response with { PinHmacBase64 = Convert.ToBase64String(forged) }, CancellationToken.None));

        Assert.False(ok);
        Assert.Equal(sentBefore, socket.Sent.Count);
    }

    [Fact]
    public async Task Complete_HostAnswersWithPairingError_ReturnsFalseAndNoSecret()
    {
        var (client, socket, _, response) = await StartedAsync();
        socket.OnSend = sent => sent.Type == MessageTypes.PairingComplete
            ? [Msg(MessageTypes.PairingError, b => b.Error = "pin expired")]
            : [];

        var ok = await Bounded(client.CompletePairingAsync(Pin, response, CancellationToken.None));

        Assert.False(ok);
        Assert.Null(client.LastReconnectSecretBase64);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(null)]
    public async Task Complete_HostConfirmationWithoutExplicitSuccess_IsNotPaired(bool? commandSuccess)
    {
        var (client, socket, _, response) = await StartedAsync();
        socket.OnSend = sent => sent.Type == MessageTypes.PairingComplete
            ? [Msg(MessageTypes.PairingComplete, b => b.Success = commandSuccess)]
            : [];

        var ok = await Bounded(client.CompletePairingAsync(Pin, response, CancellationToken.None));

        Assert.False(ok);
        Assert.Null(client.LastReconnectSecretBase64);
    }

    [Fact]
    public async Task Complete_IgnoresStrayFramesWhileAwaitingConfirmation()
    {
        var (client, socket, _, response) = await StartedAsync();
        socket.OnSend = sent => sent.Type == MessageTypes.PairingComplete
            ?
            [
                Msg(MessageTypes.PairingResponse, b => b.Response = response),
                Msg(MessageTypes.PairingComplete, b => b.Success = true),
            ]
            : [];

        var ok = await Bounded(client.CompletePairingAsync(Pin, response, CancellationToken.None));

        Assert.True(ok);
    }

    [Fact]
    public async Task Complete_HostClosesAfterTheAck_ReturnsFalseOnTheCloseFrameWithoutReadingAgain()
    {
        var (client, socket, _, response) = await StartedAsync();
        var readsBefore = socket.ReceiveCalls;

        var ok = await Bounded(client.CompletePairingAsync(Pin, response, CancellationToken.None));

        Assert.False(ok);
        Assert.Null(client.LastReconnectSecretBase64);
        Assert.Equal(readsBefore + 1, socket.ReceiveCalls);
    }

    [Fact]
    public async Task Complete_CancelledWhileAwaitingConfirmation_Throws()
    {
        var (client, socket, _, response) = await StartedAsync();
        socket.HangWhenEmpty = true;
        using var cts = new CancellationTokenSource();
        socket.OnSend = _ => [];
        socket.BeforeHang = cts.Cancel;

        var act = () => Bounded(client.CompletePairingAsync(Pin, response, cts.Token));

        await Assert.ThrowsAnyAsync<OperationCanceledException>(act);
        Assert.Null(client.LastReconnectSecretBase64);
    }

    [Fact]
    public async Task Complete_MalformedHostPayload_ThrowsAndDiscardsTheKeyPairForGood()
    {
        var (client, socket, _, response) = await StartedAsync();
        var sentBefore = socket.Sent.Count;

        var act = () => Bounded(client.CompletePairingAsync(
            Pin, response with { PinHmacBase64 = "***not-base64***" }, CancellationToken.None));
        await Assert.ThrowsAnyAsync<FormatException>(act);

        // The ephemeral key is gone, so the same (even valid) response cannot be replayed.
        var retry = await Bounded(client.CompletePairingAsync(Pin, response, CancellationToken.None));
        Assert.False(retry);
        Assert.Equal(sentBefore, socket.Sent.Count);
    }

    [Fact]
    public async Task Complete_HostPublicKeyIsNotAValidKey_Throws()
    {
        var (client, _, _, response) = await StartedAsync();

        var act = () => Bounded(client.CompletePairingAsync(
            Pin, response with { HostPublicKeyBase64 = Convert.ToBase64String(new byte[32]) }, CancellationToken.None));

        await Assert.ThrowsAnyAsync<CryptographicException>(act);
    }

    [Fact]
    public async Task Complete_AfterSuccess_SecondAttemptWithSameResponseIsRefused()
    {
        var (client, socket, _, response) = await StartedAsync();
        socket.OnSend = sent => sent.Type == MessageTypes.PairingComplete
            ? [Msg(MessageTypes.PairingComplete, b => b.Success = true)]
            : [];
        Assert.True((await Bounded(client.CompletePairingAsync(Pin, response, CancellationToken.None))));
        var sentBefore = socket.Sent.Count;

        var again = await Bounded(client.CompletePairingAsync(Pin, response, CancellationToken.None));

        Assert.False(again);
        Assert.Equal(sentBefore, socket.Sent.Count);
    }

    // ── CompletePairingAsync against a v2 host (RemEx-i9r99) ─────────────

    [Fact]
    public async Task Complete_V2Host_CorrectPinAndValidHostProof_PairsAndExposesTheSecret()
    {
        var (client, socket, host, response) = await StartedAsync(v2: true);
        socket.OnSend = sent => sent.Type == MessageTypes.PairingComplete
            ? [Msg(MessageTypes.PairingComplete, b =>
            {
                b.Success = true;
                b.HostResult = new PairingResult { HostProofBase64 = host.HostProof() };
            })]
            : [];

        var ok = await Bounded(client.CompletePairingAsync(Pin, response, CancellationToken.None));

        Assert.True(ok);
        Assert.Equal(PairingClientFailure.None, client.LastFailure);
        Assert.Equal(Convert.ToBase64String(host.SessionKey!), client.LastReconnectSecretBase64);
        Assert.Equal(host.ExpectedAck(), Convert.FromBase64String(socket.Sent.Last().PairingComplete!.ClientPinHmacBase64));
    }

    public enum BadHostProof { Missing, Malformed, WrongPin, ReflectedClientProof }

    [Theory]
    [InlineData(BadHostProof.Missing)]
    [InlineData(BadHostProof.Malformed)]
    [InlineData(BadHostProof.WrongPin)]
    [InlineData(BadHostProof.ReflectedClientProof)]
    public async Task Complete_V2Host_SuccessWithoutAValidHostProof_IsNotPairedAndKeepsNoSecret(BadHostProof kind)
    {
        var (client, socket, host, response) = await StartedAsync(v2: true);
        socket.OnSend = sent => sent.Type == MessageTypes.PairingComplete
            ? [Msg(MessageTypes.PairingComplete, b =>
            {
                b.Success = true;
                b.HostResult = kind switch
                {
                    BadHostProof.Missing => null,
                    BadHostProof.Malformed => new PairingResult { HostProofBase64 = "***not-base64***" },
                    BadHostProof.WrongPin => new PairingResult { HostProofBase64 = host.HostProof("000000") },
                    _ => new PairingResult { HostProofBase64 = Convert.ToBase64String(host.ExpectedAck()) },
                };
            })]
            : [];

        var ok = await Bounded(client.CompletePairingAsync(Pin, response, CancellationToken.None));

        Assert.False(ok);
        Assert.Null(client.LastReconnectSecretBase64);
        Assert.Equal(PairingClientFailure.HostProofInvalid, client.LastFailure);
    }

    [Fact]
    public async Task Complete_V2Host_WrongPin_SendsTheProofAndFailsOnTheHostsError()
    {
        var (client, socket, host, response) = await StartedAsync(v2: true);
        socket.OnSend = sent => sent.Type == MessageTypes.PairingComplete
            ? [Msg(MessageTypes.PairingError, b => b.Error = "PIN verification failed. Please try again.")]
            : [];

        var ok = await Bounded(client.CompletePairingAsync("000000", response, CancellationToken.None));

        Assert.False(ok);
        Assert.Null(client.LastReconnectSecretBase64);
        Assert.Equal(PairingClientFailure.PinRejected, client.LastFailure);
        // A v2 host cannot be checked first, so the (wrong) proof does go out.
        Assert.Equal(host.ExpectedAck("000000"), Convert.FromBase64String(socket.Sent.Last().PairingComplete!.ClientPinHmacBase64));
    }

    // ── RequestPinAsync ──────────────────────────────────────────────────

    [Fact]
    public async Task RequestPin_ReturnsTheHostsPin_AndTagsTheRequestForCorrelation()
    {
        var socket = new HostSocket();
        socket.OnSend = _ => [Msg(MessageTypes.PairingPinResponse, b => b.PinInfo = new PairingPinInfo(Pin, 1234))];
        var client = new PairingClient(socket) { ClientId = "phone-1" };

        var info = await Bounded(client.RequestPinAsync(CancellationToken.None));

        Assert.Equal(new PairingPinInfo(Pin, 1234), info);
        var request = Assert.Single(socket.Sent);
        Assert.Equal(MessageTypes.PairingPinRequest, request.Type);
        Assert.Equal("phone-1", request.ClientId);
        Assert.False(string.IsNullOrWhiteSpace(request.CorrelationId));
    }

    [Fact]
    public async Task RequestPin_HostDeclines_ReturnsNull()
    {
        var socket = new HostSocket();
        socket.OnSend = _ => [Msg(MessageTypes.PairingPinResponse)];

        var info = await Bounded(new PairingClient(socket).RequestPinAsync(CancellationToken.None));

        Assert.Null(info);
    }

    [Fact]
    public async Task RequestPin_SkipsStrayFramesBeforeThePinResponse()
    {
        var socket = new HostSocket();
        socket.OnSend = _ =>
        [
            Msg(MessageTypes.PairingError),
            Msg(MessageTypes.PairingPinResponse, b => b.PinInfo = new PairingPinInfo(Pin, 9)),
        ];

        var info = await Bounded(new PairingClient(socket).RequestPinAsync(CancellationToken.None));

        Assert.Equal(Pin, info!.Pin);
    }

    [Fact]
    public async Task RequestPin_SocketClosesFirst_ReturnsNullWithoutReadingAgain()
    {
        var socket = new HostSocket();

        var info = await Bounded(new PairingClient(socket).RequestPinAsync(CancellationToken.None));

        Assert.Null(info);
        Assert.Equal(1, socket.ReceiveCalls);
    }

    [Fact]
    public async Task RequestPin_AlreadyCancelled_ReturnsNullWithoutReading()
    {
        var socket = new HostSocket();
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        var info = await Bounded(new PairingClient(socket).RequestPinAsync(cts.Token));

        Assert.Null(info);
        Assert.Equal(0, socket.ReceiveCalls);
    }

    [Fact]
    public async Task RequestPin_CancelledWhileWaiting_Throws()
    {
        var socket = new HostSocket { HangWhenEmpty = true };
        using var cts = new CancellationTokenSource();
        socket.BeforeHang = cts.Cancel;

        var act = () => Bounded(new PairingClient(socket).RequestPinAsync(cts.Token));

        await Assert.ThrowsAnyAsync<OperationCanceledException>(act);
    }

    // ── Block detail (RemEx-ctcxv.27) ────────────────────────────────────

    private static RemexMessage BlockedError(string? code, int seconds) => new()
    {
        Type = MessageTypes.PairingError,
        ErrorText = "This PC isn't accepting pairing from the phone right now. Open pairing on the PC and try again.",
        PairingErrorInfo = new PairingErrorInfo { Code = code, RetryAfterSeconds = seconds },
    };

    private static async Task<PairingClient> StartAgainstAsync(RemexMessage reply)
    {
        var socket = new HostSocket();
        socket.OnSend = sent => sent.Type == MessageTypes.PairingRequest ? [reply] : [];
        var client = new PairingClient(socket);
        Assert.Null(await Bounded(client.StartPairingAsync("Pixel", "1.0", CancellationToken.None)));
        return client;
    }

    [Fact]
    public async Task Start_ABlockedRefusal_ReportsBlockedWithTheSeconds()
    {
        var client = await StartAgainstAsync(BlockedError(PairingProtocol.ErrorCodeBlocked, 30));

        Assert.Equal(PairingClientFailure.Blocked, client.LastFailure);
        Assert.Equal(30, client.LastBlockSeconds);
    }

    [Theory]
    [InlineData(null, 0, PairingClientFailure.Refused, 0)]
    [InlineData("something-else", 30, PairingClientFailure.Refused, 0)]
    [InlineData("blocked", 0, PairingClientFailure.Refused, 0)]
    [InlineData("blocked", 5000, PairingClientFailure.Blocked, 900)]
    public async Task Start_ARefusalWithoutBlockFields_IsAPlainRefusal(
        string? code, int seconds, PairingClientFailure expected, int expectedSeconds)
    {
        var reply = code is null && seconds == 0
            ? Msg(MessageTypes.PairingError, b => b.Error = "refused")
            : BlockedError(code, seconds);

        var client = await StartAgainstAsync(reply);

        Assert.Equal(expected, client.LastFailure);
        Assert.Equal(expectedSeconds, client.LastBlockSeconds);
    }

    [Fact]
    public async Task Complete_TheWrongPinThatStartsABlock_ReportsBlockedWithTheSeconds()
    {
        var (client, socket, _, response) = await StartedAsync(v2: true);
        socket.OnSend = sent => sent.Type == MessageTypes.PairingComplete
            ? [BlockedError(PairingProtocol.ErrorCodeBlocked, 30)]
            : [];

        Assert.False(await Bounded(client.CompletePairingAsync("000000", response, CancellationToken.None)));

        Assert.Equal(PairingClientFailure.Blocked, client.LastFailure);
        Assert.Equal(30, client.LastBlockSeconds);
        Assert.Null(client.LastReconnectSecretBase64);
    }

    [Fact]
    public async Task Complete_APlainWrongPin_IsStillPinRejected()
    {
        var (client, socket, _, response) = await StartedAsync(v2: true);
        socket.OnSend = sent => sent.Type == MessageTypes.PairingComplete
            ? [Msg(MessageTypes.PairingError, b => b.Error = "PIN verification failed. Please try again.")]
            : [];

        Assert.False(await Bounded(client.CompletePairingAsync("000000", response, CancellationToken.None)));

        Assert.Equal(PairingClientFailure.PinRejected, client.LastFailure);
        Assert.Equal(0, client.LastBlockSeconds);
    }

    [Fact]
    public void PairingErrorInfo_RoundTripsThroughTheSerializer_AndIsAbsentWhenUnset()
    {
        var json = Encoding.UTF8.GetString(MessageSerializer.Serialize(BlockedError(PairingProtocol.ErrorCodeBlocked, 30)));
        Assert.Contains("\"pairingErrorInfo\"", json, StringComparison.Ordinal);
        Assert.Contains("\"code\":\"blocked\"", json, StringComparison.Ordinal);
        Assert.Contains("\"retryAfterSeconds\":30", json, StringComparison.Ordinal);

        var back = MessageSerializer.Deserialize(Encoding.UTF8.GetBytes(json))!;
        Assert.Equal(PairingProtocol.ErrorCodeBlocked, back.PairingErrorInfo?.Code);
        Assert.Equal(30, back.PairingErrorInfo?.RetryAfterSeconds);

        var bare = Encoding.UTF8.GetString(MessageSerializer.Serialize(Msg(MessageTypes.PairingError, b => b.Error = "x")));
        Assert.DoesNotContain("pairingErrorInfo", bare, StringComparison.Ordinal);
    }

    [Fact]
    public void BlockedResult_IsTheNativeErrorTextTheAppParses() =>
        Assert.Equal("ERROR: PAIR_BLOCKED: 30", PairingErrorCodes.BlockedResult(30));
}

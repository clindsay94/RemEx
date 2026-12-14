using System.Net.WebSockets;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Remex.Agent.Handlers;
using Remex.Agent.Services;
using Remex.Agent.Services.Media;
using Remex.Agent.Services.Security;
using Remex.Agent.Services.Telemetry;
using Remex.Agent.Services.Theme;
using Remex.Core.Messages;
using Remex.Core.Models;
using Remex.Core.Services;
using Xunit;

namespace Remex.Agent.Tests;

/// <summary>
/// What a <c>/ws</c> connection is sent before it authenticates (RemEx-ctcxv.7): host_info, and not
/// the launcher list, telemetry or now-playing. Those start once, when a reconnect proof or a pairing
/// verifies, and never on a failed proof.
/// </summary>
public sealed class PreAuthDisclosureTests
{
    private const string ClientId = "preauth-phone";

    // Two sampler ticks, so an unpaired socket that was being streamed to would have been sent one.
    private const int HoldMs = 2500;

    private sealed class ScriptSocket(int holdMs, params Func<ScriptSocket, string?>[] script) : WebSocket
    {
        private int _next;
        private readonly List<RemexMessage> _sent = [];

        public List<RemexMessage> Sent
        {
            get { lock (_sent) return [.. _sent]; }
        }

        public override Task SendAsync(ArraySegment<byte> buffer, WebSocketMessageType t, bool e, CancellationToken c)
        {
            var message = MessageSerializer.Deserialize(buffer.AsSpan());
            if (message is not null)
            {
                lock (_sent) _sent.Add(message);
            }

            return Task.CompletedTask;
        }

        public override async Task<WebSocketReceiveResult> ReceiveAsync(ArraySegment<byte> b, CancellationToken c)
        {
            while (_next < script.Length)
            {
                var json = script[_next++](this);
                if (json is null) continue;

                var payload = System.Text.Encoding.UTF8.GetBytes(json);
                payload.AsSpan().CopyTo(b.AsSpan());
                return new WebSocketReceiveResult(payload.Length, WebSocketMessageType.Text, true);
            }

            await Task.Delay(holdMs, c);
            return new WebSocketReceiveResult(0, WebSocketMessageType.Close, true);
        }

        public override WebSocketCloseStatus? CloseStatus => null;
        public override string? CloseStatusDescription => null;
        public override WebSocketState State => WebSocketState.Open;
        public override string? SubProtocol => null;
        public override void Abort() { }
        public override Task CloseAsync(WebSocketCloseStatus s, string? d, CancellationToken c) => Task.CompletedTask;
        public override Task CloseOutputAsync(WebSocketCloseStatus s, string? d, CancellationToken c) => Task.CompletedTask;
        public override void Dispose() { }
    }

    private sealed class StubTelemetryService : ITelemetryService
    {
        public Task<TelemetryPayload> GetTelemetryAsync(CancellationToken ct = default)
            => Task.FromResult(new TelemetryPayload
            {
                Sensors =
                [
                    new SensorReading { Name = "Total CPU Usage", Value = 42, Unit = "%", Category = "CPU", Source = "Test" },
                ],
            });
    }

    private static string Json(RemexMessage message) =>
        System.Text.Encoding.UTF8.GetString(MessageSerializer.Serialize(message));

    private static Func<ScriptSocket, string?> Ping(string? clientId) =>
        _ => Json(new RemexMessage { Type = MessageTypes.Ping, ClientId = clientId, Timestamp = 7 });

    private static Func<ScriptSocket, string?> Proof(byte[] secret) => socket =>
    {
        var challenge = socket.Sent.Last(m => m.Type == MessageTypes.ReconnectChallenge);
        var nonce = Convert.FromBase64String(challenge.ReconnectChallenge!.NonceBase64);
        return Json(new RemexMessage
        {
            Type = MessageTypes.ReconnectProof,
            ClientId = ClientId,
            ReconnectProof = new ReconnectProof
            {
                ClientId = ClientId,
                ProofHmacBase64 = Convert.ToBase64String(HMACSHA256.HashData(secret, nonce)),
            },
        });
    };

    private static async Task<MediaPlaybackState> NeverAsync(CancellationToken ct)
    {
        await Task.Delay(Timeout.Infinite, ct);
        throw new OperationCanceledException(ct);
    }

    private sealed record Run(
        List<RemexMessage> Sent, int MaxConsumers, int ConsumersAfter, int DistinctSamples, Mock<IMediaSessionMonitor> Media);

    private static async Task<Run> RunAsync(ScriptSocket socket, bool isLoopback, byte[] secret)
    {
        var dir = Directory.CreateTempSubdirectory("remex-preauth-");
        var registry = new PairedClientRegistry(
            NullLogger<PairedClientRegistry>.Instance, Path.Combine(dir.FullName, "paired_clients.json"));
        registry.RegisterClient(ClientId, secret);

        var demand = new SamplingDemand();
        using var testLease = demand.Acquire();
        var sampler = new TelemetryBackgroundService(
            new StubTelemetryService(), NullLogger<TelemetryBackgroundService>.Instance, demand);
        await sampler.StartAsync(CancellationToken.None);

        var deadline = DateTime.UtcNow.AddSeconds(5);
        while (sampler.CurrentSnapshot is null && DateTime.UtcNow < deadline)
            await Task.Delay(10);
        Assert.NotNull(sampler.CurrentSnapshot);

        var launcher = new Mock<ILauncherStorageService>();
        launcher.Setup(l => l.LoadEntriesAsync()).ReturnsAsync([new AppEntry(Guid.NewGuid(), "Notepad", "notepad.exe", "", null, 0, false)]);

        var media = new Mock<IMediaSessionMonitor>();
        media.SetupGet(m => m.IsSupported).Returns(true);
        media.Setup(m => m.AcquireDemand()).Returns(Mock.Of<IDisposable>());
        var playing = new MediaPlaybackState { Title = "Song" };
        media.Setup(m => m.WaitForNextAsync(It.IsAny<MediaPlaybackState?>(), It.IsAny<CancellationToken>()))
            .Returns((MediaPlaybackState? sent, CancellationToken c) => sent is null ? Task.FromResult(playing) : NeverAsync(c));

        var fileSvc = Mock.Of<Remex.Core.Services.FileTransfer.IFileTransferService>();
        var trust = Mock.Of<Remex.Core.Services.FileTransfer.IFileTrustService>();
        var volumes = new Remex.Agent.Services.FileTransfer.VolumeEnumerator(
            NullLogger<Remex.Agent.Services.FileTransfer.VolumeEnumerator>.Instance);

        var handler = new PingPongHandler(
            NullLogger<PingPongHandler>.Instance,
            sampler,
            Mock.Of<Remex.Core.Services.Command.ISystemCommandService>(),
            Mock.Of<Remex.Core.Services.Network.IWakeOnLanService>(),
            launcher.Object,
            Mock.Of<IAppLauncherService>(),
            Mock.Of<IProcessMonitorService>(),
            Mock.Of<IHostCapabilitiesProvider>(),
            Mock.Of<IInputSimulationService>(),
            null!,
            null!,
            new FileTransferHandler(
                NullLogger<FileTransferHandler>.Instance, fileSvc, trust, volumes,
                new Remex.Agent.Services.FileTransfer.SharedRootReadResolver(fileSvc, trust, volumes)),
            null!,
            registry,
            null!,
            new ClientSessionRegistry(),
            new PairedClientNameStore(
                NullLogger<PairedClientNameStore>.Instance, Path.Combine(dir.FullName, "names.json")),
            new PairedDeviceActivityStore(
                NullLogger<PairedDeviceActivityStore>.Instance, Path.Combine(dir.FullName, "activity.json")),
            new FakeHostClipboard(),
            media.Object,
            new PhoneThemeSnapshotStore());

        var maxConsumers = 0;
        var samples = new HashSet<object>(ReferenceEqualityComparer.Instance);
        try
        {
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(15));
            var run = handler.HandleAsync(
                socket, isLoopback, isTrustedForPinAutoFetch: false,
                remoteAddress: isLoopback ? "127.0.0.1" : "192.168.1.50", cts.Token);

            while (!run.IsCompleted)
            {
                maxConsumers = Math.Max(maxConsumers, demand.Consumers);
                if (sampler.CurrentSnapshot is { } snapshot) samples.Add(snapshot);
                await Task.Delay(20);
            }

            await run;
        }
        finally
        {
            handler.Dispose();
            await sampler.StopAsync(CancellationToken.None);
            try { dir.Delete(recursive: true); } catch { /* best-effort */ }
        }

        return new Run(socket.Sent, maxConsumers, demand.Consumers, samples.Count, media);
    }

    private static void AssertNothingButHostInfoDisclosed(Run run)
    {
        Assert.True(run.DistinctSamples >= 2, $"the sampler published {run.DistinctSamples} sample(s) while the socket was held");
        Assert.Contains(run.Sent, m => m.Type == MessageTypes.HostInfo);
        Assert.DoesNotContain(run.Sent, m => m.Type == MessageTypes.Telemetry);
        Assert.DoesNotContain(run.Sent, m => m.Type == MessageTypes.LauncherSync);
        Assert.DoesNotContain(run.Sent, m => m.Type == MessageTypes.MediaState);
        Assert.Equal(1, run.MaxConsumers);
        run.Media.Verify(m => m.AcquireDemand(), Times.Never);
        run.Media.Verify(m => m.WaitForNextAsync(It.IsAny<MediaPlaybackState?>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task AnUnpairedPeerWithNoClientIdGetsHostInfoAndNothingElse()
    {
        var secret = RandomNumberGenerator.GetBytes(32);
        var run = await RunAsync(new ScriptSocket(HoldMs, Ping(null)), isLoopback: false, secret);

        AssertNothingButHostInfoDisclosed(run);
    }

    [Fact]
    public async Task AKnownClientIdThatLeavesTheChallengeUnansweredGetsNothingElse()
    {
        var secret = RandomNumberGenerator.GetBytes(32);
        var run = await RunAsync(new ScriptSocket(HoldMs, Ping(ClientId)), isLoopback: false, secret);

        Assert.Contains(run.Sent, m => m.Type == MessageTypes.ReconnectChallenge);
        AssertNothingButHostInfoDisclosed(run);
    }

    [Fact]
    public async Task AProofMadeWithTheWrongSecretStartsNothing()
    {
        var secret = RandomNumberGenerator.GetBytes(32);
        var wrong = RandomNumberGenerator.GetBytes(32);
        var run = await RunAsync(
            new ScriptSocket(HoldMs, Ping(ClientId), Proof(wrong)), isLoopback: false, secret);

        Assert.DoesNotContain(run.Sent, m => m.Type == MessageTypes.ReconnectResult);
        AssertNothingButHostInfoDisclosed(run);
    }

    [Fact]
    public async Task AValidProofStartsTheLauncherListTelemetryAndMediaOnceAndOnlyAfterTheAck()
    {
        var secret = RandomNumberGenerator.GetBytes(32);
        var run = await RunAsync(
            new ScriptSocket(HoldMs, Ping(ClientId), Proof(secret)), isLoopback: false, secret);

        var sent = run.Sent;
        var ack = sent.FindIndex(m => m.Type == MessageTypes.ReconnectResult && m.ReconnectResult?.Success == true);
        Assert.True(ack >= 0, "the proof was never acknowledged");

        Assert.Single(sent, m => m.Type == MessageTypes.LauncherSync);
        Assert.True(sent.FindIndex(m => m.Type == MessageTypes.LauncherSync) > ack);

        Assert.Contains(sent, m => m.Type == MessageTypes.Telemetry);
        Assert.True(sent.FindIndex(m => m.Type == MessageTypes.Telemetry) > ack);
        Assert.Contains(sent, m => m.Type == MessageTypes.MediaState);
        Assert.True(sent.FindIndex(m => m.Type == MessageTypes.MediaState) > ack);

        Assert.Equal(2, run.MaxConsumers);
        Assert.Equal(1, run.ConsumersAfter);
        run.Media.Verify(m => m.AcquireDemand(), Times.Once);
    }

    [Fact]
    public async Task TheLocalUiStillGetsHostInfoThenTheLauncherListAndNoStreams()
    {
        var secret = RandomNumberGenerator.GetBytes(32);
        var run = await RunAsync(new ScriptSocket(1200), isLoopback: true, secret);

        Assert.True(run.Sent.Count >= 2, $"expected at least two frames; got {run.Sent.Count}");
        Assert.Equal(MessageTypes.HostInfo, run.Sent[0].Type);
        Assert.Equal(MessageTypes.LauncherSync, run.Sent[1].Type);
        Assert.DoesNotContain(run.Sent, m => m.Type == MessageTypes.Telemetry);
        Assert.DoesNotContain(run.Sent, m => m.Type == MessageTypes.MediaState);
        Assert.Equal(1, run.MaxConsumers);
        run.Media.Verify(m => m.AcquireDemand(), Times.Never);
    }

    /// <summary>
    /// Second guard behind the behavioural tests: the three start sites, and the pairing one after
    /// the pairing_complete reply. RemEx-i9r99 rewrites that reply in the same arm.
    /// </summary>
    [Fact]
    public void HandleAsyncStartsTheAuthenticatedOutputsFromExactlyThreePlaces()
    {
        var source = File.ReadAllText(FindRepoFile("remex.agent", "Handlers", "PingPongHandler.cs"));
        Assert.Contains("public async Task HandleAsync(", source);

        Assert.Single(Regex.Matches(source, @"async Task StartAuthenticatedOutputsAsync\(\)"));
        var calls = Regex.Matches(source, @"await StartAuthenticatedOutputsAsync\(\);");
        Assert.NotEmpty(calls);
        Assert.Equal(3, calls.Count);

        var arm = source.IndexOf("case MessageTypes.PairingComplete:", StringComparison.Ordinal);
        var nextArm = source.IndexOf("case MessageTypes.PairingPinRequest:", arm, StringComparison.Ordinal);
        var reply = source.IndexOf("SendAsync(webSocket, completeResponse", arm, StringComparison.Ordinal);
        var start = source.IndexOf("await StartAuthenticatedOutputsAsync();", arm, StringComparison.Ordinal);
        Assert.True(arm >= 0 && nextArm > arm && reply > arm, "the pairing_complete arm moved; update this pin");
        Assert.True(start > reply && start < nextArm, "the pairing start must follow the pairing_complete reply, inside that arm");
    }

    private static string FindRepoFile(params string[] parts)
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            var candidate = Path.Combine([dir.FullName, .. parts]);
            if (File.Exists(candidate)) return candidate;
        }

        throw new FileNotFoundException(string.Join('/', parts));
    }

    private sealed class NonLoopbackStartupFilter : IStartupFilter
    {
        public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) => builder =>
        {
            builder.Use((context, nextMiddleware) =>
            {
                context.Connection.RemoteIpAddress = System.Net.IPAddress.Parse("192.168.1.100");
                return nextMiddleware();
            });
            next(builder);
        };
    }

    /// <summary>
    /// A real pairing through the real <c>/ws</c> endpoint on a non-loopback connection: nothing but
    /// host_info and pairing traffic before it, even after a sampler tick, then the reply, then one launcher list, then telemetry (K10).
    /// </summary>
    [Fact]
    public async Task AFreshPairingGetsTheReplyFirstThenOneLauncherListThenTelemetry()
    {
        using var factory = new RemexHostFactory().WithServices(services =>
        {
            services.AddSingleton<IStartupFilter, NonLoopbackStartupFilter>();
            services.AddSingleton<ITelemetryService, StubTelemetryService>();
        });
        var pairingService = factory.Services.GetRequiredService<PairingService>();
        pairingService.CancelPairing();

        using var bounded = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        var wsClient = factory.Server.CreateWebSocketClient();
        using var ws = await wsClient.ConnectAsync(new Uri("ws://localhost/ws"), bounded.Token);

        // Sit unpaired for longer than one sampler tick, so a socket that was streamed to before
        // pairing would have a telemetry frame queued ahead of the pairing_response.
        await Task.Delay(TelemetryBackgroundService.SamplePeriod + TimeSpan.FromMilliseconds(500), bounded.Token);

        using var clientEcdh = ECDiffieHellman.Create(ECCurve.NamedCurves.nistP256);
        await MessageSerializer.SendAsync(ws, new RemexMessage
        {
            Type = MessageTypes.PairingRequest,
            ClientId = ClientId,
            PairingRequest = new PairingRequest
            {
                ClientPublicKeyBase64 = Convert.ToBase64String(clientEcdh.PublicKey.ExportSubjectPublicKeyInfo()),
                ClientName = "Pre-auth phone",
                ClientVersion = "2.0.0",
                PairingVersion = PairingProtocol.CurrentVersion,
                ClientId = ClientId,
            },
        }, bounded.Token);

        var beforePairing = new List<RemexMessage>();
        RemexMessage? pairingResponse = null;
        while (pairingResponse is null)
        {
            var message = await MessageSerializer.ReceiveAsync(ws, bounded.Token);
            Assert.NotNull(message);
            beforePairing.Add(message!);
            if (message!.Type == MessageTypes.PairingResponse) pairingResponse = message;
        }

        Assert.Contains(beforePairing, m => m.Type == MessageTypes.HostInfo);
        Assert.DoesNotContain(beforePairing, m => m.Type == MessageTypes.Telemetry);
        Assert.DoesNotContain(beforePairing, m => m.Type is MessageTypes.LauncherSync or MessageTypes.Telemetry or MessageTypes.MediaState);

        using var hostPeer = ECDiffieHellman.Create();
        hostPeer.ImportSubjectPublicKeyInfo(
            Convert.FromBase64String(pairingResponse.PairingResponse!.HostPublicKeyBase64), out _);
        var sessionKey = HKDF.DeriveKey(
            HashAlgorithmName.SHA256,
            clientEcdh.DeriveRawSecretAgreement(hostPeer.PublicKey),
            outputLength: 32,
            salt: Convert.FromBase64String(pairingResponse.PairingResponse.CertificateSpkiHashBase64),
            info: System.Text.Encoding.UTF8.GetBytes("remex-pair-v1"));

        await MessageSerializer.SendAsync(ws, new RemexMessage
        {
            Type = MessageTypes.PairingComplete,
            ClientId = ClientId,
            PairingComplete = new PairingComplete
            {
                ClientId = ClientId,
                ClientPinHmacBase64 = Convert.ToBase64String(HMACSHA256.HashData(
                    sessionKey, System.Text.Encoding.UTF8.GetBytes("ack:" + pairingService.GetActivePin()))),
            },
        }, bounded.Token);

        var afterPairing = new List<RemexMessage>();
        while (!afterPairing.Any(m => m.Type == MessageTypes.Telemetry))
        {
            var message = await MessageSerializer.ReceiveAsync(ws, bounded.Token);
            Assert.NotNull(message);
            afterPairing.Add(message!);
        }

        var reply = afterPairing.FindIndex(m => m.Type == MessageTypes.PairingComplete);
        Assert.Equal(0, reply);
        Assert.True(afterPairing[reply].CommandSuccess);
        Assert.Single(afterPairing, m => m.Type == MessageTypes.LauncherSync);
        var launcherSync = afterPairing.FindIndex(m => m.Type == MessageTypes.LauncherSync);
        var telemetry = afterPairing.FindIndex(m => m.Type == MessageTypes.Telemetry);
        Assert.True(reply < launcherSync && launcherSync < telemetry,
            $"order was: {string.Join(", ", afterPairing.Select(m => m.Type))}");
    }
}

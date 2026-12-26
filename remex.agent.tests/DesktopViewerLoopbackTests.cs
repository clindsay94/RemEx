using System.IO;
using System.Net.WebSockets;
using Microsoft.Extensions.DependencyInjection;
using Remex.Agent.Services.RemoteDesktop;
using Remex.Core;
using Remex.Core.Messages;
using Remex.Core.Models;
using Remex.Core.Services;
using Remex.Desktop.Services;

namespace Remex.Agent.Tests;

/// <summary>
/// The watching indicator through the real <c>/ws/desktop</c> delegate (RemEx-vvzv5). TestServer
/// reports a null remote address, so every connection here is loopback: local UI plumbing, never a
/// phone, and never something the indicator may announce.
/// </summary>
public sealed class DesktopViewerLoopbackTests
{
    private static RemexHostFactory Factory() =>
        new RemexHostFactory().WithServices(services =>
        {
            services.AddSingleton<IScreenCaptureService>(new FakeScreenCaptureService());
            services.AddSingleton<Remex.Agent.Services.IHostCapabilitiesProvider, DesktopReadyHostCapabilitiesProvider>();
            services.Configure<Microsoft.Extensions.Hosting.HostOptions>(opts =>
            {
                opts.BackgroundServiceExceptionBehavior =
                    Microsoft.Extensions.Hosting.BackgroundServiceExceptionBehavior.Ignore;
            });
        });

    [Fact]
    public void TheViewerSource_IsTheSameRegistryTheDelegateUses()
    {
        using var factory = Factory();

        var source = factory.Services.GetRequiredService<IDesktopViewerSource>();
        var registry = factory.Services.GetRequiredService<DesktopSessionRegistry>();

        Assert.Same(registry, source);
    }

    // Defect: drop the !isLoopbackDesktop gate on the viewing callback in HostBootstrapper.
    [Fact]
    public async Task ALoopbackStream_NeverAppearsInTheSnapshot()
    {
        using var factory = Factory();
        var source = factory.Services.GetRequiredService<IDesktopViewerSource>();
        var registry = factory.Services.GetRequiredService<DesktopSessionRegistry>();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));

        // A non-blank, non-paired id: loopback admits it and registers it under that key, so only the
        // loopback gate stands between this stream and a viewer entry.
        using var ws = await factory.Server.CreateLocalUiWebSocketClient()
            .ConnectAsync(new Uri("ws://localhost/ws/desktop?clientId=loopback-not-a-phone"), timeout.Token);

        try
        {
            await MessageSerializer.SendAsync(ws, new RemexMessage
            {
                Type = MessageTypes.DesktopStart,
                DesktopConfig = new DesktopConfig { Quality = 50, Scale = 0.5, TargetFps = 10 },
            }, timeout.Token);

            await ReceiveFirstBinaryFrameAsync(ws, timeout.Token);

            // Anti-vacuity: the stream is live and registered, so an empty snapshot means "not
            // announced", not "never got that far".
            Assert.Equal(1, registry.ActiveSessionCount);
            Assert.Empty(source.Snapshot());

            await MessageSerializer.SendAsync(ws, new RemexMessage { Type = MessageTypes.DesktopStop }, timeout.Token);
        }
        finally
        {
            if (ws.State is WebSocketState.Open or WebSocketState.CloseReceived)
            {
                // Best effort: a teardown failure here would mask the assertion above.
                try { await ws.CloseAsync(WebSocketCloseStatus.NormalClosure, "done", CancellationToken.None); }
                catch { /* see above */ }
            }
        }

        Assert.Empty(source.Snapshot());
    }

    // Defect: drop the isLoopback check from DesktopSessionRegistry.RefusesStream.
    [Fact]
    public async Task AStopHold_NeverRefusesLoopback_ThroughTheRealDelegate()
    {
        using var factory = Factory();
        var registry = factory.Services.GetRequiredService<DesktopSessionRegistry>();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        const string clientId = "loopback-held";

        await registry.StopViewerAsync(clientId);
        // Anti-vacuity: the same id from a phone would be refused.
        Assert.True(registry.RefusesStream(clientId, isLoopback: false));

        using var ws = await factory.Server.CreateLocalUiWebSocketClient()
            .ConnectAsync(new Uri($"ws://localhost/ws/desktop?clientId={clientId}"), timeout.Token);
        try
        {
            await MessageSerializer.SendAsync(ws, new RemexMessage
            {
                Type = MessageTypes.DesktopStart,
                DesktopConfig = new DesktopConfig { Quality = 50, Scale = 0.5, TargetFps = 10 },
            }, timeout.Token);

            await ReceiveFirstBinaryFrameAsync(ws, timeout.Token);

            await MessageSerializer.SendAsync(ws, new RemexMessage { Type = MessageTypes.DesktopStop }, timeout.Token);
        }
        finally
        {
            if (ws.State is WebSocketState.Open or WebSocketState.CloseReceived)
            {
                try { await ws.CloseAsync(WebSocketCloseStatus.NormalClosure, "done", CancellationToken.None); }
                catch { /* best effort, as above */ }
            }
        }
    }

    private static async Task ReceiveFirstBinaryFrameAsync(WebSocket ws, CancellationToken ct)
    {
        var buffer = new byte[64 * 1024];
        while (true)
        {
            using var ms = new MemoryStream();
            WebSocketReceiveResult result;
            do
            {
                result = await ws.ReceiveAsync(new ArraySegment<byte>(buffer), ct);
                Assert.NotEqual(WebSocketMessageType.Close, result.MessageType);
                ms.Write(buffer, 0, result.Count);
            }
            while (!result.EndOfMessage);

            if (result.MessageType == WebSocketMessageType.Binary) return;
        }
    }
}

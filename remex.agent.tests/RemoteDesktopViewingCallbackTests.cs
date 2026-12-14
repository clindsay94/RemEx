using System.Net.WebSockets;
using System.Threading.Channels;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Remex.Agent.Handlers;
using Remex.Agent.Services;
using Remex.Agent.Services.Input;
using Remex.Agent.Services.Session;
using Remex.Core.Messages;
using Remex.Core.Models;
using Remex.Core.Services;

namespace Remex.Agent.Tests;

/// <summary>
/// <see cref="RemoteDesktopHandler"/>'s <c>onViewingTarget</c> callback, the "viewing started" and
/// "display switched" edges of the PC watching indicator (RemEx-vvzv5). Viewing starts when
/// <c>desktop_start</c> has been applied and bootstrapped, never at connect or on a display query.
/// </summary>
public sealed class RemoteDesktopViewingCallbackTests
{
    private static readonly TimeSpan Budget = TimeSpan.FromSeconds(15);

    private sealed class ScriptedSocket : WebSocket
    {
        private readonly Channel<byte[]> _incoming = Channel.CreateUnbounded<byte[]>();
        private readonly List<RemexMessage> _sent = [];
        private readonly object _gate = new();
        private WebSocketState _state = WebSocketState.Open;

        public void Receive(RemexMessage message) => _incoming.Writer.TryWrite(MessageSerializer.Serialize(message));

        public void Disconnect() => _incoming.Writer.TryComplete();

        public List<RemexMessage> Sent
        {
            get { lock (_gate) return [.. _sent]; }
        }

        public async Task<RemexMessage> WaitForAsync(Func<RemexMessage, bool> match)
        {
            var deadline = DateTime.UtcNow + Budget;
            while (DateTime.UtcNow < deadline)
            {
                var hit = Sent.FirstOrDefault(match);
                if (hit is not null) return hit;
                await Task.Delay(10);
            }

            throw new TimeoutException("Expected message was never sent. Sent types: " + string.Join(",", Sent.Select(m => m.Type)));
        }

        public override Task SendAsync(ArraySegment<byte> buffer, WebSocketMessageType type, bool endOfMessage, CancellationToken ct)
        {
            if (type == WebSocketMessageType.Text && endOfMessage)
            {
                var message = MessageSerializer.Deserialize(buffer.AsSpan());
                if (message is not null)
                    lock (_gate) _sent.Add(message);
            }

            return Task.CompletedTask;
        }

        public override async Task<WebSocketReceiveResult> ReceiveAsync(ArraySegment<byte> buffer, CancellationToken ct)
        {
            try
            {
                var bytes = await _incoming.Reader.ReadAsync(ct);
                bytes.CopyTo(buffer.AsSpan());
                return new WebSocketReceiveResult(bytes.Length, WebSocketMessageType.Text, true);
            }
            catch (ChannelClosedException)
            {
                _state = WebSocketState.CloseReceived;
                return new WebSocketReceiveResult(0, WebSocketMessageType.Close, true, WebSocketCloseStatus.NormalClosure, "bye");
            }
        }

        public WebSocketCloseStatus? ClosedOutputWith { get; private set; }
        public bool WasAborted { get; private set; }

        public override Task CloseOutputAsync(WebSocketCloseStatus status, string? description, CancellationToken ct)
        {
            ClosedOutputWith ??= status;
            _state = WebSocketState.CloseSent;
            return Task.CompletedTask;
        }

        public override Task CloseAsync(WebSocketCloseStatus status, string? description, CancellationToken ct)
            => CloseOutputAsync(status, description, ct);

        public override WebSocketCloseStatus? CloseStatus => null;
        public override string? CloseStatusDescription => null;
        public override WebSocketState State => _state;
        public override string? SubProtocol => null;

        public override void Abort()
        {
            WasAborted = true;
            _state = WebSocketState.Aborted;
        }
        public override void Dispose() { }
    }

    private sealed class TwoDisplayCapture : IScreenCaptureService
    {
        public int Captures;

        public Task<ReadOnlyMemory<byte>> CaptureScreenAsync(int quality = 50, double scale = 1.0, bool drawCursor = true, CancellationToken ct = default)
        {
            Interlocked.Increment(ref Captures);
            return Task.FromResult<ReadOnlyMemory<byte>>(new byte[] { 0xFF, 0xD8, 0xFF, 0xD9 });
        }

        public (int Width, int Height, int Left, int Top) GetScreenSize() => (1920, 1080, 0, 0);

        public DesktopDisplayCatalog GetDisplayCatalog() => new()
        {
            DisplayListVersion = 7,
            SupportedCaptureModes = [DesktopCaptureMode.VirtualDesktop, DesktopCaptureMode.Monitor],
            Displays =
            [
                new DesktopDisplayInfo { DisplayId = "D1", Name = "Display 1", IsPrimary = true, Width = 1920, Height = 1080 },
                new DesktopDisplayInfo { DisplayId = "D2", Name = "Display 2", Left = 1920, Width = 1920, Height = 1080 },
            ],
        };

        public bool TrySetCaptureTarget(DesktopCaptureTarget target, out string? error)
        {
            if (target.CaptureMode == DesktopCaptureMode.Monitor && target.DisplayId is not ("D1" or "D2"))
            {
                error = "Unknown display.";
                return false;
            }

            error = null;
            return true;
        }
    }

    private sealed class Recorder
    {
        private readonly object _gate = new();
        private readonly List<DesktopCaptureTarget?> _calls = [];
        private readonly List<bool> _stopNoticeFlags = [];

        public bool Throw { get; init; }

        public IReadOnlyList<DesktopCaptureTarget?> Calls
        {
            get { lock (_gate) return [.. _calls]; }
        }

        public IReadOnlyList<bool> StopNoticeFlags
        {
            get { lock (_gate) return [.. _stopNoticeFlags]; }
        }

        public void Record(DesktopCaptureTarget? target, bool supportsStopNotice)
        {
            lock (_gate)
            {
                _calls.Add(target);
                _stopNoticeFlags.Add(supportsStopNotice);
            }

            if (Throw) throw new InvalidOperationException("viewer callback bug");
        }

        public async Task WaitForCountAsync(int count)
        {
            var deadline = DateTime.UtcNow + Budget;
            while (Calls.Count < count && DateTime.UtcNow < deadline)
                await Task.Delay(10);
            Assert.True(Calls.Count >= count, $"Expected {count} viewing callbacks, saw {Calls.Count}.");
        }
    }

    private static Mock<IHostCapabilitiesProvider> Host()
    {
        var host = new Mock<IHostCapabilitiesProvider>();
        host.Setup(h => h.GetCurrent()).Returns(new HostCapabilities { SupportsRemoteDesktop = true });
        return host;
    }

    private static RemoteDesktopHandler NewHandler(IScreenCaptureService capture, Recorder recorder)
        => new(
            NullLogger<RemoteDesktopHandler>.Instance,
            capture,
            Mock.Of<IInputSimulationService>(),
            Mock.Of<IDesktopWindowControlService>(),
            Host().Object,
            Mock.Of<IInteractiveSessionGuard>(),
            onViewingTarget: recorder.Record);

    private static RemexMessage Start(DesktopConfig? config = null)
        => new() { Type = MessageTypes.DesktopStart, DesktopConfig = config };

    private static DesktopConfig SwitchCapableConfig(DesktopCaptureMode mode, string? displayId = null) => new()
    {
        Quality = 50,
        Scale = 0.5,
        TargetFps = 5,
        DesktopProtocolVersion = 1,
        ClientCapabilities = new DesktopClientCapabilities
        {
            SupportsDisplaySelection = true,
            SupportsFrameEnvelope = true,
            SupportsTargetSwitch = true,
        },
        CaptureMode = mode,
        DisplayId = displayId,
        DisplayListVersion = 7,
    };

    private static RemexMessage Switch(string displayId, int? displayListVersion = 7) => new()
    {
        Type = MessageTypes.DesktopTargetSwitch,
        DesktopTargetSwitch = new DesktopTargetSwitchRequest
        {
            Target = new DesktopCaptureTarget { CaptureMode = DesktopCaptureMode.Monitor, DisplayId = displayId },
            DisplayListVersion = displayListVersion,
        },
    };

    private static async Task CompletesWithinBudget(Task task)
    {
        var finished = await Task.WhenAny(task, Task.Delay(Budget));
        Assert.Same(task, finished);
        await task;
    }

    private static async Task WaitForCapturesAsync(TwoDisplayCapture capture, int atLeast)
    {
        var deadline = DateTime.UtcNow + Budget;
        while (Volatile.Read(ref capture.Captures) < atLeast && DateTime.UtcNow < deadline)
            await Task.Delay(10);
        Assert.True(Volatile.Read(ref capture.Captures) >= atLeast, "The stream stopped capturing.");
    }

    [Fact]
    public async Task DesktopStart_RaisesTheCallbackOnce_WithTheAppliedTarget()
    {
        var capture = new TwoDisplayCapture();
        var recorder = new Recorder();
        await using var handler = NewHandler(capture, recorder);
        var socket = new ScriptedSocket();
        var run = handler.HandleAsync(socket, CancellationToken.None);

        socket.Receive(Start(SwitchCapableConfig(DesktopCaptureMode.Monitor, "D2")));
        await socket.WaitForAsync(m => m.Type == MessageTypes.DesktopMeta);
        await recorder.WaitForCountAsync(1);
        socket.Disconnect();
        await CompletesWithinBudget(run);

        var target = Assert.Single(recorder.Calls);
        Assert.NotNull(target);
        Assert.Equal(DesktopCaptureMode.Monitor, target!.CaptureMode);
        Assert.Equal("D2", target.DisplayId);
    }

    [Fact]
    public async Task DesktopStart_WithoutAConfig_RaisesTheCallbackWithANullTarget()
    {
        var recorder = new Recorder();
        await using var handler = NewHandler(new TwoDisplayCapture(), recorder);
        var socket = new ScriptedSocket();
        var run = handler.HandleAsync(socket, CancellationToken.None);

        socket.Receive(Start());
        await recorder.WaitForCountAsync(1);
        socket.Disconnect();
        await CompletesWithinBudget(run);

        Assert.Null(Assert.Single(recorder.Calls));
    }

    [Fact]
    public async Task AQueryOnlySession_NeverRaisesTheCallback()
    {
        var capture = new TwoDisplayCapture();
        var recorder = new Recorder();
        await using var handler = NewHandler(capture, recorder);
        var socket = new ScriptedSocket();
        var run = handler.HandleAsync(socket, CancellationToken.None);

        socket.Receive(new RemexMessage { Type = MessageTypes.DesktopDisplayQuery });
        await socket.WaitForAsync(m => m.Type == MessageTypes.DesktopDisplayList);
        socket.Disconnect();
        await CompletesWithinBudget(run);

        Assert.Empty(recorder.Calls);
        Assert.Equal(0, capture.Captures);
    }

    [Fact]
    public async Task ARejectedDesktopStart_NeverRaisesTheCallback()
    {
        var recorder = new Recorder();
        await using var handler = NewHandler(new TwoDisplayCapture(), recorder);
        var socket = new ScriptedSocket();
        var run = handler.HandleAsync(socket, CancellationToken.None);

        socket.Receive(Start(SwitchCapableConfig(DesktopCaptureMode.Monitor, "GHOST")));
        await socket.WaitForAsync(m => m.Type == MessageTypes.DesktopError);
        socket.Disconnect();
        await CompletesWithinBudget(run);

        Assert.Empty(recorder.Calls);
    }

    [Fact]
    public async Task AGoodTargetSwitch_RaisesTheCallbackAgain_WithTheNewTarget()
    {
        var recorder = new Recorder();
        await using var handler = NewHandler(new TwoDisplayCapture(), recorder);
        var socket = new ScriptedSocket();
        var run = handler.HandleAsync(socket, CancellationToken.None);

        socket.Receive(Start(SwitchCapableConfig(DesktopCaptureMode.VirtualDesktop)));
        await recorder.WaitForCountAsync(1);
        socket.Receive(Switch("D2"));
        await recorder.WaitForCountAsync(2);
        socket.Disconnect();
        await CompletesWithinBudget(run);

        var calls = recorder.Calls;
        Assert.Equal(2, calls.Count);
        Assert.Equal(DesktopCaptureMode.VirtualDesktop, calls[0]!.CaptureMode);
        Assert.Equal(DesktopCaptureMode.Monitor, calls[1]!.CaptureMode);
        Assert.Equal("D2", calls[1]!.DisplayId);
    }

    [Theory]
    [InlineData("GHOST", 7)]
    [InlineData("D2", 6)]
    public async Task AFailedTargetSwitch_DoesNotRaiseTheCallback(string displayId, int displayListVersion)
    {
        var recorder = new Recorder();
        await using var handler = NewHandler(new TwoDisplayCapture(), recorder);
        var socket = new ScriptedSocket();
        var run = handler.HandleAsync(socket, CancellationToken.None);

        socket.Receive(Start(SwitchCapableConfig(DesktopCaptureMode.VirtualDesktop)));
        await recorder.WaitForCountAsync(1);
        socket.Receive(Switch(displayId, displayListVersion));
        await socket.WaitForAsync(m => m.Type == MessageTypes.DesktopError);
        socket.Disconnect();
        await CompletesWithinBudget(run);

        Assert.Single(recorder.Calls);
    }

    [Fact]
    public async Task AThrowingCallback_KeepsTheStreamAlive_AndTheSwitchStillApplies()
    {
        var capture = new TwoDisplayCapture();
        var recorder = new Recorder { Throw = true };
        await using var handler = NewHandler(capture, recorder);
        var socket = new ScriptedSocket();
        var run = handler.HandleAsync(socket, CancellationToken.None);

        socket.Receive(Start(SwitchCapableConfig(DesktopCaptureMode.VirtualDesktop)));
        await recorder.WaitForCountAsync(1);
        var capturesAfterStart = Volatile.Read(ref capture.Captures);
        await WaitForCapturesAsync(capture, capturesAfterStart + 2);
        Assert.False(run.IsCompleted, "A throwing viewer callback ended the stream.");

        var metasBefore = socket.Sent.Count(m => m.Type == MessageTypes.DesktopMeta);
        socket.Receive(Switch("D2"));
        await recorder.WaitForCountAsync(2);
        await socket.WaitForAsync(_ => socket.Sent.Count(m => m.Type == MessageTypes.DesktopMeta) > metasBefore);
        var capturesAfterSwitch = Volatile.Read(ref capture.Captures);
        await WaitForCapturesAsync(capture, capturesAfterSwitch + 2);
        Assert.False(run.IsCompleted, "A throwing viewer callback on a switch ended the stream.");

        socket.Disconnect();
        await CompletesWithinBudget(run);
    }

    private static DesktopConfig StopNoticeConfig() => SwitchCapableConfig(DesktopCaptureMode.VirtualDesktop) with
    {
        ClientCapabilities = new DesktopClientCapabilities
        {
            SupportsDisplaySelection = true,
            SupportsFrameEnvelope = true,
            SupportsTargetSwitch = true,
            SupportsStopNotice = true,
        },
    };

    // Defect: report a constant false instead of _clientCapabilities.SupportsStopNotice.
    [Fact]
    public async Task TheViewingReport_CarriesSupportsStopNotice_AcrossATargetSwitch()
    {
        var recorder = new Recorder();
        await using var handler = NewHandler(new TwoDisplayCapture(), recorder);
        var socket = new ScriptedSocket();
        var run = handler.HandleAsync(socket, CancellationToken.None);

        socket.Receive(Start(StopNoticeConfig()));
        await recorder.WaitForCountAsync(1);
        socket.Receive(Switch("D2"));
        await recorder.WaitForCountAsync(2);
        socket.Disconnect();
        await CompletesWithinBudget(run);

        Assert.Equal(new[] { true, true }, recorder.StopNoticeFlags);
    }

    [Fact]
    public async Task AClientWithoutTheCapability_IsReportedAsNotSupportingStopNotices()
    {
        var recorder = new Recorder();
        await using var handler = NewHandler(new TwoDisplayCapture(), recorder);
        var socket = new ScriptedSocket();
        var run = handler.HandleAsync(socket, CancellationToken.None);

        socket.Receive(Start(SwitchCapableConfig(DesktopCaptureMode.VirtualDesktop)));
        await recorder.WaitForCountAsync(1);
        socket.Disconnect();
        await CompletesWithinBudget(run);

        Assert.Equal(new[] { false }, recorder.StopNoticeFlags);
    }

    // Defect: drop stopNoticeTask from the Task.WhenAny in HandleAsync.
    [Fact]
    public async Task AStopNotice_SendsTheCodedErrorOnce_ThenClosesNormally_WithoutAnAbort()
    {
        var capture = new TwoDisplayCapture();
        var recorder = new Recorder();
        await using var handler = NewHandler(capture, recorder);
        var socket = new ScriptedSocket();
        var notice = new Remex.Agent.Services.RemoteDesktop.DesktopStopNotice();
        using var session = new CancellationTokenSource();
        var run = handler.HandleAsync(socket, session.Token, notice);

        socket.Receive(Start(StopNoticeConfig()));
        await recorder.WaitForCountAsync(1);
        await WaitForCapturesAsync(capture, 1);
        Assert.True(notice.IsListening);

        await notice.RequestAsync();
        await socket.WaitForAsync(m => m.Type == MessageTypes.DesktopError);
        var deadline = DateTime.UtcNow + Budget;
        while (socket.ClosedOutputWith is null && DateTime.UtcNow < deadline) await Task.Delay(10);

        // The phone answers the close.
        socket.Disconnect();
        await CompletesWithinBudget(run);

        var error = Assert.Single(socket.Sent, m => m.Type == MessageTypes.DesktopError);
        Assert.StartsWith(DesktopErrorCodes.StoppedByHost + DesktopErrorCodes.Delimiter, error.ErrorText, StringComparison.Ordinal);
        Assert.True(notice.Delivered);
        Assert.Equal(WebSocketCloseStatus.NormalClosure, socket.ClosedOutputWith);
        Assert.False(socket.WasAborted);
        Assert.False(session.IsCancellationRequested, "The stop needed the fallback cancel.");
        Assert.False(notice.IsListening);
    }

    [Fact]
    public async Task WithoutAStopNotice_TheStreamRunsUntilTheClientLeaves()
    {
        var capture = new TwoDisplayCapture();
        var recorder = new Recorder();
        await using var handler = NewHandler(capture, recorder);
        var socket = new ScriptedSocket();
        var run = handler.HandleAsync(socket, CancellationToken.None, stopNotice: null);

        socket.Receive(Start(StopNoticeConfig()));
        await recorder.WaitForCountAsync(1);
        var captures = Volatile.Read(ref capture.Captures);
        await WaitForCapturesAsync(capture, captures + 2);
        Assert.False(run.IsCompleted);

        socket.Disconnect();
        await CompletesWithinBudget(run);
        Assert.DoesNotContain(socket.Sent, m => m.Type == MessageTypes.DesktopError);
    }
}

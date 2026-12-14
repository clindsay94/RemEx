using System.Diagnostics;
using System.Net.WebSockets;
using Remex.Agent;
using Xunit;

namespace Remex.Agent.Tests;

// RemEx-1w1li: /ws/desktop and /ws/files refuse a failed proof through CloseRefusedAsync, which must never
// throw out to Kestrel when the socket is already aborted, cancelled or stalled.
public class RefusedChannelCloseTests
{
    [Fact]
    public async Task AbortedSocket_IsNotClosed_AndDoesNotThrow()
    {
        var ws = new ScriptedSocket(WebSocketState.Aborted)
        {
            OnClose = _ => throw new WebSocketException(WebSocketError.InvalidState),
        };

        await HostBootstrapper.CloseRefusedAsync(ws, "Proof-of-possession required.");

        Assert.Equal(0, ws.CloseCalls);
    }

    [Fact]
    public async Task CloseThatThrowsCancellation_IsSwallowed()
    {
        var ws = new ScriptedSocket(WebSocketState.Open)
        {
            OnClose = _ => throw new OperationCanceledException(),
        };

        await HostBootstrapper.CloseRefusedAsync(ws, "Proof-of-possession required.");

        Assert.Equal(1, ws.CloseCalls);
    }

    [Fact]
    public async Task CloseThatThrowsWebSocketException_IsSwallowed()
    {
        var ws = new ScriptedSocket(WebSocketState.CloseReceived)
        {
            OnClose = _ => throw new WebSocketException(WebSocketError.ConnectionClosedPrematurely),
        };

        await HostBootstrapper.CloseRefusedAsync(ws, "Proof-of-possession required.");

        Assert.Equal(1, ws.CloseCalls);
    }

    [Fact]
    public async Task CloseThatNeverCompletes_GivesUpWithinItsTimeout()
    {
        var ws = new ScriptedSocket(WebSocketState.Open)
        {
            OnClose = ct => Task.Delay(Timeout.Infinite, ct),
        };

        var watch = Stopwatch.StartNew();
        await HostBootstrapper.CloseRefusedAsync(ws, "Proof-of-possession required.").WaitAsync(TimeSpan.FromSeconds(10));

        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(10), $"took {watch.Elapsed}");
    }

    [Fact]
    public async Task OpenSocket_IsClosedWithPolicyViolation()
    {
        var ws = new ScriptedSocket(WebSocketState.Open);

        await HostBootstrapper.CloseRefusedAsync(ws, "Proof-of-possession required.");

        Assert.Equal(WebSocketCloseStatus.PolicyViolation, ws.CloseStatus);
        Assert.Equal("Proof-of-possession required.", ws.CloseStatusDescription);
    }

    private sealed class ScriptedSocket(WebSocketState state) : WebSocket
    {
        private WebSocketState _state = state;
        private WebSocketCloseStatus? _closeStatus;
        private string? _closeDescription;

        public Func<CancellationToken, Task>? OnClose { get; init; }
        public int CloseCalls { get; private set; }

        public override WebSocketState State => _state;
        public override WebSocketCloseStatus? CloseStatus => _closeStatus;
        public override string? CloseStatusDescription => _closeDescription;
        public override string? SubProtocol => null;
        public override void Abort() => _state = WebSocketState.Aborted;
        public override void Dispose() { }

        public override async Task CloseAsync(WebSocketCloseStatus s, string? d, CancellationToken c)
        {
            CloseCalls++;
            if (OnClose is not null)
                await OnClose(c);
            _closeStatus = s;
            _closeDescription = d;
            _state = WebSocketState.Closed;
        }

        public override Task CloseOutputAsync(WebSocketCloseStatus s, string? d, CancellationToken c)
            => CloseAsync(s, d, c);

        public override Task<WebSocketReceiveResult> ReceiveAsync(ArraySegment<byte> b, CancellationToken c)
            => throw new NotSupportedException();

        public override Task SendAsync(ArraySegment<byte> b, WebSocketMessageType t, bool e, CancellationToken c)
            => throw new NotSupportedException();
    }
}

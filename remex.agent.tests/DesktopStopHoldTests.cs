using System.Net.WebSockets;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using Remex.Agent.Services.RemoteDesktop;
using Remex.Core;
using Remex.Core.Messages;
using Remex.Core.Models;
using Remex.Desktop.Services;

namespace Remex.Agent.Tests;

/// <summary>
/// Stop on the PC's watching pill must stick (RemEx-vvzv5): the phone retries any dropped stream with
/// backoff, so the host refuses that phone's new streams for <see cref="DesktopSessionRegistry.StopHold"/>.
/// The <c>/ws/desktop</c> delegate only calls <see cref="DesktopSessionRegistry.RefusesStream"/> and
/// <see cref="DesktopStopRefusal.RefuseAsync"/>; TestServer is always loopback, so the non-loopback
/// refusal is covered here, at the decision and the message, not through the delegate.
/// </summary>
public sealed class DesktopStopHoldTests
{
    private static readonly TimeSpan Budget = TimeSpan.FromSeconds(10);

    private static readonly DesktopDisplayInfo Left = new()
    {
        DisplayId = "D1", Name = "Left", IsPrimary = true, Left = 0, Top = 0, Width = 1920, Height = 1080,
    };

    private static readonly DesktopDisplayInfo Right = new()
    {
        DisplayId = "D2", Name = "Right", IsPrimary = false, Left = 1920, Top = 0, Width = 2560, Height = 1440,
    };

    private static (DesktopSessionRegistry Registry, FakeTimeProvider Time) Make()
    {
        var time = new FakeTimeProvider(new DateTimeOffset(2026, 11, 13, 12, 0, 0, TimeSpan.Zero));
        return (new DesktopSessionRegistry(NullLogger<DesktopSessionRegistry>.Instance, time), time);
    }

    private static async Task<T> Bounded<T>(Task<T> task)
    {
        Assert.Same(task, await Task.WhenAny(task, Task.Delay(Budget)));
        return await task;
    }

    [Fact]
    public async Task NoStop_NoHold()
    {
        var (registry, _) = Make();
        using var cts = await Bounded(registry.TakeOverAsync("phone-a", TimeSpan.FromMilliseconds(100), CancellationToken.None));

        Assert.False(registry.RefusesStream("phone-a", isLoopback: false));
    }

    // Defect: drop the _stopHolds write from StopViewerAsync.
    [Fact]
    public async Task Stop_HoldsThatClient_AndOnlyThatClient()
    {
        var (registry, _) = Make();
        using var a = await Bounded(registry.TakeOverAsync("phone-a", TimeSpan.FromMilliseconds(100), CancellationToken.None));
        using var b = await Bounded(registry.TakeOverAsync("phone-b", TimeSpan.FromMilliseconds(100), CancellationToken.None));

        Assert.True(await Bounded(((IDesktopViewerSource)registry).StopViewerAsync("phone-a")));

        Assert.True(registry.RefusesStream("phone-a", isLoopback: false));
        Assert.False(registry.RefusesStream("phone-b", isLoopback: false));
    }

    [Fact]
    public async Task Stop_HoldsEvenWhenTheStreamHadAlreadyEnded()
    {
        // The user pressed Stop while the phone was between retries: there is nothing to cancel, but the
        // retry that is coming must still be refused.
        var (registry, _) = Make();

        Assert.False(await Bounded(registry.StopViewerAsync("phone-a")));

        Assert.True(registry.RefusesStream("phone-a", isLoopback: false));
    }

    [Fact]
    public async Task TheHold_EndsByItself_AfterSixtySeconds()
    {
        var (registry, time) = Make();
        await Bounded(registry.StopViewerAsync("phone-a"));

        time.Advance(DesktopSessionRegistry.StopHold - TimeSpan.FromMilliseconds(1));
        Assert.True(registry.RefusesStream("phone-a", isLoopback: false));

        time.Advance(TimeSpan.FromMilliseconds(1));
        Assert.False(registry.RefusesStream("phone-a", isLoopback: false));
        Assert.Equal(TimeSpan.FromSeconds(60), DesktopSessionRegistry.StopHold);
    }

    [Fact]
    public async Task ASecondStop_RestartsTheHold()
    {
        var (registry, time) = Make();
        await Bounded(registry.StopViewerAsync("phone-a"));
        time.Advance(TimeSpan.FromSeconds(50));

        await Bounded(registry.StopViewerAsync("phone-a"));
        time.Advance(TimeSpan.FromSeconds(50));

        Assert.True(registry.RefusesStream("phone-a", isLoopback: false));
    }

    // Defect: start the hold in CancelRegisteredSessionAsync instead of StopViewerAsync.
    [Fact]
    public async Task Revocation_NeverStartsAHold()
    {
        var (registry, _) = Make();
        using var cts = await Bounded(registry.TakeOverAsync("phone-a", TimeSpan.FromMilliseconds(100), CancellationToken.None));

        Assert.True(await Bounded(registry.CancelSessionsForAsync("phone-a")));

        // Anti-vacuity: the cancel really happened.
        Assert.True(cts.Token.IsCancellationRequested);
        Assert.False(registry.RefusesStream("phone-a", isLoopback: false));
    }

    // Defect: drop the isLoopback check from RefusesStream.
    [Fact]
    public async Task Loopback_IsNeverHeld()
    {
        var (registry, _) = Make();
        await Bounded(registry.StopViewerAsync("phone-a"));

        Assert.False(registry.RefusesStream("phone-a", isLoopback: true));
        Assert.True(registry.RefusesStream("phone-a", isLoopback: false));
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public async Task ABlankId_IsNeverHeld(string clientId)
    {
        var (registry, _) = Make();
        await Bounded(registry.StopViewerAsync(clientId));

        Assert.False(registry.RefusesStream(clientId, isLoopback: false));
    }

    // Stands in for a streaming handler that understands the notice: it sends it and drains.
    private static DesktopStopNotice ARespondingHandler(DesktopSessionRegistry registry, string clientId, CancellationTokenSource cts)
    {
        var notice = registry.StopNoticeFor(cts);
        notice.Listen();
        notice.Requested.Register(() =>
        {
            notice.MarkDelivered();
            notice.StopListening();
            registry.MarkDrained(clientId, cts);
        });
        return notice;
    }

    // Defect: drop the TryRemove of the hold in StopViewerAsync.
    [Fact]
    public async Task ACapableViewerToldInBand_IsNotHeld_SoItsOwnStartWorks()
    {
        var (registry, _) = Make();
        var cts = await Bounded(registry.TakeOverAsync("phone-a", TimeSpan.FromMilliseconds(100), CancellationToken.None));
        registry.ReportViewing(cts, "phone-a", "Pixel 9", DesktopCaptureMode.Monitor, [Left], supportsStopNotice: true);
        var notice = ARespondingHandler(registry, "phone-a", cts);

        Assert.True(await Bounded(registry.StopViewerAsync("phone-a")));

        Assert.True(notice.Delivered);
        Assert.False(registry.RefusesStream("phone-a", isLoopback: false));
        // In-band, not by the fallback cancel.
        Assert.False(cts.Token.IsCancellationRequested);
        Assert.Empty(((IDesktopViewerSource)registry).Snapshot());
    }

    // Defect: lift the hold on delivery alone, ignoring the capability.
    [Fact]
    public async Task AnOldViewerToldInBand_IsStillHeld_BecauseItWouldRetry()
    {
        var (registry, _) = Make();
        var cts = await Bounded(registry.TakeOverAsync("phone-a", TimeSpan.FromMilliseconds(100), CancellationToken.None));
        registry.ReportViewing(cts, "phone-a", "Old phone", DesktopCaptureMode.Monitor, [Left]);
        var notice = ARespondingHandler(registry, "phone-a", cts);

        Assert.True(await Bounded(registry.StopViewerAsync("phone-a")));

        Assert.True(notice.Delivered);
        Assert.True(registry.RefusesStream("phone-a", isLoopback: false));
    }

    [Fact]
    public async Task ASessionThatNeverReportedViewing_IsHeld()
    {
        var (registry, _) = Make();
        var cts = await Bounded(registry.TakeOverAsync("phone-a", TimeSpan.FromMilliseconds(100), CancellationToken.None));
        ARespondingHandler(registry, "phone-a", cts);

        await Bounded(registry.StopViewerAsync("phone-a"));

        Assert.True(registry.RefusesStream("phone-a", isLoopback: false));
    }

    // Defect: drop the CancelRegisteredSessionAsync fallback after the notice wait.
    [Fact]
    public async Task AHandlerThatNeverAnswers_IsCancelledAfterTheTimeout_AndTheHoldStays()
    {
        var (registry, time) = Make();
        var cts = await Bounded(registry.TakeOverAsync("phone-a", TimeSpan.FromMilliseconds(100), CancellationToken.None));
        registry.ReportViewing(cts, "phone-a", "Pixel 9", DesktopCaptureMode.Monitor, [Left], supportsStopNotice: true);
        var notice = registry.StopNoticeFor(cts);
        notice.Listen();

        var stop = registry.StopViewerAsync("phone-a");
        var deadline = DateTime.UtcNow + Budget;
        while (!notice.Requested.IsCancellationRequested && DateTime.UtcNow < deadline) await Task.Delay(10);
        await Task.Delay(50);
        Assert.False(cts.Token.IsCancellationRequested, "Cancelled before the notice had its chance.");

        while (!stop.IsCompleted && DateTime.UtcNow < deadline)
        {
            time.Advance(TimeSpan.FromMilliseconds(100));
            await Task.Delay(10);
        }

        Assert.True(await Bounded(stop));
        Assert.True(notice.Requested.IsCancellationRequested);
        Assert.True(cts.Token.IsCancellationRequested);
        Assert.False(notice.Delivered);
        Assert.True(registry.RefusesStream("phone-a", isLoopback: false));
    }

    // Defect: drop the _stopNoticeClients fallback in ReportViewing.
    [Fact]
    public async Task ARestartWithoutCapabilities_DoesNotDropACapablePhoneOntoTheHeldPath()
    {
        var (registry, _) = Make();
        var first = await Bounded(registry.TakeOverAsync("phone-a", TimeSpan.FromMilliseconds(100), CancellationToken.None));
        registry.ReportViewing(first, "phone-a", "Pixel 9", DesktopCaptureMode.Monitor, [Left], supportsStopNotice: true);
        registry.MarkDrained("phone-a", first);

        // A recovery restart that carried no capabilities, then a target re-report from it.
        var second = await Bounded(registry.TakeOverAsync("phone-a", TimeSpan.FromMilliseconds(100), CancellationToken.None));
        registry.ReportViewing(second, "phone-a", "Pixel 9", DesktopCaptureMode.Monitor, [Left]);
        registry.ReportViewing(second, "phone-a", "Pixel 9", DesktopCaptureMode.Monitor, [Right]);
        ARespondingHandler(registry, "phone-a", second);

        await Bounded(registry.StopViewerAsync("phone-a"));

        Assert.False(registry.RefusesStream("phone-a", isLoopback: false));
    }

    [Fact]
    public void TheCode_IsPinned_BecauseThePhoneMatchesItVerbatim()
    {
        Assert.Equal("stopped_by_host", DesktopErrorCodes.StoppedByHost);
    }

    [Fact]
    public async Task ARefusedPhone_GetsOneCodedError_ThenANormalClose()
    {
        var socket = new RecordingSocket();

        await DesktopStopRefusal.RefuseAsync(socket, CancellationToken.None);

        var sent = Assert.Single(socket.Sent);
        Assert.Equal(MessageTypes.DesktopError, sent.Type);
        var parts = sent.ErrorText!.Split(DesktopErrorCodes.Delimiter);
        Assert.Equal(DesktopErrorCodes.StoppedByHost, parts[0]);
        Assert.Equal(string.Empty, parts[1]);
        Assert.Equal(DesktopStopRefusal.EnglishText, parts[2]);
        Assert.Equal(WebSocketCloseStatus.NormalClosure, socket.ClosedWith);
    }

    [Fact]
    public async Task ARefusalToAGonePhone_DoesNotThrow()
    {
        var socket = new RecordingSocket { FailSends = true };

        await DesktopStopRefusal.RefuseAsync(socket, CancellationToken.None);

        Assert.Null(socket.ClosedWith);
    }

    [Fact]
    public void NoEarlierTarget_IsTheWholeDesktop()
    {
        var (registry, _) = Make();

        var (mode, displays) = DesktopViewerDisplays.Resolve(
            registry.ResolveReportedTarget(null), Catalog());

        Assert.Equal(DesktopCaptureMode.VirtualDesktop, mode);
        Assert.Equal(2, displays.Count);
    }

    // Defect: make ResolveReportedTarget return its argument unchanged.
    [Fact]
    public void AStartThatNamesNoTarget_KeepsTheLastMonitor()
    {
        var (registry, _) = Make();
        registry.ResolveReportedTarget(new DesktopCaptureTarget { CaptureMode = DesktopCaptureMode.Monitor, DisplayId = "D2" });

        var (mode, displays) = DesktopViewerDisplays.Resolve(registry.ResolveReportedTarget(null), Catalog());

        Assert.Equal(DesktopCaptureMode.Monitor, mode);
        Assert.Equal("D2", Assert.Single(displays).DisplayId);
    }

    [Fact]
    public void ALaterExplicitTarget_ReplacesTheRememberedOne()
    {
        var (registry, _) = Make();
        registry.ResolveReportedTarget(new DesktopCaptureTarget { CaptureMode = DesktopCaptureMode.Monitor, DisplayId = "D2" });
        registry.ResolveReportedTarget(new DesktopCaptureTarget { CaptureMode = DesktopCaptureMode.VirtualDesktop });

        var (mode, displays) = DesktopViewerDisplays.Resolve(registry.ResolveReportedTarget(null), Catalog());

        Assert.Equal(DesktopCaptureMode.VirtualDesktop, mode);
        Assert.Equal(2, displays.Count);
    }

    private static DesktopDisplayCatalog Catalog() => new()
    {
        SupportedCaptureModes = [DesktopCaptureMode.VirtualDesktop, DesktopCaptureMode.Monitor],
        Displays = [Left, Right],
    };

    private sealed class RecordingSocket : WebSocket
    {
        private WebSocketState _state = WebSocketState.Open;

        public List<RemexMessage> Sent { get; } = [];
        public WebSocketCloseStatus? ClosedWith { get; private set; }
        public bool FailSends { get; init; }

        public override Task SendAsync(ArraySegment<byte> buffer, WebSocketMessageType t, bool e, CancellationToken c)
        {
            if (FailSends)
            {
                _state = WebSocketState.Aborted;
                throw new WebSocketException(WebSocketError.ConnectionClosedPrematurely);
            }

            var message = MessageSerializer.Deserialize(buffer.AsSpan());
            if (message is not null) Sent.Add(message);
            return Task.CompletedTask;
        }

        public override WebSocketState State => _state;
        public override Task<WebSocketReceiveResult> ReceiveAsync(ArraySegment<byte> b, CancellationToken c)
            => throw new NotSupportedException();
        public override WebSocketCloseStatus? CloseStatus => ClosedWith;
        public override string? CloseStatusDescription => null;
        public override string? SubProtocol => null;
        public override void Abort() => _state = WebSocketState.Aborted;

        public override Task CloseAsync(WebSocketCloseStatus s, string? d, CancellationToken c)
        {
            ClosedWith = s;
            _state = WebSocketState.Closed;
            return Task.CompletedTask;
        }

        public override Task CloseOutputAsync(WebSocketCloseStatus s, string? d, CancellationToken c) => CloseAsync(s, d, c);
        public override void Dispose() { }
    }
}

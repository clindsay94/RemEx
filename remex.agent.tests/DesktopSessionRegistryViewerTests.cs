using System.Reflection;
using System.Runtime.CompilerServices;
using Microsoft.Extensions.Logging.Abstractions;
using Remex.Agent.Services.RemoteDesktop;
using Remex.Core.Models;
using Remex.Desktop.Services;

namespace Remex.Agent.Tests;

/// <summary>
/// The viewer half of <see cref="DesktopSessionRegistry"/> that drives the PC watching indicator
/// (RemEx-vvzv5). Kept out of <c>DesktopSessionRegistryTests</c> so that file stays unmodified, which
/// is how the plan proves the take-over and drain semantics did not move.
/// </summary>
public sealed class DesktopSessionRegistryViewerTests
{
    private static readonly TimeSpan ShortDrain = TimeSpan.FromMilliseconds(100);
    private static readonly TimeSpan Budget = TimeSpan.FromSeconds(10);

    private static readonly DesktopDisplayInfo Left = new()
    {
        DisplayId = "D1", Name = "Left", IsPrimary = true, Left = 0, Top = 0, Width = 1920, Height = 1080,
    };

    private static readonly DesktopDisplayInfo Right = new()
    {
        DisplayId = "D2", Name = "Right", IsPrimary = false, Left = 1920, Top = 0, Width = 2560, Height = 1440,
    };

    private static DesktopSessionRegistry MakeRegistry() => new(NullLogger<DesktopSessionRegistry>.Instance);

    private sealed class ChangeCounter
    {
        private int _count;
        public int Count => Volatile.Read(ref _count);
        public void Attach(IDesktopViewerSource source) => source.Changed += () => Interlocked.Increment(ref _count);
    }

    private static async Task<CancellationTokenSource> TakeOver(DesktopSessionRegistry registry, string clientId)
    {
        var task = registry.TakeOverAsync(clientId, ShortDrain, CancellationToken.None);
        var finished = await Task.WhenAny(task, Task.Delay(Budget));
        Assert.Same(task, finished);
        return await task;
    }

    [Fact]
    public async Task TakeOverAlone_IsNotViewing_SnapshotStaysEmptyAndNothingIsRaised()
    {
        var registry = MakeRegistry();
        var changes = new ChangeCounter();
        changes.Attach(registry);

        using var cts = await TakeOver(registry, "phone-a");

        Assert.Empty(((IDesktopViewerSource)registry).Snapshot());
        Assert.Equal(0, changes.Count);
        // Anti-vacuity: the session really is registered, it just is not viewing yet.
        Assert.Equal(1, registry.ActiveSessionCount);
    }

    [Fact]
    public async Task Report_ListsTheViewerAndRaisesOnce_AnIdenticalReportRaisesNothing()
    {
        var registry = MakeRegistry();
        IDesktopViewerSource source = registry;
        var changes = new ChangeCounter();
        changes.Attach(source);
        using var cts = await TakeOver(registry, "phone-a");

        registry.ReportViewing(cts, "phone-a", "Pixel 9", DesktopCaptureMode.Monitor, [Left]);

        var viewer = Assert.Single(source.Snapshot());
        Assert.Equal("phone-a", viewer.ClientId);
        Assert.Equal("Pixel 9", viewer.DeviceName);
        Assert.Equal(DesktopCaptureMode.Monitor, viewer.CaptureMode);
        Assert.Equal("D1", Assert.Single(viewer.Displays).DisplayId);
        Assert.Equal(1, changes.Count);

        // A fresh list with equal contents: record equality alone would call this a change.
        registry.ReportViewing(cts, "phone-a", "Pixel 9", DesktopCaptureMode.Monitor, new List<DesktopDisplayInfo> { Left });

        Assert.Single(source.Snapshot());
        Assert.Equal(1, changes.Count);
    }

    [Fact]
    public async Task Report_WithBlankClientId_IsIgnored()
    {
        var registry = MakeRegistry();
        IDesktopViewerSource source = registry;
        var changes = new ChangeCounter();
        changes.Attach(source);
        using var cts = await TakeOver(registry, string.Empty);

        registry.ReportViewing(cts, string.Empty, "Loopback", DesktopCaptureMode.VirtualDesktop, [Left]);
        registry.ReportViewing(cts, "   ", "Loopback", DesktopCaptureMode.VirtualDesktop, [Left]);

        Assert.Empty(source.Snapshot());
        Assert.Equal(0, changes.Count);
    }

    [Fact]
    public async Task Report_FromASupersededSession_IsIgnored()
    {
        var registry = MakeRegistry();
        IDesktopViewerSource source = registry;
        var first = await TakeOver(registry, "phone-a");
        // The first session never drains, so the take-over proceeds on its short timeout.
        using var second = await TakeOver(registry, "phone-a");
        var changes = new ChangeCounter();
        changes.Attach(source);

        registry.ReportViewing(first, "phone-a", "Pixel 9", DesktopCaptureMode.VirtualDesktop, [Left]);

        Assert.Empty(source.Snapshot());
        Assert.Equal(0, changes.Count);
    }

    [Fact]
    public async Task Drain_RemovesTheViewerAndRaises()
    {
        var registry = MakeRegistry();
        IDesktopViewerSource source = registry;
        using var cts = await TakeOver(registry, "phone-a");
        registry.ReportViewing(cts, "phone-a", "Pixel 9", DesktopCaptureMode.VirtualDesktop, [Left]);
        var changes = new ChangeCounter();
        changes.Attach(source);

        registry.MarkDrained("phone-a", cts);

        Assert.Empty(source.Snapshot());
        Assert.Equal(1, changes.Count);
    }

    [Fact]
    public async Task TakeOver_RemovesThePriorSessionsViewer()
    {
        var registry = MakeRegistry();
        IDesktopViewerSource source = registry;
        var first = await TakeOver(registry, "phone-a");
        registry.ReportViewing(first, "phone-a", "Pixel 9", DesktopCaptureMode.VirtualDesktop, [Left]);
        var changes = new ChangeCounter();
        changes.Attach(source);

        using var second = await TakeOver(registry, "phone-a");

        Assert.Empty(source.Snapshot());
        Assert.True(changes.Count >= 1, "Removing the superseded session's viewer must raise Changed.");
    }

    [Fact]
    public async Task ASupersededSessionsDrain_LeavesTheNewSessionsViewer()
    {
        var registry = MakeRegistry();
        IDesktopViewerSource source = registry;
        var first = await TakeOver(registry, "phone-a");
        registry.ReportViewing(first, "phone-a", "Pixel 9", DesktopCaptureMode.VirtualDesktop, [Left]);
        using var second = await TakeOver(registry, "phone-a");
        registry.ReportViewing(second, "phone-a", "Pixel 9", DesktopCaptureMode.VirtualDesktop, [Left]);

        // The old loop's finally runs late, after the reconnect is already streaming.
        registry.MarkDrained("phone-a", first);

        var viewer = Assert.Single(source.Snapshot());
        Assert.Equal("phone-a", viewer.ClientId);
    }

    [Fact]
    public async Task Changed_IsRaisedAfterTheDrainSignal()
    {
        var registry = MakeRegistry();
        IDesktopViewerSource source = registry;
        using var cts = await TakeOver(registry, "phone-a");
        registry.ReportViewing(cts, "phone-a", "Pixel 9", DesktopCaptureMode.VirtualDesktop, [Left]);

        // The drain signal is private and nothing public waits on it while this session still has a
        // viewer, so it is read the only way it can be. A rename of the field fails here, loudly.
        var field = typeof(DesktopSessionRegistry).GetField("_drainSignals", BindingFlags.Instance | BindingFlags.NonPublic);
        Assert.NotNull(field);
        var signals = Assert.IsType<ConditionalWeakTable<CancellationTokenSource, TaskCompletionSource>>(field!.GetValue(registry));
        Assert.True(signals.TryGetValue(cts, out var signal));
        Assert.False(signal!.Task.IsCompleted);

        bool? signalledWhenRaised = null;
        bool? viewerGoneWhenRaised = null;
        source.Changed += () =>
        {
            signalledWhenRaised = signal.Task.IsCompleted;
            viewerGoneWhenRaised = source.Snapshot().Count == 0;
        };

        registry.MarkDrained("phone-a", cts);

        Assert.True(signalledWhenRaised, "Changed was raised before the drain signal was set, or not at all.");
        Assert.True(viewerGoneWhenRaised, "Changed was raised before the viewer was removed.");
    }

    [Fact]
    public async Task AThrowingSubscriber_BreaksNeitherReportNorDrainNorTakeOver_AndLaterSubscribersStillRun()
    {
        var registry = MakeRegistry();
        IDesktopViewerSource source = registry;
        source.Changed += () => throw new InvalidOperationException("subscriber bug");
        var changes = new ChangeCounter();
        changes.Attach(source);

        var first = await TakeOver(registry, "phone-a");
        registry.ReportViewing(first, "phone-a", "Pixel 9", DesktopCaptureMode.VirtualDesktop, [Left]);
        Assert.Equal(1, changes.Count);

        // Take-over removes the prior viewer and raises; it must still hand back a live session.
        using var second = await TakeOver(registry, "phone-a");
        Assert.False(second.Token.IsCancellationRequested);
        registry.ReportViewing(second, "phone-a", "Pixel 9", DesktopCaptureMode.VirtualDesktop, [Left]);
        Assert.Single(source.Snapshot());

        registry.MarkDrained("phone-a", second);

        Assert.Empty(source.Snapshot());
        Assert.Equal(0, registry.ActiveSessionCount);
        Assert.True(changes.Count >= 3, $"The subscriber after the throwing one ran {changes.Count} times; expected at least 3.");
    }

    [Fact]
    public async Task ATargetReport_AppliesToEveryViewer_BecauseTheCaptureTargetIsHostWide()
    {
        var registry = MakeRegistry();
        IDesktopViewerSource source = registry;
        using var a = await TakeOver(registry, "phone-a");
        using var b = await TakeOver(registry, "phone-b");
        registry.ReportViewing(a, "phone-a", "Pixel 9", DesktopCaptureMode.Monitor, [Left]);
        registry.ReportViewing(b, "phone-b", "Galaxy", DesktopCaptureMode.Monitor, [Left]);

        registry.ReportViewing(b, "phone-b", "Galaxy", DesktopCaptureMode.VirtualDesktop, [Left, Right]);

        var viewers = source.Snapshot();
        Assert.Equal(2, viewers.Count);
        Assert.All(viewers, viewer =>
        {
            Assert.Equal(DesktopCaptureMode.VirtualDesktop, viewer.CaptureMode);
            Assert.Equal(new[] { "D1", "D2" }, viewer.Displays.Select(d => d.DisplayId).OrderBy(id => id));
        });
        // Each viewer keeps its own name.
        Assert.Equal("Pixel 9", viewers.Single(v => v.ClientId == "phone-a").DeviceName);
    }

    [Fact]
    public async Task OnlyOneViewerPerClient()
    {
        var registry = MakeRegistry();
        IDesktopViewerSource source = registry;
        using var cts = await TakeOver(registry, "phone-a");

        registry.ReportViewing(cts, "phone-a", "Pixel 9", DesktopCaptureMode.Monitor, [Left]);
        registry.ReportViewing(cts, "phone-a", "Pixel 9", DesktopCaptureMode.Monitor, [Right]);

        var viewer = Assert.Single(source.Snapshot());
        Assert.Equal("D2", Assert.Single(viewer.Displays).DisplayId);
    }

    [Fact]
    public async Task StopViewer_CancelsThatClientOnly_AndLeavesTheEntryUntilDrain()
    {
        var registry = MakeRegistry();
        IDesktopViewerSource source = registry;
        using var a = await TakeOver(registry, "phone-a");
        using var b = await TakeOver(registry, "phone-b");
        registry.ReportViewing(a, "phone-a", "Pixel 9", DesktopCaptureMode.VirtualDesktop, [Left]);
        registry.ReportViewing(b, "phone-b", "Galaxy", DesktopCaptureMode.VirtualDesktop, [Left]);

        var stopTask = source.StopViewerAsync("phone-a");
        var finished = await Task.WhenAny(stopTask, Task.Delay(Budget));
        Assert.Same(stopTask, finished);

        Assert.True(await stopTask);
        Assert.True(a.Token.IsCancellationRequested);
        Assert.False(b.Token.IsCancellationRequested);
        // The loop's own drain removes it, exactly as for a revoked pairing.
        Assert.Equal(2, source.Snapshot().Count);
        Assert.Equal(2, registry.ActiveSessionCount);

        registry.MarkDrained("phone-a", a);

        Assert.Equal("phone-b", Assert.Single(source.Snapshot()).ClientId);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("phone-nobody")]
    public async Task StopViewer_ReturnsFalse_ForBlankOrUnknownClients(string clientId)
    {
        var registry = MakeRegistry();
        IDesktopViewerSource source = registry;
        using var loopback = await TakeOver(registry, string.Empty);

        var stopTask = source.StopViewerAsync(clientId);
        var finished = await Task.WhenAny(stopTask, Task.Delay(Budget));
        Assert.Same(stopTask, finished);

        Assert.False(await stopTask);
        Assert.False(loopback.Token.IsCancellationRequested);
    }
}

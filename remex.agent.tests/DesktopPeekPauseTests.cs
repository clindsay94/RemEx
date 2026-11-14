using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using Remex.Agent.Services.RemoteDesktop;
using Remex.Core.Models;

namespace Remex.Agent.Tests;

/// <summary>
/// Stop on the PC pauses that phone's live peeks for <see cref="DesktopSessionRegistry.PeekPause"/>
/// (RemEx-xxz5f), separately from the stream hold.
/// </summary>
/// <remarks>
/// Every Stop sets the stream hold too, and <see cref="DesktopSessionRegistry.RefusesPeek"/> is true while
/// that hold is, so these tests go through the in-band Stop of a capable phone: the one path that lifts the
/// stream hold and leaves the peek pause as the only thing refusing.
/// </remarks>
public sealed class DesktopPeekPauseTests
{
    private static readonly TimeSpan Budget = TimeSpan.FromSeconds(10);

    private static readonly DesktopDisplayInfo Display = new()
    {
        DisplayId = "D1", Name = "Main", IsPrimary = true, Left = 0, Top = 0, Width = 1920, Height = 1080,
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

    /// <summary>
    /// A capable phone streaming, then stopped in-band from the PC, so its stream hold is lifted.
    /// </summary>
    internal static async Task StopCapableStreamInBandAsync(DesktopSessionRegistry registry, string clientId)
    {
        var cts = await Bounded(registry.TakeOverAsync(clientId, TimeSpan.FromMilliseconds(100), CancellationToken.None));
        registry.ReportViewing(cts, clientId, "Pixel 9", DesktopCaptureMode.Monitor, [Display], supportsStopNotice: true);
        var notice = registry.StopNoticeFor(cts);
        notice.Listen();
        notice.Requested.Register(() =>
        {
            notice.MarkDelivered();
            notice.StopListening();
            registry.MarkDrained(clientId, cts);
        });

        Assert.True(await Bounded(registry.StopViewerAsync(clientId)));
        Assert.True(notice.Delivered);
    }

    [Fact]
    public void NoStop_NoPause()
    {
        var (registry, _) = Make();

        Assert.False(registry.RefusesPeek("phone-a"));
    }

    // Defect: drop the _peekPauses write from StopViewerAsync.
    [Fact]
    public async Task AnInBandStop_LiftsTheStreamHold_ButPausesPeeks()
    {
        var (registry, _) = Make();

        await StopCapableStreamInBandAsync(registry, "phone-a");

        Assert.False(registry.RefusesStream("phone-a", isLoopback: false));
        Assert.True(registry.RefusesPeek("phone-a"));
        Assert.False(registry.RefusesPeek("phone-b"));
    }

    // Defect: drop the _peekPauses write from StopViewerAsync, or the expiry check in RefusesPeek.
    [Fact]
    public async Task ThePauseEndsAfterSixtySeconds_OnItsOwn()
    {
        var (registry, time) = Make();
        await StopCapableStreamInBandAsync(registry, "phone-a");

        time.Advance(DesktopSessionRegistry.PeekPause - TimeSpan.FromMilliseconds(1));
        Assert.False(registry.RefusesStream("phone-a", isLoopback: false));
        Assert.True(registry.RefusesPeek("phone-a"));

        time.Advance(TimeSpan.FromMilliseconds(1));
        Assert.False(registry.RefusesPeek("phone-a"));
    }

    [Fact]
    public async Task ABlankId_IsNeverPaused()
    {
        var (registry, _) = Make();
        await Bounded(registry.StopViewerAsync(string.Empty));

        Assert.False(registry.RefusesPeek(string.Empty));
    }
}

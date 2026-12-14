using System;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;
using FluentAssertions;
using Remex.Desktop.ViewModels;
using Xunit;

namespace Remex.Desktop.Tests.ViewModels;

/// <summary>
/// The transfer strip follows every queue row. A folder transfer enqueues one row per file, so the bookkeeping on
/// each queue change has to stay linear in the queue's size (RemEx-ctcxv.8).
/// </summary>
public sealed class TransferStripTrackingTests
{
    private static Action<Action> UiThreadStandIn()
    {
        var gate = new object();
        return action => { lock (gate) action(); };
    }

    private static async Task WaitForAsync(Func<bool> condition, string because)
    {
        for (var i = 0; i < 1000 && !condition(); i++)
            await Task.Delay(10);
        condition().Should().BeTrue(because);
    }

    private static TimeSpan TimeEnqueueing(FileTransferQueue queue, int files)
    {
        var clock = Stopwatch.StartNew();
        for (var i = 0; i < files; i++)
            queue.Enqueue(FileTransferQueueKind.Upload, $"photo-{i}.jpg", (_, ct) => Task.Delay(Timeout.Infinite, ct));
        clock.Stop();
        return clock.Elapsed;
    }

    [Fact]
    public async Task EnqueueingALargeFolder_KeepsTrackingLinear_AndTheCountsRight()
    {
        const int files = 6000;

        // A ratio, not a wall-clock bound, so a loaded machine cannot turn it red. Quadrupling the rows costs about 16x
        // with linear work per change; the old per-change List.Contains scan cost about 64x.
        TimeSpan small;
        using (var warmQueue = new FileTransferQueue(UiThreadStandIn()))
        using (var warmVm = new FileTransferViewModel(new ConnectionViewModel(), transferQueue: warmQueue))
        {
            small = TimeEnqueueing(warmQueue, files / 4);
            warmQueue.CancelAll();
        }

        using var queue = new FileTransferQueue(UiThreadStandIn());
        using var vm = new FileTransferViewModel(new ConnectionViewModel(), transferQueue: queue);
        var large = TimeEnqueueing(queue, files);

        (large / small).Should().BeLessThan(30, $"{files / 4} rows took {small}, {files} took {large}");
        vm.ActiveTransferCount.Should().Be(files);
        vm.HasActiveTransfers.Should().BeTrue();

        queue.CancelAll();
        await WaitForAsync(() => !vm.HasActiveTransfers, "cancelling everything leaves nothing active");
        vm.ActiveTransferCount.Should().Be(0);
    }
}

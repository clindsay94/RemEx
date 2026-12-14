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

    [Fact]
    public async Task EnqueueingALargeFolder_KeepsTrackingLinear_AndTheCountsRight()
    {
        const int files = 6000;
        using var queue = new FileTransferQueue(UiThreadStandIn());
        using var vm = new FileTransferViewModel(new ConnectionViewModel(), transferQueue: queue);

        var clock = Stopwatch.StartNew();
        for (var i = 0; i < files; i++)
            queue.Enqueue(FileTransferQueueKind.Upload, $"photo-{i}.jpg", (_, ct) => Task.Delay(Timeout.Infinite, ct));
        clock.Stop();

        // The old per-change List.Contains scan made this sum(k^2) reference compares: tens of seconds here.
        clock.Elapsed.Should().BeLessThan(TimeSpan.FromSeconds(3));
        vm.ActiveTransferCount.Should().Be(files);
        vm.HasActiveTransfers.Should().BeTrue();

        queue.CancelAll();
        await WaitForAsync(() => !vm.HasActiveTransfers, "cancelling everything leaves nothing active");
        vm.ActiveTransferCount.Should().Be(0);
    }
}

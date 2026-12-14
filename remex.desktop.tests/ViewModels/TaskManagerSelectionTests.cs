using System.Collections.Generic;
using System.Linq;
using FluentAssertions;
using Remex.Core.Models;
using Remex.Desktop.ViewModels;
using Xunit;

namespace Remex.Desktop.Tests.ViewModels;

/// <summary>
/// The process list is replaced on every poll with fresh records, so the selected row has to be carried across to the
/// same process in the new list, or the highlight and the Delete-key kill are lost every two seconds (RemEx-ctcxv.10).
/// </summary>
public sealed class TaskManagerSelectionTests
{
    private static List<ProcessInfo> Poll(double cpu, params (int Id, string Name, long Start)[] processes)
    {
        var list = new List<ProcessInfo>();
        foreach (var (id, name, start) in processes)
            list.Add(new ProcessInfo { Id = id, Name = name, CpuUsage = cpu, MemoryUsage = 1024, StartTimeUnixMs = start });
        return list;
    }

    [Fact]
    public void ANewPoll_KeepsTheSameProcessSelected()
    {
        using var vm = new TaskManagerViewModel(new ConnectionViewModel());
        vm.ApplyReceivedProcessList(Poll(1, (10, "alpha", 100), (20, "beta", 200), (30, "gamma", 300)));
        vm.SelectedProcess = vm.Processes.Single(p => p.Id == 20);

        vm.ApplyReceivedProcessList(Poll(5, (10, "alpha", 100), (20, "beta", 200), (30, "gamma", 300)));

        vm.SelectedProcess.Should().NotBeNull();
        vm.SelectedProcess!.Id.Should().Be(20);
        vm.Processes.Should().Contain(vm.SelectedProcess, "the selection has to be an item the list actually shows");
    }

    [Fact]
    public void AProcessThatIsGone_OrWasRelaunchedUnderTheSamePid_ClearsTheSelection()
    {
        using var vm = new TaskManagerViewModel(new ConnectionViewModel());
        vm.ApplyReceivedProcessList(Poll(1, (10, "alpha", 100), (20, "beta", 200)));
        vm.SelectedProcess = vm.Processes.Single(p => p.Id == 20);

        vm.ApplyReceivedProcessList(Poll(1, (10, "alpha", 100), (20, "beta", 999)));

        vm.SelectedProcess.Should().BeNull();
    }
}

using Avalonia;
using Avalonia.Automation.Peers;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Avalonia.VisualTree;
using FluentAssertions;
using Remex.Core.Models;
using Remex.Desktop.Services;
using Remex.Desktop.ViewModels;
using Remex.Desktop.Views;

namespace Remex.Desktop.Render.Tests;

/// <summary>
/// The process list is rebuilt on every poll and the selected row re-selected in the new list (RemEx-ctcxv.10). Through
/// a real two-way-bound ListBox, that must keep the row selected without dragging the list back to it.
/// </summary>
public sealed class TaskManagerListRenderTests
{
    private static List<ProcessInfo> Poll(Func<int, double> cpu)
    {
        var list = new List<ProcessInfo>();
        for (var id = 1; id <= 80; id++)
            list.Add(new ProcessInfo { Id = id, Name = $"proc{id:D2}", CpuUsage = cpu(id), MemoryUsage = 1024, StartTimeUnixMs = id * 10 });
        return list;
    }

    private static void Pump(int rounds = 20)
    {
        for (var i = 0; i < rounds; i++)
        {
            Dispatcher.UIThread.RunJobs();
            Thread.Sleep(10);
        }
    }

    [AvaloniaFact]
    public void APollThatMovesTheSelectedRow_KeepsItSelected_AndLeavesTheScrollAlone()
    {
        using var vm = new TaskManagerViewModel(new ConnectionViewModel { IsConnected = true });
        vm.SortCommand.Execute("Cpu");
        vm.ApplyReceivedProcessList(Poll(id => id));
        var window = new Window { Width = 900, Height = 500, Content = new TaskManagerView { DataContext = vm } };
        window.Show();
        Pump();

        var list = window.GetVisualDescendants().OfType<ListBox>().Single(l => ReferenceEquals(l.ItemsSource, vm.Processes));
        list.SelectedItem = vm.Processes.Single(p => p.Id == 1);
        Pump();
        var scroller = list.GetVisualDescendants().OfType<ScrollViewer>().First();
        scroller.Extent.Height.Should().BeGreaterThan(scroller.Viewport.Height * 2, "the list has to scroll for this to mean anything");
        scroller.Offset = new Vector(0, (scroller.Extent.Height - scroller.Viewport.Height) / 2);
        Pump();
        var offset = scroller.Offset;

        // The CPU sort sends the selected process from one end of the list to the other.
        vm.ApplyReceivedProcessList(Poll(id => 100 - id));
        Pump();

        var selected = list.SelectedItem.Should().BeOfType<ProcessInfo>().Subject;
        selected.Id.Should().Be(1);
        vm.Processes.Should().Contain(selected, "the selection has to be the new poll's record");
        scroller.Offset.Should().Be(offset);
        window.Close();
    }

    /// <summary>
    /// L-015/L-016 (RemEx-a17sh.2): the sort chips read out "Avalonia.Controls.StackPanel" and each row the record's
    /// ToString, "ProcessInfo { Id = 27964, Name = adb, … }".
    /// </summary>
    [AvaloniaFact]
    public void SortChipsAndRows_AreNamedByWhatTheyShow()
    {
        using var vm = new TaskManagerViewModel(new ConnectionViewModel { IsConnected = true });
        vm.ApplyReceivedProcessList(Poll(id => id).Take(5).ToList());
        var window = new Window { Width = 900, Height = 500, Content = new TaskManagerView { DataContext = vm } };
        window.Show();
        Pump();

        var t = LocalizationService.Instance;
        var chipNames = window.GetVisualDescendants().OfType<Button>()
            .Where(b => b.Command == vm.SortCommand)
            .Select(b => ControlAutomationPeer.CreatePeerForElement(b).GetName())
            .ToList();
        chipNames.Should().Equal(t["TaskMgr_SortName"], t["TaskMgr_SortCpu"], t["TaskMgr_SortRam"]);

        var rowNames = window.GetVisualDescendants().OfType<ListBoxItem>()
            .Select(i => ControlAutomationPeer.CreatePeerForElement(i).GetName())
            .ToList();
        rowNames.Should().BeEquivalentTo(vm.Processes.Select(p => p.Name));
        rowNames.Should().NotContain(n => n.Contains("ProcessInfo"));
        window.Close();
    }
}

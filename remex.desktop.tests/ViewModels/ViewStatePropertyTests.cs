using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using FluentAssertions;
using Moq;
using Remex.Core.Models;
using Remex.Core.Services;
using Remex.Core.Services.FileTransfer;
using Remex.Desktop.Services;
using Remex.Desktop.Services.Backup;
using Remex.Desktop.Services.FileTransfer;
using Remex.Desktop.ViewModels;
using Xunit;

namespace Remex.Desktop.Tests.ViewModels;

/// <summary>
/// The view-model halves of RemEx-a17sh.5's loading, empty and error states: an error is never also "empty", and every
/// state goes quiet while a load is in flight.
/// </summary>
public sealed class ViewStatePropertyTests : IDisposable
{
    private DashboardLayoutService? _layoutService;

    public void Dispose() => _layoutService?.Dispose();

    // ─────────────────────────── Processes ───────────────────────────

    [Fact]
    public void Processes_EachListStateIsExclusive()
    {
        using var vm = new TaskManagerViewModel(new ConnectionViewModel { IsConnected = true });
        (vm.ShowNoProcesses, vm.ShowLoadError).Should().Be((false, false), "nothing is known while the first poll is out");

        vm.ApplyReceivedProcessList([]);
        (vm.ShowNoProcesses, vm.ShowLoadError, vm.ShowRefreshBanner).Should().Be((true, false, false));

        vm.HasRefreshError = true;
        (vm.ShowNoProcesses, vm.ShowLoadError, vm.ShowRefreshBanner).Should().Be((false, true, false),
            "a failed load with nothing to show is an error, not an empty PC");

        vm.ApplyReceivedProcessList([new ProcessInfo { Id = 1, Name = "a" }]);
        (vm.ShowNoProcesses, vm.ShowLoadError, vm.ShowRefreshBanner).Should().Be((false, false, true),
            "with a list on screen the failure is the stale-list banner");
    }

    [Fact]
    public void Processes_ASearchThatMatchesNothing_IsNoMatches_NotNoProcesses()
    {
        using var vm = new TaskManagerViewModel(new ConnectionViewModel { IsConnected = true });
        vm.ApplyReceivedProcessList([new ProcessInfo { Id = 1, Name = "a" }]);
        vm.HasRefreshError = true;
        vm.SearchText = "zzz";

        vm.ShowNoMatches.Should().BeTrue();
        vm.ShowNoProcesses.Should().BeFalse();
        vm.ShowLoadError.Should().BeFalse();
    }

    [Fact]
    public void Processes_RaiseTheStatesWhenTheErrorFlagFlips()
    {
        using var vm = new TaskManagerViewModel(new ConnectionViewModel { IsConnected = true });
        vm.ApplyReceivedProcessList([]);
        var raised = new List<string?>();
        ((INotifyPropertyChanged)vm).PropertyChanged += (_, e) => raised.Add(e.PropertyName);

        vm.HasRefreshError = true;

        raised.Should().Contain([nameof(vm.ShowLoadError), nameof(vm.ShowNoProcesses), nameof(vm.ShowRefreshBanner)]);
    }

    // ─────────────────────────── Logs ───────────────────────────

    [Theory]
    [InlineData("", true)]
    [InlineData("   \n", true)]
    [InlineData("-- No entries --\n", true)]
    [InlineData("Dec 20 remex[1]: started\n-- No entries --", false)]
    public void Logs_AnEmptyJournalIsRecognised(string output, bool empty) =>
        DiagnosticLogsViewModel.IsEmptyJournal(output).Should().Be(empty);

    [Fact]
    public void Logs_TheServiceTabShowsOneStateAtATime()
    {
        var vm = new DiagnosticLogsViewModel(null!);
        States(vm).Should().Be((true, false, false, false), "before any query only the prompt shows");

        vm.HasQueriedServiceLogs = true;
        vm.IsFetchingServiceLogs = true;
        States(vm).Should().Be((false, false, false, true), "a running query shows its progress text");

        vm.IsFetchingServiceLogs = false;
        States(vm).Should().Be((false, true, false, false), "a finished query with nothing in it is empty");

        vm.HasServiceLogError = true;
        States(vm).Should().Be((false, false, true, false), "a failed query is an error, never empty");

        vm.HasServiceLogError = false;
        vm.HasServiceLogEntries = true;
        States(vm).Should().Be((false, false, false, true));
    }

    private static (bool Prompt, bool Empty, bool Error, bool Text) States(DiagnosticLogsViewModel vm) =>
        (vm.ShowServiceLogPrompt, vm.ShowServiceLogEmpty, vm.ShowServiceLogError, vm.ShowServiceLogText);

    // ─────────────────────────── Settings ───────────────────────────

    private sealed class NoLaunchers : ILauncherStorageService
    {
        public Task<List<AppEntry>> LoadEntriesAsync() => Task.FromResult(new List<AppEntry>());
        public Task SaveEntriesAsync(IEnumerable<AppEntry> entries) => Task.CompletedTask;
    }

    [Fact]
    public async Task Settings_AFailedTrustLoad_IsAnError_AndASuccessfulRetryClearsIt()
    {
        var savefile = new RemexSavefileService(
            _layoutService = new DashboardLayoutService(new ThemeService()),
            new NoLaunchers(),
            new FileTransferRootSettingsService());
        var vm = new SettingsViewModel(
            null!, new ConnectionViewModel(), null!, null!, savefile,
            new SensorAlertStore(), new SensorAlertTracker(), null!);
        var trust = new Mock<IFileTrustService>();
        trust.Setup(t => t.GetAllAsync(It.IsAny<CancellationToken>())).ThrowsAsync(new IOException("unreadable"));
        vm.FileTrustServiceForTests = trust.Object;

        await vm.RefreshTrustedDevicesCommand.ExecuteAsync(null);
        vm.ShowTrustedDevicesLoadError.Should().BeTrue();
        vm.ShowNoTrustedDevices.Should().BeFalse("an error must never look like an empty list");

        trust.Setup(t => t.GetAllAsync(It.IsAny<CancellationToken>())).ReturnsAsync(Array.Empty<FileTrustRecord>());
        await vm.RefreshTrustedDevicesCommand.ExecuteAsync(null);
        vm.ShowTrustedDevicesLoadError.Should().BeFalse();
        vm.ShowNoTrustedDevices.Should().BeTrue();
    }
}

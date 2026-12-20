using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Avalonia.VisualTree;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using Remex.Core.Logging;
using Remex.Core.Messages;
using Remex.Core.Models;
using Remex.Core.Routines;
using Remex.Core.Services;
using Remex.Core.Services.FileTransfer;
using Remex.Desktop.Controls;
using Remex.Desktop.Services;
using Remex.Desktop.Services.Backup;
using Remex.Desktop.Services.FileTransfer;
using Remex.Desktop.Services.Routines;
using Remex.Desktop.ViewModels;
using Remex.Desktop.Views;
using Remex.Desktop.Views.Personalize;

namespace Remex.Desktop.Render.Tests;

/// <summary>
/// RemEx-a17sh.5: every main view shows loading, empty and error the same way, and an error never looks like empty.
/// Each test puts a real view model into one state and asserts the state piece is shown and its rivals are not.
/// </summary>
public sealed class ViewStatesRenderTests
{
    private static void Pump(int rounds = 20)
    {
        for (var i = 0; i < rounds; i++)
        {
            Dispatcher.UIThread.RunJobs();
            Thread.Sleep(10);
        }
    }

    private static Window Show(Control view, double width = 1200, double height = 800)
    {
        var window = new Window { Width = width, Height = height, Content = view };
        window.Show();
        Pump();
        return window;
    }

    private static T Named<T>(Control view, string name) where T : Control =>
        view.GetVisualDescendants().OfType<T>().SingleOrDefault(c => c.Name == name)
        ?? throw new InvalidOperationException($"{name} is not in the visual tree; the probe is blind");

    private static bool Shown(Control view, string name) => Named<StateMessage>(view, name).IsEffectivelyVisible;

    private static Button? VisibleAction(StateMessage state) =>
        state.GetVisualDescendants().OfType<Button>().SingleOrDefault(b => b.IsEffectivelyVisible);

    // ─────────────────────────── the shared piece ───────────────────────────

    [AvaloniaFact]
    public void StateMessage_ShowsItsHintAndButtonOnlyWhenItHasThem()
    {
        var titleOnly = new StateMessage { Title = "No things yet" };
        var full = new StateMessage
        {
            Title = "Couldn't load things",
            Hint = "Try again.",
            IsError = true,
            ActionText = "Try again",
            ActionCommand = new CommunityToolkit.Mvvm.Input.RelayCommand(() => { }),
        };
        var noCommand = new StateMessage { Title = "t", ActionText = "Try again" };
        var window = Show(new StackPanel { Children = { titleOnly, full, noCommand } });

        titleOnly.GetVisualDescendants().OfType<TextBlock>().Count(t => t.IsEffectivelyVisible).Should().Be(1, "a title-only state draws one line");
        VisibleAction(titleOnly).Should().BeNull();
        full.Classes.Should().Contain("error");
        full.GetVisualDescendants().OfType<TextBlock>().Count(t => t.IsEffectivelyVisible).Should().BeGreaterThanOrEqualTo(2, "title and hint");
        VisibleAction(full).Should().NotBeNull("a state with a command offers it");
        VisibleAction(noCommand).Should().BeNull("a button with nothing to run would be a dead control");
        window.Close();
    }

    // ─────────────────────────── Processes ───────────────────────────

    private static List<ProcessInfo> Processes(int count) =>
        [.. Enumerable.Range(1, count).Select(id => new ProcessInfo { Id = id, Name = $"proc{id}", MemoryUsage = 1024 })];

    // The view starts polling when it attaches, and with no host behind the connection each poll re-arms the
    // skeleton; stop it so the test, not the poll loop, decides the state.
    private static (Window Window, TaskManagerView View) ShowProcesses(TaskManagerViewModel vm)
    {
        var view = new TaskManagerView { DataContext = vm };
        var window = Show(view);
        vm.StopPolling();
        Pump();
        return (window, view);
    }

    [AvaloniaFact]
    public void Processes_AFailedFirstLoad_IsAnErrorWithTryAgain_NotAnEmptyList()
    {
        using var vm = new TaskManagerViewModel(new ConnectionViewModel { IsConnected = true });
        var (window, view) = ShowProcesses(vm);
        vm.ApplyReceivedProcessList([]);
        vm.HasRefreshError = true;
        Pump();

        Shown(view, "LoadErrorState").Should().BeTrue();
        Shown(view, "NoProcessesState").Should().BeFalse("an error must never look like empty");
        VisibleAction(Named<StateMessage>(view, "LoadErrorState"))!.Command.Should().BeSameAs(vm.RefreshCommand);
        window.Close();
    }

    [AvaloniaFact]
    public void Processes_EmptyAndStaleList_ShowTheirOwnStates()
    {
        using var vm = new TaskManagerViewModel(new ConnectionViewModel { IsConnected = true });
        var (window, view) = ShowProcesses(vm);
        vm.ApplyReceivedProcessList([]);
        Pump();
        Shown(view, "NoProcessesState").Should().BeTrue();
        Shown(view, "LoadErrorState").Should().BeFalse();

        vm.ApplyReceivedProcessList(Processes(3));
        vm.HasRefreshError = true;
        Pump();
        Shown(view, "NoProcessesState").Should().BeFalse();
        Shown(view, "LoadErrorState").Should().BeFalse("a stale list stays on screen under the banner");
        vm.ShowRefreshBanner.Should().BeTrue();
        window.Close();
    }

    [AvaloniaFact]
    public void Processes_Loading_IsTheSkeleton()
    {
        using var vm = new TaskManagerViewModel(new ConnectionViewModel { IsConnected = true });
        var (window, view) = ShowProcesses(vm);

        vm.IsLoading.Should().BeTrue("nothing has arrived yet");
        view.GetVisualDescendants().OfType<BusyPlaceholder>().Single().IsBusy.Should().BeTrue();
        Shown(view, "NoProcessesState").Should().BeFalse();
        Shown(view, "LoadErrorState").Should().BeFalse();
        window.Close();
    }

    // The sweep's Chalk-Light-C0 cell. A live window can only reach an error state with input the capture rules
    // forbid, so this one is drawn headlessly; set REMEX_RENDER_SNAPSHOT_DIR to keep the PNG.
    [AvaloniaFact]
    public void AnErrorState_TakesTheErrorRole_OnTheChalkLightPalette()
    {
        new ThemeService().ApplyCustomization(new CustomizationSettings
        {
            ThemeId = "Dynamic", AccentColor = "#F5F5F5", SchemeVariant = "TonalSpot", ThemeMode = "Light", ThemeContrast = 0,
        });
        Dispatcher.UIThread.RunJobs();
        using var vm = new TaskManagerViewModel(new ConnectionViewModel { IsConnected = true });
        var (window, view) = ShowProcesses(vm);
        vm.ApplyReceivedProcessList([]);
        vm.HasRefreshError = true;
        Pump();

        var title = Named<StateMessage>(view, "LoadErrorState").GetVisualDescendants().OfType<TextBlock>().Single(t => t.Name == "PART_Title");
        Avalonia.Application.Current!.TryFindResource("SystemErrorBrush", Avalonia.Styling.ThemeVariant.Light, out var error).Should().BeTrue();
        title.Foreground.Should().BeSameAs(error, "an error title wears the error role, so it never reads as a plain empty state");

        var dir = Environment.GetEnvironmentVariable("REMEX_RENDER_SNAPSHOT_DIR");
        if (!string.IsNullOrWhiteSpace(dir))
        {
            Directory.CreateDirectory(dir);
            using var stream = File.Create(Path.Combine(dir, "Chalk-Light-C0-Processes-error.png"));
            window.CaptureRenderedFrame()?.Save(stream, new Avalonia.Media.Imaging.PngBitmapEncoderOptions());
        }
        window.Close();
    }

    // ─────────────────────────── Logs ───────────────────────────

    [AvaloniaFact]
    public async Task Logs_EmptyLiveList_AndEveryServiceTabState()
    {
        using var shell = await ShellRenderFixture.CreateAsync();
        var vm = new DiagnosticLogsViewModel(shell.ViewModel);
        vm.VisibleEntries.Clear();
        var view = new DiagnosticLogsView { DataContext = vm };
        var window = Show(view);
        Shown(view, "LiveEmptyState").Should().BeTrue();

        vm.VisibleEntries.Add(new LogEntry(DateTime.Now, Microsoft.Extensions.Logging.LogLevel.Information, "c", "m", null));
        Pump();
        Shown(view, "LiveEmptyState").Should().BeFalse();

        view.GetVisualDescendants().OfType<TabControl>().Single().SelectedIndex = 1;
        Pump();
        Shown(view, "ServicePromptState").Should().BeTrue("nothing has been asked for yet");

        vm.IsFetchingServiceLogs = true;
        vm.HasQueriedServiceLogs = true;
        Pump();
        Shown(view, "ServicePromptState").Should().BeFalse();
        Named<BusyPlaceholder>(view, "ServiceLogsBusy").IsBusy.Should().BeTrue();

        vm.IsFetchingServiceLogs = false;
        Pump();
        Shown(view, "ServiceEmptyState").Should().BeTrue();

        vm.HasServiceLogError = true;
        Pump();
        Shown(view, "ServiceErrorState").Should().BeTrue();
        Shown(view, "ServiceEmptyState").Should().BeFalse("an error must never look like empty");
        VisibleAction(Named<StateMessage>(view, "ServiceErrorState"))!.Command.Should().BeSameAs(vm.FetchServiceLogsCommand);
        window.Close();
    }

    // ─────────────────────────── Home ───────────────────────────

    [AvaloniaFact]
    public async Task Home_EmptyCardsAndAnUnreachableStatusCheck_UseTheSharedPiece()
    {
        using var shell = await ShellRenderFixture.CreateAsync();
        var vm = new HomeViewModel(shell.ViewModel.Connection, shell.ViewModel);
        ActivityService.Instance.Clear(); // a process-wide feed: earlier tests leave entries in it
        var view = new HomeView { DataContext = vm };
        var window = Show(view, 1280);

        Shown(view, "NoPinnedSensorsState").Should().BeTrue("a fresh profile pins nothing");
        VisibleAction(Named<StateMessage>(view, "NoPinnedSensorsState"))!.Command.Should().BeSameAs(vm.NavigateToCanvasCommand);
        Shown(view, "NoRecentActivityState").Should().BeTrue();

        vm.SystemStatus.IsChecking = true;
        Pump();
        Named<BusyPlaceholder>(view, "SystemStatusBusy").IsBusy.Should().BeTrue();

        vm.SystemStatus.IsChecking = false;
        vm.SystemStatus.IsUnavailable = true;
        Pump();
        Shown(view, "SystemStatusUnavailableState").Should().BeTrue();
        Named<StateMessage>(view, "SystemStatusUnavailableState").Classes.Should().Contain("error");
        window.Close();
    }

    // ─────────────────────────── Sensors ───────────────────────────

    private static async Task<(ShellRenderFixture Shell, CanvasDashboardViewModel Vm)> CanvasAsync()
    {
        var shell = await ShellRenderFixture.CreateAsync();
        var vm = new CanvasDashboardViewModel(shell.ViewModel.Connection, shell.ViewModel.LayoutService, shell.ViewModel,
            new SensorAlertStore(), new SensorAlertTracker());
        await vm.InitializeAsync();
        return (shell, vm);
    }

    [AvaloniaFact]
    public async Task Sensors_WaitingFailedAndNoSensorCards_AreThreeDifferentStates()
    {
        var (shell, vm) = await CanvasAsync();
        using (shell)
        using (vm)
        {
            var view = new CanvasView { DataContext = vm };
            var window = Show(view);
            var busy = Named<BusyPlaceholder>(view, "ReadingsBusy");

            Shown(view, "ReadingsFailedState").Should().BeTrue("no connection and nothing staged");
            busy.IsBusy.Should().BeFalse();

            shell.ViewModel.Connection.IsConnected = true;
            Pump();
            busy.IsBusy.Should().BeTrue("connected, readings not here yet");
            Shown(view, "ReadingsFailedState").Should().BeFalse("waiting must not look like a failure");

            vm.StagedCards.Add(new CanvasCardViewModel { CardType = "Sensor", CardTitle = "CPU" });
            Pump();
            busy.IsBusy.Should().BeFalse();
            Shown(view, "NoSensorCardsState").Should().BeTrue("readings exist but none is on the canvas");
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task Sensors_TheLatencyCard_SaysItIsWaitingForAPhone_NotADash()
    {
        var (shell, vm) = await CanvasAsync();
        var presence = PhonePresenceMonitor.Instance;
        var attached = presence.IsPhoneAttached;
        try
        {
            presence.IsPhoneAttached = false;
            var view = new CanvasView { DataContext = vm };
            var window = Show(view);
            // Every card shares one template; only the latency card's copy of the section is shown.
            static bool OnLatencyCard(Control c) => c.DataContext is CanvasCardViewModel { CardType: "Latency" };
            var waiting = view.GetVisualDescendants().OfType<StateMessage>().Where(s => s.Name == "LatencyWaitingState" && OnLatencyCard(s)).ToList();
            var readouts = view.GetVisualDescendants().OfType<StackPanel>().Where(s => s.Name == "LatencyReadout" && OnLatencyCard(s)).ToList();
            waiting.Should().NotBeEmpty("the latency card must be on the canvas for this to mean anything");

            waiting.Should().OnlyContain(s => s.IsEffectivelyVisible, "L-011: no phone means no latency to show");
            readouts.Should().OnlyContain(r => !r.IsEffectivelyVisible);

            presence.IsPhoneAttached = true;
            Pump();
            waiting.Should().OnlyContain(s => !s.IsEffectivelyVisible);
            readouts.Should().OnlyContain(r => r.IsEffectivelyVisible);
            window.Close();
        }
        finally
        {
            presence.IsPhoneAttached = attached;
            vm.Dispose();
            shell.Dispose();
        }
    }

    // ─────────────────────────── Files ───────────────────────────

    /// <summary>Answers with one shared folder, which is empty, or refuses every request.</summary>
    private sealed class FolderHost(bool fail) : IFileTransferConnection
    {
        public event Action<RemexMessage>? FileTransferMessageReceived;

        public Task SendAsync(RemexMessage m)
        {
            if (fail)
                throw new IOException("the host went away");
            RemexMessage? reply = m.Type switch
            {
                MessageTypes.FileRootsRequest => new RemexMessage
                {
                    Type = MessageTypes.FileRootsResponse,
                    FileRootsResponse = new FileRootsResponse
                    {
                        Roots = [new FileSharedRoot { RootId = "docs", DisplayName = "Documents", IsWritable = true }],
                        FileCapabilities = new FileCapabilities { Protocol = 3, Binary = true, Ops = [] },
                    },
                },
                MessageTypes.FileBrowseRequest => new RemexMessage
                {
                    Type = MessageTypes.FileBrowseResponse,
                    FileBrowseResponse = new FileBrowseResponse { RequestId = m.FileBrowseRequest!.RequestId, Entries = [] },
                },
                _ => null,
            };
            if (reply is not null)
                Dispatcher.UIThread.Post(() => FileTransferMessageReceived?.Invoke(reply));
            return Task.CompletedTask;
        }
    }

    private static (Window Window, FileTransferView View, FileTransferViewModel Vm) OpenFiles(bool fail)
    {
        var vm = new FileTransferViewModel(
            new ConnectionViewModel { IsConnected = true },
            transferQueue: new FileTransferQueue(post: work => Dispatcher.UIThread.Post(work)),
            client: new FileTransferClient(new FolderHost(fail)),
            phoneAccess: () => null,
            phoneTransfers: () => null);
        var view = new FileTransferView { DataContext = vm };
        var window = Show(view, 1400, 860);
        Pump(40);
        return (window, view, vm);
    }

    [AvaloniaFact]
    public void Files_AnEmptyFolder_SaysSo_AndLoadingIsTheSpinner()
    {
        var (window, view, vm) = OpenFiles(fail: false);

        Shown(view, "FolderEmptyState").Should().BeTrue();
        Shown(view, "BrowseErrorState").Should().BeFalse();

        vm.IsLoading = true;
        Pump();
        Named<BusyPlaceholder>(view, "ListingBusy").IsBusy.Should().BeTrue();
        Shown(view, "FolderEmptyState").Should().BeFalse("a folder still loading is not known to be empty");
        window.Close();
    }

    [AvaloniaFact]
    public void Files_AFailedLoad_IsAnErrorWithTryAgain_NotAnEmptyFolder()
    {
        var (window, view, vm) = OpenFiles(fail: true);

        vm.HasBrowseError.Should().BeTrue();
        Shown(view, "BrowseErrorState").Should().BeTrue();
        Shown(view, "FolderEmptyState").Should().BeFalse("an error must never look like empty");
        Named<StateMessage>(view, "BrowseErrorState").Hint.Should().Be(vm.StatusText).And.NotBeNullOrWhiteSpace();
        VisibleAction(Named<StateMessage>(view, "BrowseErrorState")).Should().NotBeNull();
        window.Close();
    }

    // ─────────────────────────── Launcher ───────────────────────────

    private sealed class NoLaunchers : ILauncherStorageService
    {
        public Task<List<AppEntry>> LoadEntriesAsync() => Task.FromResult(new List<AppEntry>());
        public Task SaveEntriesAsync(IEnumerable<AppEntry> entries) => Task.CompletedTask;
    }

    [AvaloniaFact]
    public async Task Launcher_WithNoApps_OffersAddProgram()
    {
        using var shell = await ShellRenderFixture.CreateAsync();
        var vm = new AppLauncherViewModel(new ConnectionViewModel(), shell.ViewModel, new NoLaunchers());
        var view = new AppLauncherView { DataContext = vm };
        var window = Show(view);

        Shown(view, "NoAppsState").Should().BeTrue();
        Shown(view, "NoSearchResultsState").Should().BeFalse();
        var add = VisibleAction(Named<StateMessage>(view, "NoAppsState"))!;
        add.Command.Should().BeSameAs(vm.OpenAddProgramDialogCommand);
        add.Classes.Should().Contain("primary");
        window.Close();
    }

    // ─────────────────────────── Routines ───────────────────────────

    private sealed class EmptyRoutinesHost : IRoutinesHost
    {
        public event EventHandler? Changed { add { } remove { } }
        public RoutinesHostSnapshot GetSnapshot() => new(false, false, "idle", "session", [], []);
        public IReadOnlyList<RoutineRun> GetHistory(string? ownerClientId = null, string? routineId = null) => [];
        public Task SetHostPausedAsync(bool paused) => Task.CompletedTask;
        public Task SetDisabledOnPcAsync(string ownerClientId, string routineId, bool disabled) => Task.CompletedTask;
        public Task SetBlockedAsync(string ownerClientId, bool blocked) => Task.CompletedTask;
        public Task<RoutineRun> RunNowAsync(string ownerClientId, string routineId, bool presenceConfirmed) =>
            Task.FromResult(new RoutineRun { RunId = "r", Outcome = RoutineRunOutcomes.Running });
        public bool CancelRun(string runId) => false;
    }

    [AvaloniaTheory]
    [InlineData(true)]
    [InlineData(false)]
    public void Routines_AnUnreachableHost_IsAnError_AndNoRoutinesIsTheEmptyState(bool hostReachable)
    {
        var host = new EmptyRoutinesHost();
        var vm = new RoutinesViewModel(() => hostReachable ? host : null, layoutService: null, shell: null);
        var view = new RoutinesView { DataContext = vm };
        var window = Show(view);

        Shown(view, "UnavailableState").Should().Be(!hostReachable);
        Named<StackPanel>(view, "EmptyState").IsEffectivelyVisible.Should().Be(hostReachable, "an error must never look like empty");
        window.Close();
    }

    // ─────────────────────────── Settings ───────────────────────────

    private sealed class FailingTrust : IFileTrustService
    {
        public bool Fail { get; set; } = true;
        public Task<FileTrustRecord?> GetTrustAsync(string clientId, CancellationToken ct) => Task.FromResult<FileTrustRecord?>(null);
        public Task<IReadOnlyList<FileTrustRecord>> GetAllAsync(CancellationToken ct) =>
            Fail ? throw new IOException("trust store unreadable") : Task.FromResult<IReadOnlyList<FileTrustRecord>>([]);
        public Task<bool> IsFullBrowseGrantedAsync(string clientId, CancellationToken ct) => Task.FromResult(false);
        public Task<bool> IsAutoAcceptIncomingAsync(string clientId, CancellationToken ct) => Task.FromResult(false);
        public Task SetFullBrowseGrantedAsync(string clientId, bool granted, CancellationToken ct) => Task.CompletedTask;
        public Task SetAutoAcceptIncomingAsync(string clientId, bool autoAccept, CancellationToken ct) => Task.CompletedTask;
        public Task RevokeAsync(string clientId, CancellationToken ct) => Task.CompletedTask;
        public Task<FileConsentDecision> RequestConsentAsync(string clientId, FileConsentRequest request, CancellationToken ct) =>
            Task.FromResult(new FileConsentDecision(false, false));
        public void ResolveConsent(string consentId, bool granted, bool remember) { }
        public bool TryResolveRemoteConsent(string? clientId, string? consentId, bool granted, bool remember) => false;
        public event Action<FileConsentPrompt>? ConsentRequested { add { } remove { } }
    }

    [AvaloniaFact]
    public async Task Settings_AnUnreadableTrustStore_IsAnError_NotNoTrustedDevices()
    {
        using var shell = await ShellRenderFixture.CreateAsync();
        var savefile = new RemexSavefileService(shell.ViewModel.LayoutService, new NoLaunchers(), new FileTransferRootSettingsService());
        var settings = new SettingsViewModel(
            shell.ViewModel.LayoutService, new ConnectionViewModel(), shell.ViewModel, new FileTransferRootSettingsService(), savefile,
            new SensorAlertStore(), new SensorAlertTracker(), null!);
        var trust = new FailingTrust();
        settings.FileTrustServiceForTests = trust;
        var view = new SettingsView { DataContext = settings };
        var window = Show(view, 1280, 2400);

        settings.IsLoadingTrustedDevices = true;
        Pump();
        Named<BusyPlaceholder>(view, "TrustBusy").IsBusy.Should().BeTrue();
        Shown(view, "TrustEmptyState").Should().BeFalse("a list still loading is not known to be empty");

        await settings.RefreshTrustedDevicesCommand.ExecuteAsync(null);
        Pump();
        Shown(view, "TrustLoadErrorState").Should().BeTrue();
        Shown(view, "TrustEmptyState").Should().BeFalse("an error must never look like empty");

        trust.Fail = false;
        VisibleAction(Named<StateMessage>(view, "TrustLoadErrorState"))!.Command.Should().BeSameAs(settings.RefreshTrustedDevicesCommand);
        await settings.RefreshTrustedDevicesCommand.ExecuteAsync(null);
        Pump();
        Shown(view, "TrustLoadErrorState").Should().BeFalse();
        Shown(view, "TrustEmptyState").Should().BeTrue();
        window.Close();
    }

    // ─────────────────────────── About, Remote desktop, Personalize ───────────────────────────

    [AvaloniaFact]
    public void About_CheckingForUpdates_ShowsTheSpinnerOnItsButton()
    {
        var vm = new AboutViewModel(new ConnectionViewModel(), null!);
        var view = new AboutView { DataContext = vm };
        var window = Show(view);

        Named<BusyPlaceholder>(view, "UpdateCheckBusy").IsBusy.Should().BeFalse();
        vm.IsCheckingForUpdate = true;
        Pump();
        Named<BusyPlaceholder>(view, "UpdateCheckBusy").IsBusy.Should().BeTrue();
        window.Close();
    }

    [AvaloniaFact]
    public async Task RemoteDesktop_FindingDisplays_ShowsTheSpinnerOnThePicker()
    {
        using var shell = await ShellRenderFixture.CreateAsync();
        var vm = new RemoteDesktopViewModel(new ConnectionViewModel(), shell.ViewModel);
        var view = new RemoteDesktopView { DataContext = vm };
        var window = Show(view);

        vm.IsLoadingDisplays = true;
        Pump();
        Named<BusyPlaceholder>(view, "DisplaysBusy").IsBusy.Should().BeTrue();
        vm.IsLoadingDisplays = false;
        Pump();
        Named<BusyPlaceholder>(view, "DisplaysBusy").IsBusy.Should().BeFalse();
        window.Close();
    }

    [AvaloniaFact]
    public void Personalize_NoSavedPalettes_SaysHowToSaveOne()
    {
        var theme = new ThemeService { PostToUiThread = a => a() };
        using var layout = new DashboardLayoutService(theme);
        layout.RequestSave(new DashboardProfile { Customization = new CustomizationSettings() });
        var vm = new CustomizationViewModel(null!, layout, theme);
        var view = new PersonalizePalettesTab { DataContext = vm };
        var window = Show(view);

        vm.SavedPalettes.Should().BeEmpty();
        Shown(view, "NoSavedPalettesState").Should().BeTrue();
        window.Close();
    }
}

using Microsoft.Extensions.Logging;
using Remex.Core.Logging;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using System.IO;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Remex.Desktop.Configuration;
using Remex.Desktop.Models;
using Remex.Desktop.Services;
using Remex.Desktop.ViewModels;
using Remex.Desktop.Views;
using Remex.Desktop.Services.Security;
using Remex.Desktop.Services.Backup;
using Remex.Desktop.Services.FileTransfer;
using Remex.Desktop.Services.Hotkeys;
using Remex.Desktop.Services.PhoneScreen;
using Remex.Core.Services;
using Remex.Core.Services.Network;
using Remex.Core.Services.PhoneScreen;

namespace Remex.Desktop;

public partial class App : Application
{
    private TrayFlyoutWindow? _flyout;
    /// <summary>The two tray-menu items whose text or enablement follows phone presence.</summary>
    private NativeMenuItem? _statusHeaderItem;
    private NativeMenuItem? _remoteDesktopItem;
    /// <summary>The tray menu, and its "Cancel routine" item shown only during a routine countdown.</summary>
    private NativeMenu? _trayMenu;
    private NativeMenuItem? _cancelRoutineItem;
    /// <summary>"Stop screen viewing", present only while a phone streams this screen (RemEx-vvzv5).</summary>
    private NativeMenuItem? _stopViewingItem;
    /// <summary>The tooltip before the viewing line is put in front of it; both writers set this.</summary>
    private string _trayTooltipBase = string.Empty;
    private WatchingPillPresenter? _watchingPillPresenter;
    private PresenceMomentsPresenter? _presenceMomentsPresenter;
    private IPhoneScreenService? _phoneOfferSource;
    private TrayIndicator? _trayIconIndicator;
    public static IServiceProvider Services { get; private set; } = null!;
    public static bool IsShuttingDown { get; set; }

    /// <summary>
    /// Test-only seam (RemEx-0e9eq, remex.desktop.render.tests). When set,
    /// <see cref="OnFrameworkInitializationCompleted"/> returns immediately after the base call -
    /// none of the production DI container, tray, IPC listener or window creation runs. This lets
    /// the render harness use the real <c>App</c> type (so App.axaml's MaterialTheme and
    /// BaseDarkGlass resources actually load) without also standing up production startup, which
    /// touches ProgramData and opens a network listener.
    /// </summary>
    internal static bool SkipProductionStartup { get; set; }

    /// <summary>
    /// Test-only seam (RemEx-0e9eq): lets the render harness hand <see cref="Services"/> a
    /// container it built itself, since <see cref="SkipProductionStartup"/> means the normal
    /// container in <see cref="OnFrameworkInitializationCompleted"/> never runs.
    /// </summary>
    internal static void SetServicesForTests(IServiceProvider services) => Services = services;

    public static int? OverrideHostPort { get; set; }
    public static Action<IServiceCollection>? RegisterPlatformServices { get; set; }
    public static Func<Task>? StopEmbeddedHostAsync { get; set; }
    public static string? EmbeddedHostInstanceId { get; set; }

    /// <summary>
    /// Service provider of the in-process embedded host (desktop only). Used by the
    /// Avalonia UI to subscribe to host-side events (e.g. pairing PIN display).
    /// </summary>
    public static IServiceProvider? EmbeddedHostServices { get; set; }

    public override void Initialize()
    {
        AvaloniaXamlLoader.Load(this);
    }

    public override void OnFrameworkInitializationCompleted()
    {
        if (SkipProductionStartup)
        {
            base.OnFrameworkInitializationCompleted();
            return;
        }

        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            desktop.ShutdownMode = ShutdownMode.OnExplicitShutdown;
        }

        var collection = new ServiceCollection();

        collection.AddSingleton<ILauncherStorageService, LauncherStorageService>();
        collection.AddSingleton<IIconExtractionService, IconExtractionService>();
        collection.AddSingleton<DashboardLayoutService>();
        collection.AddSingleton<SensorAlertStore>();
        collection.AddSingleton<SensorAlertTracker>();
        collection.AddSingleton<RemexSavefileService>(sp => new RemexSavefileService(
            sp.GetRequiredService<DashboardLayoutService>(),
            sp.GetRequiredService<ILauncherStorageService>(),
            new FileTransferRootSettingsService()));
        collection.AddSingleton<ThemeService>();
        collection.AddSingleton(_ => new WindowsAccentWatcher(SystemSeedSources.TryGetWindowsAccent, TimeProvider.System));
        collection.AddSingleton<ColorSourceCoordinator>();
        collection.AddSingleton<UpdateCheckService>();
        collection.AddSingleton<PinnedCertStore>();

        collection.AddSingleton<ConnectionViewModel>();
        collection.AddTransient<AppLauncherViewModel>();
        collection.AddTransient<AddProgramViewModel>();
        collection.AddTransient<TaskManagerViewModel>();
        collection.AddSingleton<HomeViewModel>();
        // The OS animation probe is passed explicitly (sweep D8): a bare Func<bool?> is not something
        // to register container-wide, and the shell is the one place that reads it.
        collection.AddSingleton<ShellViewModel>(sp => ActivatorUtilities.CreateInstance<ShellViewModel>(
            sp, (Func<bool?>)SystemMotionPreference.TryGetOsPrefersReducedMotion));
        // Singleton: the tray flyout window is created once and reused, and its tile list is
        // rebuilt in place as phone presence changes rather than per show.
        collection.AddSingleton<TrayFlyoutViewModel>();
        collection.AddTransient<DiagnosticLogsViewModel>();

        collection.AddPhoneWindow(EmbeddedHostServiceLocator.TryResolve<IPhoneScreenService>, new PhoneWindowStore());

        RegisterPlatformServices?.Invoke(collection);

        var configBuilder = new Microsoft.Extensions.Configuration.ConfigurationBuilder();
        CommandModeContext.ConfigureServices(collection, configBuilder.Build());

        Services = collection.BuildServiceProvider();
        CommandModeContext.StartListener(Services);

        // Apply the saved theme before the window opens, so SolarFlare (or any non-default) users do
        // not see a dark-glass flash.
        //
        // "SYNCHRONOUSLY" IS WHAT THIS SAID AND IT WAS NOT TRUE. ThemeService.ApplyCustomization
        // posts its whole body to the dispatcher, and MainWindow.Show happens later from the
        // fire-and-forget InitializeAppAsync. The ordering that actually prevents the flash is
        // priority, not synchrony: a DispatcherPriority.Default job runs ahead of Render, so the
        // palette lands before the first frame. Worth stating accurately because the flash is now
        // one shared DARK fallback under every preset (RemEx-07jij), so lowering that priority would
        // regress a light preset with nothing to point at the cause.
        ApplyThemeBeforeWindowShown();

        // Install the notification surfaces BEFORE app init, because app init is one of the things
        // that can fail and needs to announce it. The in-app toast host is not set here — ShellView
        // installs it once there is a window to draw the toast over.
        //
        // The probe re-reads the lifetime on every call rather than capturing a window: MainWindow
        // is created lazily and can be replaced, and a captured reference would go on reporting the
        // visibility of a window that is no longer the one on screen.
        NotificationService.Instance.TrayBalloon = new TrayBalloonSink();
        NotificationService.Instance.WindowVisibleProbe = () =>
            ApplicationLifetime is IClassicDesktopStyleApplicationLifetime lifetime
            && lifetime.MainWindow is { IsVisible: true, WindowState: not WindowState.Minimized };

        BuildTrayMenu();
        WireRoutineCancelItem();
        WireTrayTooltipToPhonePresence();
        WireDesktopViewing();
        WirePhoneWindow();

        _ = InitializeAppAsync();

        base.OnFrameworkInitializationCompleted();
    }

    private void ApplyThemeBeforeWindowShown()
    {
        try
        {
            // THE SERVICE'S OWN PATH, NOT A SECOND HAND-BUILT ONE (RemEx-mzbn). This read happens
            // before the window is shown, so it predates the service — but building the path here
            // meant it did not honour RemexDataPaths' test redirect, and a file with two resolvers
            // where only one is redirected is what RemEx-ln0k existed to remove.
            // Fully qualified: `Services` binds to App.Services, the IServiceProvider, not the namespace.
            var filePath = Remex.Desktop.Services.DashboardLayoutService.DefaultFilePath;

            // READ AND MIGRATED THROUGH THE SERVICE'S OWN PATH, not a hand-built deserialize
            // (RemEx-dbkzy). This method used to build its own JsonSerializerOptions and apply the
            // RAW record — so for a profile written before the seed engine it painted the theme the
            // migration exists to replace. A 2.4 Cyber-NOC user's window opened violet and turned
            // cyan once LoadAsync landed, or opened cyan, depending on how this file read raced the
            // window: the whole point of this method is which palette the window OPENS on, which is
            // the phrase the bead's acceptance uses.
            //
            // The same argument as RemEx-mzbn one line up, one level deeper: a second reader of a
            // file is a second opinion about what that file means, and the two drift.
            var profile = Remex.Desktop.Services.DashboardLayoutService.ReadAndMigrate(filePath, out _);

            if (profile?.Customization == null) return;

            var themeService = Services.GetRequiredService<ThemeService>();
            
            // Apply the full customization object immediately.
            // This ensures colors, corner radii, and base theme are set BEFORE the window is shown.
            themeService.ApplyCustomization(profile.Customization);
        }
        catch (Exception ex)
        {
            // Falls back to the default dark theme already declared in App.axaml, which is the right
            // behaviour - but the user sees a theme they did not choose, with nothing to explain it.
            // "my theme keeps resetting" is unanswerable without this line.
            InMemoryLogSink.Append(LogLevel.Warning, "App",
                "Could not apply the saved theme customization; falling back to the default dark theme", ex);
        }
    }

    private async Task InitializeAppAsync()
    {
        try
        {
            // Start the activity feed's background load now, not on whichever agent thread records the
            // first event (perf audit P3-59).
            ActivityService.Warm();

            var layoutService = Services.GetRequiredService<DashboardLayoutService>();
            var savefileService = Services.GetRequiredService<RemexSavefileService>();
            // ReloadAsync (RemEx-waqb4 review): the very first load genuinely replaces the
            // constructor-default CurrentProfile with whatever is actually on disk, so it is a real
            // replacement in the same sense a savefile import is - harmless either way this early
            // (nothing has cached a view model against the default yet), but correct to name it as one.
            var profile = await layoutService.ReloadAsync();

            // Auto-check for a newer GitHub release on startup unless the user opted out. Fire-and-forget
            // so a slow/absent network never delays the window; the About page reads the cached result.
            // CheckOnStartupAsync reuses a successful answer from the last 24 h instead of calling
            // GitHub on every launch, minimized logon starts included (perf audit P3-56).
            if (profile == null || profile.CheckForUpdatesAutomatically)
            {
                _ = Services.GetService<UpdateCheckService>()?.CheckOnStartupAsync();
            }

            // Silent rolling auto-snapshot: restart the debounce timer every time the dashboard
            // profile is written to disk (canvas moves, settings changes, theme swaps, etc.).
            layoutService.ProfileSaved += () => savefileService.NotifyStateChanged();

            // First-run restore: dashboard_layout.json was missing on load (fresh install or a
            // wiped %LocalAppData%\Remex) but a rolling auto-snapshot exists from a previous
            // install. Offer to restore from it once the main window exists.
            var profileFileWasMissing = layoutService.ProfileFileMissingOnLoad;

            if (profile != null && !string.IsNullOrWhiteSpace(profile.Language))
            {
                try
                {
                    var culture = new System.Globalization.CultureInfo(profile.Language);
                    Remex.Desktop.Localization.Strings.Culture = culture;
                    System.Threading.Thread.CurrentThread.CurrentUICulture = culture;
                    System.Globalization.CultureInfo.DefaultThreadCurrentUICulture = culture;
                }
                catch (System.Globalization.CultureNotFoundException ex)
                {
                    // Ignoring it and using the default culture is correct, but the user picked a
                    // language and the app came up in another one. That is a support case nobody can
                    // answer from a log that never mentions it - and the bad code is in the message,
                    // which is the one fact needed to fix it.
                    InMemoryLogSink.Append(LogLevel.Warning, "App",
                        $"Settings hold an unrecognised language code '{profile.Language}'; using the default culture", ex);
                }
            }

            var viewModel = Services.GetRequiredService<ShellViewModel>();
            viewModel.NavigateToHome();

            // --view <Name> (RemEx-8q7de): opens a specific view at startup for the palette sweep
            // script, which launches the host once per cell x view rather than sending keystrokes
            // through a running one (SendKeys navigation is banned — no InvokePattern on the nav
            // list items for UI Automation to click instead). An unrecognised name just stays on
            // Home with a log line; it is not a reason to fail startup.
            var launchArgs = (ApplicationLifetime as IClassicDesktopStyleApplicationLifetime)?.Args;
            var requestedView = StartupViewArgument.ExtractRequestedViewName(launchArgs);
            if (StartupViewArgument.IsPhoneWindowRequested(launchArgs))
            {
                // Its own top-level window over Home, which is also the sweep's lever for it.
                Avalonia.Threading.Dispatcher.UIThread.Post(() =>
                    Services.GetRequiredService<PhoneWindowPresenter>().ShowOrFocus());
            }
            else if (requestedView != null && !StartupViewArgument.TryApply(launchArgs, viewModel))
            {
                InMemoryLogSink.Append(LogLevel.Warning, "App",
                    $"--view '{requestedView}' is not a recognised view name; staying on Home", null);
            }

            // The UI's socket goes to this PC's own host and nowhere else (sweep D1, hard rule 1).
            // The profile's stored HostAddress is deliberately NOT applied any more: the Settings box
            // and Discover button that used to write it could point it at ANOTHER PC, and an address
            // saved that way would otherwise keep this app a client of that machine with no control
            // left to undo it. Without an override the default (wss://localhost:5005/ws) stands.
            if (OverrideHostPort.HasValue)
            {
                viewModel.Connection.HostAddress = $"wss://localhost:{OverrideHostPort.Value}{Remex.Core.RemexConstants.WebSocketPath}";
            }

            // Wire the embedded host's pairing service so the desktop UI can display
            // the PIN that the user's phone is asking for.
            if (EmbeddedHostServices?.GetService(typeof(Remex.Core.Services.Security.IPairingService))
                is Remex.Core.Services.Security.IPairingService pairingService)
            {
                viewModel.Connection.AttachEmbeddedPairingService(pairingService);
            }

            // Wire the embedded host's file-trust service so this (serving) PC raises a consent dialog when
            // a paired device asks for full-device browse or an incoming file push (plan §2). Mirrors the
            // pairing-service event pattern above.
            if (EmbeddedHostServices?.GetService(typeof(Remex.Core.Services.FileTransfer.IFileTrustService))
                is Remex.Core.Services.FileTransfer.IFileTrustService fileTrustService)
            {
                fileTrustService.ConsentRequested += prompt =>
                    Avalonia.Threading.Dispatcher.UIThread.Post(
                        () => ShowFileConsentDialogAsync(fileTrustService, prompt)
                            .FireAndForget("show the file-consent dialog"));
            }

            _ = viewModel.Connection.AutoConnectAsync();

            // Perf audit P0-10: the host's sensor sampler now runs only while something is reading.
            WireTelemetryDemand(viewModel);

            // P8-G: keep tray icon tooltip in sync with live sensor readings
            viewModel.Connection.TelemetryReceived += telemetry =>
            {
                viewModel.UpdateTrayStatus(telemetry);
                UpdateTrayTooltip(viewModel.TrayStatusSummary);
            };

            // Update the tooltip as soon as the PHONE presence line changes (a phone arrives or leaves,
            // or the language switches) - not on the loopback link, which says nothing about a phone
            // (3.0 comb, tray-tooltip-connected-lie). The presence poll runs while hidden to the tray.
            viewModel.Presence.PropertyChanged += (_, e) =>
            {
                if (e.PropertyName == nameof(PhonePresenceMonitor.PresenceText))
                {
                    viewModel.UpdateTrayStatus(viewModel.Connection.Telemetry);
                    UpdateTrayTooltip(viewModel.TrayStatusSummary);
                }
            };

            // Rebuilding is the simplest correct response to a language switch - every header is
            // read from LocalizationService at build time, so there is nothing to re-address.
            LocalizationService.Instance.PropertyChanged += (s, e) => BuildTrayMenu();

            await Avalonia.Threading.Dispatcher.UIThread.InvokeAsync(() =>
            {
                if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
                {
                    bool startMinimized = desktop.Args != null && Array.Exists(desktop.Args, arg => arg.Equals("--minimized", StringComparison.OrdinalIgnoreCase));

                    // P1-29: a logon-task --minimized start used to build MainWindow (and the whole
                    // ShellView tree - theme apply, wallpaper decode) unconditionally, only skipping
                    // Show(). Deferred entirely for a minimized start: BringMainWindowToFront()
                    // already does `desktop.MainWindow ??= new MainWindow {...}`
                    // (docs/REGRESSION-GUARDS.md RG:1032-1049) and every consumer that can surface
                    // the window later - the tray "Show" entry, and the Desktop-route file-consent
                    // dialog that guard exists for - already goes through that helper, so nothing
                    // here needs to duplicate the construction responsibility.
                    if (!startMinimized)
                    {
                        desktop.MainWindow ??= new MainWindow { DataContext = viewModel };
                        desktop.MainWindow.Show();
                    }
                }
                else if (ApplicationLifetime is ISingleViewApplicationLifetime singleViewPlatform)
                {
                    singleViewPlatform.MainView = new ShellView { DataContext = viewModel };
                }
            });

            // First-run restore prompt (desktop lifetimes only): dashboard_layout.json was
            // missing on load — not merely corrupt — and a rolling auto-snapshot from a previous
            // install exists. Offer to restore everything from it, no restart required.
            if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime restoreDesktop
                && profileFileWasMissing
                && savefileService.TryGetLatestSnapshotPath() is { } snapshotPath)
            {
                await Avalonia.Threading.Dispatcher.UIThread.InvokeAsync(async () =>
                {
                    // P1-29 review round 1 HIGH: a '--minimized' logon start defers MainWindow's
                    // construction, so `restoreDesktop.MainWindow is { } mainWindow` used to gate
                    // this whole block would have been null and silently skipped the offer -
                    // permanently, since the profile gets written on the user's next settings
                    // change regardless, and profileFileWasMissing only ever fires once per launch.
                    // This prompt genuinely needs a visible window (it is the whole point), so build
                    // one lazily here rather than requiring one to already exist.
                    var mainWindow = restoreDesktop.MainWindow ??= new MainWindow { DataContext = viewModel };
                    if (!mainWindow.IsVisible)
                    {
                        mainWindow.Show();
                    }

                    var shouldRestore = await MaterialDialogs.RestoreAsync(mainWindow, snapshotPath);
                    if (shouldRestore)
                    {
                        await using var stream = File.OpenRead(snapshotPath);
                        await savefileService.ImportAsync(stream);
                    }
                });
            }
        }
        catch (Exception ex)
        {
            // ROUTED TO THE IN-APP LOG, NOT JUST Debug.WriteLine (RemEx-43ha). Debug output exists
            // only in a debugger, so on a user's machine this failure left NO trace anywhere - and
            // it is the whole of app initialization, so it is the single most valuable line a
            // support case could have. The in-app sink is what the diagnostics export reads, which
            // is how it reaches someone who can act on it.
            InMemoryLogSink.Append(LogLevel.Error, "App", "Failed to initialize app", ex);
            System.Diagnostics.Debug.WriteLine($"Failed to initialize app: {ex.Message}");

            // AND SHOW IT. The log line above is what a support case reads; this is what the user
            // in front of the machine gets. Without it the app simply comes up wrong and the only
            // person who could say so has no idea anything failed (RemEx-5wc2).
            NotificationService.Instance.Notify(
                NotificationImportance.Problem,
                LocalizationService.Instance["Notification_StartupFailed_Title"],
                LocalizationService.Instance["Notification_StartupFailed_Message"]);
        }
    }

    /// <summary>
    /// Shows the file-sharing consent dialog for a pending prompt and relays the user's decision back to the
    /// host's <see cref="Remex.Core.Services.FileTransfer.IFileTrustService"/>. Dismissing the window (or a
    /// missing decision) resolves as a clean deny; the service's own 60-second timeout is the backstop.
    /// </summary>
    /// <remarks>
    /// <c>async Task</c> rather than <c>async void</c>: an exception escaping an async void
    /// method is raised on the synchronization context and takes the process down, rather than being
    /// observable by the caller. The body is already try/catch-wrapped so this is a
    /// belt-and-braces change, but the shape is what the convention asks for (RemEx-ajk3).
    /// </remarks>
    private async Task ShowFileConsentDialogAsync(
        Remex.Core.Services.FileTransfer.IFileTrustService service,
        Remex.Core.Services.FileTransfer.FileConsentPrompt prompt)
    {
        try
        {
            var vm = new FileConsentDialogViewModel(prompt.Request);

            Remex.Core.Services.FileTransfer.FileConsentDecision decision;
            if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
            {
                // SURFACE THE OWNER FIRST, OR THERE IS NO DIALOG (RemEx-6bfyt). Avalonia's ShowDialog
                // throws "Cannot show window with non-visible parent", and not-visible is RemEx's
                // NORMAL state rather than an edge case: the logon task starts it '--minimized'
                // (scripts/autostart-remex.ps1), and hide-to-tray returns it there. The throw lands
                // in the catch below, which denies fail-closed with no reason code - byte-identical
                // to the user tapping Deny. So the prompt nobody could see becomes a refusal nobody
                // can explain.
                //
                // This was latent while the desktop route only served phones too old to render the
                // prompt. Routing full browse here by kind made it the ONLY path for that grant, so
                // the guard stops being optional.
                //
                // CALLED UNCONDITIONALLY, BEFORE READING MainWindow (P1-29 review round 1 HIGH). A
                // '--minimized' logon start now defers MainWindow's construction entirely, so
                // `desktop.MainWindow is { } owner` here would have been null and silently fallen to
                // the ownerless branch below - exactly the "prompt nobody could see" failure this
                // whole guard exists to prevent, just via a route the guard's own text didn't
                // anticipate. BringMainWindowToFront() already does `desktop.MainWindow ??= new
                // MainWindow {...}`, so calling it first guarantees a non-null, surfaced owner
                // regardless of how the window got to this point.
                //
                // THROUGH THE HELPER, NOT A LOCAL Show()/Activate() PAIR (RemEx-b3bi). All three of
                // its steps are load-bearing and none implies another - in particular a MINIMIZED
                // window reports IsVisible true, so an `if (!owner.IsVisible) Show()` guard skips it
                // and Activate alone leaves it in the taskbar. That is a reachable state (open from
                // the tray, then minimize) and it lands in exactly the same silent-deny as the one
                // above. This was written as a local two-step first; the helper is the whole reason
                // that class of bug has one place to be fixed.
                BringMainWindowToFront();

                decision = await MaterialDialogs.FileConsentAsync(desktop.MainWindow, vm);
            }
            else
            {
                decision = await MaterialDialogs.FileConsentAsync(owner: null, vm);
            }

            service.ResolveConsent(prompt.Request.ConsentId, decision.Granted, decision.Remember);
        }
        catch (Exception ex)
        {
            // Never let a UI failure hang the host's pending consent — deny cleanly instead.
            //
            // AND SAY SO IN THE LOG. Denying is correct and fail-closed, but it is indistinguishable
            // from the user having chosen to deny, so without this line a transfer is refused and
            // nobody can tell why. That is the shape of report this export exists to answer.
            InMemoryLogSink.Append(LogLevel.Error, "App",
                "File consent dialog failed; denying the request fail-closed", ex);
            System.Diagnostics.Debug.WriteLine($"File consent dialog failed: {ex.Message}");
            service.ResolveConsent(prompt.Request.ConsentId, granted: false, remember: false);

            // Denying is correct, but from the phone's end it is indistinguishable from the user
            // having said no — and from this end it is indistinguishable from nothing happening at
            // all. Announce it so the person at the PC knows a request arrived and was refused for
            // a reason they did not choose.
            NotificationService.Instance.Notify(
                NotificationImportance.Problem,
                LocalizationService.Instance["Notification_ConsentFailed_Title"],
                LocalizationService.Instance["Notification_ConsentFailed_Message"]);
        }
    }

    private void OnTrayIconClicked(object? sender, EventArgs e)
    {
        // Interacting with the tray icon deactivates the flyout, and a transient flyout hides on
        // deactivation - so without this, clicking the icon that owns the window is indistinguishable
        // from clicking away from it. The flag is cleared again in ShowAtTray, so arming it for a
        // deactivation that never arrives cannot swallow the next genuine click-away.
        //
        // NOTE this covers the LEFT click only. Avalonia raises Clicked for the left button; a
        // right-click opens the native menu without routing through here, so the "right-click the
        // tray icon and the flyout survives" behaviour is unverified and has no hook to hang on -
        // TrayIcon exposes no menu-opening event. See Task 7's verification list.
        _flyout?.SuppressNextDeactivate();

        ToggleLiveGlance();
    }

    private void ToggleLiveGlance()
    {
        if (_flyout == null)
        {
            var vm = Services.GetRequiredService<TrayFlyoutViewModel>();
            _flyout = new TrayFlyoutWindow { DataContext = vm };

            // The flyout is a visible Window, so it can host a modal dialog. Wired here rather than
            // in the view model because a view model owns no UI (RemEx-07jx). ConfirmationDialogHost
            // returns false when the owner has no visible window, so a destructive action declines
            // rather than proceeding unconfirmed if that ever stops being true.
            vm.OnConfirmationRequested = ConfirmationDialogHost.For(_flyout);
            vm.PickFilesToSendAsync = _flyout.PickFilesToSendAsync;
            vm.RaiseMainWindow = BringMainWindowToFront;

            TrackFlyoutTelemetryDemand(_flyout, vm);
        }

        // The flyout refreshes itself in ShowAtTray now - HomeViewModel is no longer its data
        // context, so refreshing that here would have refreshed something nothing was binding to.

        if (_flyout.IsVisible)
        {
            _flyout.Hide();
        }
        else
        {
            _flyout.ShowAtTray();
        }
    }

    /// <summary>
    /// Keeps the tray tooltip saying what the shell's dot says (RemEx-3s4v).
    /// </summary>
    /// <remarks>
    /// THE TRAY IS THE STATUS SURFACE FOR MOST OF THIS APP'S LIFE, because it closes to the tray by
    /// default — so a tooltip that read "RemEx Desktop - Remote Execution" whether or not a phone was
    /// attached was answering the one question it is well placed to answer with a constant.
    /// Subscribed rather than bound: TrayIcon is a NativeMenu-adjacent object declared in App.axaml,
    /// not a control in a visual tree, so there is no data context to bind through.
    /// </remarks>
    private void WireTrayTooltipToPhonePresence()
    {
        if (TrayIcon.GetIcons(this) is not { Count: > 0 }) return;

        var product = LocalizationService.Instance["Tray_TooltipDefault"];

        void Apply()
        {
            _trayTooltipBase = TrayTooltip.Compose(product, PhonePresenceMonitor.Instance.PresenceText);
            ApplyTrayTooltip();
        }

        // One 3-second poll drives both surfaces. The menu's status header is the same sentence as
        // the tooltip, so refreshing them from separate subscriptions would only create a window in
        // which they disagree.
        PhonePresenceMonitor.Instance.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName is nameof(PhonePresenceMonitor.PresenceText)) Apply();
            RefreshTrayMenu();
        };

        Apply();
    }

    /// <summary>The UI's claim on the in-process host's sensor sampler (perf audit P0-10).</summary>
    private TelemetryDemandCoordinator? _telemetryDemand;

    /// <summary>
    /// Feeds <see cref="TelemetryDemandCoordinator"/> the window and sensor-alert signals (perf audit
    /// P0-10). The flyout's signal is added when the flyout is first built, in
    /// <see cref="TrackFlyoutTelemetryDemand"/>.
    /// </summary>
    /// <remarks>
    /// <para>
    /// NO IN-PROCESS HOST, NOTHING TO GATE: a UI whose host failed to start takes telemetry off the
    /// socket from wherever it is connected, and there is no local sampler to keep running.
    /// </para>
    /// <para>
    /// SEEDED, THEN SUBSCRIBED. The alert store may already hold the profile's alerts by the time this
    /// runs (the dashboard view model loads them as the shell is built), and its Changed event does
    /// not replay, so reading it once here is what keeps an alert armed at start-up from being missed
    /// until the user next edits one.
    /// </para>
    /// </remarks>
    private void WireTelemetryDemand(ShellViewModel shell)
    {
        if (EmbeddedHostServices?.GetService(typeof(ITelemetryBroadcaster)) is not ITelemetryBroadcaster broadcaster)
            return;

        var alerts = Services.GetRequiredService<SensorAlertStore>();
        var demand = new TelemetryDemandCoordinator(broadcaster.AcquireDemand);
        _telemetryDemand = demand;

        demand.IsWindowVisible = shell.IsWindowVisible;
        demand.HasArmedAlerts = alerts.All.Count > 0;

        shell.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(ShellViewModel.IsWindowVisible))
                OnUiThread(() => demand.IsWindowVisible = shell.IsWindowVisible);
        };

        // The store is UI-thread affine and its own callers keep to that, but a profile import can
        // start off it; the post is cheap insurance for a coordinator that is not thread-safe.
        alerts.Changed += () => OnUiThread(() => demand.HasArmedAlerts = alerts.All.Count > 0);
    }

    /// <summary>
    /// Adds the tray flyout's signal to the telemetry demand: open, with pinned sensor cards in it
    /// (perf audit P0-10). It is the only live readout on screen while the main window is hidden.
    /// </summary>
    private void TrackFlyoutTelemetryDemand(TrayFlyoutWindow flyout, TrayFlyoutViewModel vm)
    {
        if (_telemetryDemand is not { } demand)
            return;

        void Apply() => demand.IsFlyoutShowingSensors = flyout.IsVisible && vm.FlyoutSensors.Count > 0;

        flyout.PropertyChanged += (_, e) =>
        {
            if (e.Property == Visual.IsVisibleProperty) Apply();
        };
        vm.FlyoutSensors.CollectionChanged += (_, _) => OnUiThread(Apply);
        Apply();
    }

    private static void OnUiThread(Action action)
    {
        if (Avalonia.Threading.Dispatcher.UIThread.CheckAccess())
            action();
        else
            Avalonia.Threading.Dispatcher.UIThread.Post(action);
    }

    private void OnShowMainWindow(object? sender, EventArgs e) => BringMainWindowToFront();

    /// <summary>
    /// Creates the main window if it is gone, then shows, activates and un-minimizes it.
    /// </summary>
    /// <remarks>
    /// <para>
    /// ONE COPY, BECAUSE THREE AGREED UNTIL THEY DID NOT (RemEx-b3bi). The tray menu, the tray
    /// flyout's "open" button and a pressed balloon each carried their own version of this. They
    /// matched, which is exactly what makes the drift invisible: the failure mode is one entry point
    /// quietly not restoring a MINIMIZED window while the other two do, and nobody notices until they
    /// happen to use that entry point with the window in that state.
    /// </para>
    /// <para>
    /// ALL THREE STEPS ARE LOAD-BEARING and none is implied by another. Show brings back a window
    /// hidden by close-to-tray, Activate raises and focuses it above whatever the user was doing, and
    /// WindowState resolves Minimized — a minimized window is already "shown", so Show alone leaves
    /// it in the taskbar and the click appears to do nothing. It returns to maximized if it was, and a
    /// window that is not minimized keeps its state (<see cref="WindowPlacementRules.Reopened"/>).
    /// </para>
    /// </remarks>
    public static void BringMainWindowToFront()
    {
        if (Current?.ApplicationLifetime is not IClassicDesktopStyleApplicationLifetime desktop)
            return;

        desktop.MainWindow ??= new MainWindow { DataContext = Services.GetRequiredService<ShellViewModel>() };
        desktop.MainWindow.Show();
        desktop.MainWindow.Activate();
        desktop.MainWindow.WindowState = WindowPlacementRules.Reopened(
            desktop.MainWindow.WindowState, desktop.MainWindow is MainWindow { WasMaximized: true });
    }

    private void OnExitApp(object? sender, EventArgs e) => ShutdownApplication();

    private bool _shutdownInitiated;

    /// <summary>
    /// Tears the entire application down — the single source of truth for "Exit",
    /// used by the tray menu, the in-app Exit button, and the close-to-exit window
    /// behavior. Stops the embedded host gracefully (time-boxed), releases the
    /// service mutex, then force-terminates the process via <see cref="Environment.Exit"/>
    /// so that no lingering foreground thread (Kestrel, the mDNS responder, the
    /// network listener, or hardware-monitor interop) can keep the process alive.
    /// </summary>
    public void ShutdownApplication()
    {
        if (_shutdownInitiated) return;
        _shutdownInitiated = true;
        IsShuttingDown = true;

        // Hide the UI immediately so exit feels instant while the host stops.
        try { _flyout?.Close(); } catch { /* best-effort */ }
        _flyout = null;

        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            try { (desktop.MainWindow as MainWindow)?.SavePlacement(); } catch { /* best-effort */ }
            try { desktop.MainWindow?.Hide(); } catch { /* best-effort */ }
        }

        var layout = Services?.GetService<DashboardLayoutService>(); // optional service

        if (Services?.GetService<ShellViewModel>() is IDisposable disposableVm) // optional service
        {
            try { disposableVm.Dispose(); } catch { /* best-effort */ }
        }

        // Graceful, time-boxed host shutdown on a background thread, then a hard exit.
        _ = Task.Run(async () =>
        {
            // The window placement queued above sits behind a two-second debounce that Environment.Exit
            // would otherwise cut short (RemEx-pp4cm.6).
            try
            {
                if (layout is not null)
                    await layout.FlushAsync().WaitAsync(TimeSpan.FromSeconds(2));
            }
            catch { /* best-effort */ }

            try
            {
                if (StopEmbeddedHostAsync is { } stopHost)
                    await stopHost().WaitAsync(TimeSpan.FromSeconds(3));
            }
            catch { /* best-effort — we force-exit regardless */ }

            try { CommandModeContext.Cleanup(); } catch { /* best-effort */ }

            Environment.Exit(0);
        });
    }

    /// <summary>
    /// Convenience entry point for callers that only hold a reference to
    /// <see cref="Application.Current"/> (e.g. windows and view-models).
    /// </summary>
    public static void RequestApplicationShutdown()
    {
        if (Current is App app)
            app.ShutdownApplication();
    }

    public static Action? RequestPlatformWidgetUpdate { get; set; }
    private void TriggerPlatformWidgetUpdate() => RequestPlatformWidgetUpdate?.Invoke();

    // ═══════════════ P8-G: Tray Tooltip ═══════════════

    private void UpdateTrayTooltip(string text)
    {
        _trayTooltipBase = text;
        ApplyTrayTooltip();
    }

    /// <summary>
    /// The ONE place the tray tooltip is written. The screen-viewing line goes first so the OS's
    /// tooltip truncation can never cut it (RemEx-vvzv5); both tooltip writers feed this.
    /// </summary>
    private void ApplyTrayTooltip()
    {
        if (TrayIcon.GetIcons(this)?.FirstOrDefault() is { } icon)
            icon.ToolTipText = TrayTooltip.WithViewing(
                _trayTooltipBase, DesktopViewerMonitor.Instance.ViewingText, DesktopViewerMonitor.Instance.PeekingText);
    }

    // ═══════════════ Screen viewing (RemEx-vvzv5) ═══════════════

    /// <summary>
    /// Wires every "a phone is viewing this screen" surface, once for the app's life: the monitor's
    /// host subscription, the pill presenter, and the tray icon, tooltip and menu item. The live link
    /// arrival and departure moments (RemEx-d1od5) start here too, for the same minimized-start reason.
    /// </summary>
    /// <remarks>
    /// Runs at app init, before and independent of MainWindow, so a <c>--minimized</c> start with no
    /// main window still announces a stream. The host container is already published by then.
    /// </remarks>
    private void WireDesktopViewing()
    {
        var monitor = DesktopViewerMonitor.Instance;
        monitor.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName is nameof(DesktopViewerMonitor.ViewingText) or nameof(DesktopViewerMonitor.IsAnyoneViewing)
                or nameof(DesktopViewerMonitor.PeekingText) or nameof(DesktopViewerMonitor.IsAnyonePeeking))
                SyncDesktopViewingTray();
        };
        monitor.Attach();

        try
        {
            _watchingPillPresenter = new WatchingPillPresenter(
                monitor,
                Services.GetRequiredService<DashboardLayoutService>(),
                TimeProvider.System,
                WatchingPillPresenter.PlatformSupportsPill,
                WatchingPillPresenter.PlatformSupportsBorder);
            _watchingPillPresenter.Start();
        }
        catch (Exception ex)
        {
            // The tray still shows the state and still offers Stop.
            InMemoryLogSink.Append(LogLevel.Warning, "Watching", "The screen viewing banner could not start", ex);
        }

        try
        {
            _presenceMomentsPresenter = new PresenceMomentsPresenter(
                PhonePresenceMonitor.Instance,
                Services.GetRequiredService<DashboardLayoutService>(),
                () => Services.GetRequiredService<ShellViewModel>(),
                TimeProvider.System);
            _presenceMomentsPresenter.Start();
        }
        catch (Exception ex)
        {
            InMemoryLogSink.Append(LogLevel.Warning, "Presence", "Phone arrival and departure moments could not start", ex);
        }

        SyncDesktopViewingTray();
    }

    /// <summary>
    /// The phone window's ways in (RemEx-lycq5, spec §6.3): the phone's offer, the global shortcut, and the
    /// phones and viewers it has to know about. Runs at app init, independent of MainWindow.
    /// </summary>
    private void WirePhoneWindow()
    {
        try
        {
            var presenter = Services.GetRequiredService<PhoneWindowPresenter>();
            var card = Services.GetRequiredService<PhoneWindowCardViewModel>();
            var hotkeys = Services.GetRequiredService<IGlobalHotkeyService>();
            var viewModel = presenter.ViewModel;

            // Raised on the hotkey's pump thread.
            hotkeys.Pressed += (_, _) => Avalonia.Threading.Dispatcher.UIThread.Post(() =>
                presenter.ShowFromHotkeyAsync().FireAndForget("open the phone window from the shortcut"));

            var viewers = DesktopViewerMonitor.Instance;
            viewers.PropertyChanged += (_, e) =>
            {
                if (e.PropertyName is nameof(DesktopViewerMonitor.Viewers))
                    viewModel.OnDesktopViewersChanged(viewers.Viewers);
            };
            viewModel.OnDesktopViewersChanged(viewers.Viewers);

            // A phone coming or going is also the moment a late-registered host service becomes reachable.
            PhonePresenceMonitor.Instance.PropertyChanged += (_, _) => Avalonia.Threading.Dispatcher.UIThread.Post(() =>
            {
                viewModel.RefreshPhones();
                AttachPhoneOffers(presenter);
            });
            AttachPhoneOffers(presenter);

            LoadPhoneWindowSettingsAsync(presenter, card).FireAndForget("load the phone window settings");
        }
        catch (Exception ex)
        {
            InMemoryLogSink.Append(LogLevel.Warning, "PhoneWindow", "The phone window could not be wired up", ex);
        }
    }

    private static async Task LoadPhoneWindowSettingsAsync(PhoneWindowPresenter presenter, PhoneWindowCardViewModel card)
    {
        await presenter.EnsureLoadedAsync();
        card.ApplySavedShortcut();
    }

    /// <summary>Subscribes to the host's phone offers once it exists; an offer opens the window and asks back.</summary>
    private void AttachPhoneOffers(PhoneWindowPresenter presenter)
    {
        if (_phoneOfferSource is not null)
            return;

        _phoneOfferSource = EmbeddedHostServiceLocator.TryResolve<IPhoneScreenService>();
        if (_phoneOfferSource is null)
            return;

        // Raised on a background thread.
        _phoneOfferSource.OfferReceived += (_, offer) => Avalonia.Threading.Dispatcher.UIThread.Post(() =>
            AcceptPhoneOfferAsync(presenter, offer).FireAndForget("open the phone window for a phone's offer"));
    }

    private static async Task AcceptPhoneOfferAsync(PhoneWindowPresenter presenter, PhoneScreenOffer offer)
    {
        await presenter.EnsureLoadedAsync();
        presenter.ShowOrFocus();
        presenter.ViewModel.AcceptOffer(offer);
    }

    /// <summary>Brings the tray icon, tooltip and Stop item in line with who is viewing.</summary>
    private void SyncDesktopViewingTray()
    {
        ApplyTrayTooltip();
        SyncStopViewingItem();

        var monitor = DesktopViewerMonitor.Instance;
        var indicator = DesktopViewing.ChooseTrayIndicator(monitor.IsAnyoneViewing, monitor.IsAnyonePeeking);
        if (_trayIconIndicator == indicator) return;
        if (TrayIcon.GetIcons(this)?.FirstOrDefault() is not { } icon) return;

        try
        {
            using var stream = Avalonia.Platform.AssetLoader.Open(new Uri(DesktopViewing.TrayIconUri(indicator)));
            icon.Icon = new WindowIcon(stream);
            _trayIconIndicator = indicator;
        }
        catch (Exception ex)
        {
            InMemoryLogSink.Append(LogLevel.Warning, "Watching", "Could not swap the tray icon", ex);
        }
    }

    /// <summary>Adds or removes the tray menu's "Stop screen viewing" item to match who is viewing.</summary>
    private void SyncStopViewingItem()
    {
        if (_trayMenu is null || _stopViewingItem is null)
            return;

        var viewing = DesktopViewerMonitor.Instance.IsAnyoneViewing;
        var present = _trayMenu.Items.Contains(_stopViewingItem);
        if (viewing && !present)
        {
            _trayMenu.Items.Insert(0, _stopViewingItem);
        }
        else if (!viewing && present)
        {
            _trayMenu.Items.Remove(_stopViewingItem);
        }
    }

    // ═══════════════ Tray context menu ═══════════════

    /// <summary>
    /// Builds the tray context menu in code.
    /// </summary>
    /// <remarks>
    /// IN CODE RATHER THAN IN App.axaml BECAUSE THE ITEMS ARE NOT STATIC. The declared menu could
    /// only be updated by index — <c>menu.Items[2] as NativeMenuItem</c> — which silently did
    /// nothing the moment anyone inserted an item, and could not enable or disable anything at all.
    /// Holding the two live items in fields removes both problems.
    /// <para>
    /// The theme toggle that used to live here is gone rather than ported. It only ever swapped
    /// BaseDarkGlass and SolarFlare, which is two of the four themes, and Settings already offers
    /// all four.
    /// </para>
    /// </remarks>
    private void BuildTrayMenu()
    {
        var strings = LocalizationService.Instance;

        _statusHeaderItem = new NativeMenuItem { IsEnabled = false };
        _remoteDesktopItem = new NativeMenuItem { Header = strings["Palette_RemoteDesktop"] };
        _remoteDesktopItem.Click += (_, _) =>
        {
            BringMainWindowToFront();
            Services.GetRequiredService<ShellViewModel>().NavigateToRemoteDesktop();
        };

        // Opens over whatever is showing, and needs no MainWindow (the window is ownerless).
        var phoneWindowItem = new NativeMenuItem { Header = strings["PhoneWindow_Title"] };
        phoneWindowItem.Click += (_, _) => Services.GetRequiredService<PhoneWindowPresenter>().ShowOrFocus();

        var lockItem = new NativeMenuItem { Header = strings["Palette_LockPc"] };

        // NOT `async (_, _) => await ...`. An exception escaping an async void handler is raised on
        // the synchronization context and takes the process down (RemEx-ajk3, and the note on
        // ShowFileConsentDialogAsync above). LockAsync reaches string.Format over a localized format
        // string, which is the failure PhonePresenceMonitor guards its own first Refresh against: a
        // translation that gains a placeholder throws FormatException in one language only.
        lockItem.Click += (_, _) =>
            Services.GetRequiredService<ShellViewModel>().Connection.LockAsync()
                .FireAndForget("lock the PC from the tray menu");

        var transfersItem = new NativeMenuItem { Header = strings["Tray_Menu_OpenTransfers"] };
        transfersItem.Click += (_, _) =>
        {
            BringMainWindowToFront();
            Services.GetRequiredService<ShellViewModel>().NavigateToFileTransfer();
        };

        var pairItem = new NativeMenuItem { Header = strings["Tray_Menu_PairDevice"] };
        pairItem.Click += (_, _) =>
        {
            BringMainWindowToFront();
            // Opens Settings with the QR code and PIN already showing (3.0 comb, pair-two-clicks).
            Services.GetRequiredService<ShellViewModel>().StartPairing();
        };

        var logsFolderItem = new NativeMenuItem { Header = strings["Tray_Menu_OpenLogsFolder"] };
        logsFolderItem.Click += (_, _) => OpenLogsFolder();

        var showItem = new NativeMenuItem { Header = strings["Tray_ShowMainWindow"] };
        showItem.Click += OnShowMainWindow;

        var settingsItem = new NativeMenuItem { Header = strings["Palette_Settings"] };
        settingsItem.Click += (_, _) =>
        {
            BringMainWindowToFront();
            Services.GetRequiredService<ShellViewModel>().NavigateToSettings();
        };

        var exitItem = new NativeMenuItem { Header = strings["Tray_Exit"] };
        exitItem.Click += OnExitApp;

        var menu = new NativeMenu();
        menu.Items.Add(_statusHeaderItem);
        menu.Items.Add(new NativeMenuItemSeparator());
        menu.Items.Add(lockItem);
        menu.Items.Add(_remoteDesktopItem);
        menu.Items.Add(phoneWindowItem);
        menu.Items.Add(transfersItem);
        menu.Items.Add(pairItem);
        menu.Items.Add(logsFolderItem);
        menu.Items.Add(new NativeMenuItemSeparator());
        menu.Items.Add(showItem);
        menu.Items.Add(settingsItem);
        menu.Items.Add(exitItem);

        if (TrayIcon.GetIcons(this)?.FirstOrDefault() is { } icon)
            icon.Menu = menu;

        // "Cancel routine" (routines spec §8.6): present only while a routine countdown runs, at the
        // top so it is the first thing under the pointer. The tray is the one cancel surface that
        // exists whether or not MainWindow was ever built.
        _trayMenu = menu;
        _cancelRoutineItem = new NativeMenuItem { Header = strings["Routine_Tray_CancelMenu"] };
        _cancelRoutineItem.Click += (_, _) =>
            Remex.Desktop.Services.Routines.RoutineCountdownTrayState.Instance.CancelActive();
        // The Changed subscription is NOT made here: this method reruns on every language change,
        // and subscribing per rebuild would pile up handlers. It is made once, in
        // WireRoutineCancelItem, and SyncRoutineCancelItem reads whichever menu is current.
        SyncRoutineCancelItem();

        // The keyboard-reachable Stop, and the only one in tray-only mode (RemEx-vvzv5). Its
        // subscription is made once, in WireDesktopViewing, for the same reason as the item above.
        _stopViewingItem = new NativeMenuItem { Header = strings["Tray_Menu_StopViewing"] };
        _stopViewingItem.Click += (_, _) =>
            DesktopViewerMonitor.Instance.StopAllAsync().FireAndForget("stop screen viewing from the tray menu");
        SyncStopViewingItem();

        RefreshTrayMenu();
    }

    /// <summary>
    /// Subscribes the tray's "Cancel routine" item to the countdown state, once for the app's life
    /// (like the other process-wide singleton subscriptions here, it is never removed).
    /// </summary>
    private void WireRoutineCancelItem() =>
        Remex.Desktop.Services.Routines.RoutineCountdownTrayState.Instance.Changed += () =>
            Avalonia.Threading.Dispatcher.UIThread.Post(SyncRoutineCancelItem);

    /// <summary>Adds or removes the tray menu's "Cancel routine" item to match the countdown state.</summary>
    private void SyncRoutineCancelItem()
    {
        if (_trayMenu is null || _cancelRoutineItem is null)
            return;

        var active = Remex.Desktop.Services.Routines.RoutineCountdownTrayState.Instance.IsActive;
        var present = _trayMenu.Items.Contains(_cancelRoutineItem);
        if (active && !present)
        {
            _trayMenu.Items.Insert(0, _cancelRoutineItem);
        }
        else if (!active && present)
        {
            _trayMenu.Items.Remove(_cancelRoutineItem);
        }
    }

    /// <summary>Republishes the state-dependent parts: the status header and Remote's enablement.</summary>
    /// <remarks>
    /// Reuses <see cref="TrayTileRules.IsRemoteDesktopEnabled"/> rather than restating
    /// <c>IsPhoneAttached</c> — one rule, two surfaces, no chance of them disagreeing. That is the
    /// mistake the flyout's presence dot made before RemEx-7zzw.
    /// </remarks>
    private void RefreshTrayMenu()
    {
        var presence = PhonePresenceMonitor.Instance;

        if (_statusHeaderItem is not null)
            _statusHeaderItem.Header = presence.PresenceText;

        if (_remoteDesktopItem is not null)
            _remoteDesktopItem.IsEnabled = TrayTileRules.IsRemoteDesktopEnabled(presence.IsPhoneAttached);
    }

    /// <summary>
    /// Opens <see cref="PathSettings.LogsDirectory"/> — the configured logs directory, resolved
    /// through <see cref="Remex.Core.Services.RemexDataPaths.PerUserDirectory"/> so it honours the
    /// same test/host-state redirect as every other per-user store (RemEx-kjdi).
    /// </summary>
    /// <remarks>
    /// Reuses <see cref="DiagnosticLogsViewModel.LaunchFolder"/> rather than a second
    /// <c>Process.Start</c> call — the export folder's "reveal in Explorer/xdg-open" logic
    /// (RemEx-a8du) is the one true folder launcher, called directly rather than through a
    /// transient <see cref="DiagnosticLogsViewModel"/> instance: that VM subscribes to
    /// <see cref="InMemoryLogSink.LogAdded"/> in its constructor and is never disposed here, which
    /// would leak a subscription every time the tray item is clicked.
    /// </remarks>
    private static void OpenLogsFolder()
    {
        try
        {
            // Accepted gap (review, RemEx-kjdi): `new PathSettings()` reads the type's own default,
            // not any configured RemexClientSettings.Paths from DI — RemexClientSettings is not
            // currently wired into this app's service collection at all (its own file is the only
            // place it is referenced), so there is nothing configured to diverge from yet.
            var directory = new PathSettings().LogsDirectory;
            Directory.CreateDirectory(directory);
            DiagnosticLogsViewModel.LaunchFolder(directory);
        }
        catch (Exception ex)
        {
            InMemoryLogSink.Append(LogLevel.Warning, "Tray", "Could not open the logs folder", ex);
        }
    }
}

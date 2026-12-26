using Remex.Desktop.Services.Security;
using System.Diagnostics;
using System.Globalization;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text;
using Microsoft.AspNetCore.Server.Kestrel.Core;
using Remex.Core;
using Remex.Core.Services;
using Remex.Core.Services.Security;
using Remex.Agent.Handlers;
using Remex.Agent.Services;
using Remex.Agent.Services.RemoteDesktop.Windows;
using Remex.Agent.Services.Security;
using Remex.Agent.Services.Telemetry;
using Remex.Agent.Services.ProcessMonitor;
using Remex.Core.Services.FileTransfer;
using Remex.Agent.Services.FileTransfer;
using Remex.Agent.Services.Input;

namespace Remex.Agent;

/// <summary>
/// Encapsulates the host WebApplication setup. remex.agent is a single process that is both the
/// host and the UI, so this runs in-process alongside the Avalonia app rather than as a separate
/// server. Kept as a standalone entry point so the host can also be started headless for tests.
/// </summary>
public static class HostBootstrapper
{
    internal const string WindowsEventLogName = "Application";
    internal const string WindowsEventSourceName = "Remex.Agent";

    /// <summary>
    /// Unique instance identifier for this host process.
    /// Used by remote desktop to detect self-connections (infinite mirror prevention).
    /// </summary>
    public static string InstanceId { get; } = Guid.NewGuid().ToString("N");
    public static string HostId => Environment.MachineName;


    /// <summary>
    /// Builds and configures the Remex Host <see cref="WebApplication"/>
    /// without starting it. Call <c>Run()</c> or <c>StartAsync()</c> on
    /// the returned application to begin listening.
    /// </summary>
    /// <param name="args">Command-line arguments forwarded to the builder.</param>
    /// <param name="port">
    /// Override the listening port. Defaults to <see cref="RemexConstants.DefaultPort"/>.
    /// </param>
    /// <param name="configureWebHost">
    /// Test hook. When supplied, the canonical-port probing/reclaim and Kestrel HTTPS binding are
    /// skipped and this callback configures the web host instead (the integration tests use it to
    /// call <c>UseTestServer()</c>). Null in production — Kestrel binds the real port.
    /// </param>
    /// <param name="configureServices">
    /// Test hook applied to the service collection immediately before <c>Build()</c>, so tests can
    /// override registrations (e.g. mock <c>ISystemCommandService</c>). Null in production.
    /// </param>
    public static WebApplication CreateApplication(
        string[] args,
        int port = RemexConstants.DefaultPort,
        HostMode mode = HostMode.Full,
        Action<IWebHostBuilder>? configureWebHost = null,
        Action<IServiceCollection>? configureServices = null)
    {
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions
        {
            Args = args,
            ContentRootPath = AppContext.BaseDirectory
        });

        // No Windows Service (SCM) lifetime: RemEx is a single interactive user-session app that runs
        // the host in-process, always elevated, started by an elevated Task Scheduler logon task. This
        // host's lifetime is driven explicitly via StartAsync()/StopAsync() in Program.Main. The
        // `mode` parameter is retained purely as a test seam — HostAgentModeTests builds a non-Full
        // host directly via RemexHostFactory.WithMode(...) to exercise the /ws/desktop 404 path.

        // Register custom in-memory logger provider to capture live host and Kestrel logs
        builder.Logging.AddProvider(new Remex.Core.Logging.InMemoryLoggerProvider());

        if (OperatingSystem.IsWindows())
        {
            EnablePerMonitorV2DpiAwareness();
            ConfigureWindowsEventLog(builder.Logging);
            RemoveConsoleLoggerProvider(builder.Services);
        }

        builder.Services.AddSingleton<Remex.Core.Services.Network.IWakeOnLanService, Remex.Core.Services.Network.WakeOnLanService>();
        builder.Services.AddSingleton<Remex.Core.Services.Network.INetworkListener, Remex.Core.Services.Network.RemexNetworkListener>();
        // PROTO-1 (RemEx-htt): the 8338 command channel authenticates callers against the paired-client
        // registry. Without this registration the listener fails closed (rejects every command).
        builder.Services.AddSingleton<Remex.Core.Services.Network.ICommandChannelAuthenticator, Remex.Agent.Services.Network.PairedClientChannelAuthenticator>();
        // A FACTORY RATHER THAN A TYPE REGISTRATION, so the media-session probe can be supplied
        // (RemEx-xx6xf). Its parameter is an optional Func that defaults to FALSE, so a plain
        // AddSingleton<,>() would compile, resolve, and quietly tell every phone that this PC will
        // never report what it is playing.
        builder.Services.AddSingleton<IHostCapabilitiesProvider>(sp => new HostCapabilitiesProvider(
            sp.GetRequiredService<IScreenCaptureService>(),
            sp.GetRequiredService<IInputSimulationService>(),
            mediaStateProbe: () => sp.GetRequiredService<Remex.Agent.Services.Media.IMediaSessionReader>().IsSupported));
        // The PC clipboard, for clipboard_push (RemEx-hgqs). Lives in remex.desktop because that is
        // where Avalonia is; the implementation hops to the UI thread, which nothing in this project
        // can do - remex.agent has no Dispatcher reference of its own.
        builder.Services.AddSingleton<Remex.Core.Services.Clipboard.IHostClipboard,
            Remex.Desktop.Services.AvaloniaHostClipboard>();
        builder.Services.AddSingleton<IDesktopWindowControlService, UnsupportedDesktopWindowControlService>();
        // No LocalIpcServerService: the desktop UI runs in THIS process and resolves command/WoL/pairing
        // services straight from DI (see EmbeddedHostServiceLocator), so the RemExLocalIPC named pipe and
        // its cross-process identity gate were removed. (RemEx-aep Phase 3)
        builder.Services.AddHostedService<Remex.Agent.Services.Network.ExternalNetworkListenerService>();
        builder.Services.AddHostedService<Remex.Agent.Services.Network.MdnsAdvertisingService>();

        if (OperatingSystem.IsWindows())
        {
            builder.Services.AddSingleton<ITelemetryService, WindowsTelemetryService>();
            // RemEx runs INSIDE the interactive user session, so lock / monitor-off / sign-out take
            // effect directly — the former SessionBridgingCommandService (which forwarded them into the
            // console session when headless in Session 0) is gone. Register the platform command service
            // straight up. (RemEx-aep Phase 4)
            builder.Services.AddSingleton<Remex.Core.Services.Command.ISystemCommandService,
                Remex.Core.Services.Command.WindowsSystemCommandService>();
            builder.Services.AddSingleton<IProcessMonitorService, WindowsProcessMonitorService>();
#if WGC_CAPTURE
            // Windows.Graphics.Capture backend (preferred). Only compiled/referenced on Windows — the
            // WGC_CAPTURE constant is defined alongside the Windows-only ProjectReference in Remex.Agent.csproj.
            builder.Services.AddSingleton<Remex.Core.Services.IWgcCaptureSource, Remex.Agent.Windows.WgcDesktopCapture>();
#endif
            // Resolve WGC as an OPTIONAL dependency: GetService returns null when the WGC project isn't
            // referenced (so the orchestrator falls through to its DXGI → GDI tiers unchanged).
            builder.Services.AddSingleton<IScreenCaptureService>(sp =>
                new Remex.Agent.Services.ScreenCapture.WindowsScreenCaptureService(
                    sp.GetRequiredService<Microsoft.Extensions.Logging.ILogger<Remex.Agent.Services.ScreenCapture.WindowsScreenCaptureService>>(),
                    sp.GetService<Remex.Core.Services.IWgcCaptureSource>()));
            builder.Services.AddSingleton<IInputSimulationService, Remex.Agent.Services.Input.WindowsInputSimulationService>();
            builder.Services.AddSingleton<IDesktopWindowControlService, Remex.Agent.Services.Input.WindowsDesktopWindowControlService>();
        }
        else if (OperatingSystem.IsLinux())
        {
            builder.Services.AddSingleton<ITelemetryService, LinuxTelemetryService>();
            builder.Services.AddSingleton<Remex.Core.Services.Command.ISystemCommandService, Remex.Core.Services.Command.LinuxSystemCommandService>();
            builder.Services.AddSingleton<IProcessMonitorService, LinuxProcessMonitorService>();
            builder.Services.AddSingleton<IScreenCaptureService, Remex.Agent.Services.ScreenCapture.LinuxScreenCaptureService>();
            // Factory rather than a plain type registration so the input service can be handed the
            // virtual-desktop origin. It needs one because ydotool has no absolute pointer mode: its
            // --absolute homes the pointer to the desktop's top-left and then moves by the operands,
            // so those operands are an OFFSET, and the two only coincide when the origin is (0,0)
            // (RemEx-dyvd). The type test lives here because this is the only place that knows the
            // concrete capture service; GetVirtualDesktopBounds is deliberately not on the shared
            // interface, where a default implementation would be wrong on Windows.
            builder.Services.AddSingleton<IInputSimulationService>(sp =>
                new Remex.Agent.Services.Input.LinuxInputSimulationService(
                    sp.GetRequiredService<ILogger<Remex.Agent.Services.Input.LinuxInputSimulationService>>(),
                    sp.GetService<Remex.Agent.Services.RemoteDesktop.Linux.Capture.LinuxCaptureSessionLifetime>(),
                    sp.GetRequiredService<IScreenCaptureService>() is Remex.Agent.Services.ScreenCapture.LinuxScreenCaptureService linuxCapture
                        ? () => { var (left, top, _, _) = linuxCapture.GetVirtualDesktopBounds(); return (left, top); }
                        : null));
            builder.Services.AddSingleton<IDesktopWindowControlService, LinuxDesktopWindowControlService>();
            builder.Services.AddSingleton<Remex.Agent.Services.RemoteDesktop.Linux.Capture.LinuxCaptureSessionLifetime>();
        }

        // Interactive session guard: opt-in (off by default) feature that keeps the signed-in session
        // AWAKE (no idle sleep / display-off) while a paired client is connected. Ref-counted across
        // clients; Windows-only mechanism (SetThreadExecutionState), no-op elsewhere. (RemEx-aep Phase 4)
        builder.Services.AddSingleton<Remex.Agent.Services.Session.IInteractiveSessionGuard>(sp =>
            OperatingSystem.IsWindows()
                ? new Remex.Agent.Services.Session.WindowsInteractiveSessionGuard(
                    sp.GetRequiredService<Microsoft.Extensions.Logging.ILogger<Remex.Agent.Services.Session.WindowsInteractiveSessionGuard>>())
                : new Remex.Agent.Services.Session.NoOpInteractiveSessionGuard());

        // THE SAMPLERS ARE GATED ON WHO IS READING THEM (perf audit P0-10), and the gate is handed in
        // explicitly rather than left to plain activation: their constructors treat a missing gate as
        // "always sample" so tests can build them bare, which means `AddSingleton<T>()` here would
        // compile, run, and silently bring back the 1 Hz poll on every idle tray-resident PC. One
        // SamplingDemand EACH - telemetry and media have different readers, and sharing one would let
        // the PC's own window keep the media session polled for nobody.
        builder.Services.AddSingleton(sp =>
            ActivatorUtilities.CreateInstance<TelemetryBackgroundService>(sp, new SamplingDemand()));
        builder.Services.AddHostedService(sp => sp.GetRequiredService<TelemetryBackgroundService>());
        // Same instance again, under the interface the in-process UI can name (RemEx-ite8).
        builder.Services.AddSingleton<Remex.Core.Services.ITelemetryBroadcaster>(
            sp => sp.GetRequiredService<TelemetryBackgroundService>());

        // ── Media session reporting (RemEx-xx6xf) ──
        // The reader is chosen here and NOWHERE ELSE branches on the platform: an unsupported host
        // gets a real stub rather than a null registration, so the sampler, the capability provider
        // and the per-connection stream are all platform-agnostic. What a host cannot do is said once,
        // in HostCapabilities.SupportsMediaState, rather than re-derived at each call site.
        // The #if is not belt-and-braces over the runtime check: WindowsMediaSessionReader consumes
        // WinRT projections that exist only under the windows-versioned TFM, so off Windows the type
        // is not compiled at all (see the Compile Remove in Remex.Agent.csproj) and naming it here
        // would be a compile error, not a branch never taken. The OperatingSystem.IsWindows() call
        // still earns its place inside: the windows TFM is chosen by the BUILD host, so a Windows
        // build can still be published for a linux-x64 RID and must not construct an SMTC reader there.
        builder.Services.AddSingleton<Remex.Agent.Services.Media.IMediaSessionReader>(sp =>
        {
#if WINDOWS_MEDIA
            if (OperatingSystem.IsWindows())
            {
                return new Remex.Agent.Services.Media.WindowsMediaSessionReader(
                    sp.GetRequiredService<ILogger<Remex.Agent.Services.Media.WindowsMediaSessionReader>>());
            }
#endif
            if (OperatingSystem.IsLinux())
            {
                return new Remex.Agent.Services.Media.LinuxMediaSessionReader(
                    sp.GetRequiredService<ILogger<Remex.Agent.Services.Media.LinuxMediaSessionReader>>());
            }

            return new Remex.Agent.Services.Media.UnsupportedMediaSessionReader();
        });

        builder.Services.AddSingleton<Remex.Agent.Services.Media.IMediaArtworkStore, Remex.Agent.Services.Media.MediaArtworkStore>();
        // The platform readers opt into artwork resolution by implementing IMediaArtworkSource
        // themselves (WindowsMediaSessionReader, LinuxMediaSessionReader) — the handle they resolve
        // from comes out of the same session object the reading did. A reader that does not is a
        // platform with no artwork at all, and falls back to the null object rather than a nullable
        // dependency every call site would have to check.
        builder.Services.AddSingleton<Remex.Agent.Services.Media.IMediaArtworkSource>(sp =>
            sp.GetRequiredService<Remex.Agent.Services.Media.IMediaSessionReader>() as Remex.Agent.Services.Media.IMediaArtworkSource
            ?? Remex.Agent.Services.Media.NullMediaArtworkSource.Instance);

        // Seeking opts in the same way and for the same reason: the session to seek is the session
        // the reading came from, and nothing else in this process knows which player that is. A
        // reader that is not a seek target is a platform that cannot move a playback position, and
        // the null object answers false rather than making every call site check for null.
        builder.Services.AddSingleton<Remex.Agent.Services.Media.IMediaSeekTarget>(sp =>
            sp.GetRequiredService<Remex.Agent.Services.Media.IMediaSessionReader>() as Remex.Agent.Services.Media.IMediaSeekTarget
            ?? Remex.Agent.Services.Media.NullMediaSeekTarget.Instance);

        // Gated on connected clients (perf audit P0-10); see the telemetry sampler above for why the
        // gate is passed explicitly.
        builder.Services.AddSingleton(sp =>
            ActivatorUtilities.CreateInstance<Remex.Agent.Services.Media.MediaSessionBackgroundService>(
                sp, new SamplingDemand()));
        builder.Services.AddHostedService(sp =>
            sp.GetRequiredService<Remex.Agent.Services.Media.MediaSessionBackgroundService>());
        // Same instance under the interface its consumers name, the shape used by the telemetry
        // broadcaster above: one sampler, several readers, no second poll.
        builder.Services.AddSingleton<Remex.Agent.Services.Media.IMediaSessionMonitor>(
            sp => sp.GetRequiredService<Remex.Agent.Services.Media.MediaSessionBackgroundService>());

        builder.Services.AddSingleton<Remex.Core.Services.ILauncherStorageService, Remex.Core.Services.LauncherStorageService>();
        // Apps, links and folders RemEx opens for the user start at the user's normal permissions,
        // not RemEx's administrator token (RemEx-pp4cm.2). AppLauncherService takes it by injection;
        // the About/Home/Logs view models resolve it through EmbeddedHostServiceLocator. Linux has no
        // split token to drop, so it gets the pass-through and launches exactly as before.
        builder.Services.AddSingleton<Remex.Desktop.Services.Launching.IUnelevatedLauncher>(sp =>
            OperatingSystem.IsWindows()
                ? new Remex.Agent.Services.Launching.WindowsUnelevatedLauncher(
                    sp.GetRequiredService<ILogger<Remex.Agent.Services.Launching.WindowsUnelevatedLauncher>>())
                : new Remex.Agent.Services.Launching.NoOpUnelevatedLauncher());
        builder.Services.AddSingleton<Remex.Core.Services.IAppLauncherService, Remex.Agent.Services.AppLauncherService>();
        // IAppLauncherService backs both the remote "LaunchApp" WebSocket command and the desktop UI's
        // offline launch path (the UI resolves it in-process via EmbeddedHostServiceLocator). The old
        // RemExLocalIPC pipe + LocalIpcServerService that used to bridge the UI here are gone. (RemEx-aep)

        // ── 2.0 Security Services ──
        // CertificateService is instantiated once here so that Kestrel and the DI container
        // share a single instance.  Registering a concrete instance via AddSingleton(instance)
        // avoids the previous double-registration bug where AddSingleton<ICertificateService,
        // CertificateService>() (line 86) and then AddSingleton<ICertificateService>(certService)
        // (line 124) produced two separate registrations — the first was silently shadowed by the
        // second but both allocations happened.  GetAwaiter().GetResult() is acceptable here
        // because CreateApplication() is called once on the startup path before the async host
        // loop begins; no synchronisation context is active.
        builder.Services.AddSingleton<PairingService>();
        builder.Services.AddSingleton<IPairingService>(sp => sp.GetRequiredService<PairingService>());
        builder.Services.AddSingleton<PairedClientRegistry>();
        builder.Services.AddTransient<PairingHandler>();
        // ONE instance under two interfaces (RemEx-xt0af). IFileTransferService is the shared-root API a
        // phone's requests reach; IStagedFilePromoter lands a PC-started pull in a folder the person at
        // the PC picked. Two registrations of the concrete type would build two services with two
        // views of the shared-root list.
        builder.Services.AddSingleton<FileTransferService>();
        builder.Services.AddSingleton<IFileTransferService>(sp => sp.GetRequiredService<FileTransferService>());
        builder.Services.AddSingleton<IStagedFilePromoter>(sp => sp.GetRequiredService<FileTransferService>());
        // ── 2.1 File Sharing Overhaul (protocolVersion 3) — WP2: trust/consent + volume enumeration ──
        builder.Services.AddSingleton<IFileTrustService, FileTrustService>();
        builder.Services.AddSingleton<VolumeEnumerator>();
        // The one place a client-supplied rootId is turned into a readable location, shared by the v2
        // handler and the v3 sender so full-device browsing cannot be wired up on only one of them
        // (RemEx-hb1t.6).
        builder.Services.AddSingleton<SharedRootReadResolver>();
        builder.Services.AddTransient<FileTransferHandler>();
        // ── 2.1 File Sharing Overhaul (protocolVersion 3) — WP4: binary channel, sessions, resume, queue ──
        // Singletons on purpose: TransferSessionManager holds live per-transfer state that MUST be shared
        // between the /ws control plane (offer/ready/complete/result/control) and the /ws/files binary data
        // plane, and TransferQueueService owns the process-death-surviving transfer_queue.json.
        // Singleton: it IS the live-session list, so a per-request instance would be empty.
        builder.Services.AddSingleton<ClientSessionRegistry>();

        // The same instance under the interface the DESKTOP can name (RemEx-0z7w). A second
        // AddSingleton<IClientSessionSource, ClientSessionRegistry>() would construct a SECOND
        // registry holding no sessions, and the UI would confidently report zero phones forever —
        // the failure this feature exists to fix, arriving by way of its own wiring.
        builder.Services.AddSingleton<Remex.Desktop.Services.IClientSessionSource>(
            sp => sp.GetRequiredService<ClientSessionRegistry>());
        builder.Services.AddSingleton<PairedClientNameStore>();
        builder.Services.AddSingleton<PairedDeviceActivityStore>();
        builder.Services.AddSingleton<PairedDeviceNameOverrideStore>();

        // ── 3.0 Routines: the step executor for phone-run routines (RemEx-pp0rt.4, spec §8.4) ──
        // In-process only: routine_step_request arrives on the authenticated /ws control channel and is
        // executed here. Nothing is registered with RemexNetworkListener; TCP 8338 is untouched (T15).
        // Dry run is decided ONCE from argv and has no other way in (T23).
        builder.Services.AddSingleton(Remex.Desktop.Services.Routines.RoutineDryRunMode.FromCommandLine(args));
        builder.Services.AddSingleton(TimeProvider.System);
        builder.Services.AddSingleton<Remex.Desktop.Services.Routines.IRoutineUi, Remex.Desktop.Services.Routines.AvaloniaRoutineUi>();
        builder.Services.AddSingleton<Remex.Agent.Services.Routines.RoutineTriggerAvailability>();
        builder.Services.AddSingleton<Remex.Agent.Services.Routines.RoutineCausality>();
        builder.Services.AddSingleton<Remex.Agent.Services.Routines.ISessionLockProbe, Remex.Agent.Services.Routines.SessionLockProbe>();
        // The verb issue itself marks the routines loop guard (T9), for PC runs and phone step requests alike.
        builder.Services.AddSingleton<Remex.Agent.Services.Routines.SharedVerbRoutinePowerExecutor>();
        builder.Services.AddSingleton<Remex.Agent.Services.Routines.IRoutinePowerExecutor>(sp =>
            new Remex.Agent.Services.Routines.CausalityMarkingPowerExecutor(
                sp.GetRequiredService<Remex.Agent.Services.Routines.SharedVerbRoutinePowerExecutor>(),
                sp.GetRequiredService<Remex.Agent.Services.Routines.RoutineCausality>()));
        builder.Services.AddSingleton<Remex.Agent.Services.Routines.IRoutineMediaKeys, Remex.Agent.Services.Routines.InputSimulationMediaKeys>();
        builder.Services.AddSingleton<Remex.Agent.Services.Routines.IRoutineOwnerDirectory, Remex.Agent.Services.Routines.PairedRoutineOwnerDirectory>();
        builder.Services.AddSingleton<Remex.Agent.Services.Routines.RoutineCountdownCoordinator>();
        builder.Services.AddSingleton<Remex.Agent.Services.Routines.RoutineStepExecutor>();
        builder.Services.AddSingleton<Remex.Agent.Services.Routines.RoutineStepRequestHandler>();

        // ── 3.0 Routines: PC-run routines (RemEx-pp0rt.9, spec §6.9, §7.4, §8.4, §8.5) ──
        // routines.json / routine_runs.json in the host state directory, the sync handler, the runner, the
        // idle and session sources, and the IRoutinesHost backend of the PC Routines page. Still in-process
        // only: nothing here reaches RemexNetworkListener (T15).
        builder.Services.AddSingleton<Remex.Agent.Services.Routines.RoutineHostReadiness>();
        builder.Services.AddSingleton<Remex.Agent.Services.Routines.IRoutineStateFiles, Remex.Agent.Services.Routines.RoutineStateFiles>();
        builder.Services.AddSingleton<Remex.Agent.Services.Routines.RoutineHostStore>();
        builder.Services.AddSingleton<Remex.Agent.Services.Routines.RoutineRunStore>();
        builder.Services.AddSingleton<Remex.Agent.Services.Routines.IRoutinePhoneChannel, Remex.Agent.Services.Routines.SessionRoutinePhoneChannel>();
        // Routines S5 (§7.3.5, Q6): live when the owner is connected, otherwise held on disk for an hour.
        // One instance under both names: the runner notifies through it, the sync handler flushes it and
        // the message handler acknowledges it, so a second instance would hold messages nobody delivers.
        builder.Services.AddSingleton<Remex.Agent.Services.Routines.RoutineNotifyQueue>();
        builder.Services.AddSingleton<Remex.Agent.Services.Routines.IRoutinePhoneNotifier>(
            sp => sp.GetRequiredService<Remex.Agent.Services.Routines.RoutineNotifyQueue>());
        builder.Services.AddSingleton(sp => new Remex.Agent.Services.Routines.RoutineSensorCatalog(
            sp.GetRequiredService<Remex.Core.Services.ITelemetryBroadcaster>(),
            sp.GetRequiredService<TimeProvider>()));
        builder.Services.AddSingleton<Remex.Agent.Services.Routines.IRoutinePlatformSources, Remex.Agent.Services.Routines.RoutinePlatformSources>();
        builder.Services.AddSingleton(sp =>
        {
            // This PC's routine identity: the key the phone binds a routine to (wrong_pc otherwise).
            var certificates = sp.GetRequiredService<ICertificateService>();
            return new Remex.Agent.Services.Routines.RoutineHostIdentity(certificates.GetSpkiSha256Base64);
        });
        builder.Services.AddSingleton(sp => new Remex.Agent.Services.Routines.RoutineHostValidator(
            sp.GetRequiredService<Remex.Core.Services.ILauncherStorageService>(),
            sp.GetRequiredService<IHostCapabilitiesProvider>(),
            sp.GetRequiredService<Remex.Agent.Services.Routines.RoutineTriggerAvailability>(),
            sp.GetRequiredService<Remex.Agent.Services.Routines.RoutineHostIdentity>().Get,
            sp.GetRequiredService<Remex.Agent.Services.Routines.RoutineSensorCatalog>()));
        builder.Services.AddSingleton(sp => new Remex.Agent.Services.Routines.RoutineHostRunner(
            sp.GetRequiredService<Remex.Agent.Services.Routines.RoutineHostStore>(),
            sp.GetRequiredService<Remex.Agent.Services.Routines.RoutineRunStore>(),
            sp.GetRequiredService<Remex.Agent.Services.Routines.RoutineStepExecutor>(),
            sp.GetRequiredService<Remex.Agent.Services.Routines.RoutineCountdownCoordinator>(),
            sp.GetRequiredService<Remex.Agent.Services.Routines.IRoutineOwnerDirectory>(),
            sp.GetRequiredService<Remex.Agent.Services.Routines.IRoutinePhoneChannel>(),
            sp.GetRequiredService<Remex.Agent.Services.Routines.IRoutinePhoneNotifier>(),
            sp.GetRequiredService<Remex.Desktop.Services.Routines.IRoutineUi>(),
            sp.GetRequiredService<Remex.Agent.Services.Routines.RoutineHostIdentity>().Get,
            sp.GetRequiredService<TimeProvider>(),
            sp.GetRequiredService<ILogger<Remex.Agent.Services.Routines.RoutineHostRunner>>()));
        builder.Services.AddSingleton<Remex.Agent.Services.Routines.RoutineSyncHandler>();
        builder.Services.AddSingleton<Remex.Agent.Services.Routines.RoutineHostMessageHandler>();
        builder.Services.AddSingleton<Remex.Agent.Services.Routines.RoutineHostService>();
        builder.Services.AddHostedService(sp => sp.GetRequiredService<Remex.Agent.Services.Routines.RoutineHostService>());
        builder.Services.AddSingleton<Remex.Desktop.Services.Routines.IRoutinesHost>(
            sp => sp.GetRequiredService<Remex.Agent.Services.Routines.RoutineHostService>());
        builder.Services.AddSingleton<Remex.Agent.Services.Routines.IRoutineOwnerLifecycle>(
            sp => sp.GetRequiredService<Remex.Agent.Services.Routines.RoutineHostService>());

        // The phone's last-known palette, for "Match my phone" (RemEx-sudp8). Interface lives in
        // Remex.Core so the desktop can depend on it without referencing Remex.Agent, resolved there
        // via App.EmbeddedHostServices the same way SystemStatusViewModel reaches ISystemReadinessService.
        // Explicit factory so the PERSISTED constructor is chosen, never the memory-only one tests
        // use: the snapshot must survive a host restart (RemEx-qean1).
        builder.Services.AddSingleton<Remex.Core.Services.Theme.IPhoneThemeSnapshotStore>(
            sp => new Remex.Agent.Services.Theme.PhoneThemeSnapshotStore(
                sp.GetRequiredService<Microsoft.Extensions.Logging.ILogger<
                    Remex.Agent.Services.Theme.PhoneThemeSnapshotStore>>()));

        // The PC Home's pinned sensors, shared by PingPongHandler (phones) and the desktop's
        // HomePinsBridge (via App.EmbeddedHostServices) - same arrangement as the store above, and
        // in memory only: the durable list is the desktop's own profile file (RemEx-wqo7a.5).
        builder.Services.AddSingleton<Remex.Core.Services.Home.IHomePinnedSensorsStore>(
            sp => new Remex.Agent.Services.Home.HomePinnedSensorsStore(sp.GetRequiredService<TimeProvider>()));

        // The PC's sensor alerts, mirrored to paired phones (RemEx-pp4cm.12): PingPongHandler takes a
        // phone's requests, and the desktop's PhoneSensorAlertsBridge (via App.EmbeddedHostServices)
        // publishes the PC's firings and rules through the same instance. Holds no rules.
        builder.Services.AddSingleton<Remex.Core.Services.Alerts.IPhoneSensorAlerts>(
            sp => new Remex.Agent.Services.Alerts.PhoneSensorAlerts(
                sp.GetRequiredService<ClientSessionRegistry>(),
                sp.GetRequiredService<PairedClientRegistry>(),
                sp.GetRequiredService<Microsoft.Extensions.Logging.ILogger<Remex.Agent.Services.Alerts.PhoneSensorAlerts>>(),
                sp.GetRequiredService<TimeProvider>()));

        // The composed read-only list, under the interface remex.desktop declares (RemEx-nrsv).
        // Same arrangement as IClientSessionSource, and for the same reason: the desktop cannot
        // name the host's types without a project-reference cycle.
        // The rename seam, deliberately a SEPARATE registration from the read-only list: one is a
        // list and one is a mutation, and the interfaces are kept apart for the same reason
        // (RemEx-4gbp2). It resolves only the name store, so it cannot reach the pairing registry.
        builder.Services.AddSingleton<Remex.Desktop.Services.IPairedDeviceNameWriter>(
            sp => new PairedDeviceRenamer(sp.GetRequiredService<PairedDeviceNameOverrideStore>()));

        // The revoker: its own registration, its own interface, because it is the only one of the
        // three that touches the pairing registry (RemEx-5lb90). It takes the trust service too —
        // that store is the fifth thing keyed by client id, and it is pruned only for clients that
        // are NOT paired, so a grant that outlives a revocation becomes live again on the re-pair.
        // Cutting the live connections is its own service, not four more constructor parameters on
        // the revoker: the stores are persistent state and the channels are lifetimes owned by three
        // other classes, and keeping them apart is what lets either be tested without the other
        // (RemEx-6nkht).
        builder.Services.AddSingleton<IPairedDeviceDisconnector, PairedDeviceDisconnector>();
        builder.Services.AddSingleton<Remex.Desktop.Services.IPairedDeviceRevoker>(
            sp => new PairedDeviceRevoker(
                sp.GetRequiredService<PairedClientRegistry>(),
                sp.GetRequiredService<PairedClientNameStore>(),
                sp.GetRequiredService<PairedDeviceNameOverrideStore>(),
                sp.GetRequiredService<PairedDeviceActivityStore>(),
                sp.GetRequiredService<IFileTrustService>(),
                sp.GetRequiredService<IPairedDeviceDisconnector>(),
                sp.GetRequiredService<ILogger<PairedDeviceRevoker>>(),
                sp.GetRequiredService<Remex.Agent.Services.Routines.IRoutineOwnerLifecycle>()));

        builder.Services.AddSingleton<Remex.Desktop.Services.IPairedDeviceSource>(
            sp => new PairedDeviceDirectory(
                sp.GetRequiredService<PairedClientRegistry>(),
                sp.GetRequiredService<PairedClientNameStore>(),
                sp.GetRequiredService<PairedDeviceActivityStore>(),
                sp.GetRequiredService<ClientSessionRegistry>(),
                sp.GetRequiredService<PairedDeviceNameOverrideStore>()));
        // The PC Commands page hides the power actions this PC cannot do, from the same probe the
        // phone reads in host_info (RemEx-kq10x.3).
        builder.Services.AddSingleton<Remex.Desktop.Services.IHostPowerVerbSource>(
            sp => new HostPowerVerbSource(sp.GetRequiredService<IHostCapabilitiesProvider>()));
        builder.Services.AddSingleton<TransferSessionManager>();
        // RESOLVED BY TransferSessionManager, which is the only production writer of
        // transfer_queue.json. Until that constructor parameter existed this registration had ZERO
        // production resolution sites: nothing ever constructed the service, so the file was never
        // written on a real machine and two beads (RemEx-kow1, RemEx-njzcx) had hardened a store only
        // the tests instantiated. Do not "simplify" this back to an unresolved registration — the
        // singleton is what makes the queue file survive a restart. It is constructed when
        // TransferSessionManager is first resolved, which is the same moment TSM's own constructor
        // already creates its staging directory under %ProgramData%: this adds no new startup ordering
        // question, it joins one that was already answered.
        builder.Services.AddSingleton<TransferQueueService>();

        // The PC browsing a paired phone (RemEx-xt0af): read-only file_* requests relayed down the
        // phone's own session, and PC-started transfers over its own /ws/files channel. One instance
        // under both desktop-declared interfaces, resolved by the File Transfer screen through
        // App.EmbeddedHostServices, and under its own type for PingPongHandler, which hands it the
        // phone's replies.
        builder.Services.AddSingleton<PhoneFileRelay>();
        builder.Services.AddSingleton<Remex.Desktop.Services.FileTransfer.IPhoneFileAccess>(
            sp => sp.GetRequiredService<PhoneFileRelay>());
        builder.Services.AddSingleton<Remex.Desktop.Services.FileTransfer.IPhoneFileTransfers>(
            sp => sp.GetRequiredService<PhoneFileRelay>());

        // The phone's screen on the PC (RemEx-lycq5): the uplink's admission tokens, and the request /
        // response / state / offer messages on the phone's own /ws session, which PingPongHandler hands in.
        builder.Services.AddSingleton<Remex.Agent.Services.PhoneScreen.PhoneScreenOfferRegistry>();
        builder.Services.AddSingleton<Remex.Agent.Services.PhoneScreen.PhoneScreenRelay>();
        // The session itself, and the same instance under the interface the phone window resolves through
        // EmbeddedHostServiceLocator. The decoder factory is its own registration so tests can swap ffmpeg out.
        builder.Services.AddSingleton<Func<Remex.Agent.Services.Video.IH264Decoder>>(sp =>
        {
            var loggerFactory = sp.GetRequiredService<ILoggerFactory>();
            return () => new Remex.Agent.Services.Video.FFmpegH264Decoder(
                loggerFactory.CreateLogger<Remex.Agent.Services.Video.FFmpegH264Decoder>());
        });
        builder.Services.AddSingleton(sp => new Remex.Agent.Services.PhoneScreen.PhoneScreenSessionService(
            sp.GetRequiredService<ILogger<Remex.Agent.Services.PhoneScreen.PhoneScreenSessionService>>(),
            sp.GetRequiredService<Remex.Agent.Services.PhoneScreen.PhoneScreenRelay>(),
            sp.GetRequiredService<Remex.Agent.Services.PhoneScreen.PhoneScreenOfferRegistry>(),
            sp.GetRequiredService<ClientSessionRegistry>(),
            sp.GetRequiredService<Remex.Desktop.Services.IPairedDeviceSource>(),
            sp.GetRequiredService<Func<Remex.Agent.Services.Video.IH264Decoder>>()));
        builder.Services.AddSingleton<Remex.Core.Services.PhoneScreen.IPhoneScreenService>(
            sp => sp.GetRequiredService<Remex.Agent.Services.PhoneScreen.PhoneScreenSessionService>());
        builder.Services.AddSingleton<Remex.Agent.Services.RemoteDesktop.DesktopSessionRegistry>();

        // The same registry under the interface the desktop's watching indicator reads (RemEx-vvzv5).
        // A forward, not a second AddSingleton<Interface, Impl>, which would build an empty registry.
        builder.Services.AddSingleton<Remex.Desktop.Services.IDesktopViewerSource>(
            sp => sp.GetRequiredService<Remex.Agent.Services.RemoteDesktop.DesktopSessionRegistry>());

        // Live peek (RemEx-xxz5f), and the same instance under the interface the tray dot reads.
        builder.Services.AddSingleton<Remex.Agent.Services.Screenshot.DesktopPeekService>(sp =>
            new Remex.Agent.Services.Screenshot.DesktopPeekService(
                sp.GetRequiredService<Remex.Agent.Services.Screenshot.IScreenshotService>(),
                sp.GetRequiredService<IScreenCaptureService>(),
                sp.GetRequiredService<Remex.Agent.Services.Routines.ISessionLockProbe>(),
                sp.GetRequiredService<Remex.Agent.Services.RemoteDesktop.DesktopSessionRegistry>(),
                sp.GetRequiredService<ILogger<Remex.Agent.Services.Screenshot.DesktopPeekService>>()));
        builder.Services.AddSingleton<Remex.Desktop.Services.IDesktopPeekSource>(
            sp => sp.GetRequiredService<Remex.Agent.Services.Screenshot.DesktopPeekService>());

        // Headless: suppress browser launch and Kestrel HTTPS dev-cert noise.
        // Clients (Android + desktop) dial the canonical port. If a stale/duplicate Remex.Agent
        // is still holding it, we first reclaim it (terminate the stale instance) so we keep the
        // canonical port the clients expect — drifting onto a fallback port would silently desync
        // every client. Only an alternate (non-canonical) port is used as a last resort, and only
        // if the occupant isn't a Remex.Agent we can reclaim.
        // Probe on both IPv4 and IPv6 interfaces to completely avoid dual-stack wildcard collisions.
        int actualPort = port;
        // Skip real-port probing/reclaim under TestServer (no socket is bound, and we must not
        // terminate other Remex.Agent processes from a test run).
        if (configureWebHost is null)
        {
            for (int attempt = 0; attempt < 5; attempt++)
            {
                int testPort = port + attempt;
                if (IsPortFree(testPort))
                {
                    actualPort = testPort;
                    break;
                }

                // On the canonical port only, try to reclaim it from a stale Remex.Agent before
                // drifting to a fallback port the clients would never dial.
                if (testPort == port
                    && Services.Network.StalePortReclaimer.TryReclaim(testPort)
                    && IsPortFree(testPort))
                {
                    actualPort = testPort;
                    break;
                }
            }
        }

        // ── 2.0 TLS Configuration ──
        // Instantiate CertificateService once, run its async initializer synchronously
        // (acceptable: startup path, no active sync context), then register the live
        // instance as the ICertificateService singleton so DI resolves the same object
        // that Kestrel was configured with.
        //
        // NO CONSOLE PROVIDER ON WINDOWS (perf audit P3-50). The agent is a WinExe: its stdout goes
        // nowhere (only --doctor attaches to a parent console, and that exits before this runs), yet
        // AddConsole starts a dedicated console-processor thread that this never-disposed factory
        // keeps parked for the whole process lifetime. The factory cannot simply be disposed after
        // setup instead — certService keeps its logger and logs from it later. Linux keeps the
        // console, where running the host from a terminal is a real workflow.
        var certLoggerFactory = Microsoft.Extensions.Logging.LoggerFactory.Create(b =>
        {
            if (!OperatingSystem.IsWindows())
            {
                b.AddConsole();
            }
            b.AddProvider(new Remex.Core.Logging.InMemoryLoggerProvider());
        });
        var certService = new CertificateService(certLoggerFactory.CreateLogger<CertificateService>());
        var tlsCert = certService.GetOrCreateCertificateAsync(CancellationToken.None)
            .GetAwaiter().GetResult();

        builder.Services.AddSingleton<ICertificateService>(certService);

        // SCREENSHOTS (RemEx-tjve), registered after the capture backends above so it picks up
        // whichever one this platform negotiated rather than opening a second one.
        //
        // PICTURES, NOT A REMEX-PRIVATE FOLDER. A screenshot is the user's, not the app's: they will
        // look for it where every other screenshot on the machine lives, and a gallery indexes that
        // location already. On Linux this follows the user's XDG PICTURES directory, falling back to
        // ~/Pictures - so on a localised desktop it is ~/Bilder or ~/Images, not literally ~/Pictures.
        builder.Services.AddSingleton<Remex.Agent.Services.FileTransfer.FilePushOriginator>();
        builder.Services.AddSingleton<Remex.Agent.Services.Screenshot.IScreenshotService>(sp =>
            new Remex.Agent.Services.Screenshot.ScreenshotService(
                sp.GetRequiredService<IScreenCaptureService>(),
                () =>
                {
                    // EMPTY IS A REAL ANSWER, not a theoretical one: GetFolderPath returns "" when
                    // the folder cannot be resolved - Pictures redirected to an unavailable share, or
                    // HOME unset under an XDG autostart. Path.Combine would then yield a RELATIVE
                    // path, which an elevated process resolves against a working directory it did not
                    // choose. The write would succeed in somewhere like System32 BECAUSE of the
                    // elevation, and the user would never find the file.
                    var pictures = Environment.GetFolderPath(Environment.SpecialFolder.MyPictures);
                    if (string.IsNullOrEmpty(pictures))
                    {
                        throw new InvalidOperationException(
                            "This PC has no Pictures folder available, so there is nowhere sensible to "
                                + "save a screenshot.");
                    }

                    return Path.Combine(pictures, "RemEx Screenshots");
                },
                () => DateTimeOffset.Now));

        // THE READINESS REPORT, REGISTERED WHERE ITS INPUTS ALREADY LIVE (RemEx-id37). It needs the
        // certificate path and the port, and both are here - certService a line above, port the
        // parameter of this method - so building it anywhere else would mean recomputing one of them.
        //
        // AUTOSTART IS RESOLVED LAZILY, THROUGH THE OTHER CONTAINER. IStartupRegistrationService is
        // registered into App.Services (the Avalonia container) by Program.RegisterPlatformServices,
        // not into this one, and in the headless/--doctor path there is no Avalonia container at all.
        // A Func closed over App.Services is read at probe time rather than now, and TryIsEnabled's
        // own contract already returns null for "could not determine" - which the service maps to
        // Unknown, the honest answer when the UI is not there to ask.
        builder.Services.AddSingleton<Remex.Core.Services.Readiness.ISystemReadinessService>(_ =>
            new Remex.Agent.Services.Readiness.SystemReadinessService(
                new Remex.Agent.Services.Readiness.SystemReadinessProbe(
                    isAutostartRegistered: () =>
                        (Remex.Desktop.App.Services?.GetService(typeof(Remex.Desktop.Services.IStartupRegistrationService))
                            as Remex.Desktop.Services.IStartupRegistrationService)?.TryIsEnabled(),
                    certificatePath: certService.CertificatePath),
                port));

        // The phone's read-only view of the PC's logs and status (RemEx-pp4cm.13). Reads the same
        // in-memory buffer the PC's Logs page reads; everything it returns is redacted first.
        var hostStartedAt = DateTimeOffset.UtcNow;
        builder.Services.AddSingleton(sp => new Remex.Agent.Services.Diagnostics.PhoneDiagnosticsService(
            () => Remex.Core.Logging.InMemoryLogSink.GetEntries(),
            () => Remex.Core.Logging.InMemoryLogSink.LastSeq,
            sp.GetRequiredService<Remex.Core.Services.Readiness.ISystemReadinessService>(),
            () => sp.GetRequiredService<IHostCapabilitiesProvider>().GetCurrent(),
            () => DateTimeOffset.UtcNow - hostStartedAt,
            sp.GetRequiredService<TimeProvider>(),
            sp.GetRequiredService<ILogger<Remex.Agent.Services.Diagnostics.PhoneDiagnosticsService>>()));

        if (tlsCert is not null)
            Remex.Desktop.Services.LocalUiAuth.HostSpkiHash = CertificatePinPolicy.ComputeSpkiHash(tlsCert);

        if (configureWebHost is null)
        {
            builder.WebHost.ConfigureKestrel(kestrel =>
            {
                kestrel.ListenAnyIP(actualPort, listenOptions =>
                {
                    listenOptions.Protocols = HttpProtocols.Http1AndHttp2;
                    listenOptions.UseHttps(httpsOptions =>
                    {
                        httpsOptions.ServerCertificate = tlsCert;
                        httpsOptions.SslProtocols = SslProtocols.Tls13 | SslProtocols.Tls12;
                    });
                });
            });
        }
        else
        {
            // Test mode: the caller supplies the server (e.g. TestServer); no real Kestrel binding.
            configureWebHost(builder.WebHost);
        }

        builder.Configuration["Host:Port"] = actualPort.ToString();

        configureServices?.Invoke(builder.Services);

        var app = builder.Build();
        var hostCapabilitiesProvider = app.Services.GetRequiredService<IHostCapabilitiesProvider>();

        // Built now, not when the phone window first asks: it subscribes to the relay, and a phone's offer
        // that arrives before then would otherwise be heard by nobody.
        app.Services.GetRequiredService<Remex.Agent.Services.PhoneScreen.PhoneScreenSessionService>();

        PrintStartupBanner(actualPort.ToString());

        if (OperatingSystem.IsWindows())
        {
            var logger = app.Services.GetRequiredService<ILoggerFactory>().CreateLogger("Remex.Agent");
            var diagnostics = hostCapabilitiesProvider.GetWindowsRemoteDesktopDiagnosticReport();
            LogWindowsRemoteDesktopDiagnostics(logger, diagnostics);
        }

        // Surface missing Linux capture/input tools at startup, loud and early. This is the
        // root cause of the "RD is black, commands don't work" report on Linux hosts: the
        // services silently return empty bytes when their external tools aren't installed.
        if (OperatingSystem.IsLinux())
        {
            var logger = app.Services.GetRequiredService<ILoggerFactory>().CreateLogger("Remex.Agent");
            var caps = hostCapabilitiesProvider.GetCurrent();
            if (!caps.SupportsRemoteDesktop && caps.RemoteDesktopUnavailableReason is { } reason)
            {
                // LogError so it shows up under default console verbosity.
                logger.LogError("Remote desktop unavailable: {Reason}", reason);
                Console.Error.WriteLine($"[Remex.Agent] {reason}");
            }
        }

        // Enable WebSocket support.
        app.UseWebSockets();

        // --- Minimal API endpoints ---

        // Minimal, unauthenticated health-check / discovery handshake. Deliberately does NOT expose
        // host capabilities or the remote-desktop diagnostic report (OS, capture backend, capability
        // and failure detail) to anonymous callers — that detail aids targeting (VULN-6, RemEx-s032.6).
        // On /ws the launcher list, telemetry and now-playing wait for authentication (RemEx-ctcxv.7),
        // but host_info, which carries this detail, still goes out on connect until RemEx-35new trims it.
        app.MapGet("/", () => Results.Ok(new
        {
            service = "Remex.Agent",
            status = "running",
        }));

        // Serves only public-by-design pairing metadata (host id + certificate SPKI hash, which the
        // client pins at pairing time) plus the listen port. No machine name or other identifying
        // detail is exposed here (VULN-6 review, RemEx-s032.6).
        app.MapGet("/pairing-qr", (ICertificateService certService, IConfiguration config) =>
        {
            var port = int.Parse(config["Host:Port"] ?? "5005", NumberStyles.Integer, CultureInfo.InvariantCulture);
            return Results.Ok(new
            {
                host = "0.0.0.0", // Client should substitute with actual host address
                port = port,
                hostId = HostId,
                spkiHashBase64 = certService.GetSpkiSha256Base64()
            });
        });

        // NOTE: The former HTTP PIN endpoints (GET /pairing-pin, POST /start-pairing) were retired in
        // 2.3.x+ (RemEx-0xp0). PIN auto-fetch now runs exclusively over the /ws pairing socket via
        // pairing_pin_request, gated by the identical TransportTrust.IsTrustedForPinAutoFetch check (see
        // the /ws map below). The only shipped client that used the HTTP path (Android ≤2.2.4) is past
        // the fleet's minimum, so the trust-all HTTP surface Google Play ASI flagged is gone entirely.

        // NOTE: GET /debug/logs was REMOVED (VULN-1, RemEx-s032.1). It served the in-memory log buffer
        // — which retained the live pairing PIN and full paired clientIds — to any network-reachable
        // caller with no auth or loopback gate (Kestrel binds 0.0.0.0:5005). Diagnostics read the buffer
        // in-process via InMemoryLogSink.GetEntries(); there is no remote consumer. Do NOT re-add a
        // network-exposed log endpoint. Precedent: PAIR-5 (RemEx-a75) loopback-gated the pairing-PIN
        // HTTP endpoints for the same reason.
        //
        // GET /download/apk was also REMOVED (VULN-6, RemEx-s032.6): dead dev-only code that served a
        // hardcoded Z:\ debug-APK path and never shipped a real artifact in production.

        // WebSocket hub
        app.Map(RemexConstants.WebSocketPath, async (HttpContext context) =>
        {
            if (!context.WebSockets.IsWebSocketRequest)
            {
                context.Response.StatusCode = StatusCodes.Status400BadRequest;
                await context.Response.WriteAsync("WebSocket connections only.");
                return;
            }

            // P1-24: permessage-deflate for this socket only - repetitive telemetry/control JSON
            // compresses well. NOT applied to /ws/desktop or /ws/files below: those carry already-
            // compressed binary payloads (H.264/MJPEG frames, file chunks) where deflate spends CPU
            // for no size win.
            //
            // DisableServerContextTakeover = true is REQUIRED, not optional - do not remove it. This
            // socket carries attacker-reachable content (PingPongHandler's MediaState, settable via
            // any browser tab's OS media-session API) alongside secrets (ClipboardContent, which can
            // hold a password-manager secret) on the SAME connection. With context takeover on, a
            // compression dictionary persists across messages, so a secret sent in one message stays
            // in the deflate window and a later attacker-chosen title compresses against it - a
            // CRIME/BREACH-class oracle a passive network observer (unaffected by this connection's
            // SPKI cert pinning, which only stops an ACTIVE man-in-the-middle) could exploit via TLS
            // record-length side channel. Per-message-only compression (context takeover off) closes
            // that: no message's compressed size can leak information about a DIFFERENT message's
            // content. See RemexNativeClient.cs's matching client-side option (must also be off).
            using var ws = await context.WebSockets.AcceptWebSocketAsync(
                new WebSocketAcceptContext { DangerousEnableCompression = true, DisableServerContextTakeover = true });
            var logger = context.RequestServices.GetRequiredService<ILogger<PingPongHandler>>();
            var telemetry = context.RequestServices.GetRequiredService<TelemetryBackgroundService>();
            using var handler = new PingPongHandler(
                logger,
                telemetry,
                context.RequestServices.GetRequiredService<Remex.Core.Services.Command.ISystemCommandService>(),
                context.RequestServices.GetRequiredService<Remex.Core.Services.Network.IWakeOnLanService>(),
                context.RequestServices.GetRequiredService<Remex.Core.Services.ILauncherStorageService>(),
                context.RequestServices.GetRequiredService<Remex.Core.Services.IAppLauncherService>(),
                context.RequestServices.GetRequiredService<Remex.Core.Services.IProcessMonitorService>(),
                context.RequestServices.GetRequiredService<IHostCapabilitiesProvider>(),
                context.RequestServices.GetRequiredService<IInputSimulationService>(),
                context.RequestServices.GetRequiredService<Remex.Agent.Services.Screenshot.IScreenshotService>(),
                context.RequestServices.GetRequiredService<PairingHandler>(),
                context.RequestServices.GetRequiredService<FileTransferHandler>(),
                context.RequestServices.GetRequiredService<TransferSessionManager>(),
                context.RequestServices.GetRequiredService<PairedClientRegistry>(),
                context.RequestServices.GetRequiredService<Remex.Agent.Services.FileTransfer.FilePushOriginator>(),
                context.RequestServices.GetRequiredService<ClientSessionRegistry>(),
                context.RequestServices.GetRequiredService<PairedClientNameStore>(),
                context.RequestServices.GetRequiredService<PairedDeviceActivityStore>(),
                context.RequestServices.GetRequiredService<Remex.Core.Services.Clipboard.IHostClipboard>(),
                context.RequestServices.GetRequiredService<Remex.Agent.Services.Media.IMediaSessionMonitor>(),
                context.RequestServices.GetRequiredService<Remex.Core.Services.Theme.IPhoneThemeSnapshotStore>(),
                context.RequestServices.GetRequiredService<Remex.Agent.Services.Routines.RoutineStepRequestHandler>(),
                context.RequestServices.GetRequiredService<Remex.Agent.Services.Routines.RoutineHostMessageHandler>(),
                context.RequestServices.GetRequiredService<Remex.Core.Services.Home.IHomePinnedSensorsStore>(),
                context.RequestServices.GetRequiredService<PhoneFileRelay>(),
                context.RequestServices.GetRequiredService<Remex.Agent.Services.Diagnostics.PhoneDiagnosticsService>(),
                context.RequestServices.GetRequiredService<Remex.Core.Services.Alerts.IPhoneSensorAlerts>(),
                context.RequestServices.GetRequiredService<Remex.Agent.Services.Screenshot.DesktopPeekService>(),
                context.RequestServices.GetRequiredService<Remex.Agent.Services.PhoneScreen.PhoneScreenRelay>());

            // Loopback / in-process connections come from the embedded host on the same machine
            // (or in-process test servers). Pairing adds no security here — it would prompt for
            // a PIN the user's own desktop generated — so we satisfy the pairing gate
            // automatically. A null RemoteIpAddress means no real socket (TestServer/in-process
            // transport) and is treated as loopback for the same reason.
            var remoteIp = context.Connection.RemoteIpAddress;
            var isLoopback = IsLocalUi(context);

            // Whether this connection may auto-fetch the pairing PIN over /ws (pairing_pin_request).
            // Computed here from the real Kestrel connection addresses via the same
            // TransportTrust.IsTrustedForPinAutoFetch gate that the retired GET /pairing-pin endpoint
            // used (RemEx-0xp0). Tailscale-both-ends only: loopback is NOT trusted for the PIN, even
            // though isLoopback above still satisfies the pairing gate (RemEx-fd7e) — the PC UI reads
            // the PIN in-process, so the only loopback caller the wire path ever served was some other
            // local process. A null RemoteIpAddress (TestServer/in-process) fails closed.
            var isTrustedForPinAutoFetch = Remex.Agent.Services.Security.TransportTrust
                .IsTrustedForPinAutoFetch(remoteIp, context.Connection.LocalIpAddress);

            await handler.HandleAsync(
                ws, isLoopback, isTrustedForPinAutoFetch,
                remoteAddress: remoteIp?.ToString(), context.RequestAborted);
        });

        // Remote Desktop WebSocket endpoint (dedicated binary stream)
        app.Map("/ws/desktop", async (HttpContext context, PairedClientRegistry pairedClientRegistry) =>
        {
            // A non-Full host (test seam only; see CreateApplication) does not stream the desktop:
            // respond 404 before any auth/capture/portal work so no screen-capture or PipeWire
            // session is ever started.
            if (mode != HostMode.Full)
            {
                context.Response.StatusCode = StatusCodes.Status404NotFound;
                return;
            }

            var authLogger = context.RequestServices.GetRequiredService<ILoggerFactory>()
                .CreateLogger("Remex.Agent.DesktopAuth");

            if (!context.WebSockets.IsWebSocketRequest)
            {
                authLogger.LogWarning(
                    "Rejected /ws/desktop: non-WebSocket request from {RemoteIp}.",
                    context.Connection.RemoteIpAddress);
                context.Response.StatusCode = StatusCodes.Status400BadRequest;
                await context.Response.WriteAsync("WebSocket connections only.");
                return;
            }

            var remoteIp = context.Connection.RemoteIpAddress;
            var clientId = context.Request.Query["clientId"].ToString();
            var protocolVersion = context.Request.Query["protocolVersion"].ToString();

            var isLocalUi = IsLocalUi(context);
            var evaluation = EvaluateDesktopAuth(isLocalUi, clientId, protocolVersion, pairedClientRegistry);
            if (evaluation.StatusCode != StatusCodes.Status200OK)
            {
                authLogger.LogWarning(
                    "Rejected /ws/desktop from {RemoteIp} (clientIdPrefix={ClientIdPrefix}, protocolVersion={ProtocolVersion}): {Reason}",
                    remoteIp,
                    RedactClientId(clientId),
                    string.IsNullOrEmpty(protocolVersion) ? "<unset>" : protocolVersion,
                    evaluation.Reason);
                context.Response.StatusCode = evaluation.StatusCode;
                await context.Response.WriteAsync(evaluation.Reason ?? "Unauthorized.");
                return;
            }

            // Track B: cancel any prior StreamFramesAsync loop for this clientId and await
            // its drain before accepting the new socket. This eliminates orphaned loops.
            var registry = context.RequestServices
                .GetRequiredService<Remex.Agent.Services.RemoteDesktop.DesktopSessionRegistry>();
            using var sessionCts = await registry.TakeOverAsync(
                clientId,
                TimeSpan.FromMilliseconds(2000),
                context.RequestAborted);

            // Declare before try so the finally block can always call MarkDrained and
            // ReleaseAsync — even if AcceptWebSocketAsync or handler construction throws.
            var captureStarted = false;
            Remex.Agent.Services.RemoteDesktop.Linux.Capture.LinuxCaptureSessionLifetime? lifetime = null;

            try
            {
                using var ws = await context.WebSockets.AcceptWebSocketAsync();

                // VULN-2 (RemEx-s032.2): a paired-registry presence check is NOT authentication. Before any
                // screen-capture/PipeWire session starts, require the client to prove possession of its
                // reconnect secret via the same PAIR-1 HMAC-over-nonce handshake /ws enforces. The PC's own
                // UI (IsLocalUi) is pre-paired and skips this. A client that can't prove is closed before capture begins.
                if (!isLocalUi
                    && !await Remex.Agent.Services.Security.ChannelReconnectAuth.ChallengeAndVerifyAsync(
                        ws, clientId, pairedClientRegistry, authLogger, context.RequestAborted))
                {
                    authLogger.LogWarning(
                        "Rejected /ws/desktop from {RemoteIp} (clientIdPrefix={ClientIdPrefix}): proof-of-possession failed.",
                        remoteIp, RedactClientId(clientId));
                    await CloseRefusedAsync(ws, "Proof-of-possession required.");
                    return;
                }

                // Stop on the PC holds this phone off for a minute (RemEx-vvzv5); it retries dropped
                // streams by itself, so without this Stop would be undone seconds later. After auth, so
                // an unproven caller learns nothing, and before any capture starts.
                if (registry.RefusesStream(clientId, isLocalUi))
                {
                    authLogger.LogInformation(
                        "Refused /ws/desktop for clientIdPrefix={ClientIdPrefix}: stopped from the PC.",
                        RedactClientId(clientId));
                    await Remex.Agent.Services.RemoteDesktop.DesktopStopRefusal.RefuseAsync(ws, context.RequestAborted);
                    return;
                }

                // Track A: acquire the PipeWire lifetime (Linux only; returns null on other platforms).
                // The cast guard keeps this code path CA1416-clean on Windows builds.
                if (OperatingSystem.IsLinux())
                {
                    lifetime = context.RequestServices
                        .GetService<Remex.Agent.Services.RemoteDesktop.Linux.Capture.LinuxCaptureSessionLifetime>(); // optional service
                    if (lifetime is not null)
                    {
                        try
                        {
                            captureStarted = await lifetime.AcquireAsync(context.RequestAborted);
                        }
                        catch (Exception ex)
                        {
                            authLogger.LogWarning(
                                ex, "PipeWire lifetime acquire failed; falling back to legacy capture.");
                        }

                    }
                }

                // The PC's watching indicator (RemEx-vvzv5). Gated on loopback, not on a blank id:
                // loopback can arrive with a blank or an unpaired id, and is never a phone.
                Action<Remex.Core.Models.DesktopCaptureTarget?, bool>? onViewingTarget = null;
                if (!isLocalUi)
                {
                    var viewerCapture = context.RequestServices.GetRequiredService<IScreenCaptureService>();
                    var ownerDirectory = context.RequestServices
                        .GetRequiredService<Remex.Agent.Services.Routines.IRoutineOwnerDirectory>();
                    onViewingTarget = (target, supportsStopNotice) =>
                    {
                        var (captureMode, displays) = Remex.Agent.Services.RemoteDesktop.DesktopViewerDisplays.Resolve(
                            registry.ResolveReportedTarget(target), viewerCapture.GetDisplayCatalog());
                        registry.ReportViewing(
                            sessionCts, clientId, ownerDirectory.DisplayName(clientId), captureMode, displays, supportsStopNotice);
                    };
                }

                // AWAIT using: teardown waits up to 2 s for the input thread to drain, and that wait
                // should not park a request thread (perf audit P3-40).
                await using var handler = new RemoteDesktopHandler(
                    context.RequestServices.GetRequiredService<ILogger<RemoteDesktopHandler>>(),
                    context.RequestServices.GetRequiredService<IScreenCaptureService>(),
                    context.RequestServices.GetRequiredService<IInputSimulationService>(),
                    context.RequestServices.GetRequiredService<IDesktopWindowControlService>(),
                    context.RequestServices.GetRequiredService<IHostCapabilitiesProvider>(),
                    context.RequestServices.GetRequiredService<Remex.Agent.Services.Session.IInteractiveSessionGuard>(),
                    onViewingTarget);

                // Pass sessionCts.Token (not context.RequestAborted) so the registry
                // can cancel this loop independently of the HTTP connection lifetime.
                await handler.HandleAsync(ws, sessionCts.Token, registry.StopNoticeFor(sessionCts));
            }
            finally
            {
                // Signal drain completion before releasing the PipeWire lifetime so the
                // next connection can start its portal session in parallel with drain ack.
                // Always reached: covers AcceptWebSocketAsync failures and handler ctor failures
                // in addition to the normal HandleAsync completion path.
                registry.MarkDrained(clientId, sessionCts);
                if (OperatingSystem.IsLinux() && lifetime is not null && captureStarted)
                    await lifetime.ReleaseAsync();
            }
        });

        // File-transfer binary WebSocket endpoint (dedicated binary stream, plan §1.1). Bulk chunk data and
        // acks flow here; the JSON control plane (offer/ready/complete/result/control, browse, consent) stays
        // on /ws. Auth mirrors /ws/desktop (local-UI bypass + paired-registry presence check) but additionally
        // demands protocolVersion ≥ 3 — the binary channel is a v3-only feature, so v2 peers keep the legacy
        // base64 path on /ws and are never admitted here (plan §1.5).
        app.Map("/ws/files", async (HttpContext context, PairedClientRegistry pairedClientRegistry) =>
        {
            var authLogger = context.RequestServices.GetRequiredService<ILoggerFactory>()
                .CreateLogger("Remex.Agent.FilesAuth");

            if (!context.WebSockets.IsWebSocketRequest)
            {
                authLogger.LogWarning(
                    "Rejected /ws/files: non-WebSocket request from {RemoteIp}.",
                    context.Connection.RemoteIpAddress);
                context.Response.StatusCode = StatusCodes.Status400BadRequest;
                await context.Response.WriteAsync("WebSocket connections only.");
                return;
            }

            var remoteIp = context.Connection.RemoteIpAddress;
            var clientId = context.Request.Query["clientId"].ToString();
            var protocolVersion = context.Request.Query["protocolVersion"].ToString();

            var isLocalUi = IsLocalUi(context);
            var evaluation = EvaluateFilesAuth(isLocalUi, clientId, protocolVersion, pairedClientRegistry);
            if (evaluation.StatusCode != StatusCodes.Status200OK)
            {
                authLogger.LogWarning(
                    "Rejected /ws/files from {RemoteIp} (clientIdPrefix={ClientIdPrefix}, protocolVersion={ProtocolVersion}): {Reason}",
                    remoteIp,
                    RedactClientId(clientId),
                    string.IsNullOrEmpty(protocolVersion) ? "<unset>" : protocolVersion,
                    evaluation.Reason);
                context.Response.StatusCode = evaluation.StatusCode;
                await context.Response.WriteAsync(evaluation.Reason ?? "Unauthorized.");
                return;
            }

            using var ws = await context.WebSockets.AcceptWebSocketAsync();

            // VULN-2 (RemEx-s032.2): require reconnect proof-of-possession before any bulk file data flows,
            // mirroring /ws/desktop and the /ws control channel. The PC's own UI is pre-paired and skips this.
            if (!isLocalUi
                && !await Remex.Agent.Services.Security.ChannelReconnectAuth.ChallengeAndVerifyAsync(
                    ws, clientId, pairedClientRegistry, authLogger, context.RequestAborted))
            {
                authLogger.LogWarning(
                    "Rejected /ws/files from {RemoteIp} (clientIdPrefix={ClientIdPrefix}): proof-of-possession failed.",
                    remoteIp, RedactClientId(clientId));
                await CloseRefusedAsync(ws, "Proof-of-possession required.");
                return;
            }

            var sessions = context.RequestServices.GetRequiredService<TransferSessionManager>();

            // RunChannelAsync owns the socket for its lifetime: it services inbound data frames (writing to the
            // matching receive session with periodic acks) and inbound acks (advancing send-session
            // backpressure), and on exit suspends this client's receive sessions (partials kept for resume)
            // and cancels its sends. It never throws out to here.
            await sessions.RunChannelAsync(clientId, ws, context.RequestAborted);
        });

        // The phone's screen, phone to PC (RemEx-lycq5, spec §3.1). The phone opens it after its owner agreed
        // to a phone_screen_request; admission is all four steps, in order, with no loopback bypass.
        app.Map("/ws/phone-screen", async (HttpContext context, PairedClientRegistry pairedClientRegistry) =>
        {
            var authLogger = context.RequestServices.GetRequiredService<ILoggerFactory>()
                .CreateLogger("Remex.Agent.PhoneScreenAuth");

            var remoteIp = context.Connection.RemoteIpAddress;
            var clientId = context.Request.Query["clientId"].ToString();

            var evaluation = EvaluatePhoneScreenAuth(remoteIp, clientId, pairedClientRegistry);
            if (evaluation.StatusCode != StatusCodes.Status200OK)
            {
                authLogger.LogWarning(
                    "Rejected /ws/phone-screen from {RemoteIp} (clientIdPrefix={ClientIdPrefix}): {Reason}",
                    remoteIp, RedactClientId(clientId), evaluation.Reason);
                context.Response.StatusCode = evaluation.StatusCode;
                await context.Response.WriteAsync(evaluation.Reason ?? "Unauthorized.");
                return;
            }

            if (!context.WebSockets.IsWebSocketRequest)
            {
                context.Response.StatusCode = StatusCodes.Status400BadRequest;
                await context.Response.WriteAsync("WebSocket connections only.");
                return;
            }

            using var ws = await context.WebSockets.AcceptWebSocketAsync();
            var requestId = await AdmitUplinkAsync(
                ws,
                clientId,
                context.Request.Query["token"].ToString(),
                (socket, ct) => Remex.Agent.Services.Security.ChannelReconnectAuth.ChallengeAndVerifyAsync(
                    socket, clientId, pairedClientRegistry, authLogger, ct),
                context.RequestServices.GetRequiredService<Remex.Agent.Services.PhoneScreen.PhoneScreenOfferRegistry>(),
                authLogger,
                context.RequestAborted);
            if (requestId is null)
                return;

            await context.RequestServices.GetRequiredService<Remex.Agent.Services.PhoneScreen.PhoneScreenSessionService>()
                .RunUplinkAsync(clientId, requestId, ws, context.RequestAborted);
        });

        return app;
    }

    /// <summary>
    /// Returns true when <paramref name="port"/> can be bound on the IPv4 (and, when available,
    /// IPv6 dual-stack) wildcard interface — i.e. no other process holds that port.
    /// Used during startup to probe for port availability before reclaiming a stale instance.
    /// </summary>
    internal static bool IsPortFree(int port)
    {
        try
        {
            using (var v4 = new System.Net.Sockets.Socket(
                System.Net.Sockets.AddressFamily.InterNetwork,
                System.Net.Sockets.SocketType.Stream,
                System.Net.Sockets.ProtocolType.Tcp))
            {
                v4.Bind(new System.Net.IPEndPoint(System.Net.IPAddress.Any, port));
            }

            if (System.Net.Sockets.Socket.OSSupportsIPv6)
            {
                using var v6 = new System.Net.Sockets.Socket(
                    System.Net.Sockets.AddressFamily.InterNetworkV6,
                    System.Net.Sockets.SocketType.Stream,
                    System.Net.Sockets.ProtocolType.Tcp)
                {
                    DualMode = true
                };
                v6.Bind(new System.Net.IPEndPoint(System.Net.IPAddress.IPv6Any, port));
            }

            return true;
        }
        catch (System.Net.Sockets.SocketException)
        {
            return false;
        }
    }

    /// <summary>
    /// Evaluates whether an inbound /ws/desktop request is allowed, mirroring the trust model
    /// used by /ws (local-UI bypass + paired-client registry). Returns the HTTP status and a
    /// short reason string; <see cref="StatusCodes.Status200OK"/> means "accept".
    /// </summary>
    /// <remarks>
    /// Extracted so the auth decision can be exercised by unit tests without standing up Kestrel.
    /// The default <c>WebApplicationFactory</c> TestServer reports a null RemoteIpAddress,
    /// which we treat as loopback — that bypasses the registry check, so the rejection paths
    /// have to be validated through this helper directly.
    /// </remarks>
    internal static (int StatusCode, string? Reason) EvaluateDesktopAuth(
        bool isLocalUi,
        string clientId,
        string protocolVersion,
        PairedClientRegistry registry)
    {
        // Optional protocol-version handshake parameter. Clients that omit it are accepted for
        // backwards compatibility — the current Android client doesn't set it yet. When supplied it
        // is parsed once and run through the same ProtocolVersionPolicy rule as the /ws control
        // channel, so the two paths can never disagree on what counts as supported. A value that is
        // non-numeric or below the supported range is a clear-cut reject.
        if (!string.IsNullOrEmpty(protocolVersion))
        {
            // INVARIANT: protocolVersion arrives off the wire from a phone in an unknown locale, and
            // is compared against a fixed supported range. Parsing it under the host's ambient
            // culture makes the same query string mean different things on different PCs.
            if (!int.TryParse(protocolVersion, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsedVersion)
                || !Remex.Core.Messages.ProtocolVersionPolicy.IsSupported(parsedVersion))
            {
                return (StatusCodes.Status400BadRequest,
                    $"Unsupported protocolVersion '{protocolVersion}'. " +
                    $"Expected '{Remex.Core.Messages.ProtocolVersionPolicy.Minimum}' or later.");
            }
        }

        if (isLocalUi)
        {
            // Same guard, same reason as EvaluateFilesAuth (RemEx-4u0d). This endpoint had the
            // identical hole one function over: loopback returned 200 with any ?clientId=, and the
            // caller then cancels the prior StreamFramesAsync loop for that id (Track B), so a local
            // process could name a paired phone and kill its screen stream. The bead was written
            // about /ws/files; this is the same copy-pasted bypass, and fixing only the reported one
            // would have left its sibling live - which is exactly how the shadowed
            // InitializeComponent defect (RemEx-wdqx) reached three views.
            if (!string.IsNullOrWhiteSpace(clientId) && registry.IsClientPaired(clientId))
            {
                return (StatusCodes.Status403Forbidden, "Loopback may not claim a paired client identity.");
            }

            return (StatusCodes.Status200OK, null);
        }

        if (string.IsNullOrWhiteSpace(clientId))
        {
            return (StatusCodes.Status401Unauthorized, "Paired client ID is required.");
        }

        // PAIR-1: this is a presence check, not the authentication. The desktop binary stream is
        // a secondary channel — a client must first authenticate on the /ws control channel via
        // the reconnect proof-of-possession handshake (HMAC over a host nonce), and the transport
        // is TLS with the host SPKI pinned by the client at pairing time. A bare clientId on /ws
        // no longer authenticates; this gate additionally requires the client to be a known paired
        // identity before any screen-capture/PipeWire session is started.
        if (!registry.IsClientPaired(clientId))
        {
            return (StatusCodes.Status403Forbidden, "Client is not paired.");
        }

        return (StatusCodes.Status200OK, null);
    }

    /// <summary>
    /// This PC's own UI: a loopback caller holding the in-memory token (RemEx-irbcw). Any other local
    /// program is treated like a remote device and has to pair. A null address is the TestServer.
    /// </summary>
    internal static bool IsLocalUi(HttpContext context)
    {
        var remoteIp = context.Connection.RemoteIpAddress;
        return (remoteIp is null || System.Net.IPAddress.IsLoopback(remoteIp))
            && Remex.Desktop.Services.LocalUiAuth.Matches(context.Request.Headers[Remex.Desktop.Services.LocalUiAuth.HeaderName]);
    }

    /// <summary>
    /// Evaluates whether an inbound /ws/files request is allowed. Mirrors <see cref="EvaluateDesktopAuth"/>
    /// (local-UI bypass + paired-client registry presence check) with one deliberate difference: because the
    /// binary file channel is a v3-only feature, a supplied <paramref name="protocolVersion"/> must satisfy
    /// <see cref="Remex.Core.Messages.ProtocolVersionPolicy.SupportsBinaryFileTransfer"/> (≥ 3) rather than
    /// merely <see cref="Remex.Core.Messages.ProtocolVersionPolicy.IsSupported"/> (≥ 2). An explicit v2 is
    /// rejected here so v2 peers stay on the legacy base64 path on /ws and never reach the binary channel
    /// (plan §1.5). Extracted so the auth decision can be exercised by unit tests without standing up Kestrel.
    /// </summary>
    internal static (int StatusCode, string? Reason) EvaluateFilesAuth(
        bool isLocalUi,
        string clientId,
        string protocolVersion,
        PairedClientRegistry registry)
    {
        // v3-only channel. When the client advertises a version it MUST support the binary file transport; an
        // explicit v2 (or a non-numeric value) is a clear-cut reject. An omitted value is tolerated for the
        // same forward-compat reason as /ws/desktop — a genuine v2 client never dials this endpoint (it does
        // not know it exists), so in practice only paired v3 clients ever reach here.
        if (!string.IsNullOrEmpty(protocolVersion))
        {
            // Invariant, for the same reason as the /ws/desktop pre-auth above.
            if (!int.TryParse(protocolVersion, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsedVersion)
                || !Remex.Core.Messages.ProtocolVersionPolicy.SupportsBinaryFileTransfer(parsedVersion))
            {
                return (StatusCodes.Status400BadRequest,
                    $"Unsupported protocolVersion '{protocolVersion}' for the binary file channel. " +
                    $"Expected '{Remex.Core.Messages.ProtocolVersionPolicy.BinaryFileTransferMinimum}' or later.");
            }
        }

        if (isLocalUi)
        {
            // THE PC'S OWN UI IS AUTHENTICATED BY ITS TOKEN, BUT IT IS NOT A PAIRING - so it may not ACT
            // AS one (RemEx-4u0d, the /ws/files half of RemEx-4215). The bypass below used to return
            // 200 for loopback with ANY ?clientId=, before the IsClientPaired check, and the caller
            // hands that same id straight to TransferSessionManager.RunChannelAsync, which does
            // existing.MarkSuperseded() and re-keys the channel on it. An unelevated local process
            // could therefore name a paired phone, DISPLACE that phone's binary channel, and receive
            // or inject the elevated agent's bulk file bytes for an in-flight transfer. The control
            // plane was closed for exactly this in RemEx-4215; the binary channel never went through
            // connectionClientId at all, so it was one hop away and still open.
            //
            // This is also what makes the loopback proof-of-possession SKIP below sound. That skip
            // was only ever safe if loopback could not hold a paired identity, and until this guard
            // existed it could - so the skip was resting on something that was not true.
            //
            // No legitimate loopback caller needs a PAIRED id, so refusing one costs nothing real.
            // A blank or unknown id is still admitted, which keeps the TestServer path working (it
            // reports a null RemoteIpAddress and so arrives here) and admits the one genuine local
            // consumer: the PC UI's LoopbackFileChannelConnector (perf audit P1-5), which dials
            // with NO clientId, i.e. the blank key. Neither can collide with a phone's channel key.
            //
            // KNOWN TRADEOFF, ACCEPTED FOR NOW: every blank-key local caller shares ONE channel key.
            // A second local process that opens /ws/files with a blank id while a PC upload is in
            // flight supersedes the PC UI's channel and so kills that upload. That is a local-only
            // denial of service - it cannot reach a phone's transfer - and it is not worth a
            // per-process identity today.
            //
            // WHY THIS IS NARROWER THAN RemEx-4215, which froze loopback at NO identity outright:
            // there the id was connectionClientId, a per-connection variable, so blanking it cost
            // nothing. Here it is a shared dictionary key - TransferSessionManager._channels and
            // DesktopSessionRegistry._activeSessions - so forcing every loopback caller to a blank
            // id would collapse them onto ONE key and make two local consumers silently supersede
            // each other. Refusing only a paired id is the narrowest rule that closes the attack.
            if (!string.IsNullOrWhiteSpace(clientId) && registry.IsClientPaired(clientId))
            {
                return (StatusCodes.Status403Forbidden, "Loopback may not claim a paired client identity.");
            }

            return (StatusCodes.Status200OK, null);
        }

        if (string.IsNullOrWhiteSpace(clientId))
        {
            return (StatusCodes.Status401Unauthorized, "Paired client ID is required.");
        }

        // Presence check, not authentication: a client must first authenticate on the /ws control channel via
        // the reconnect proof-of-possession handshake, and the transport is TLS with the host SPKI pinned. This
        // gate additionally requires the client to be a known paired identity before any bulk data flows.
        if (!registry.IsClientPaired(clientId))
        {
            return (StatusCodes.Status403Forbidden, "Client is not paired.");
        }

        return (StatusCodes.Status200OK, null);
    }

    /// <summary>
    /// Steps 1 and 2 of <c>/ws/phone-screen</c> admission (spec §3.1): not loopback, then a paired
    /// <paramref name="clientId"/>. Steps 3 and 4 are <see cref="AdmitUplinkAsync"/>.
    /// </summary>
    /// <remarks>
    /// NO LOOPBACK BYPASS, UNLIKE <see cref="EvaluateFilesAuth"/> AND <see cref="EvaluateDesktopAuth"/>. Those admit
    /// the PC's own UI; nothing on this PC has a reason to send a phone's screen to it, and an admitted local
    /// process would be painting a picture in a window that says it is the phone. A null address is what the
    /// TestServer reports and is treated as loopback, as everywhere else.
    /// </remarks>
    internal static (int StatusCode, string? Reason) EvaluatePhoneScreenAuth(
        System.Net.IPAddress? remoteIp,
        string clientId,
        PairedClientRegistry registry)
    {
        if (remoteIp is null
            || System.Net.IPAddress.IsLoopback(remoteIp.IsIPv4MappedToIPv6 ? remoteIp.MapToIPv4() : remoteIp))
        {
            return (StatusCodes.Status403Forbidden, "The phone screen uplink does not accept connections from this PC.");
        }

        if (string.IsNullOrWhiteSpace(clientId) || !registry.IsClientPaired(clientId))
        {
            return (StatusCodes.Status401Unauthorized, "Client is not paired.");
        }

        return (StatusCodes.Status200OK, null);
    }

    /// <summary>
    /// Steps 3 and 4 of <c>/ws/phone-screen</c> admission: proof of possession, then the single-use token.
    /// Returns the request id the token was minted for, or null after closing <paramref name="ws"/>.
    /// </summary>
    /// <remarks>
    /// PROOF FIRST, AND THE ORDER IS THE RULE. The token travels in a query string; redeeming it before the proof
    /// would let anyone who saw one, and can name the phone, spend it and lock the real phone out of its own
    /// session. A refused proof leaves the token pending.
    /// </remarks>
    internal static async Task<string?> AdmitUplinkAsync(
        System.Net.WebSockets.WebSocket ws,
        string clientId,
        string? token,
        Func<System.Net.WebSockets.WebSocket, CancellationToken, Task<bool>> proveAsync,
        Remex.Agent.Services.PhoneScreen.PhoneScreenOfferRegistry tokens,
        ILogger logger,
        CancellationToken ct)
    {
        string? refusal = null;
        var requestId = string.Empty;
        if (!await proveAsync(ws, ct))
            refusal = "proof-of-possession failed";
        else if (string.IsNullOrEmpty(token) || !tokens.TryRedeem(clientId, token, out requestId))
            refusal = "the token is not this phone's pending one";

        if (refusal is null)
            return requestId;

        logger.LogWarning(
            "Rejected /ws/phone-screen (clientIdPrefix={ClientIdPrefix}): {Reason}.", RedactClientId(clientId), refusal);
        try
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(2));
            await ws.CloseAsync(
                System.Net.WebSockets.WebSocketCloseStatus.PolicyViolation, "Not admitted.", timeout.Token);
        }
        catch (Exception ex) when (ex is System.Net.WebSockets.WebSocketException or IOException
                                       or ObjectDisposedException or OperationCanceledException)
        {
            // The phone is already gone; refusing it is done either way.
        }

        return null;
    }

    /// <summary>
    /// Closes a refused secondary channel. A failed proof often means the socket is already aborted (the proof
    /// timeout cancels the receive, which aborts it) or the request was cancelled, so this never throws (RemEx-1w1li).
    /// </summary>
    internal static async Task CloseRefusedAsync(System.Net.WebSockets.WebSocket ws, string reason)
    {
        if (ws.State is not (System.Net.WebSockets.WebSocketState.Open or System.Net.WebSockets.WebSocketState.CloseReceived))
            return;

        try
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(2));
            await ws.CloseAsync(System.Net.WebSockets.WebSocketCloseStatus.PolicyViolation, reason, timeout.Token);
        }
        catch (Exception ex) when (ex is System.Net.WebSockets.WebSocketException or IOException
                                       or ObjectDisposedException or OperationCanceledException)
        {
        }
    }

    private static string RedactClientId(string clientId)
        => Remex.Agent.Services.Security.LogRedaction.RedactClientId(clientId);

    private static void LogWindowsRemoteDesktopDiagnostics(ILogger logger, WindowsRemoteDesktopDiagnosticReport? diagnostics)
    {
        if (diagnostics is null)
        {
            return;
        }

        if (diagnostics.RemoteDesktopUnavailableReason is { } unavailableReason)
        {
            logger.LogError("Windows remote desktop unavailable: {Reason}", unavailableReason);
            Console.Error.WriteLine($"[Remex.Agent] {unavailableReason}");
        }
        else if (diagnostics.CurrentDesktopUnavailableReason is { } currentIssue)
        {
            logger.LogWarning("Windows remote desktop currently blocked: {Reason}", currentIssue);
        }

        if (diagnostics.CaptureBackendDegradedReason is { } degradedReason)
        {
            logger.LogWarning("Windows remote desktop capture degraded: {Reason}", degradedReason);
        }

        foreach (var issue in diagnostics.Issues)
        {
            logger.LogDebug("Windows remote desktop diagnostic detail: {Issue}", issue);
        }
    }

    private static void ConfigureWindowsEventLog(ILoggingBuilder logging)
    {
        logging.AddEventLog(settings =>
        {
            settings.LogName = WindowsEventLogName;
            settings.SourceName = WindowsEventSourceName;
        });
    }

    // Same reason as the P3-50 note in the certificate logger factory: a WinExe's stdout goes nowhere.
    private static void RemoveConsoleLoggerProvider(IServiceCollection services)
    {
        var console = services.FirstOrDefault(s => s.ServiceType == typeof(ILoggerProvider)
            && s.ImplementationType == typeof(Microsoft.Extensions.Logging.Console.ConsoleLoggerProvider));
        if (console is not null)
            services.Remove(console);
    }

    [SupportedOSPlatform("windows")]
    private static void EnablePerMonitorV2DpiAwareness()
    {
        try
        {
            SetProcessDpiAwarenessContext(DPI_AWARENESS_CONTEXT_PER_MONITOR_AWARE_V2);
        }
        catch
        {
            // Best effort: older Windows builds or restricted contexts may reject this.
        }
    }

    private static readonly nint DPI_AWARENESS_CONTEXT_PER_MONITOR_AWARE_V2 = -4;

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetProcessDpiAwarenessContext(nint dpiContext);

    private static void PrintStartupBanner(string port)
    {
        try
        {
            const string ansiCyan = "\x1b[1;36m";
            const string ansiGold = "\x1b[1;33m";
            const string ansiWhite = "\x1b[1;37m";
            const string ansiReset = "\x1b[0m";

            Console.WriteLine(ansiReset);
            Console.WriteLine($"{ansiCyan}██████╗ ███████╗███╗   ███╗███████╗██╗  ██╗   {ansiGold}⚡{ansiReset}");
            Console.WriteLine($"{ansiCyan}██╔══██╗██╔════╝████╗ ████║██╔════╝╚██╗██╔╝  {ansiGold}⚡⚡{ansiReset}");
            Console.WriteLine($"{ansiCyan}██████╔╝█████╗  ██╔████╔██║█████╗   ╚███╔╝  {ansiGold}⚡⚡⚡{ansiReset}");
            Console.WriteLine($"{ansiCyan}██╔══██╗██╔══╝  ██║╚██╔╝██║██╔══╝   ██╔██╗   {ansiGold}⚡{ansiReset}");
            Console.WriteLine($"{ansiCyan}██║  ██║███████╗██║ ╚═╝ ██║███████╗██╔╝ ██╗  {ansiGold}⚡{ansiReset}");
            Console.WriteLine($"{ansiCyan}╚═╝  ╚═╝╚══════╝╚═╝     ╚═╝╚══════╝╚═╝  ╚═╝{ansiReset}");
            Console.WriteLine($"{ansiWhite}------------------------------------------------------------{ansiReset}");
            Console.WriteLine($"{ansiWhite}⚡ REMEX REMOTE EXECUTION COMMAND CENTER v2.0.0 ⚡{ansiReset}");
            Console.WriteLine($"{ansiWhite}------------------------------------------------------------{ansiReset}");
            Console.WriteLine($"{ansiCyan}Status:      {ansiWhite}Active & Listening{ansiReset}");
            Console.WriteLine($"{ansiCyan}Host ID:     {ansiWhite}{HostId}{ansiReset}");
            Console.WriteLine($"{ansiCyan}Platform:    {ansiWhite}.NET 10.0 ({RuntimeInformation.OSDescription}){ansiReset}");
            Console.WriteLine($"{ansiCyan}API Port:    {ansiWhite}{port} (Secure TLS 1.3 Active){ansiReset}");
            Console.WriteLine($"{ansiWhite}------------------------------------------------------------{ansiReset}");
            Console.WriteLine(ansiReset);
        }
        catch
        {
            // Fallback in case of console writing issues
        }
    }
}

using System.Collections.ObjectModel;
using System.Collections.Specialized;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using QRCoder;
using Remex.Core.Messages;
using Remex.Desktop.Services;
using Remex.Desktop.Services.Launching;

namespace Remex.Desktop.ViewModels;

/// <summary>
/// ViewModel for the Home "NOC-style" landing page.
/// Shows connection status, pinned sensor summaries, and navigation buttons.
/// </summary>
public partial class HomeViewModel : ObservableObject, IDisposable
{
    private readonly ShellViewModel _shell;
    private readonly System.ComponentModel.PropertyChangedEventHandler _onConnectionChanged;
    private readonly Action<TelemetryPayload> _onTelemetry;
    private readonly NotifyCollectionChangedEventHandler _onActivityChanged;

    /// <summary>Shared connection ViewModel — drives the status hero card.</summary>
    public ConnectionViewModel Connection { get; }

    /// <summary>Whether a phone is attached, shared with every other indicator (RemEx-7zzw).</summary>
    /// <remarks>
    /// The same singleton the shell reads. Bound by this screen's status dot so it cannot disagree
    /// with the sidebar about whether a phone is there — which is what happened when RemEx-0z7w
    /// rebound only the shell.
    /// </remarks>
    public PhonePresenceMonitor Presence => PhonePresenceMonitor.Instance;

    /// <summary>Exposes ShellViewModel so AXAML can bind to shell-level preferences.</summary>
    public ShellViewModel Shell => _shell;

    /// <summary>Pinned sensor summaries displayed in the UniformGrid.</summary>
    public ObservableCollection<SensorViewModel> PinnedSensors { get; } = new();

    /// <summary>
    /// The System status card (RemEx-id37).
    /// </summary>
    /// <remarks>
    /// Refreshed once when Home is built and then only when the user asks. It is NOT polled: the
    /// probe shells out for the firewall check, and running that on a timer would spend a process
    /// launch every few seconds to re-answer a question whose answer almost never changes.
    /// </remarks>
    public SystemStatusViewModel SystemStatus { get; } = new();

    // ─── Always-on stats strip (sourced live from the host telemetry stream) ───

    /// <summary>CPU load as a display string (e.g. "37%"), or "—" when no telemetry is flowing.</summary>
    [ObservableProperty]
    private string _cpuText = "—";

    /// <summary>Memory load as a display string (e.g. "58%"), or "—" when disconnected.</summary>
    [ObservableProperty]
    private string _ramText = "—";

    /// <summary>Host uptime display string (e.g. "3d 5h 12m"), or "—" when disconnected.</summary>
    [ObservableProperty]
    private string _uptimeText = "—";

    /// <summary>CPU load 0–100, for the mini progress bar.</summary>
    [ObservableProperty]
    private double _cpuPercent;

    /// <summary>Memory load 0–100, for the mini progress bar.</summary>
    [ObservableProperty]
    private double _ramPercent;

    // ─── Recent activity feed (shared, cross-container store) ───

    /// <summary>Newest-first feed of recent file transfers, app launches, and commands.</summary>
    public ObservableCollection<ActivityEntry> RecentActivity => ActivityService.Instance.Recent;

    /// <summary>True when there is at least one activity entry (drives the empty-state).</summary>
    public bool HasRecentActivity => ActivityService.Instance.Recent.Count > 0;

    /// <summary>
    /// The footer's "Status" line (RemEx-pp4cm.23). It used to bind <c>Connection.StatusText</c>, the
    /// window's link to its OWN in-process host, so the footer read "No phone connected" over
    /// "Status: Connected". With the link up and no phone attached it now says it is waiting for one.
    /// </summary>
    public string LinkStatusText => PhonePresenceText.LinkStatusText(Connection, Presence);

    /// <summary>
    /// The footer's latency line. The in-process host link alone counts as connected, so on the link
    /// alone it showed a bare "—" under "Waiting for a phone" (L-005), and with a phone attached it showed
    /// the same unlabelled dash until the first measurement (L-043).
    /// </summary>
    public bool ShowsLatency => Connection.IsConnected && Presence.IsPhoneAttached
        && !string.IsNullOrEmpty(Connection.LatencyText) && Connection.LatencyText != "—";

    /// <summary>Phone presence or the language changed: the status line is recomputed.</summary>
    private void OnLinkInputsChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        OnPropertyChanged(nameof(LinkStatusText));
        OnPropertyChanged(nameof(ShowsLatency));
    }

    public HomeViewModel(ConnectionViewModel connection, ShellViewModel shell)
    {
        Connection = connection;
        _shell = shell;

        // FIRE AND FORGET, DELIBERATELY. RefreshAsync hands the blocking probe to the thread pool
        // and the card renders nothing until a report arrives, so awaiting here would only delay
        // Home appearing. Any failure inside is already contained - the card's own Unavailable state
        // is what a missing host looks like.
        _ = SystemStatus.RefreshAsync();

        // Blank the stats strip the instant the link drops so it never shows stale numbers. The
        // presence halo follows Shell.ShowPresencePulse (RemEx-s19yc), not the connection axis, so
        // nothing here recomputes a pulse any more (RemEx-alwfa.4).
        _onConnectionChanged = (_, e) =>
        {
            if (e.PropertyName == nameof(ConnectionViewModel.IsConnected) && !Connection.IsConnected)
                UpdateStats(null);
            if (e.PropertyName is nameof(ConnectionViewModel.IsConnected) or nameof(ConnectionViewModel.StatusText))
                OnPropertyChanged(nameof(LinkStatusText));
            if (e.PropertyName is nameof(ConnectionViewModel.IsConnected) or nameof(ConnectionViewModel.LatencyText))
                OnPropertyChanged(nameof(ShowsLatency));
        };
        Connection.PropertyChanged += _onConnectionChanged;

        // The footer's status line reads the phone axis too (RemEx-pp4cm.23), and its text is localized.
        Presence.PropertyChanged += OnLinkInputsChanged;
        LocalizationService.Instance.PropertyChanged += OnLinkInputsChanged;

        // Drive the always-on stats strip from the existing ~1 Hz telemetry stream (already
        // marshalled to the UI thread by ConnectionViewModel — no extra timer needed).
        _onTelemetry = payload => UpdateStats(payload);
        Connection.TelemetryReceived += _onTelemetry;
        UpdateStats(Connection.Telemetry);

        // Keep the recent-activity empty-state flag live as events are recorded.
        _onActivityChanged = (_, _) => OnPropertyChanged(nameof(HasRecentActivity));
        ActivityService.Instance.Recent.CollectionChanged += _onActivityChanged;
    }

    /// <summary>Projects a telemetry payload into the CPU / memory / uptime strip. Null blanks it.</summary>
    private void UpdateStats(TelemetryPayload? payload)
    {
        if (payload is null)
        {
            CpuText = "—";
            RamText = "—";
            UptimeText = "—";
            CpuPercent = 0;
            RamPercent = 0;
            return;
        }

        // CPU: any "%" reading in the CPU category (HWiNFO relabels the literal name), else the
        // WindowsPerf/Linux "Total CPU Usage" fallback. Both are 0–100.
        var cpu = payload.Sensors.FirstOrDefault(s =>
                      string.Equals(s.Category, "CPU", StringComparison.OrdinalIgnoreCase) && s.Unit == "%")
                  ?? payload.Sensors.FirstOrDefault(s => s.Name == "Total CPU Usage");

        // RAM: the 0–100 "Physical Memory Load" reading — avoids the MB-vs-GB cross-platform
        // mismatch in the "used/available" sensors.
        var ram = payload.Sensors.FirstOrDefault(s => s.Name == "Physical Memory Load")
                  ?? payload.Sensors.FirstOrDefault(s =>
                      string.Equals(s.Category, "Memory", StringComparison.OrdinalIgnoreCase) && s.Unit == "%");

        CpuPercent = cpu?.Value ?? 0;
        RamPercent = ram?.Value ?? 0;
        CpuText = cpu is null ? "—" : $"{cpu.Value:F0}%";
        RamText = ram is null ? "—" : $"{ram.Value:F0}%";
        UptimeText = string.IsNullOrWhiteSpace(payload.UptimeText) ? "—" : payload.UptimeText;
    }

    /// <summary>Clears the recent-activity feed.</summary>
    [RelayCommand]
    private void ClearActivity() => ActivityService.Instance.Clear();

    /// <summary>
    /// Refreshes the pinned sensor list from the canvas VM's data.
    /// Called when navigating back to Home.
    /// </summary>
    public void RefreshPinnedSensors()
    {
        var canvas = _shell.CanvasViewModel;
        if (canvas is null) return;

        // Use the profile as the source of truth for which sensors are pinned
        var pinnedIds = _shell.LayoutService.CurrentProfile?.PinnedSensorIds ?? new List<string>();

        var resolved = new List<SensorViewModel>(pinnedIds.Count);

        // Strategy: find a SensorViewModel for every ID in the pinned list.
        // We look in placed cards first, then in staged (discovered) templates.
        foreach (var id in pinnedIds)
        {
            var sensorVm = canvas.Cards
                .Where(c => c.CardType == "Sensor" && string.Equals(c.Sensor?.Name, id, StringComparison.OrdinalIgnoreCase))
                .Select(c => c.Sensor)
                .FirstOrDefault()
                ?? canvas.StagedCards
                .Where(c => c.CardType == "Sensor" && string.Equals(c.Sensor?.Name, id, StringComparison.OrdinalIgnoreCase))
                .Select(c => c.Sensor)
                .FirstOrDefault();

            if (sensorVm != null)
            {
                resolved.Add(sensorVm);
            }
        }

        // UNCHANGED PINS RAISE NOTHING (perf audit P3-67). Every tray-flyout show calls this, and the
        // Clear-plus-Add below raises N+1 CollectionChanged events, each of which made the flyout
        // rebuild its whole tile row. Same sensors in the same order is the ordinary case.
        if (PinnedSensors.SequenceEqual(resolved, ReferenceEqualityComparer.Instance))
            return;

        PinnedSensors.Clear();
        foreach (var sensorVm in resolved)
            PinnedSensors.Add(sensorVm);
    }

    // ═══════════════ Navigation ═══════════════

    [RelayCommand]
    private void NavigateToHome() => _shell.NavigateToHome();

    [RelayCommand]
    private void NavigateToCanvas() => _shell.NavigateToCanvas();

    [RelayCommand]
    private void NavigateToSettings() => _shell.NavigateToSettings();

    [RelayCommand]
    private void NavigateToRemote() => _shell.NavigateToRemote();

    [RelayCommand]
    private void NavigateToRoutines() => _shell.NavigateToRoutines();

    [RelayCommand]
    private void NavigateToAppLauncher() => _shell.NavigateToAppLauncher();

    [RelayCommand]
    private void NavigateToCustomization() => _shell.NavigateToCustomization();

    [RelayCommand]
    private void NavigateToRemoteDesktop() => _shell.NavigateToRemoteDesktop();

    [RelayCommand]
    private void NavigateToTaskManager() => _shell.NavigateToTaskManager();

    [RelayCommand]
    private void NavigateToFileTransfer() => _shell.NavigateToFileTransfer();

    [RelayCommand]
    private void NavigateToDiagnosticLogs() => _shell.NavigateToDiagnosticLogs();

    [RelayCommand]
    private void NavigateToAbout() => _shell.NavigateToAbout();

    // ═══════════════ External links ═══════════════

    [RelayCommand]
    private void OpenGitHub() => OpenUrl("https://github.com/clindsay94/remex");

    /// <summary>The RemEx listing on Google Play, opened by "Open in browser instead".</summary>
    internal const string PlayStoreUrl = "https://play.google.com/store/apps/details?id=com.clindsay94.remex";

    /// <summary>
    /// What the Play card's scan-to-install QR code encodes: the listing plus a Play Console
    /// install-attribution referrer, so installs that came from this code show up as such in the
    /// console. Nothing in the app reads the referrer.
    /// </summary>
    internal const string PlayStoreQrUrl =
        PlayStoreUrl + "&referrer=utm_source%3Dremex_pc%26utm_medium%3Dqr";

    private Avalonia.Media.Imaging.Bitmap? _playStoreQrImage;

    /// <summary>
    /// The scan-to-install QR code shown in the Play card's flyout, built the first time it is read
    /// and kept for the life of this view model.
    /// </summary>
    /// <remarks>
    /// LAZY ON PURPOSE. Flyout content is only realized when the flyout opens, so a user who never
    /// clicks the card never pays for the encode. The URL is a constant, so there is nothing that
    /// could ever make a rebuild necessary.
    /// </remarks>
    public Avalonia.Media.Imaging.Bitmap PlayStoreQrImage
    {
        get
        {
            if (_playStoreQrImage is null)
            {
                using var ms = new MemoryStream(BuildQrPng(PlayStoreQrUrl));
                _playStoreQrImage = new Avalonia.Media.Imaging.Bitmap(ms);
            }
            return _playStoreQrImage;
        }
    }

    /// <summary>
    /// Encodes <paramref name="text"/> as a QR code PNG: error correction level M, 10 pixels per
    /// module, QRCoder's default black on white. Pure, so it can be tested without a renderer.
    /// </summary>
    internal static byte[] BuildQrPng(string text)
    {
        using var generator = new QRCodeGenerator();
        using var data = generator.CreateQrCode(text, QRCodeGenerator.ECCLevel.M);
        return new PngByteQRCode(data).GetGraphic(10);
    }

    [RelayCommand]
    private void OpenPlayStore() => OpenUrl(PlayStoreUrl);

    [RelayCommand]
    private void OpenHwInfo() => OpenUrl("https://www.hwinfo.com/download/");

    private static void OpenUrl(string url)
    {
        try
        {
            // Through UserLauncher so the browser starts with the user's normal permissions, not
            // this elevated host's (RemEx-pp4cm.2). It never falls back to an administrator browser;
            // if the link can't open normally the user gets a "Couldn't open it" notification.
            UserLauncher.LaunchOrNotify(EmbeddedHostServiceLocator.TryResolve<IUnelevatedLauncher>(), url);
        }
        catch
        {
            // Ignore if no browser / handler is available.
        }
    }

    public void Dispose()
    {
        SystemStatus.Dispose();
        Connection.PropertyChanged -= _onConnectionChanged;
        Presence.PropertyChanged -= OnLinkInputsChanged;
        LocalizationService.Instance.PropertyChanged -= OnLinkInputsChanged;
        Connection.TelemetryReceived -= _onTelemetry;
        ActivityService.Instance.Recent.CollectionChanged -= _onActivityChanged;
        _playStoreQrImage?.Dispose();
        _playStoreQrImage = null;
    }
}

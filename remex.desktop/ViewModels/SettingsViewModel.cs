using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Platform.Storage;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Remex.Core.Guards;
using Remex.Desktop.Services;
using Remex.Desktop.Services.Backup;
using Remex.Desktop.Services.FileTransfer;
using Remex.Core.Models;
using Remex.Core.Services.FileTransfer;

namespace Remex.Desktop.ViewModels;

/// <summary>
/// ViewModel for the Settings page. Manages persisted host address, language, tray/update/session
/// toggles, sensor alerts, file-sharing trust and backup/restore. Snap to grid and grid size live on
/// the Sensors page (<see cref="CanvasDashboardViewModel"/>, RemEx-172ba).
/// </summary>
public partial class SettingsViewModel : ObservableObject, IDisposable
{
    private readonly DashboardLayoutService _layoutService;
    private readonly ConnectionViewModel _connection;
    private readonly ShellViewModel _shell;
    private readonly FileTransferRootSettingsService _fileTransferRootSettings;
    private readonly RemexSavefileService _savefileService;
    private DashboardProfile _profile = new();

    [ObservableProperty]
    private string _language = "en";

    /// <summary>
    /// When true, the main window's X button hides the app to the system tray instead
    /// of exiting. When false, closing the window exits the app entirely.
    /// </summary>
    [ObservableProperty]
    private bool _isCloseToTrayEnabled = true;

    partial void OnIsCloseToTrayEnabledChanged(bool value) => Save();

    /// <summary>
    /// When true, screen viewing shows on the tray only, with no banner on the streamed screen
    /// (RemEx-vvzv5). There is no "off".
    /// </summary>
    [ObservableProperty]
    private bool _isWatchingIndicatorTrayOnly;

    partial void OnIsWatchingIndicatorTrayOnlyChanged(bool value) => Save();

    /// <summary>Whether the PC greets a phone that comes back after a long absence (RemEx-d1od5).</summary>
    [ObservableProperty]
    private bool _isArrivalMomentsEnabled = true;

    partial void OnIsArrivalMomentsEnabledChanged(bool value) => Save();

    /// <summary>Whether the PC offers to lock itself after the last phone leaves (RemEx-d1od5).</summary>
    [ObservableProperty]
    private bool _isDepartureLockToastEnabled;

    partial void OnIsDepartureLockToastEnabledChanged(bool value) => Save();

    /// <summary>
    /// When true, the app checks GitHub for a newer release on startup and surfaces it in About.
    /// A single anonymous request to api.github.com; no telemetry. Defaults to true.
    /// </summary>
    [ObservableProperty]
    private bool _isCheckForUpdatesEnabled = true;

    partial void OnIsCheckForUpdatesEnabledChanged(bool value) => Save();

    // Guards the load-time assignment so SEEDING the toggle from the real registration state does not
    // turn straight back into a write. Its neighbour (keep-session-unlocked) has had this guard since
    // RemEx-l6o; launch-at-login did not, so every trip through Settings re-registered the logon task
    // - rewriting it with whatever Environment.ProcessPath happened to be at that moment.
    private bool _suppressLaunchAtLoginWrite;

    [ObservableProperty]
    private bool _isLaunchAtLoginEnabled;

    partial void OnIsLaunchAtLoginEnabledChanged(bool value)
    {
        if (_suppressLaunchAtLoginWrite) return;

        var startupService = App.Services?.GetService(typeof(IStartupRegistrationService)) as IStartupRegistrationService;
        if (startupService != null && startupService.IsSupported)
        {
            startupService.SetEnabled(value);
        }
    }

    /// <summary>
    /// What seeding the launch-at-login toggle from a tri-state read should produce.
    /// </summary>
    /// <param name="Enabled">The value the switch should take.</param>
    /// <param name="StateUnknown">Whether the query failed, and the user must be told so.</param>
    internal readonly record struct LaunchAtLoginSeed(bool Enabled, bool StateUnknown);

    /// <summary>
    /// Decides what the toggle shows given the real registration state (RemEx-h5lr).
    /// </summary>
    /// <param name="registered">From <c>TryIsEnabled()</c>; null means the query failed.</param>
    /// <param name="currentToggleState">What the switch shows now.</param>
    /// <remarks>
    /// **INTERNAL AND PURE SO A TEST CAN CALL THE REAL RULE.** Review caught the first version of
    /// this covered only by a private reimplementation inside the test file — the same "the test
    /// exercises a stand-in" gap that mutation testing had already found once in this change, on the
    /// schtasks mapping. A copy of the logic in the test verifies the copy.
    /// <para>
    /// UNKNOWN HOLDS THE CURRENT VALUE rather than asserting either state. Forcing "off" is the
    /// drift this bead exists to fix; forcing "on" is the same lie in the other direction. And since
    /// the switch is also the write control, the caller must apply this WITHOUT triggering a write.
    /// </para>
    /// </remarks>
    internal static LaunchAtLoginSeed SeedLaunchAtLogin(bool? registered, bool currentToggleState) =>
        new(registered ?? currentToggleState, registered is null);

    /// <summary>
    /// True when the real registration state could not be read (RemEx-h5lr).
    /// </summary>
    /// <remarks>
    /// **THE SWITCH IS ALSO THE CONTROL THAT WRITES, WHICH IS WHY THIS IS NOT COSMETIC.** The query
    /// can fail for reasons that say nothing about the task — an EDR blocking <c>schtasks</c>, an
    /// unavailable Task Scheduler endpoint, an unreadable autostart directory — and the old read
    /// reported every one of those as "off". A user who then flips the switch to correct it issues a
    /// real registration against a state nobody established, and the UI has meanwhile told them
    /// their PC will not start RemEx at sign-in, which may be untrue.
    /// </remarks>
    [ObservableProperty]
    private bool _isLaunchAtLoginStateUnknown;

    [ObservableProperty]
    private bool _isLaunchAtLoginSupported;

    // --- Keep session unlocked (opt-in unattended access) (RemEx-l6o) ---
    // Guards the load-time assignment so seeding the toggle from the persisted flag does not trigger
    // a redundant write (and a possible revert) back through the change handler.
    private bool _suppressKeepUnlockedWrite;

    [ObservableProperty]
    private bool _isKeepSessionUnlockedEnabled;

    [ObservableProperty]
    private bool _isKeepSessionUnlockedSupported;

    partial void OnIsKeepSessionUnlockedEnabledChanged(bool value)
    {
        if (_suppressKeepUnlockedWrite)
        {
            return;
        }

        var svc = App.Services?.GetService(typeof(ISessionKeepUnlockedService)) as ISessionKeepUnlockedService;
        if (svc == null || !svc.IsSupported)
        {
            return;
        }

        if (!svc.SetEnabled(value))
        {
            // Persisting the flag failed (e.g. insufficient rights). Revert the toggle without
            // re-entering this handler so the UI reflects the true, unchanged state.
            _suppressKeepUnlockedWrite = true;
            IsKeepSessionUnlockedEnabled = !value;
            _suppressKeepUnlockedWrite = false;
        }
    }

    /// <summary>Fully exits the application (stops the process), same as the tray "Exit".</summary>
    [RelayCommand]
    private void ExitApplication() => App.RequestApplicationShutdown();

    public ObservableCollection<LanguageItem> AvailableLanguages { get; } = new()
    {
        new("English", "en"),
        new("Español", "es"),
        new("Français", "fr"),
        new("हिन्दी", "hi"),
        new("Bahasa Indonesia", "id"),
        new("Polski", "pl"),
        new("Português (BR)", "pt-BR"),
        new("Türkçe", "tr"),
        new("Українська", "uk")
    };

    public Func<FolderPickerOpenOptions, Task<IReadOnlyList<IStorageFolder>>>? PickSharedFolderAsync { get; set; }

    /// <summary>Wired by the view to a native "Save File" picker. Used by <see cref="ExportSettingsCommand"/>.</summary>
    public Func<FilePickerSaveOptions, Task<IStorageFile?>>? PickSaveFileAsync { get; set; }

    /// <summary>Wired by the view to a native "Open File" picker. Used by <see cref="ImportSettingsCommand"/>.</summary>
    public Func<FilePickerOpenOptions, Task<IReadOnlyList<IStorageFile>>>? PickOpenFileAsync { get; set; }

    public ObservableCollection<FileTransferSharedRootItem> SharedRoots { get; } = new();

    /// <summary>Always true on this platform; see the note on <see cref="SupportsTrustManagement"/>.</summary>
    public bool SupportsSharedFolderConfiguration => true;

    public bool HasSharedRoots => SharedRoots.Count > 0;

    // ═══════════════ File-sharing trust management (2.1) ═══════════════

    /// <summary>Per-paired-device file-sharing consent (full-browse + auto-accept), backed by the
    /// in-process host's <see cref="IFileTrustService"/>. Only meaningful when this PC is running the
    /// embedded host (it is the serving device); resolved lazily and null in client-only mode.</summary>
    private IFileTrustService? _fileTrustService;
    private bool _fileTrustServiceResolved;

    public ObservableCollection<FileTrustDeviceItem> TrustedDevices { get; } = new();

    /// <summary>True while <see cref="LoadTrustedDevicesAsync"/> is fetching the trust list — drives
    /// the skeleton-row placeholder over the card's first fill and every manual refresh (RemEx-kjdi).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowNoTrustedDevices), nameof(ShowTrustedDevicesLoadError))]
    private bool _isLoadingTrustedDevices;

    /// <summary>Forwards the shell's reduced-motion setting for the busy placeholder's shimmer gate
    /// (RemEx-kjdi). <c>_shell</c> is <see langword="null"/> in some existing tests.</summary>
    /// <remarks>Accepted gap (review, RemEx-kjdi): no <c>PropertyChanged</c> is re-raised when
    /// <c>_shell.IsReducedMotion</c> changes live — low stakes, since reduced motion is a settings
    /// toggle, not something flipped mid-wait.</remarks>
    public bool IsReducedMotion => _shell?.IsReducedMotion ?? false;

    /// <summary>
    /// The phones paired to this PC (RemEx-kirdm).
    /// </summary>
    /// <remarks>
    /// A DIFFERENT LIST FROM <see cref="TrustedDevices"/>, AND THEY MUST NOT BE MERGED. That one is
    /// the File-Sharing Trust list — per-device file grants, revocable without touching pairing. This
    /// one is the pairing itself. Showing them as a single list would let a user revoke the wrong
    /// thing, which on the pairing side means a phone that has to pair again with a new PIN.
    /// </remarks>
    public ObservableCollection<PairedDeviceItem> PairedDevices { get; } = new();

    /// <summary>Whether this PC can list its pairings at all — false when no host is in this process.</summary>
    /// <remarks>
    /// COMPUTED, NOT A FLAG SET BY THE REFRESH (review). It was an [ObservableProperty] defaulting to
    /// false, assigned true only inside RefreshPairedDevices — whose only caller was the Refresh
    /// button INSIDE the card this gates. A closed loop: the card was never visible, so the button
    /// was never reachable, so the flag was never set. The whole feature was dead in the shipped
    /// binary and nothing failed, logged or looked wrong. SupportsTrustManagement, six lines up, is
    /// computed for exactly this reason and is why the Trust card renders before anything loads.
    /// </remarks>
    public bool CanListPairedDevices => ResolvePairedDeviceSource() is not null;

    /// <summary>Finds the host's paired-device list, or null when no host is in this process.</summary>
    /// <remarks>
    /// Resolved on every call rather than cached: the embedded host publishes its container after it
    /// starts and this view model can be built first, so a cached null would stick for the session
    /// (the mistake found in review of RemEx-n8xk, on the same two-container arrangement).
    /// </remarks>
    private static IPairedDeviceSource? ResolvePairedDeviceSource() => ResolveHostService<IPairedDeviceSource>();

    /// <summary>
    /// Finds a service the embedded host registered, or null when no host is in this process.
    /// </summary>
    /// <remarks>
    /// ONE RESOLVER, BECAUSE THE THIRD COPY WAS ABOUT TO LAND. The paired-device surface now has a
    /// list, a renamer and a revoker, and each had its own verbatim copy of this two-container
    /// fallback (review of RemEx-4gbp2 called it before the third arrived).
    /// <para>
    /// DELEGATES TO <see cref="EmbeddedHostServiceLocator.TryResolve{T}"/> (review, LOW,
    /// RemEx-rjnbo.1) rather than re-implementing the same two-container fallback a second time —
    /// the tray flyout's device-count badge became the fourth copy the summary above warned about,
    /// so the logic now lives once, on the locator, and this stays only as the name every existing
    /// call site here already uses.
    /// </para>
    /// </remarks>
    private static T? ResolveHostService<T>() where T : class
        => EmbeddedHostServiceLocator.TryResolve<T>();

    /// <summary>
    /// Re-reads the paired devices and their live state.
    /// </summary>
    /// <remarks>
    /// THE SOURCE IS RESOLVED ON EVERY CALL, not cached — the embedded host publishes its container
    /// after it starts and this view model can be built first, so a cached null would stick for the
    /// session (the mistake found in review of RemEx-n8xk, on the same two-container arrangement).
    /// <para>
    /// The rows are REPLACED rather than diffed. The list is a handful of items a person reads, the
    /// refresh is user-initiated or on-navigate, and a diff would buy nothing but a way to leave a
    /// stale row on screen.
    /// </para>
    /// </remarks>
    public void RefreshPairedDevices()
    {
        var source = ResolvePairedDeviceSource();

        OnPropertyChanged(nameof(CanListPairedDevices));
        OnPropertyChanged(nameof(CanRenamePairedDevices));
        OnPropertyChanged(nameof(CanUnpairDevices));
        PairedDevices.Clear();
        if (source is null) return;

        var unknown = LocalizationService.Instance["Settings_PairedDeviceUnknownDate"];
        var rows = source.PairedDevices();
        var names = BuildDeviceNameMap(rows);

        foreach (var row in rows)
        {
            PairedDevices.Add(new PairedDeviceItem
            {
                ClientId = row.ClientId,
                DisplayName = PairedDeviceDisplayName.Resolve(row.ClientId, names),
                FirstPairedText = PairedDeviceRowText.Describe(
                    row.FirstPairedUtc, unknown, System.Globalization.CultureInfo.CurrentCulture),
                LastSeenText = PairedDeviceRowText.Describe(
                    row.LastSeenUtc, unknown, System.Globalization.CultureInfo.CurrentCulture),
                IsOnline = row.IsOnline,
                // SEEDED FROM THE OVERRIDE, NOT LEFT EMPTY (review). An empty field beside a Rename
                // button makes the button's RESTING state destructive: blank means clear, so a second
                // click — or a click after the post-apply refresh — would wipe the name just set.
                // Seeding it means clearing is "select all, delete, apply", which is the deliberate
                // act the hint describes.
                PendingName = row.NameOverride ?? string.Empty,
                StatusAccessibleName = LocalizationService.Instance[
                    row.IsOnline ? "A11y_PairedDeviceOnline" : "A11y_PairedDeviceOffline"],
            });
        }

        // THE TRUST CARD READS THE SAME NAMES, SO IT REFRESHES HERE — one wiring point, not four
        // (RemEx-9me77, review). This was hung off ApplyPairedDeviceRename alone, which covered the
        // rename button and missed the other three callers of this method. The map's value is
        // (NameOverride ?? DeviceName), and the DeviceName half changes without anyone renaming
        // anything: a phone renamed in Android settings that then re-pairs shifts it. Pressing
        // Refresh on the paired card would have updated that row and left the trust row below it
        // showing the old string.
        //
        // Free when the trust list is empty — RefreshTrustedDeviceNames early-returns on Count == 0 —
        // and deliberately after the early return above, so a vanished host leaves the last known
        // names on screen rather than degrading them all to raw ids.
        RefreshTrustedDeviceNames();
    }

    [RelayCommand]
    private void RefreshPairedDeviceList() => RefreshPairedDevices();

    // ═══════════════ "Paired" success line (RemEx-172ba) ═══════════════
    //
    // UI STATE ONLY. The host's PinCleared means "consumed, expired or cancelled" and nothing on the wire
    // or in IPairedDeviceSource says which, so success is read off the paired list: a device that was
    // not there when the PIN appeared, or one whose last-PAIRED time moved. Not last-seen: a reconnect
    // bumps that, so a cancelled PIN plus a known phone coming back would have been called a pairing
    // (review R1). Only RecordPaired writes last-paired. The QR and PIN panels already close on PinCleared
    // (ConnectionViewModel.ClearActivePairingPin); this only adds the line that says who paired.

    private IReadOnlyList<PairedDeviceRow>? _pairingBaseline;
    private bool _pairingPinExpired;
    private int _pairingWatchGeneration;

    /// <summary>The phone that just paired, for the success line under the pairing button.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasJustPairedDevice))]
    private string? _justPairedDeviceName;

    public bool HasJustPairedDevice => !string.IsNullOrEmpty(JustPairedDeviceName);

    /// <summary>
    /// PinCleared is raised when the session is consumed, before the host has recorded the device, and
    /// it reaches this VM through a dispatcher post, so the new row can trail it. Polled for ~10 s.
    /// </summary>
    internal static readonly TimeSpan PairingWatchInterval = TimeSpan.FromMilliseconds(500);
    internal const int PairingWatchAttempts = 20;

    /// <summary>Test seam: the wait between two looks at the paired list.</summary>
    internal Func<TimeSpan, Task> PairingWatchDelay { get; init; } = Task.Delay;

    private void OnPairingPinPresenceChanged()
    {
        if (_connection.HasActivePairingPin)
        {
            ArmPairingWatch();
            return;
        }

        if (_pairingBaseline is not { } baseline)
            return;
        _pairingBaseline = null;

        // An expired PIN can only have ended without a pairing.
        if (_pairingPinExpired)
            return;

        var generation = ++_pairingWatchGeneration;
        WatchForNewPairingAsync(baseline, generation).FireAndForget("SettingsViewModel.WatchForNewPairing");
    }

    private void ArmPairingWatch()
    {
        // A fresh PIN replaces the last success line and stops any watch still polling for it.
        JustPairedDeviceName = null;
        _pairingWatchGeneration++;
        _pairingPinExpired = _connection.IsPairingPinExpired;

        // Kept from the FIRST PIN of a window: a "get a new PIN" after expiry must not move it.
        // No host means no list to compare against, and an empty baseline would call every phone new.
        if (_pairingBaseline is null && ResolvePairedDeviceSource() is { } source)
            _pairingBaseline = source.PairedDevices();
    }

    private async Task WatchForNewPairingAsync(IReadOnlyList<PairedDeviceRow> baseline, int generation)
    {
        for (var attempt = 0; attempt < PairingWatchAttempts; attempt++)
        {
            if (generation != _pairingWatchGeneration || ResolvePairedDeviceSource() is not { } source)
                return;

            var rows = source.PairedDevices();
            if (FindNewlyPaired(baseline, rows) is { } paired)
            {
                JustPairedDeviceName = PairedDeviceDisplayName.Resolve(paired.ClientId, BuildDeviceNameMap(rows));
                RefreshPairedDevices();
                return;
            }

            await PairingWatchDelay(PairingWatchInterval);
        }
    }

    /// <summary>
    /// The device a pairing just added, comparing the paired list from when the PIN appeared with the
    /// list now: a client id that is new, else one whose last-paired time moved forward. Null when neither.
    /// </summary>
    internal static PairedDeviceRow? FindNewlyPaired(
        IReadOnlyList<PairedDeviceRow> before, IReadOnlyList<PairedDeviceRow> after)
    {
        var earlier = before.ToDictionary(r => r.ClientId, StringComparer.Ordinal);

        foreach (var row in after)
        {
            if (!earlier.ContainsKey(row.ClientId))
                return row;
        }

        foreach (var row in after)
        {
            var was = earlier[row.ClientId].LastPairedUtc;
            if (row.LastPairedUtc is { } paired && (was is null || paired > was))
                return row;
        }

        return null;
    }

    /// <summary>
    /// The friendly names to show for paired devices, keyed by client id.
    /// </summary>
    /// <remarks>
    /// <para>
    /// THE USER'S OVERRIDE OUTRANKS THE DEVICE'S REPORTED NAME, which is what
    /// <see cref="PairedDeviceDisplayName.Resolve"/> implements — it takes this map and falls back.
    /// The two are kept apart all the way from their separate stores to here, so a re-pair can
    /// refresh one without discarding the other (review of RemEx-4gbp2).
    /// </para>
    /// <para>
    /// SHARED BY BOTH CARDS, and that is the point of it being a method (RemEx-9me77). This was
    /// inline in <see cref="RefreshPairedDevices"/>, so the File-Sharing Trust list had no way to
    /// reach it and rendered raw ids instead — the exact "opaque" list
    /// <see cref="PairedDeviceDisplayName"/>'s own remarks cite as the bad example it was written to
    /// avoid. Two lists on one page deriving names from two places is how they come to disagree.
    /// </para>
    /// </remarks>
    private static IReadOnlyDictionary<string, string> BuildDeviceNameMap(
        IEnumerable<PairedDeviceRow> rows)
        => rows
            .Where(r => !string.IsNullOrWhiteSpace(r.NameOverride) || !string.IsNullOrWhiteSpace(r.DeviceName))
            .ToDictionary(
                r => r.ClientId,
                r => (r.NameOverride ?? r.DeviceName)!,
                StringComparer.Ordinal);

    /// <summary>
    /// The current name map, or null when no host is in this process.
    /// </summary>
    /// <remarks>
    /// Resolved fresh rather than cached, for the reason given on
    /// <see cref="ResolvePairedDeviceSource"/>: the embedded host publishes its container after it
    /// starts and this view model can be built first, so a cached null would stick for the session.
    /// </remarks>
    private static IReadOnlyDictionary<string, string>? CurrentDeviceNames()
        => ResolvePairedDeviceSource() is { } source
            ? BuildDeviceNameMap(source.PairedDevices())
            : null;

    /// <summary>Whether this PC can rename a paired device — false when no host is in this process.</summary>
    public bool CanRenamePairedDevices => ResolvePairedDeviceNameWriter() is not null;

    private static IPairedDeviceNameWriter? ResolvePairedDeviceNameWriter()
        => ResolveHostService<IPairedDeviceNameWriter>();

    /// <summary>Whether this PC can end a pairing — false when no host is in this process.</summary>
    public bool CanUnpairDevices => ResolveHostService<IPairedDeviceRevoker>() is not null;

    /// <summary>
    /// Ends a device's pairing, after a confirmation that says what it costs.
    /// </summary>
    /// <remarks>
    /// <para>
    /// FAILS CLOSED, matching every other confirmed action in this class: an unwired view model, or a
    /// view with no visible parent window, DECLINES rather than revoking unconfirmed. This is the one
    /// action here that cannot be undone — the phone must pair again with a new PIN, because the
    /// credential is gone — so an unconfirmed revocation is the worst possible failure mode.
    /// </para>
    /// <para>
    /// The confirmation names the device and says what happens next. "Remove" on its own reads like
    /// tidying a list, and a user who reads it that way will be surprised when their phone stops
    /// connecting.
    /// </para>
    /// <para>
    /// AND IT REPORTS, like the two sibling confirmed actions twelve lines apart from it. The revoker
    /// throws when a teardown failed; letting that escape an <c>AsyncRelayCommand</c> kills the app
    /// on the dispatcher, and swallowing it would be worse — the row vanishes from a rebuilt list, the
    /// user reads that as success, and the pairing is still on disk after a restart.
    /// </para>
    /// </remarks>
    [RelayCommand]
    private async Task UnpairDeviceAsync(PairedDeviceItem? item)
    {
        if (item is null) return;

        var revoker = ResolveHostService<IPairedDeviceRevoker>();
        if (revoker is null) return;

        if (OnConfirmationRequested is null
            || !await OnConfirmationRequested(
                LocalizationService.Instance["Confirm_Unpair_Title"],
                string.Format(
                    System.Globalization.CultureInfo.CurrentCulture,
                    LocalizationService.Instance["Confirm_Unpair_Message"],
                    item.DisplayName),
                LocalizationService.Instance["Confirm_Unpair_Btn"]))
        {
            return;
        }

        string? failureStatus = null;
        try
        {
            await revoker.RevokeAsync(item.ClientId, CancellationToken.None);
        }
        catch (PairedDeviceRevocationException ex)
        {
            // THE ONE FAILURE WITH SOMETHING TO DO ABOUT IT (RemEx-pynli). The credential store
            // removes from memory and then persists, so a failed write leaves this device unpaired
            // now and still on disk — it is back the next time the host starts. "Something went
            // wrong" would leave the user believing a pairing they ended is over.
            //
            // ex.Reason, NOT ex.Message: the message is a fixed summary for the log, and putting it
            // where the reason belongs would show every non-English user one untranslated English
            // sentence and tell nobody what actually failed (review).
            failureStatus = string.Format(
                System.Globalization.CultureInfo.CurrentCulture,
                LocalizationService.Instance[ex.PairingMayReturn
                    ? "Settings_UnpairFailedPairingReturns"
                    : "Status_ErrorFormat"],
                ex.Reason);
        }
        catch (Exception ex)
        {
            failureStatus = string.Format(
                System.Globalization.CultureInfo.CurrentCulture,
                LocalizationService.Instance["Status_ErrorFormat"], ex.Message);
        }

        // BOTH CARDS, AND ON THE FAILURE PATH TOO. The device appears twice on this page — once as a
        // pairing and once, if it has file-access grants, under Trusted Devices — and revoking clears
        // both stores. Rebuilding only the first would leave the same phone listed below with a
        // "revoke trust" button for a pairing that no longer exists. Rebuilding after a FAILED
        // revocation matters more: a partial teardown is exactly when the two lists can disagree, and
        // the screen should show what is actually stored rather than what was meant to happen.
        RefreshPairedDevices();
        await LoadTrustedDevicesAsync();

        ShowTransientStatus(failureStatus ?? LocalizationService.Instance["Settings_DeviceUnpaired"]);
    }

    /// <summary>
    /// Applies the name typed into a row, then rebuilds the list so the row shows the result.
    /// </summary>
    /// <remarks>
    /// REFRESHING AFTERWARDS IS THE POINT, not tidiness. The store normalizes — it trims, caps at 48
    /// characters, and treats blank as CLEAR — so what the user typed and what is now stored are not
    /// always the same string. Showing the typed text would tell them a 60-character name had been
    /// kept whole. Re-reading shows what a phone will actually be called.
    /// </remarks>
    [RelayCommand]
    private void ApplyPairedDeviceRename(PairedDeviceItem? item)
    {
        if (item is null) return;

        var writer = ResolvePairedDeviceNameWriter();
        if (writer is null) return;

        writer.Rename(item.ClientId, item.PendingName);

        // Refreshes BOTH cards: the trust list resolves names from the same map and is refreshed at
        // the tail of RefreshPairedDevices, so the two can never show different names for one device
        // (RemEx-9me77).
        RefreshPairedDevices();
    }

    /// <summary>
    /// True when the trust-management UI should be shown, i.e. an embedded host is present.
    /// </summary>
    /// <remarks>
    /// The "and not Android" half of this condition is gone because it could never be false:
    /// remex.desktop targets net10.0, not net10.0-android, so <c>OperatingSystem.IsAndroid()</c>
    /// is unreachable here (RemEx-f167). Kept as a property rather than inlined at the call site
    /// because it gates a whole Settings section and the binding needs a name.
    /// </remarks>
    public bool SupportsTrustManagement => ResolveTrustService() is not null;

    public bool HasTrustedDevices => TrustedDevices.Count > 0;

    /// <summary>Gates the "no trusted devices" caption (review finding, RemEx-kjdi): without the
    /// loading half of this, the caption sat OUTSIDE the BusyPlaceholder and rendered on top of the
    /// skeleton rows during every refresh, since an empty list makes <see cref="HasTrustedDevices"/>
    /// false whether or not a fetch is in flight.</summary>
    public bool ShowNoTrustedDevices => !HasTrustedDevices && !IsLoadingTrustedDevices && !HasTrustedDevicesLoadError;

    /// <summary>The last fetch of the trust list failed. Without it the card said "no devices" after a
    /// failure, as if the list had loaded empty (RemEx-a17sh.5).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowNoTrustedDevices), nameof(ShowTrustedDevicesLoadError))]
    private bool _hasTrustedDevicesLoadError;

    public bool ShowTrustedDevicesLoadError => HasTrustedDevicesLoadError && !IsLoadingTrustedDevices;

    /// <summary>
    /// Test-only seam: supplies the trust service instead of resolving it from the embedded host.
    /// </summary>
    /// <remarks>
    /// <see cref="ResolveTrustService"/> reaches into <c>EmbeddedHostServiceLocator</c>, which in a
    /// test run has no host to find — so every trust action returned early and the destructive-action
    /// coverage stopped at the guard rather than proving anything past it. Setting this also latches
    /// the resolution flag, so the locator is never consulted (RemEx-e1re).
    /// </remarks>
    internal IFileTrustService? FileTrustServiceForTests
    {
        set
        {
            _fileTrustService = value;
            _fileTrustServiceResolved = true;
        }
    }

    private IFileTrustService? ResolveTrustService()
    {
        if (_fileTrustServiceResolved)
            return _fileTrustService;

        _fileTrustServiceResolved = true;
        try
        {
            _fileTrustService = EmbeddedHostServiceLocator.Require<IFileTrustService>();
        }
        catch (Exception)
        {
            // Client-only mode (no embedded host): trust management is unavailable.
            _fileTrustService = null;
        }
        return _fileTrustService;
    }

    [ObservableProperty]
    private string _hostRuntimeText = LocalizationService.Instance["Service_HostUnavailable"];

    [ObservableProperty]
    private string _hostCapabilityText = LocalizationService.Instance["Service_HostUnavailableHint"];

    /// <summary>Host JPEG compression quality (10–100) for the screen stream.</summary>
    [ObservableProperty]
    private int _streamQuality = 100;

    /// <summary>Host target frames-per-second for the screen stream.</summary>
    [ObservableProperty]
    private int _streamFps = 30;

    partial void OnStreamQualityChanged(int value) => Save();
    partial void OnStreamFpsChanged(int value) => Save();

    public SettingsViewModel(
        DashboardLayoutService layoutService,
        ConnectionViewModel connection,
        ShellViewModel shell,
        FileTransferRootSettingsService fileTransferRootSettings,
        RemexSavefileService savefileService,
        SensorAlertStore alertStore,
        SensorAlertTracker alertTracker,
        ISensorCatalog sensorCatalog)
    {
        _layoutService = layoutService;
        _connection = connection;
        _shell = shell;
        _fileTransferRootSettings = fileTransferRootSettings;
        _savefileService = Guard.NotNull(savefileService);
        _connection.PropertyChanged += OnConnectionPropertyChanged;
        LocalizationService.Instance.PropertyChanged += OnLocaleChanged;
        // Null in some tests, which pass null! for the shell.
        if (shell is not null)
            shell.PropertyChanged += OnShellPropertyChanged;

        // RemEx-8wpvr.5: constructed here, not resolved lazily, because ShellViewModel builds its
        // CanvasDashboardViewModel (the ISensorCatalog implementation) in its own constructor, before
        // EnsureSettingsVm can ever run — unlike this ViewModel, the canvas is never null by the time
        // Settings is first opened.
        AlertsSection = new SensorAlertsSectionViewModel(alertStore, alertTracker, sensorCatalog);

        // A PIN already on screen when Settings is first built still gets its success line.
        if (_connection.HasActivePairingPin)
            ArmPairingWatch();
    }

    /// <summary>
    /// The Settings › Tray pop-up card (moved off Personalize › Layout, RemEx-172ba). It is the shell's
    /// one <see cref="CustomizationViewModel"/>, not a second copy: that VM writes every
    /// CustomizationSettings field in one save, so a second writer of the flyout fields would clobber it.
    /// Null only when there is no shell (some tests).
    /// </summary>
    public CustomizationViewModel? TrayFlyoutSettings => _shell?.CustomizationVm;

    // The shell rebuilds its CustomizationViewModel when a savefile import replaces the profile, and
    // raises CustomizationVm when it does; the card must follow, or it stays bound to a disposed VM.
    private void OnShellPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(ShellViewModel.CustomizationVm))
            OnPropertyChanged(nameof(TrayFlyoutSettings));
    }

    /// <summary>Backs the Settings "Sensor alerts" card (RemEx-8wpvr.5).</summary>
    public SensorAlertsSectionViewModel AlertsSection { get; }

    /// <summary>Whether a phone is attached, shared with every other indicator (RemEx-7zzw).</summary>
    /// <remarks>
    /// The same singleton the shell reads. Bound by this screen's status dot so it cannot disagree
    /// with the sidebar about whether a phone is there — which is what happened when RemEx-0z7w
    /// rebound only the shell.
    /// </remarks>
    public PhonePresenceMonitor Presence => PhonePresenceMonitor.Instance;

    /// <summary>Live connection view-model — bound directly from the Connection settings card.</summary>
    public ConnectionViewModel Connection => _connection;

    /// <summary>Exposes ShellViewModel so the view's code-behind can gate the entrance animation on
    /// reduced motion (RemEx-alwfa.2), same pattern as HomeViewModel.Shell.</summary>
    public ShellViewModel Shell => _shell;

    private void OnLocaleChanged(object? sender, PropertyChangedEventArgs e)
    {
        // SetCulture raises "Item", "Item[]" and "" in sequence, so an unguarded handler runs three
        // times per switch. Harmless when the body only re-raises notifications; this one re-reads
        // state, so it does the work once. Borrowed from AboutViewModel, which was the only handler
        // in the codebase getting this right.
        if (!string.IsNullOrEmpty(e.PropertyName))
            return;

        // The paired-device rows hold ALREADY-FORMATTED strings, including the localized "unknown"
        // date marker, so nothing in the binding layer can re-translate them on a language switch —
        // they have to be rebuilt (review; RemEx-q3h0's pattern).
        RefreshPairedDevices();

        // Same defect, same card stack: every alert row's Summary and TrippedSummary are composed
        // once at row-build time from the localizer, so a language switch leaves them in the
        // previous language until the store happens to change (review; RemEx-8wpvr.5).
        AlertsSection.Refresh();

        Avalonia.Threading.Dispatcher.UIThread.Post(() =>
        {
            if (_connection.HostCapabilities == null)
            {
                // Not connected: these two are the placeholder wording, resolved here.
                HostRuntimeText = LocalizationService.Instance["Service_HostUnavailable"];
                HostCapabilityText = LocalizationService.Instance["Service_HostUnavailableHint"];
                return;
            }

            // CONNECTED - the case this handler used to skip entirely, and the case a user is
            // normally in. Both properties hold a SNAPSHOT taken from the connection's localized
            // summaries, so nothing about them changes when the language does; they simply kept the
            // previous wording until host capabilities happened to change next. Recomputing from the
            // source is the whole fix (RemEx-q3h0).
            UpdateHostCapabilitySummary();
        });
    }

    /// <summary>Loads current values from the persisted profile.</summary>
    public async Task InitializeAsync()
    {
        _profile = await _layoutService.LoadAsync();

        Avalonia.Threading.Dispatcher.UIThread.Post(() =>
        {
            Language = string.IsNullOrWhiteSpace(_profile.Language) ? "en" : _profile.Language;
            IsCloseToTrayEnabled = _profile.CloseToTray;
            IsWatchingIndicatorTrayOnly = _profile.WatchingIndicatorTrayOnly;
            IsArrivalMomentsEnabled = _profile.ArrivalMomentsEnabled;
            IsDepartureLockToastEnabled = _profile.DepartureLockToastEnabled;
            IsCheckForUpdatesEnabled = _profile.CheckForUpdatesAutomatically;

            var startupService = App.Services?.GetService(typeof(IStartupRegistrationService)) as IStartupRegistrationService;
            if (startupService != null)
            {
                IsLaunchAtLoginSupported = startupService.IsSupported;
                if (IsLaunchAtLoginSupported)
                {
                    // TRI-STATE READ, SEEDED WITHOUT WRITING BACK. A null means the query failed, and
                    // the switch must not present that as "off" - that is the drift RemEx-q0j7 was a
                    // real instance of, and it is worse than a stale display because the switch is
                    // also the write path.
                    var seed = SeedLaunchAtLogin(startupService.TryIsEnabled(), IsLaunchAtLoginEnabled);
                    IsLaunchAtLoginStateUnknown = seed.StateUnknown;

                    _suppressLaunchAtLoginWrite = true;
                    try
                    {
                        IsLaunchAtLoginEnabled = seed.Enabled;
                    }
                    finally
                    {
                        _suppressLaunchAtLoginWrite = false;
                    }
                }
            }

            var keepUnlockedService = App.Services?.GetService(typeof(ISessionKeepUnlockedService)) as ISessionKeepUnlockedService;
            if (keepUnlockedService != null)
            {
                IsKeepSessionUnlockedSupported = keepUnlockedService.IsSupported;
                if (IsKeepSessionUnlockedSupported)
                {
                    // Seed from the persisted flag without triggering a write-back. (RemEx-l6o)
                    _suppressKeepUnlockedWrite = true;
                    IsKeepSessionUnlockedEnabled = keepUnlockedService.IsEnabled();
                    _suppressKeepUnlockedWrite = false;
                }
            }

            Services.LocalizationService.Instance.SetCulture(Language);
            StreamQuality = _profile.StreamQuality;
            StreamFps = _profile.StreamFps;
            UpdateHostCapabilitySummary();
        });

        await LoadSharedRootsAsync();
        await LoadTrustedDevicesAsync();

        // MARSHALLED, because this mutates an ObservableCollection bound to an ItemsControl and we
        // are on a continuation after two awaits, not necessarily on the UI thread (review).
        await Avalonia.Threading.Dispatcher.UIThread.InvokeAsync(RefreshPairedDevices);
    }

    public void Dispose()
    {
        _connection.PropertyChanged -= OnConnectionPropertyChanged;
        LocalizationService.Instance.PropertyChanged -= OnLocaleChanged;
        if (_shell is not null)
            _shell.PropertyChanged -= OnShellPropertyChanged;
        _pairingWatchGeneration++;
        foreach (var root in SharedRoots)
            UnsubscribeSharedRoot(root);
        foreach (var device in TrustedDevices)
            UnsubscribeTrustDevice(device);
        AlertsSection.Dispose();
    }

    // ═══════════════ Change handlers ═══════════════

    partial void OnLanguageChanged(string value)
    {
        Services.LocalizationService.Instance.SetCulture(value);
        Save();
    }

    [ObservableProperty]
    private string _savedStatus = string.Empty;

    private void ShowTransientStatus(string message)
    {
        if (string.IsNullOrWhiteSpace(message))
            return;

        SavedStatus = message;

        _ = Task.Delay(3000).ContinueWith(_ =>
            Avalonia.Threading.Dispatcher.UIThread.Post(() =>
            {
                if (SavedStatus == message)
                    SavedStatus = string.Empty;
            }));
    }

    // No SaveCommand (3.0 comb, redundant-save): every setting on this page saves as it changes,
    // through Save() below and the layout service's debounced write, so the header's "Save changes"
    // button only ever re-saved what was already saved. The page shows a passive note instead.

    // ═══════════════ Navigation ═══════════════

    [RelayCommand]
    private void NavigateBack()
    {
        _shell.NavigateToHome();
    }

    [RelayCommand]
    private void OpenPersonalize()
    {
        _shell.NavigateToCustomization();
    }

    [RelayCommand]
    private void ReplayTutorial()
    {
        _shell.CloseSettingsPanel();
        _shell.ReplayTutorial();
    }

    [RelayCommand]
    private async Task AddSharedFolderAsync()
    {
        if (!SupportsSharedFolderConfiguration)
            return;

        if (PickSharedFolderAsync is null)
        {
            ShowTransientStatus(LocalizationService.Instance["Settings_FileTransferPickerUnavailable"]);
            return;
        }

        var folders = await PickSharedFolderAsync(new FolderPickerOpenOptions
        {
            Title = LocalizationService.Instance["Settings_FileTransferPickerTitle"],
            AllowMultiple = false,
        });

        if (folders.Count == 0)
            return;

        var selectedPath = folders[0].TryGetLocalPath();
        if (string.IsNullOrWhiteSpace(selectedPath))
        {
            ShowTransientStatus(LocalizationService.Instance["Settings_FileTransferLocalPathUnavailable"]);
            return;
        }

        var normalizedPath = Path.GetFullPath(selectedPath);
        if (SharedRoots.Any(root => PathsEqual(root.AbsolutePath, normalizedPath)))
        {
            ShowTransientStatus(LocalizationService.Instance["Settings_FileTransferFolderExists"]);
            return;
        }

        var item = new FileTransferSharedRootItem(
            $"custom-{Guid.NewGuid():N}",
            GetSharedRootDisplayName(normalizedPath),
            normalizedPath,
            isWritable: false);

        SubscribeSharedRoot(item);
        SharedRoots.Add(item);
        OnPropertyChanged(nameof(HasSharedRoots));

        await SaveSharedRootsAsync(LocalizationService.Instance["Settings_FileTransferFolderAdded"]);
    }

    /// <summary>
    /// Delegate set by the View to display a confirmation dialog.
    /// Parameters: (title, message, confirmButtonText). Returns true if the user confirmed.
    /// Guards the three destructive Settings actions: restoring default shared folders, removing a
    /// shared folder, and revoking a device's trust (RemEx-6p1f).
    /// </summary>
    public Func<string, string, string, Task<bool>>? OnConfirmationRequested { get; set; }

    [RelayCommand]
    private async Task RestoreDefaultSharedFoldersAsync()
    {
        if (!SupportsSharedFolderConfiguration)
            return;

        // Silently discards every folder the user added to sharing, so confirm first (RemEx-6p1f).
        // Fails CLOSED: with no dialog wired the current folder list is left alone.
        if (OnConfirmationRequested is null
            || !await OnConfirmationRequested(
                LocalizationService.Instance["Confirm_RestoreFolders_Title"],
                LocalizationService.Instance["Confirm_RestoreFolders_Msg"],
                LocalizationService.Instance["Settings_FileTransferRestoreDefaults"]))
        {
            return;
        }

        try
        {
            var roots = await _fileTransferRootSettings.ResetToDefaultsAsync();
            ReplaceSharedRoots(roots);
            ShowTransientStatus(LocalizationService.Instance["Settings_FileTransferDefaultsRestored"]);
        }
        catch (Exception ex)
        {
            ShowTransientStatus(string.Format(LocalizationService.Instance["Status_ErrorFormat"], ex.Message));
        }
    }

    private async Task LoadTrustedDevicesAsync()
    {
        var service = ResolveTrustService();
        OnPropertyChanged(nameof(SupportsTrustManagement));
        if (service is null)
            return;

        IsLoadingTrustedDevices = true;
        try
        {
            var records = await service.GetAllAsync(CancellationToken.None);
            HasTrustedDevicesLoadError = false;
            Avalonia.Threading.Dispatcher.UIThread.Post(() => ReplaceTrustedDevices(records));
        }
        catch (Exception ex)
        {
            HasTrustedDevicesLoadError = true;
            Avalonia.Threading.Dispatcher.UIThread.Post(() =>
                ShowTransientStatus(string.Format(LocalizationService.Instance["Status_ErrorFormat"], ex.Message)));
        }
        finally
        {
            IsLoadingTrustedDevices = false;
        }
    }

    [RelayCommand]
    private async Task RefreshTrustedDevicesAsync() => await LoadTrustedDevicesAsync();

    /// <summary>
    /// Rebuilds the trust list from freshly-fetched records.
    /// </summary>
    /// <remarks>
    /// INTERNAL RATHER THAN PRIVATE, AND WITHOUT A ForTests ALIAS (the RemEx-mzbn lesson). The load
    /// path above hops through <c>Dispatcher.UIThread.Post</c>, which never runs in a headless test,
    /// so a test driving the async loader would assert against an empty list forever. Tests call
    /// this — the method production actually uses — rather than a parallel alias that could drift
    /// from it.
    /// </remarks>
    internal void ReplaceTrustedDevices(IReadOnlyList<FileTrustRecord> records)
    {
        foreach (var existing in TrustedDevices)
            UnsubscribeTrustDevice(existing);

        TrustedDevices.Clear();

        // The SAME name map the Paired Devices card above uses (RemEx-9me77). Resolved once for the
        // whole list rather than per row, because it walks the host's pairing list each time.
        var names = CurrentDeviceNames();

        foreach (var record in records)
        {
            var item = new FileTrustDeviceItem(
                record.ClientId, record.FullBrowseGranted, names);
            SubscribeTrustDevice(item);
            TrustedDevices.Add(item);
        }

        OnPropertyChanged(nameof(HasTrustedDevices));
        OnPropertyChanged(nameof(ShowNoTrustedDevices));
    }

    /// <summary>
    /// Re-resolves the trust rows' display names in place, after a rename (RemEx-9me77).
    /// </summary>
    /// <remarks>
    /// WITHOUT THIS THE TWO CARDS ON THIS PAGE DISAGREE until the user hits Refresh — the paired row
    /// shows the new name and the trust row below it still shows the old one, which reads as the
    /// rename having half-failed. Renaming only touches the name map, so nothing needs re-fetching
    /// from the trust service; the rows already on screen just resolve again.
    /// </remarks>
    internal void RefreshTrustedDeviceNames()
    {
        if (TrustedDevices.Count == 0) return;

        var names = CurrentDeviceNames();
        foreach (var item in TrustedDevices)
            item.DisplayName = PairedDeviceDisplayName.Resolve(item.ClientId, names);
    }

    private void SubscribeTrustDevice(FileTrustDeviceItem item)
    {
        item.FullBrowseChanged += OnTrustFullBrowseChanged;
        item.RevokeRequested += OnTrustRevokeRequested;
    }

    private void UnsubscribeTrustDevice(FileTrustDeviceItem item)
    {
        item.FullBrowseChanged -= OnTrustFullBrowseChanged;
        item.RevokeRequested -= OnTrustRevokeRequested;
    }

    private async void OnTrustFullBrowseChanged(object? sender, bool granted)
    {
        if (sender is not FileTrustDeviceItem item || ResolveTrustService() is not { } service)
            return;
        try
        {
            await service.SetFullBrowseGrantedAsync(item.ClientId, granted, CancellationToken.None);
            ShowTransientStatus(LocalizationService.Instance["Settings_TrustUpdated"]);
        }
        catch (Exception ex)
        {
            ShowTransientStatus(string.Format(LocalizationService.Instance["Status_ErrorFormat"], ex.Message));
        }
    }

    /// <summary>
    /// Event plumbing only. The work lives in <see cref="RevokeTrustAsync"/> so it can be awaited.
    /// </summary>
    /// <remarks>
    /// An <c>async void</c> handler cannot be awaited, so a test can raise the event but not know
    /// when the handler finished — which left this destructive action, and the shared-root one below,
    /// as the two of six that RemEx-w9ui could not cover with the fail-closed cases. Splitting the
    /// body out costs one line and makes the same three cases apply here as everywhere else
    /// (RemEx-e1re).
    /// </remarks>
    private async void OnTrustRevokeRequested(object? sender, EventArgs e)
    {
        if (sender is FileTrustDeviceItem item) await RevokeTrustAsync(item);
    }

    /// <summary>
    /// Revokes one paired device's file-access trust, after confirmation.
    /// </summary>
    /// <remarks>
    /// Internal rather than private purely so the fail-closed tests can await it; nothing in
    /// production calls it except the handler above.
    /// </remarks>
    internal async Task RevokeTrustAsync(FileTrustDeviceItem item)
    {
        if (ResolveTrustService() is not { } service)
            return;

        // One mis-click here severs that phone's file access until the user pairs and approves it
        // again, so confirm first (RemEx-6p1f). The confirmation lives in this handler rather than
        // in FileTrustDeviceItem.Revoke() because this is where the revocation actually happens —
        // the item only raises the event. Fails CLOSED: with no dialog wired, trust is kept.
        if (OnConfirmationRequested is null
            || !await OnConfirmationRequested(
                LocalizationService.Instance["Confirm_RevokeTrust_Title"],
                string.Format(
                    LocalizationService.Instance["Confirm_RevokeTrust_Format"],
                    // The NAME, not the raw id (RemEx-9me77). What this dialog has to establish is
                    // WHICH device is about to lose access, and an id the user has never seen cannot
                    // do that. Resolve's contract is that this is never blank.
                    item.DisplayName),
                LocalizationService.Instance["Settings_TrustRevoke"]))
        {
            return;
        }

        try
        {
            await service.RevokeAsync(item.ClientId, CancellationToken.None);
            UnsubscribeTrustDevice(item);
            TrustedDevices.Remove(item);
            OnPropertyChanged(nameof(HasTrustedDevices));
            OnPropertyChanged(nameof(ShowNoTrustedDevices));
            ShowTransientStatus(LocalizationService.Instance["Settings_TrustRevoked"]);
        }
        catch (Exception ex)
        {
            ShowTransientStatus(string.Format(LocalizationService.Instance["Status_ErrorFormat"], ex.Message));
        }
    }

    // ═══════════════ Backup & Restore (savefile export/import) ═══════════════

    [RelayCommand]
    private async Task ExportSettingsAsync()
    {
        if (PickSaveFileAsync is null)
        {
            ShowTransientStatus(LocalizationService.Instance["Settings_FileTransferPickerUnavailable"]);
            return;
        }

        try
        {
            var file = await PickSaveFileAsync(new FilePickerSaveOptions
            {
                Title = LocalizationService.Instance["Settings_ExportButton"],
                SuggestedFileName = $"RemEx-settings-{DateTime.Now:yyyyMMdd}",
                DefaultExtension = "remexsave",
                FileTypeChoices = new[]
                {
                    new FilePickerFileType(LocalizationService.Instance["Settings_SavefileType"])
                    {
                        Patterns = new[] { "*.remexsave" },
                    },
                },
            });

            if (file is null)
                return;

            await using var stream = await file.OpenWriteAsync();
            await _savefileService.ExportAsync(stream);

            ShowTransientStatus(LocalizationService.Instance["Settings_ExportDone"]);
        }
        catch (Exception ex)
        {
            ShowTransientStatus(string.Format(LocalizationService.Instance["Status_ErrorFormat"], ex.Message));
        }
    }

    [RelayCommand]
    private async Task ImportSettingsAsync()
    {
        if (PickOpenFileAsync is null)
        {
            ShowTransientStatus(LocalizationService.Instance["Settings_FileTransferPickerUnavailable"]);
            return;
        }

        try
        {
            var files = await PickOpenFileAsync(new FilePickerOpenOptions
            {
                Title = LocalizationService.Instance["Settings_ImportButton"],
                AllowMultiple = false,
                FileTypeFilter = new[]
                {
                    new FilePickerFileType(LocalizationService.Instance["Settings_SavefileType"])
                    {
                        Patterns = new[] { "*.remexsave" },
                    },
                },
            });

            if (files.Count == 0)
                return;

            // Import replaces the layout, apps, folders and look in one go; fails CLOSED with no dialog wired.
            if (OnConfirmationRequested is null
                || !await OnConfirmationRequested(
                    LocalizationService.Instance["Confirm_ImportSettings_Title"],
                    LocalizationService.Instance["Confirm_ImportSettings_Message"],
                    LocalizationService.Instance["Confirm_ImportSettings_Btn"]))
            {
                return;
            }

            await using var stream = await files[0].OpenReadAsync();
            var result = await _savefileService.ImportAsync(stream);

            // Import wrote the imported layout to disk and reloaded the live theme/language, but the
            // already-open canvas holds its own cards — refresh it in place so the restored layout
            // appears without an app restart (RemEx-83c4). That also re-reads snap to grid and grid
            // size, which live on the canvas since RemEx-172ba.
            _shell.CanvasViewModel?.ReloadFromPersistedLayout();

            ShowTransientStatus(string.Format(
                LocalizationService.Instance["Settings_ImportDone"],
                result.AppliedSections.Count,
                result.Warnings.Count));
        }
        catch (SavefileNewerVersionException)
        {
            ShowTransientStatus(LocalizationService.Instance["Settings_ImportNewerVersion"]);
        }
        catch (SavefileFormatException)
        {
            ShowTransientStatus(LocalizationService.Instance["Settings_ImportInvalidFile"]);
        }
        catch (JsonException)
        {
            ShowTransientStatus(LocalizationService.Instance["Settings_ImportInvalidFile"]);
        }
        catch (Exception ex)
        {
            ShowTransientStatus(string.Format(LocalizationService.Instance["Status_ErrorFormat"], ex.Message));
        }
    }

    /// <summary>Test seam for opening a folder; the default opens it with the user's normal permissions.</summary>
    internal Func<string, bool>? OpenFolder { get; set; }

    [RelayCommand]
    private void OpenBackupsFolder()
    {
        try
        {
            var directory = _savefileService.BackupsDirectory;
            Directory.CreateDirectory(directory);
            (OpenFolder ?? DefaultOpenFolder)(directory);
        }
        catch (Exception ex)
        {
            ShowTransientStatus(string.Format(LocalizationService.Instance["Status_ErrorFormat"], ex.Message));
        }
    }

    private static bool DefaultOpenFolder(string path)
        => Services.Launching.UserLauncher.LaunchOrNotify(EmbeddedHostServiceLocator.TryResolve<Services.Launching.IUnelevatedLauncher>(), path);

    private void OnConnectionPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(ConnectionViewModel.HasActivePairingPin))
        {
            OnPairingPinPresenceChanged();
            return;
        }

        // Only while a PIN exists: clearing the PIN also raises this (as false), and that must not
        // erase the fact that the PIN had run out first.
        if (e.PropertyName == nameof(ConnectionViewModel.IsPairingPinExpired) && _connection.HasActivePairingPin)
        {
            _pairingPinExpired = _connection.IsPairingPinExpired;
            return;
        }

        if (e.PropertyName is nameof(ConnectionViewModel.HostCapabilities)
            or nameof(ConnectionViewModel.IsConnected)
            or nameof(ConnectionViewModel.IsConnecting)
            or nameof(ConnectionViewModel.IsAutoReconnecting))
        {
            Avalonia.Threading.Dispatcher.UIThread.Post(UpdateHostCapabilitySummary);
        }
    }

    private void UpdateHostCapabilitySummary()
    {
        HostRuntimeText = _connection.HostRuntimeSummary;
        HostCapabilityText = _connection.RemoteDesktopAvailabilitySummary;
    }

    private async Task LoadSharedRootsAsync()
    {
        if (!SupportsSharedFolderConfiguration)
            return;

        try
        {
            var roots = await _fileTransferRootSettings.LoadAsync();
            Avalonia.Threading.Dispatcher.UIThread.Post(() => ReplaceSharedRoots(roots));
        }
        catch (Exception ex)
        {
            Avalonia.Threading.Dispatcher.UIThread.Post(() =>
                ShowTransientStatus(string.Format(LocalizationService.Instance["Status_ErrorFormat"], ex.Message)));
        }
    }

    private void ReplaceSharedRoots(IReadOnlyList<FileTransferRootConfiguration> roots)
    {
        foreach (var existing in SharedRoots)
            UnsubscribeSharedRoot(existing);

        SharedRoots.Clear();

        foreach (var root in roots)
        {
            var item = new FileTransferSharedRootItem(root.RootId, root.DisplayName, root.AbsolutePath, root.IsWritable);
            SubscribeSharedRoot(item);
            SharedRoots.Add(item);
        }

        OnPropertyChanged(nameof(HasSharedRoots));
    }

    private void SubscribeSharedRoot(FileTransferSharedRootItem item)
    {
        item.WritableChanged += OnSharedRootWritableChanged;
        item.RemoveRequested += OnSharedRootRemoveRequested;
    }

    private void UnsubscribeSharedRoot(FileTransferSharedRootItem item)
    {
        item.WritableChanged -= OnSharedRootWritableChanged;
        item.RemoveRequested -= OnSharedRootRemoveRequested;
    }

    private async void OnSharedRootWritableChanged(object? sender, bool isWritable)
    {
        await SaveSharedRootsAsync(LocalizationService.Instance["Settings_FileTransferSaved"]);
    }

    /// <summary>
    /// Event plumbing only. The work lives in <see cref="RemoveSharedRootAsync"/> so it can be
    /// awaited — see the note on <see cref="OnTrustRevokeRequested"/>.
    /// </summary>
    private async void OnSharedRootRemoveRequested(object? sender, EventArgs e)
    {
        if (sender is FileTransferSharedRootItem item) await RemoveSharedRootAsync(item);
    }

    /// <summary>
    /// Removes one shared folder, after confirmation. Internal so the fail-closed tests can await it.
    /// </summary>
    internal async Task RemoveSharedRootAsync(FileTransferSharedRootItem item)
    {
        // Removing a shared root revokes the phone's access to that whole folder tree, so confirm
        // first (RemEx-6p1f). Same reasoning as trust revocation: the confirmation belongs in this
        // handler, not in the item's Remove() command, because the removal happens here. Fails
        // CLOSED: with no dialog wired the folder stays shared.
        if (OnConfirmationRequested is null
            || !await OnConfirmationRequested(
                LocalizationService.Instance["Confirm_RemoveSharedFolder_Title"],
                string.Format(
                    LocalizationService.Instance["Confirm_RemoveSharedFolder_Format"],
                    item.DisplayName),
                LocalizationService.Instance["Settings_FileTransferRemove"]))
        {
            return;
        }

        try
        {
            // Re-find by RootId rather than trusting `item`'s object identity: while the
            // confirmation dialog above was awaited, ReplaceSharedRoots may have rebuilt the whole
            // collection (a host push or a savefile import), in which case `item` is a stale
            // instance no longer present by reference and SharedRoots.Remove(item) would silently
            // no-op. This is an access-REVOCATION path (a shared root grants the phone access to
            // an entire folder tree), so we must not tell the user it was saved unless something
            // was actually removed (RemEx-xqcx).
            var current = SharedRoots.FirstOrDefault(root => root.RootId == item.RootId);
            if (current is null)
            {
                // Already gone from the list - there is nothing to unsubscribe, remove, or save.
                // Reporting "Saved" here would be a false confirmation of a revocation that never
                // happened. No localized "already removed" string currently exists for this exact
                // case, so we simply avoid the false-positive message rather than show nothing
                // truthful; see handoff notes for the follow-up to add one.
                return;
            }

            UnsubscribeSharedRoot(current);
            SharedRoots.Remove(current);
            OnPropertyChanged(nameof(HasSharedRoots));
        }
        catch (Exception ex)
        {
            // OnSharedRootRemoveRequested is async void (it must be, as an event handler), so an
            // exception here would otherwise escape uncaught. SaveSharedRootsAsync below already
            // has its own try/catch; this covers the unsubscribe/remove lines that ran before it.
            ShowTransientStatus(string.Format(LocalizationService.Instance["Status_ErrorFormat"], ex.Message));
            return;
        }

        await SaveSharedRootsAsync(LocalizationService.Instance["Settings_FileTransferSaved"]);
    }

    private async Task SaveSharedRootsAsync(string successMessage)
    {
        try
        {
            await _fileTransferRootSettings.SaveAsync(SharedRoots.Select(root => new FileTransferRootConfiguration
            {
                RootId = root.RootId,
                DisplayName = root.DisplayName,
                AbsolutePath = root.AbsolutePath,
                IsWritable = root.IsWritable,
                CanRename = root.IsWritable,
                CanMove = root.IsWritable,
                CanDelete = root.IsWritable,
            }).ToList());

            ShowTransientStatus(successMessage);
        }
        catch (Exception ex)
        {
            ShowTransientStatus(string.Format(LocalizationService.Instance["Status_ErrorFormat"], ex.Message));
        }
    }

    private static bool PathsEqual(string left, string right)
    {
        var comparison = OperatingSystem.IsWindows()
            ? StringComparison.OrdinalIgnoreCase
            : StringComparison.Ordinal;

        return string.Equals(
            Path.GetFullPath(left).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar),
            Path.GetFullPath(right).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar),
            comparison);
    }

    private static string GetSharedRootDisplayName(string absolutePath)
    {
        var trimmed = absolutePath.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        return Path.GetFileName(trimmed) is { Length: > 0 } name ? name : trimmed;
    }

    // Windows Service Management was removed in RemEx 2.0 (RemEx-aep Phase 3). RemEx no longer runs
    // as a Windows Service; auto-start is an elevated Task Scheduler logon task driven by the
    // "Launch at login" toggle above (see StartupRegistrationService / autostart-remex.ps1).
    // ═══════════════ Persistence ═══════════════

    private void Save()
    {
        // BASE OF THE `with` IS _layoutService.CurrentProfile, NOT THE STALE _profile FIELD
        // (RemEx-4kv0g.4.2). This VM does not own IsSnapToGridEnabled/GridSize/PinnedSensorIds — the
        // canvas does, saving through its own CurrentProfile-based RequestSave calls — so _profile here
        // is only ever as fresh as this VM's own last load/save. Building from it would silently
        // clobber whatever the canvas had just written with whatever this field still remembered.
        var updated = _layoutService.CurrentProfile with
        {
            Language = Language,
            CloseToTray = IsCloseToTrayEnabled,
            WatchingIndicatorTrayOnly = IsWatchingIndicatorTrayOnly,
            ArrivalMomentsEnabled = IsArrivalMomentsEnabled,
            DepartureLockToastEnabled = IsDepartureLockToastEnabled,
            CheckForUpdatesAutomatically = IsCheckForUpdatesEnabled,
            StreamQuality = StreamQuality,
            StreamFps = StreamFps
        };

        // No `_profile = updated` here: nothing reads _profile after InitializeAsync, and keeping a
        // second copy alive is exactly the stale-base hazard the comment above describes.
        _layoutService.RequestSave(updated);
    }
}

public partial class FileTransferSharedRootItem : ObservableObject
{
    public string RootId { get; }

    public string DisplayName { get; }

    public string AbsolutePath { get; }

    [ObservableProperty]
    private bool _isWritable;

    public event EventHandler<bool>? WritableChanged;
    public event EventHandler? RemoveRequested;

    public FileTransferSharedRootItem(string rootId, string displayName, string absolutePath, bool isWritable)
    {
        RootId = rootId;
        DisplayName = displayName;
        AbsolutePath = absolutePath;
        _isWritable = isWritable;
    }

    partial void OnIsWritableChanged(bool value) => WritableChanged?.Invoke(this, value);

    [RelayCommand]
    private void Remove() => RemoveRequested?.Invoke(this, EventArgs.Empty);
}

public record LanguageItem(string DisplayName, string Code);

/// <summary>
/// One paired device's file-sharing trust state, shown in the Settings trust-management list (2.1).
/// Toggling a switch raises an event the <see cref="SettingsViewModel"/> persists through the
/// <see cref="IFileTrustService"/>; the initial seed is suppressed so loading does not write back.
/// </summary>
public partial class FileTrustDeviceItem : ObservableObject
{
    public string ClientId { get; }

    /// <summary>
    /// The name this device is shown under — the user's own, when they have set one (RemEx-9me77).
    /// </summary>
    /// <remarks>
    /// <para>
    /// THE HEADLINE OF THE ROW, because "07ca4e9d5383…" is not something anyone can act on and this
    /// row carries a Revoke button. Resolved through <see cref="PairedDeviceDisplayName.Resolve"/>,
    /// the same helper the Paired Devices card on this page already uses, so the two cards cannot
    /// disagree about what a device is called.
    /// </para>
    /// <para>
    /// SETTABLE, so a rename applied on the paired card can refresh this one in place. Trust rows
    /// and pairing rows are separate lists over separate stores; a rename only touches the name map,
    /// so re-fetching trust records to pick up a new name would be a round trip for nothing.
    /// </para>
    /// <para>
    /// Never blank — that is <see cref="PairedDeviceDisplayName.Resolve"/>'s documented contract, and
    /// its fallback is the id itself. A nameless row beside a Revoke button is a decision the user
    /// cannot make safely.
    /// </para>
    /// </remarks>
    [ObservableProperty]
    private string _displayName;

    /// <summary>Short, friendly identifier for a (non-technical) user — the leading chars of the client id.</summary>
    /// <remarks>
    /// KEPT, AND DEMOTED TO A SECOND LINE (RemEx-9me77). It is no longer the row's headline, but it
    /// stays visible because it is the one thing on this card comparable against what the phone
    /// shows — which is how a user tells two identically-named devices apart, and how anyone
    /// debugging a trust problem matches a row to a log line.
    /// </remarks>
    public string ShortId => ClientId.Length > 12 ? ClientId[..12] + "…" : ClientId;

    private readonly bool _seeding;

    [ObservableProperty]
    private bool _fullBrowseGranted;

    // NO "AUTO-ACCEPT INCOMING" SWITCH ANY MORE (RemEx-bezf). It persisted a flag nothing has read
    // since RemEx-e11w deleted the PC's incoming-push prompt, so turning it off protected a user
    // exactly as much as turning it on. A control that does nothing still reads like protection.
    public event EventHandler<bool>? FullBrowseChanged;
    public event EventHandler? RevokeRequested;

    /// <param name="names">
    /// The friendly-name map, or null when there is genuinely none.
    /// </param>
    /// <remarks>
    /// <c>names</c> IS REQUIRED, NOT OPTIONAL, and that is deliberate (review of RemEx-9me77). A
    /// default would make "no name map" the compiler-blessed path, so the next list to construct one
    /// of these — a pending-trust-request card, say — would compile, ship, and render raw ids: this
    /// bead again, in a new place. Passing an explicit null documents "deliberately no map here"
    /// instead of hiding it.
    /// </remarks>
    public FileTrustDeviceItem(
        string clientId,
        bool fullBrowseGranted,
        IReadOnlyDictionary<string, string>? names)
    {
        ClientId = clientId;
        // Resolve BEFORE the seeding window opens: DisplayName is not one of the properties whose
        // change events write back to the trust service, but constructing it in the same shape as
        // the others keeps that obvious.
        _displayName = PairedDeviceDisplayName.Resolve(clientId, names);
        _seeding = true;
        FullBrowseGranted = fullBrowseGranted;
        _seeding = false;
    }

    partial void OnFullBrowseGrantedChanged(bool value)
    {
        if (!_seeding)
            FullBrowseChanged?.Invoke(this, value);
    }

    [RelayCommand]
    private void Revoke() => RevokeRequested?.Invoke(this, EventArgs.Empty);
}

using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Windows.Input;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.Logging;
using Remex.Core.Logging;
using Remex.Core.Models;
using Remex.Desktop.Services;
using Remex.Desktop.Services.Launching;

namespace Remex.Desktop.ViewModels;

public partial class TaskManagerViewModel : ObservableObject, IDisposable
{
    private readonly ConnectionViewModel _connection;
    private readonly ShellViewModel? _shell;
    private CancellationTokenSource? _pollingCts;

    /// <summary>Exposes the connection state for view bindings.</summary>
    public ConnectionViewModel Connection => _connection;

    private static readonly HashSet<string> ExcludedProcesses = new(StringComparer.OrdinalIgnoreCase)
    {
        "svchost", "System Idle Process", "System", "Registry",
        "smss", "csrss", "wininit", "services", "lsass",
        "fontdrvhost", "dwm", "conhost", "sihost",
        "dasHost", "ctfmon", "dllhost", "WUDFHost",
        "SearchIndexer", "SecurityHealthService", "SgrmBroker",
        "spoolsv", "LsaIso", "Memory Compression"
    };

    [ObservableProperty]
    private ObservableCollection<ProcessInfo> _processes = new();

    [ObservableProperty]
    private ProcessInfo? _selectedProcess;

    [ObservableProperty]
    private string? _killError;

    /// <summary>
    /// True while the last attempt to refresh the process list failed (3.0 comb, taskmgr-poll-fault).
    /// The poll used to swallow the failure and leave a stale list on screen with no sign anything
    /// was wrong. The view shows a localized line while this is set; the next good refresh clears it.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowLoadError), nameof(ShowNoProcesses), nameof(ShowRefreshBanner))]
    private bool _hasRefreshError;

    /// <summary>Full scale of the CPU mini bars: the busiest listed process (RemEx-kq10x.5).</summary>
    [ObservableProperty]
    private double _maxCpuUsage = 1;

    /// <summary>Full scale of the memory mini bars, in bytes: the largest listed process (RemEx-kq10x.5).</summary>
    [ObservableProperty]
    private double _maxMemoryUsage = 1;

    [ObservableProperty]
    private string _searchText = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsSortedByName))]
    [NotifyPropertyChangedFor(nameof(IsSortedByCpu))]
    [NotifyPropertyChangedFor(nameof(IsSortedByMemory))]
    private string _sortBy = "Name"; // Name, Cpu, Memory

    [ObservableProperty]
    private bool _sortDescending = false;

    /// <summary>True until the first process list arrives, then true again only while an explicit
    /// refresh has no data on screen yet (RemEx-kjdi) — drives the skeleton-row placeholder over the
    /// list's first fill without blanking an already-populated list on a routine poll.</summary>
    [ObservableProperty]
    private bool _isLoading = true;

    private List<ProcessInfo> _lastRawProcesses = new();

    public bool IsSortedByName => SortBy == "Name";
    public bool IsSortedByCpu => SortBy == "Cpu";
    public bool IsSortedByMemory => SortBy == "Memory";

    /// <summary>True when a search is hiding every program (and the first list has arrived).</summary>
    public bool ShowNoMatches =>
        !IsLoading && Processes.Count == 0 && !string.IsNullOrWhiteSpace(SearchText);

    /// <summary>The list is empty because refreshing failed, which must not read as "nothing is running".</summary>
    public bool ShowLoadError =>
        !IsLoading && HasRefreshError && Processes.Count == 0 && string.IsNullOrWhiteSpace(SearchText);

    /// <summary>No search and no failure, yet nothing to list (the host link is down, so no list has arrived).</summary>
    public bool ShowNoProcesses =>
        !IsLoading && !HasRefreshError && Processes.Count == 0 && string.IsNullOrWhiteSpace(SearchText);

    /// <summary>The "list below is the last one RemEx received" banner, only while there is a list below.</summary>
    public bool ShowRefreshBanner => HasRefreshError && !ShowLoadError;

    /// <summary>Shows a program's file in the PC's file manager; a seam so tests never spawn Explorer.</summary>
    internal Action<string> RevealInFileManager { get; set; } = FileManagerLauncher.Reveal;

    /// <summary>Puts text on the clipboard. The clipboard lives on the view, so the view wires this.</summary>
    public Func<string, Task>? CopyToClipboardAsync { get; set; }

    public ICommand RefreshCommand { get; }
    public ICommand KillProcessCommand { get; }
    public ICommand SortCommand { get; }

    /// <summary>Forwards the shell's reduced-motion setting for the busy placeholder's shimmer gate
    /// (RemEx-kjdi). <c>_shell</c> is optional (see the constructor) — a null shell just answers
    /// <see langword="false"/> here rather than throwing.</summary>
    /// <remarks>Accepted gap (review, RemEx-kjdi): no <c>PropertyChanged</c> is re-raised when
    /// <c>_shell.IsReducedMotion</c> changes live — low stakes, since reduced motion is a settings
    /// toggle, not something flipped mid-wait.</remarks>
    public bool IsReducedMotion => _shell?.IsReducedMotion ?? false;

    public TaskManagerViewModel(ConnectionViewModel connection, ShellViewModel? shell = null)
    {
        _connection = connection;
        _shell = shell;
        RefreshCommand = new AsyncRelayCommand(RefreshProcessesAsync);
        KillProcessCommand = new AsyncRelayCommand<ProcessInfo>(KillProcessAsync);
        SortCommand = new RelayCommand<string>(SortByColumn);

        _connection.ProcessListReceived += Connection_ProcessListReceived;
        _connection.PropertyChanged += Connection_PropertyChanged;
    }

    /// <summary>
    /// Clears the skeleton if the connection drops while a refresh is outstanding (review finding,
    /// RemEx-kjdi). <see cref="RefreshProcessesAsync"/>'s own post-await check only catches a
    /// refresh that was ALREADY disconnected; this catches the connected-then-dropped race, where
    /// <see cref="ConnectionViewModel.RequestProcessListAsync"/> has already returned (its guarded
    /// send is fire-and-forget) and no reply will ever arrive to run
    /// <see cref="ApplyReceivedProcessList"/>.
    /// </summary>
    private void Connection_PropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(ConnectionViewModel.IsConnected) && !_connection.IsConnected)
        {
            IsLoading = false;
        }
    }

    partial void OnSearchTextChanged(string value)
    {
        UpdateProcessList();
    }

    partial void OnIsLoadingChanged(bool value) => RaiseListStates();

    private void RaiseListStates()
    {
        OnPropertyChanged(nameof(ShowNoMatches));
        OnPropertyChanged(nameof(ShowLoadError));
        OnPropertyChanged(nameof(ShowNoProcesses));
        OnPropertyChanged(nameof(ShowRefreshBanner));
    }

    [RelayCommand]
    private void DismissKillError() => KillError = null;

    private static bool HasFilePath(ProcessInfo? process) => !string.IsNullOrEmpty(process?.FilePath);

    [RelayCommand(CanExecute = nameof(HasFilePath))]
    private void OpenFileLocation(ProcessInfo? process)
    {
        if (HasFilePath(process))
            RevealInFileManager(process!.FilePath);
    }

    [RelayCommand(CanExecute = nameof(HasFilePath))]
    private async Task CopyFilePathAsync(ProcessInfo? process)
    {
        if (HasFilePath(process) && CopyToClipboardAsync is { } copy)
            await copy(process!.FilePath);
    }

    private void SortByColumn(string? column)
    {
        if (string.IsNullOrEmpty(column)) return;
        if (SortBy == column)
        {
            SortDescending = !SortDescending;
        }
        else
        {
            SortBy = column;
            // CPU and memory read best biggest-first; names read A to Z (same rule as the phone).
            SortDescending = column != "Name";
        }
        UpdateProcessList();
    }

    private void Connection_ProcessListReceived(List<ProcessInfo> list)
    {
        Dispatcher.UIThread.Post(() => ApplyReceivedProcessList(list));
    }

    /// <summary>
    /// The real handler for a received process list. INTERNAL RATHER THAN PRIVATE (the RemEx-mzbn
    /// pattern <c>SettingsViewModel.ReplaceTrustedDevices</c> already uses): the production path
    /// above hops through <c>Dispatcher.UIThread.Post</c>, which never runs in a headless test, so a
    /// test driving <see cref="Connection_ProcessListReceived"/> would assert against a first-fill
    /// that never actually fills. Tests call this directly instead — the method production uses.
    /// </summary>
    internal void ApplyReceivedProcessList(List<ProcessInfo> list)
    {
        _lastRawProcesses = list;
        UpdateProcessList();
        IsLoading = false;
    }

    private void UpdateProcessList()
    {
        var query = _lastRawProcesses.Where(p => !ExcludedProcesses.Contains(p.Name)).AsEnumerable();

        if (!string.IsNullOrWhiteSpace(SearchText))
        {
            query = query.Where(p => p.Name.Contains(SearchText, StringComparison.OrdinalIgnoreCase) ||
                                     p.Id.ToString().Contains(SearchText));
        }

        query = SortBy switch
        {
            "Cpu" => SortDescending ? query.OrderByDescending(p => p.CpuUsage) : query.OrderBy(p => p.CpuUsage),
            "Memory" => SortDescending ? query.OrderByDescending(p => p.MemoryUsage) : query.OrderBy(p => p.MemoryUsage),
            _ => SortDescending ? query.OrderByDescending(p => p.Name) : query.OrderBy(p => p.Name),
        };

        var visible = query.ToList();
        MaxCpuUsage = ScaleMax(visible.Select(p => p.CpuUsage));
        MaxMemoryUsage = ScaleMax(visible.Select(p => (double)p.MemoryUsage));
        // Read before the swap: the ListBox's two-way SelectedItem pushes null back when its source is replaced.
        var selected = SelectedProcess;
        Processes = new ObservableCollection<ProcessInfo>(visible);
        if (selected is not null)
        {
            SelectedProcess = visible.FirstOrDefault(p =>
                p.Id == selected.Id && p.StartTimeUnixMs == selected.StartTimeUnixMs && p.Name == selected.Name);
        }
        RaiseListStates();
    }

    /// <summary>
    /// The mini bars' scale: the largest value in the list, or 1 when there is none or it is 0, so
    /// an idle host draws empty bars instead of dividing by zero. Same rule as the phone's
    /// <c>ProcessRows.scaleMax</c> (RemEx-kq10x.5).
    /// </summary>
    internal static double ScaleMax(IEnumerable<double> values)
    {
        var max = values.DefaultIfEmpty(0).Max();
        return max > 0 ? max : 1;
    }

    private async Task RefreshProcessesAsync()
    {
        if (Processes.Count == 0)
        {
            IsLoading = true;
        }

        try
        {
            await _connection.RequestProcessListAsync();
        }
        catch
        {
            IsLoading = false;
            throw;
        }

        // RequestProcessListAsync silently no-ops when the socket is not open
        // (ConnectionViewModel.SendGuardedAsync returns early rather than throwing or reporting
        // failure) - no reply will ever arrive to clear the flag via ApplyReceivedProcessList, so a
        // refresh issued while disconnected must not leave the skeleton shimmering forever
        // (review finding, RemEx-kjdi). The connected-then-dropped-before-the-reply race is instead
        // caught by Connection_PropertyChanged above, since IsConnected is still true here.
        if (!_connection.IsConnected)
        {
            IsLoading = false;
        }
    }

    /// <summary>
    /// Delegate set by the View to display a confirmation dialog.
    /// Parameters: (title, message, confirmButtonText). Returns true if the user confirmed.
    /// </summary>
    public Func<string, string, string, Task<bool>>? OnConfirmationRequested { get; set; }

    /// <summary>
    /// True when <paramref name="current"/> still contains the very process the user confirmed, so
    /// it is safe to act on <paramref name="confirmed"/>.<see cref="ProcessInfo.Id"/>.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Extracted and <c>internal</c> so the safety decision can be unit-tested directly; a PID-reuse
    /// race is not something to verify by hand.
    /// </para>
    /// <para>
    /// Fails CLOSED - anything short of an exact match reports "not present" and leaves the process
    /// running, because ending the wrong program has no undo. Comparisons are case-SENSITIVE on
    /// purpose: both sides come from the same host enumeration, so their casing is stable and a
    /// case-only difference means something genuinely changed. Ignoring case could only ever turn a
    /// mismatch into a match, which is the unsafe direction, and it would be plainly wrong on Linux,
    /// where two paths differing only in case are two different files.
    /// </para>
    /// <para>
    /// This deliberately does NOT use <see cref="ProcessInfo.StartTimeUnixMs"/>, even though it now
    /// exists (RemEx-on4n). Adding it here would tighten a check that can never be authoritative:
    /// whatever this concludes, the PID can still change hands during the network round trip that
    /// follows. The start-time comparison that actually decides is the host's, immediately before
    /// the kill, and duplicating it here would suggest this check carries a guarantee it cannot.
    /// What this one is for is failing CLOSED on the obvious case without a round trip at all.
    /// </para>
    /// </remarks>
    internal static bool ConfirmedTargetStillPresent(ProcessInfo confirmed, IReadOnlyList<ProcessInfo> current)
    {
        var match = current.FirstOrDefault(
            p => p.Id == confirmed.Id && string.Equals(p.Name, confirmed.Name, StringComparison.Ordinal));
        if (match is null)
        {
            return false;
        }

        // FilePath is empty when the host could not read it (access denied is common for processes
        // worth protecting), so it can only be compared when BOTH sides have one. Demanding equality
        // against an empty value would refuse every kill of a protected process.
        if (confirmed.FilePath.Length > 0
            && match.FilePath.Length > 0
            && !string.Equals(match.FilePath, confirmed.FilePath, StringComparison.Ordinal))
        {
            return false;
        }

        return true;
    }

    private async Task KillProcessAsync(ProcessInfo? process)
    {
        if (process == null) return;

        // Clear any previous failure before the dialog: cancelling this kill should not leave an
        // unrelated earlier error on screen.
        KillError = null;

        // Ending a process discards whatever that program had not saved, and there is no undo, so
        // confirm first (RemEx-6p1f). Deliberately fails CLOSED: if no dialog is wired the process
        // is left running, which is the safe outcome.
        if (OnConfirmationRequested is null
            || !await OnConfirmationRequested(
                LocalizationService.Instance["Confirm_KillProcess_Title"],
                string.Format(
                    LocalizationService.Instance["Confirm_KillProcess_Format"],
                    process.Name,
                    process.Id),
                LocalizationService.Instance["TaskMgr_KillProcess"]))
        {
            return;
        }

        // The dialog can sit open indefinitely while polling keeps REPLACING _lastRawProcesses
        // underneath, so by the time the user confirms, the captured PID may belong to a completely
        // different program - operating systems reuse PIDs freely, and the confirmation added by
        // RemEx-6p1f is what opened this window (the previous no-prompt behaviour acted at once).
        // Re-verify the target still matches what the dialog actually named before sending anything
        // (RemEx-2s91).
        //
        // There is no concurrent access here to defend against, so do NOT "harden" this with a lock
        // or Interlocked - that would only obscure why it is already safe. Connection_ProcessListReceived
        // writes _lastRawProcesses exclusively via Dispatcher.UIThread.Post, and this continuation also
        // runs on the UI thread. TWO SEPARATE REASONS, and an earlier version of this comment gave a
        // third that was simply wrong - that Avalonia never captures a SynchronizationContext, which
        // is the opposite of the truth (RemEx-rbfq):
        //
        //   - The dialog await above resumes on the UI thread even without a captured context:
        //     Avalonia's ShowDialog completes a plain TaskCompletionSource from the window's close
        //     handler, which already runs there, so the continuation runs inline on that thread.
        //   - The KillProcessWithResponseAsync await BELOW is the one that genuinely depends on the
        //     capture. Its TaskCompletionSource is built with RunContinuationsAsynchronously and
        //     completed by the receive loop, so the continuation cannot run on the completing thread;
        //     the captured context is what returns it to the UI thread before KillError - a bound
        //     property - is assigned. That is the concrete reason ConfigureAwait(false) is banned
        //     rather than merely discouraged.
        //
        // Either way this read is single-threaded access, not a race won by a lucky read. It also assigns a whole new list rather than mutating
        // this one, so even a hypothetical cross-thread reader could not see a half-updated collection.
        if (!ConfirmedTargetStillPresent(process, _lastRawProcesses))
        {
            KillError = string.Format(
                LocalizationService.Instance["TaskManager_KillTargetChanged"],
                process.Name,
                process.Id);
            await RefreshProcessesAsync();
            return;
        }

        var resp = await _connection.KillProcessWithResponseAsync(
            process.Id,
            expectedName: process.Name,
            expectedStartUnixMs: process.StartTimeUnixMs);
        if (!resp.Success)
        {
            // TaskManager_KillFailed existed in no .resx file at all, and LocalizationService's
            // indexer ends in "?? key", so this branch used to render the literal developer string
            // "TaskManager_KillFailed" on screen - in every language, English included. The old call
            // also passed process.Id into a format string that had no placeholder, so even had the
            // key existed the PID would have been dropped. Both are fixed here rather than deferred:
            // it is the same error surface this bead is extending (RemEx-2s91).
            KillError = string.IsNullOrWhiteSpace(resp.Message)
                ? string.Format(
                    LocalizationService.Instance["TaskManager_KillFailed"],
                    process.Name,
                    process.Id)
                : LocalizeKillFailure(resp.Message);
            System.Diagnostics.Debug.WriteLine($"Kill process failed: {KillError}");
        }
        await RefreshProcessesAsync();
    }

    /// <summary>
    /// Turns a host kill failure into a sentence in the user's language.
    /// </summary>
    /// <remarks>
    /// The host authors these in English and cannot do otherwise — it does not know which language
    /// this window is running in, and the phone does not share this resource file. So it sends
    /// <c>"code␟arg␟englishFallback"</c> and each client owns the wording, the same shape remote
    /// desktop already uses (RemEx-728, RemEx-r37a).
    /// <para>
    /// Untagged text is returned verbatim rather than replaced with something generic. That is the
    /// compatibility path — an older host sends plain English, and showing it is strictly better
    /// than discarding a specific reason for a vague one. Unknown codes fall back the same way,
    /// which is why the fallback must remain a complete sentence on the host side.
    /// </para>
    /// </remarks>
    public static string LocalizeKillFailure(string raw)
    {
        var parts = raw.Split(ProcessKillErrorCodes.Delimiter);
        if (parts.Length < 3)
            return raw;

        var code = parts[0];
        var arg = parts[1];
        // Rejoin, so a fallback that happens to contain the delimiter survives intact.
        var fallback = string.Join(ProcessKillErrorCodes.Delimiter, parts.Skip(2));

        return code switch
        {
            ProcessKillErrorCodes.AccessDenied => LocalizationService.Instance["TaskManager_KillErrAccessDenied"],
            ProcessKillErrorCodes.NotRunning => LocalizationService.Instance["TaskManager_KillErrNotRunning"],
            ProcessKillErrorCodes.IdentityMismatch when !string.IsNullOrWhiteSpace(arg) =>
                string.Format(LocalizationService.Instance["TaskManager_KillErrIdentityChangedFormat"], arg),
            ProcessKillErrorCodes.IdentityMismatch => LocalizationService.Instance["TaskManager_KillErrNotRunning"],
            ProcessKillErrorCodes.Failed => LocalizationService.Instance["TaskManager_KillErrFailed"],
            _ => string.IsNullOrWhiteSpace(fallback) ? raw : fallback,
        };
    }

    public void StartPolling()
    {
        _pollingCts?.Cancel();
        _pollingCts = new CancellationTokenSource();
        _ = PollAsync(_pollingCts.Token);
    }

    public void StopPolling()
    {
        _pollingCts?.Cancel();
    }

    private Task PollAsync(CancellationToken ct) => PollAsync(ct, RefreshProcessesAsync, PollInterval);

    private static readonly TimeSpan PollInterval = TimeSpan.FromSeconds(2);

    /// <summary>
    /// The poll loop, with the refresh and the pause between rounds passed in so a test can drive a
    /// failing refresh without a live host.
    /// </summary>
    internal async Task PollAsync(CancellationToken ct, Func<Task> refresh, TimeSpan interval)
    {
        while (!ct.IsCancellationRequested)
        {
            try
            {
                // Perf audit P0-9: OnLoaded/OnUnloaded only gate visual-tree attachment, not the
                // window being minimized or hidden to tray, so a cached-but-still-loaded page kept
                // rebuilding the process ObservableCollection every 2s with nothing to look at. A
                // null shell (design-time / tests) polls unconditionally, same as before this row.
                if (_shell is { IsWindowVisible: false })
                {
                    await WaitForWindowVisibleAsync(ct);
                    continue;
                }

                await refresh();
                HasRefreshError = false;
                await Task.Delay(interval, ct);
            }
            catch (OperationCanceledException) { /* polling was cancelled because the view went away */ }
            catch (Exception ex)
            {
                // The retry pause lives in its OWN try: Task.Delay(ct) throws when polling is stopped
                // during it, and from inside this catch block that exception escaped the loop and
                // faulted the fire-and-forget poll task unobserved.
                InMemoryLogSink.Append(LogLevel.Warning, "Processes", "Refreshing the process list failed", ex);
                HasRefreshError = true;
                try { await Task.Delay(interval, ct); }
                catch (OperationCanceledException) { /* polling was stopped while waiting to retry */ }
            }
        }
    }

    /// <summary>Suspends until the shell's window becomes visible again, woken by
    /// <see cref="ShellViewModel.IsWindowVisible"/>'s PropertyChanged rather than polling.</summary>
    private async Task WaitForWindowVisibleAsync(CancellationToken ct)
    {
        if (_shell is not { } shell)
            return;

        var tcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        PropertyChangedEventHandler handler = (_, e) =>
        {
            if (e.PropertyName == nameof(ShellViewModel.IsWindowVisible) && shell.IsWindowVisible)
                tcs.TrySetResult();
        };
        shell.PropertyChanged += handler;
        try
        {
            using var registration = ct.Register(() => tcs.TrySetCanceled(ct));
            await tcs.Task;
        }
        finally
        {
            shell.PropertyChanged -= handler;
        }
    }

    public void Dispose()
    {
        _connection.ProcessListReceived -= Connection_ProcessListReceived;
        _connection.PropertyChanged -= Connection_PropertyChanged;
        StopPolling();
    }
}
